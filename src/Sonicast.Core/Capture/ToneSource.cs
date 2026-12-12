using System.Diagnostics;
using Sonicast.Core.Audio;

namespace Sonicast.Core.Capture;

/// <summary>
/// Generates a safe, low-amplitude sine test tone in the canonical format. The producer thread is paced by the
/// monotonic host clock (Stopwatch) and writes small blocks so readers stay fed. A short fade-in avoids a start click.
/// Playback only happens when the engine renders it; constructing or initializing this source is silent.
/// </summary>
public sealed class ToneSource : IAudioSource
{
    /// <summary>Default amplitude: 0.1 linear (−20 dBFS).</summary>
    public const float DefaultAmplitude = 0.1f;

    /// <summary>Hard upper bound for amplitude: 0.5 linear (≈ −6 dBFS).</summary>
    public const float MaxAmplitude = 0.5f;

    private const int BlockFrames = 240;          // 5 ms at 48 kHz
    private const double LeadSeconds = 0.010;     // stay slightly ahead of real time
    private const double FadeInSeconds = 0.050;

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

        _frequency = frequencyHz;
        _amplitude = amplitude;
        Format = AudioFormat.Float32(sampleRate, channels);
        _block = new float[BlockFrames * channels];
    }

    /// <inheritdoc />
    public string Description => $"tone {_frequency:0.##} Hz, amplitude {_amplitude:0.###} ({20 * Math.Log10(_amplitude):0.#} dBFS)";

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
        _thread = new Thread(() => Run(writer)) { IsBackground = true, Name = "Sonicast tone source" };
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
            var gain = n < fadeFrames ? n / fadeFrames : 1.0;
            var value = (float)(_amplitude * gain * Math.Sin(2 * Math.PI * _frequency * n / rate));
            for (var c = 0; c < channels; c++)
            {
                destination[(i * channels) + c] = value;
            }
        }
    }

    private void Run(IFrameWriter writer)
    {
        try
        {
            var rate = Format.SampleRate;
            var clock = Stopwatch.StartNew();
            long produced = 0;
            while (!_stopRequested)
            {
                var due = (long)((clock.Elapsed.TotalSeconds + LeadSeconds) * rate);
                while (produced + BlockFrames <= due && !_stopRequested)
                {
                    Generate(_block, produced);
                    writer.Write(_block);
                    produced += BlockFrames;
                    Interlocked.Exchange(ref _framesProduced, produced);
                }

                // The tone thread is a producer, not a device-paced render thread: a short sleep is acceptable here.
                Thread.Sleep(2);
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _fault, ex);
        }
    }
}
