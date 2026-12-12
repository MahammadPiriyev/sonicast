using System.Diagnostics;
using Sonicast.Core.Buffers;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Windows;

namespace Sonicast.Core.Rendering;

/// <summary>
/// One independent render pipeline: ring reader → channel map + gain + clamp → render sink, on its own thread.
/// Any exception is contained here (state <see cref="PipelineState.Faulted"/>); it never reaches the capture
/// or other pipelines. The steady-state loop performs no allocations, locks, or logging.
/// </summary>
public sealed class EndpointPipeline : IDisposable
{
    private readonly IRenderSink _sink;               // owned: disposed in Dispose
    private readonly BroadcastRing _ring;             // not owned
    private readonly PipelineOptions _options;
    private DriftEstimator? _drift;                   // control-thread only; created lazily
    private RingReader? _reader;
    private ChannelMapper? _mapper;
    private float[] _readScratch = [];
    private float[] _writeScratch = [];
    private Thread? _thread;
    private volatile bool _stopRequested;
    private volatile bool _muted;
    private volatile bool _mmcss;
    private int _state = (int)PipelineState.Created;  // Volatile/Interlocked access only
    private string? _error;
    private long _framesDelivered;
    private long _waitTimeouts;
    private int _lastPadding;

    // Timing sample published by the render thread with a sequence counter (odd = write in progress).
    private long _timingSeq;
    private long _timingFrames;
    private long _timingQpc;
    private long _lastTimingSeqConsumed = -1;
    private int _targetLatencyFrames;
    private bool _disposed;

    /// <summary>Creates a pipeline that takes ownership of <paramref name="sink"/>.</summary>
    public EndpointPipeline(IRenderSink sink, BroadcastRing ring, PipelineOptions options)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _ring = ring ?? throw new ArgumentNullException(nameof(ring));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.Gain is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Gain must be in [0, 1].");
        }
    }

    /// <summary>Exact endpoint ID.</summary>
    public string EndpointId => _sink.EndpointId;

    /// <summary>Current state (thread-safe).</summary>
    public PipelineState State => (PipelineState)Volatile.Read(ref _state);

    /// <summary>Failure reason, if any (thread-safe).</summary>
    public string? Error => Volatile.Read(ref _error);

    /// <summary>
    /// Opens the device. Failure is contained: returns false and sets <see cref="PipelineState.Failed"/>.
    /// </summary>
    public bool TryInitialize(int sampleRate)
    {
        try
        {
            _sink.Initialize(sampleRate);
            var format = _sink.Format;
            if (!format.IsFloat32 || format.SampleRate != sampleRate)
            {
                throw new InvalidOperationException($"Sink returned unexpected format {format}.");
            }

            _mapper = new ChannelMapper(_ring.Channels, format.Channels, format.ChannelMask);
            var frames = Math.Max(_sink.BufferFrames, 1);
            _readScratch = new float[frames * _ring.Channels];
            _writeScratch = new float[frames * format.Channels];

            // The reader must buffer more than one device request plus one source chunk, otherwise every request
            // underruns (review M4). Margin: 30 ms for source packet size and scheduling jitter.
            var minimum = frames + (sampleRate * 30 / 1000);
            _targetLatencyFrames = Math.Min(Math.Max(_options.TargetLatencyFrames, minimum), _ring.MaxTargetLatencyFrames);
            SetState(PipelineState.Ready);
            return true;
        }
        catch (Exception ex)
        {
            Fail(PipelineState.Failed, ex);
            return false;
        }
    }

    /// <summary>Starts the render thread. Only valid in <see cref="PipelineState.Ready"/>.</summary>
    public void Start()
    {
        if (State != PipelineState.Ready)
        {
            throw new InvalidOperationException($"Pipeline is {State}, not Ready.");
        }

        _reader = _ring.CreateReader(_targetLatencyFrames);
        _stopRequested = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "Sonicast render " + _sink.DisplayName };
        _thread.Start();
    }

    /// <summary>Signals the render thread to stop (non-blocking).</summary>
    public void RequestStop() => _stopRequested = true;

    /// <summary>Waits for the render thread. Returns false if it did not exit in time.</summary>
    public bool Join(TimeSpan timeout)
    {
        var thread = _thread;
        return thread is null || thread.Join(timeout);
    }

    /// <summary>Desired native-mute flag (D-010), independent of the current state.</summary>
    public bool IsMutedNative => _muted;

    /// <summary>Frames this reader keeps buffered (configured target raised to fit the device buffer).</summary>
    public int TargetLatencyFrames => _targetLatencyFrames;

    /// <summary>
    /// Mutes or unmutes rendering (silence is written; the reader keeps advancing). The flag applies in any state,
    /// including before the render thread has started; the visible state only swaps Running ↔ MutedNative with a
    /// compare-exchange, so a terminal state (Faulted, Stopped, Failed) is never overwritten (review M1).
    /// </summary>
    public void SetMutedNative(bool muted)
    {
        _muted = muted;
        SyncMuteState();
    }

    /// <summary>
    /// Marks this pipeline as rejected before start (e.g. rule R1 at pipeline start). Only valid before
    /// <see cref="Start"/>.
    /// </summary>
    public void Reject(string reason)
    {
        if (_thread is not null)
        {
            throw new InvalidOperationException("Pipeline already started.");
        }

        Volatile.Write(ref _error, reason);
        SetState(PipelineState.Failed);
    }

    /// <summary>Builds a diagnostic snapshot. Control thread only (feeds the drift estimator).</summary>
    public EndpointSnapshot GetSnapshot()
    {
        var reader = _reader;
        if (_drift is null && State is PipelineState.Running or PipelineState.MutedNative)
        {
            _drift = new DriftEstimator(_sink.Format.SampleRate);
        }

        if (_drift is not null && TryReadTiming(out var frames, out var qpc, out var seq) && seq != _lastTimingSeqConsumed)
        {
            _lastTimingSeqConsumed = seq;
            _drift.AddSample(frames, qpc);
        }

        var drift = _drift?.DriftPpm;
        var initialized = State is not (PipelineState.Created or PipelineState.Failed);
        return new EndpointSnapshot
        {
            EndpointId = _sink.EndpointId,
            DisplayName = _sink.DisplayName,
            State = State,
            Error = Error,
            RenderFormat = initialized ? _sink.Format : null,
            BufferFrames = initialized ? _sink.BufferFrames : 0,
            EstimatedStreamLatencyMs = initialized ? _sink.StreamLatencyMilliseconds : null,
            FramesDelivered = Interlocked.Read(ref _framesDelivered),
            FramesRead = reader?.FramesRead ?? 0,
            SilenceFrames = reader?.SilenceFrames ?? 0,
            Underruns = reader?.UnderrunCount ?? 0,
            Overruns = reader?.OverrunCount ?? 0,
            DroppedFrames = reader?.DroppedFrames ?? 0,
            RingBufferedFrames = reader?.AvailableFrames ?? 0,
            DevicePaddingFrames = Volatile.Read(ref _lastPadding),
            TargetLatencyFrames = _targetLatencyFrames,
            WaitTimeouts = Interlocked.Read(ref _waitTimeouts),
            MmcssRegistered = _mmcss,
            EstimatedDriftPpm = drift,
        };
    }

    /// <summary>Stops (if needed) and disposes the sink. Call after <see cref="Join"/> succeeded.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopRequested = true;
        _sink.Dispose();
    }

    private void Run()
    {
        var mmcssHandle = IntPtr.Zero;
        try
        {
            if (_options.RegisterMmcss)
            {
                mmcssHandle = Mmcss.TryRegister("Audio", out _);
                _mmcss = mmcssHandle != IntPtr.Zero;
            }

            // Pre-fill the device buffer with silence before Start to avoid an initial glitch.
            var prefill = _sink.GetWritableFrames();
            if (prefill > 0)
            {
                var span = _writeScratch.AsSpan(0, prefill * _sink.Format.Channels);
                span.Clear();
                _sink.Write(span);
            }

            _sink.Start();
            Interlocked.CompareExchange(ref _state, (int)(_muted ? PipelineState.MutedNative : PipelineState.Running), (int)PipelineState.Ready);
            RenderLoop();
            SetState(PipelineState.Stopped);
        }
        catch (Exception ex)
        {
            Fail(PipelineState.Faulted, ex);
        }
        finally
        {
            _sink.Stop();
            if (mmcssHandle != IntPtr.Zero)
            {
                Mmcss.Revert(mmcssHandle);
            }
        }
    }

    private void RenderLoop()
    {
        var reader = _reader!;
        var mapper = _mapper!;
        var srcChannels = _ring.Channels;
        var dstChannels = _sink.Format.Channels;
        var maxFrames = _readScratch.Length / srcChannels;
        var timingInterval = Stopwatch.Frequency * _options.TimingSampleMilliseconds / 1000;
        var stallLimit = Math.Max(1, _options.StallFaultMilliseconds / Math.Max(1, _options.WaitTimeoutMilliseconds));
        var consecutiveTimeouts = 0;
        var nextTiming = Stopwatch.GetTimestamp();

        while (!_stopRequested)
        {
            if (!_sink.WaitForBufferRequest(_options.WaitTimeoutMilliseconds))
            {
                Interlocked.Increment(ref _waitTimeouts);
                if (++consecutiveTimeouts >= stallLimit)
                {
                    throw new TimeoutException($"Device stopped requesting data for {_options.StallFaultMilliseconds} ms.");
                }

                continue;
            }

            consecutiveTimeouts = 0;
            var writable = _sink.GetWritableFrames();
            if (writable <= 0)
            {
                continue;
            }

            var frames = Math.Min(writable, maxFrames);
            var src = _readScratch.AsSpan(0, frames * srcChannels);
            var dst = _writeScratch.AsSpan(0, frames * dstChannels);

            // Always read, even when muted, so the cursor stays current and the ring never laps this reader.
            reader.Read(src);
            if (_muted)
            {
                dst.Clear();
            }
            else
            {
                mapper.Map(src, dst, frames, _options.Gain);
            }

            _sink.Write(dst);
            Interlocked.Add(ref _framesDelivered, frames);
            SyncMuteState();
            Volatile.Write(ref _lastPadding, _sink.GetPaddingFrames());

            var now = Stopwatch.GetTimestamp();
            if (now >= nextTiming)
            {
                nextTiming = now + timingInterval;
                if (_sink.TryGetTiming(out var timing))
                {
                    PublishTiming(timing.DevicePositionFrames, timing.QpcTicks);
                }
            }
        }
    }

    private void PublishTiming(long frames, long qpc)
    {
        Interlocked.Increment(ref _timingSeq);          // odd: write in progress
        Volatile.Write(ref _timingFrames, frames);
        Volatile.Write(ref _timingQpc, qpc);
        Interlocked.Increment(ref _timingSeq);          // even: stable
    }

    private bool TryReadTiming(out long frames, out long qpc, out long seq)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var before = Interlocked.Read(ref _timingSeq);
            frames = Volatile.Read(ref _timingFrames);
            qpc = Volatile.Read(ref _timingQpc);
            var after = Interlocked.Read(ref _timingSeq);
            if (before == after && (before & 1) == 0 && before > 0)
            {
                seq = before;
                return true;
            }
        }

        frames = qpc = seq = 0;
        return false;
    }

    private void SetState(PipelineState state) => Volatile.Write(ref _state, (int)state);

    /// <summary>Reconciles the visible state with the mute flag; never leaves a terminal state.</summary>
    private void SyncMuteState()
    {
        if (_muted)
        {
            Interlocked.CompareExchange(ref _state, (int)PipelineState.MutedNative, (int)PipelineState.Running);
        }
        else
        {
            Interlocked.CompareExchange(ref _state, (int)PipelineState.Running, (int)PipelineState.MutedNative);
        }
    }

    private void Fail(PipelineState state, Exception ex)
    {
        var hr = ex.HResult != 0 ? $" (HRESULT 0x{ex.HResult:X8})" : string.Empty;
        Volatile.Write(ref _error, $"{ex.GetType().Name}: {ex.Message}{hr}");
        SetState(state);
    }
}
