using System.Diagnostics;
using Sonicast.Core.Audio;

namespace Sonicast.Core.Capture;

/// <summary>
/// Generates a safe, low-amplitude sine test tone, continuous or as short periodic beeps, in the canonical format.
/// The producer thread writes fixed 10 ms blocks on the monotonic host clock through an <see cref="IProducerTimer"/>,
/// so the source publishes like a capture device rather than in timer-tick bursts. A short fade-in avoids a start
/// click and every beep has raised-cosine edges. Playback only happens when the engine renders it; constructing or
/// initializing this source is silent.
/// </summary>
public sealed class ToneSource : IAudioSource
{
    /// <summary>Default amplitude: 0.1 linear (−20 dBFS).</summary>
    public const float DefaultAmplitude = 0.1f;

    /// <summary>Hard upper bound for amplitude: 0.5 linear (≈ −6 dBFS).</summary>
    public const float MaxAmplitude = 0.5f;

    /// <summary>Default beep length.</summary>
    public static readonly TimeSpan DefaultBeepLength = TimeSpan.FromMilliseconds(40);

    /// <summary>Default beep interval.</summary>
    public static readonly TimeSpan DefaultBeepInterval = TimeSpan.FromSeconds(1);

    private const double BlockSeconds = 0.010;    // one block per 10 ms, like a shared-mode capture packet
    private const double LeadSeconds = 0.010;     // stay slightly ahead of real time
    private const double FadeInSeconds = 0.050;
    private const double BeepEdgeSeconds = 0.002;
    private const double MaximumCatchUpSeconds = 0.1;

    private readonly int _blockFrames;
    private readonly long _beepPeriodFrames;      // 0: continuous tone
    private readonly long _beepFrames;
    private readonly Func<IProducerTimer> _timerFactory;

    private readonly double _frequency;
    private readonly float _amplitude;
    private readonly float[] _block;              // owned; reused by the producer thread only
    private Thread? _thread;                      // owned; joined in Stop
    private volatile bool _stopRequested;
    private long _framesProduced;
    private Exception? _fault;

    /// <summary>Creates a tone source.</summary>
    /// <param name="frequencyHz">Tone frequency, 20–20000 Hz.</param>
    /// <param name="amplitude">Linear amplitude in (0, <see cref="MaxAmplitude"/>].</param>
    /// <param name="sampleRate">Output sample rate (default 48 kHz).</param>
    /// <param name="channels">Interleaved channels (default stereo).</param>
    public ToneSource(double frequencyHz = 440, float amplitude = DefaultAmplitude, int sampleRate = 48000, int channels = 2)
        : this(frequencyHz, amplitude, sampleRate, channels, null, null, null)
    {
    }

    /// <summary>Creates a tone or beep source.</summary>
    /// <param name="frequencyHz">Tone frequency, 20–20000 Hz.</param>
    /// <param name="amplitude">Linear amplitude in (0, <see cref="MaxAmplitude"/>].</param>
    /// <param name="sampleRate">Output sample rate.</param>
    /// <param name="channels">Interleaved channels.</param>
    /// <param name="beepInterval">Null for a continuous tone; otherwise the beep period (0.1–10 s). The first beep
    /// starts half a period after the start.</param>
    /// <param name="beepLength">Beep length (5–500 ms, shorter than the interval); default 40 ms.</param>
    /// <param name="timerFactory">Creates the pacing timer on the producer thread; the source disposes it. Default:
    /// <see cref="SleepProducerTimer"/>.</param>
    public ToneSource(double frequencyHz, float amplitude, int sampleRate, int channels, TimeSpan? beepInterval,
        TimeSpan? beepLength, Func<IProducerTimer>? timerFactory)
    {
        if (!(frequencyHz >= 20 && frequencyHz <= 20000)) // also rejects NaN (QA-01)
        {
            throw new ArgumentOutOfRangeException(nameof(frequencyHz), frequencyHz, "Frequency must be between 20 and 20000 Hz.");
        }

        if (!(amplitude > 0f && amplitude <= MaxAmplitude))
        {
            throw new ArgumentOutOfRangeException(nameof(amplitude), amplitude, $"Amplitude must be in (0, {MaxAmplitude}].");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);

        if (beepInterval is { } interval)
        {
            var length = beepLength ?? DefaultBeepLength;
            if (!(interval.TotalSeconds >= 0.1 && interval.TotalSeconds <= 10))
            {
                throw new ArgumentOutOfRangeException(nameof(beepInterval), interval, "Beep interval must be between 0.1 and 10 s.");
            }

            if (!(length.TotalMilliseconds >= 5 && length.TotalMilliseconds <= 500 && length < interval))
            {
                throw new ArgumentOutOfRangeException(nameof(beepLength), length, "Beep length must be 5–500 ms and shorter than the interval.");
            }

            _beepPeriodFrames = (long)Math.Round(interval.TotalSeconds * sampleRate);
            _beepFrames = (long)Math.Round(length.TotalSeconds * sampleRate);
        }
        else if (beepLength is not null)
        {
            throw new ArgumentException("A beep length needs a beep interval.", nameof(beepLength));
        }

        _frequency = frequencyHz;
        _amplitude = amplitude;
        Format = AudioFormat.Float32(sampleRate, channels);
        _blockFrames = Math.Max(1, (int)Math.Round(sampleRate * BlockSeconds));
        _block = new float[_blockFrames * channels];
        _timerFactory = timerFactory ?? (() => new SleepProducerTimer());
    }

    /// <inheritdoc />
    public string Description => _beepPeriodFrames == 0
        ? $"tone {_frequency:0.##} Hz, amplitude {_amplitude:0.###} ({20 * Math.Log10(_amplitude):0.#} dBFS)"
        : $"beep {_frequency:0.##} Hz, {_beepFrames * 1000.0 / Format.SampleRate:0} ms every " +
          $"{_beepPeriodFrames * 1000.0 / Format.SampleRate:0} ms, amplitude {_amplitude:0.###} ({20 * Math.Log10(_amplitude):0.#} dBFS)";

    /// <summary>Beep period in frames, or 0 for a continuous tone.</summary>
    public long BeepPeriodFrames => _beepPeriodFrames;

    /// <inheritdoc />
    public AudioFormat Format { get; }

    /// <inheritdoc />
    public long FramesProduced => Interlocked.Read(ref _framesProduced);

    /// <inheritdoc />
    public Exception? Fault => Volatile.Read(ref _fault);

    /// <inheritdoc />
    public void Initialize()
    {
        // Nothing to open: the tone is generated in-process.
    }

    /// <inheritdoc />
    public void Start(IFrameWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (writer.Channels != Format.Channels)
        {
            throw new ArgumentException("Writer channel count does not match the tone format.", nameof(writer));
        }

        if (_thread is not null)
        {
            throw new InvalidOperationException("Tone source already started.");
        }

        _stopRequested = false;
        // Above normal priority: a late producer wake is a publication hiccup every endpoint has to absorb.
        _thread = new Thread(() => Run(writer)) { IsBackground = true, Name = "Sonicast tone source", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    /// <inheritdoc />
    public void Stop()
    {
        _stopRequested = true;
        var thread = _thread;
        if (thread is not null && thread != Thread.CurrentThread)
        {
            thread.Join();
        }

        _thread = null;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>
    /// Fills <paramref name="destination"/> with tone samples starting at absolute frame <paramref name="startFrame"/>.
    /// Pure function of its inputs (deterministic; used by tests).
    /// </summary>
    internal void Generate(Span<float> destination, long startFrame)
    {
        var channels = Format.Channels;
        var rate = (double)Format.SampleRate;
        var fadeFrames = FadeInSeconds * rate;
        var frames = destination.Length / channels;
        for (var i = 0; i < frames; i++)
        {
            var n = startFrame + i;
            var gain = (n < fadeFrames ? n / fadeFrames : 1.0) * BeepGain(n, rate);
            var value = (float)(_amplitude * gain * Math.Sin(2 * Math.PI * _frequency * n / rate));
            for (var c = 0; c < channels; c++)
            {
                destination[(i * channels) + c] = value;
            }
        }
    }

    /// <summary>Beep envelope at absolute frame <paramref name="n"/>: 1 for a continuous tone.</summary>
    private double BeepGain(long n, double rate)
    {
        if (_beepPeriodFrames == 0)
        {
            return 1.0;
        }

        // Beeps start half a period in, so the first one is not inside the start fade.
        long phase = (n + (_beepPeriodFrames / 2)) % _beepPeriodFrames;
        if (phase >= _beepFrames)
        {
            return 0.0;
        }

        double edge = BeepEdgeSeconds * rate;
        double distance = Math.Min(phase, _beepFrames - 1 - phase);
        return distance >= edge ? 1.0 : 0.5 - (0.5 * Math.Cos(Math.PI * distance / edge));
    }

    private void Run(IFrameWriter writer)
    {
        try
        {
            using var timer = _timerFactory();
            var rate = Format.SampleRate;
            var start = Stopwatch.GetTimestamp();
            var ticksPerFrame = Stopwatch.Frequency / (double)rate;
            long produced = 0;
            while (!_stopRequested)
            {
                // Write every block whose time (minus the lead) has come, then wait for the next block boundary.
                var due = (long)((((Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency) + LeadSeconds) * rate);
                if (due - produced > MaximumCatchUpSeconds * rate)
                {
                    // After a long stall (suspend, debugger) restart the schedule instead of flooding the readers with
                    // every missed block; the waveform stays continuous, only its timeline moves.
                    start += (long)((due - produced - _blockFrames) * ticksPerFrame);
                    due = produced + _blockFrames;
                }

                while (produced + _blockFrames <= due && !_stopRequested)
                {
                    Generate(_block, produced);
                    writer.Write(_block);
                    produced += _blockFrames;
                    Interlocked.Exchange(ref _framesProduced, produced);
                }

                var next = start + (long)(((produced + _blockFrames) - (LeadSeconds * rate)) * ticksPerFrame);
                timer.WaitUntil(next);
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _fault, ex);
        }
    }
}
