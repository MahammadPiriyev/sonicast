using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Rendering;

/// <summary>
/// One independent render pipeline: ring reader → channel map + gain + clamp → render sink, on its own thread.
/// Any exception is contained here (state <see cref="PipelineState.Faulted"/>); it never reaches the capture
/// or other pipelines. The steady-state loop performs no allocations, locks, or logging.
/// Call initialization, start, diagnostics and disposal on the owning control thread.
/// </summary>
public sealed class EndpointPipeline : IDisposable
{
    private readonly IRenderSink _sink;               // owned: disposed in Dispose
    private readonly BroadcastRing _ring;             // not owned
    private readonly PipelineOptions _options;
    private DriftEstimator? _drift;                   // control-thread only; created lazily
    private RingReader? _reader;
    private ChannelMapper? _mapper;
    private AudioFormat? _renderFormat;
    private double? _estimatedStreamLatencyMs;
    private float[] _readScratch = [];
    private float[] _writeScratch = [];
    private Thread? _thread;
    private volatile bool _stopRequested;
    private volatile bool _muted;
    private volatile bool _realtimeSchedulingEnabled;
    private int _state = (int)PipelineState.Created;  // Volatile/Interlocked access only
    private string? _error;
    private long _framesDelivered;
    private long _waitTimeouts;
    private int _lastPadding;
    private int _bufferFrames;
    private long _lastProcessingTicks = -1;
    private RenderTiming? _lastRenderTiming;

    // Timing sample published by the render thread with a sequence counter (odd = write in progress).
    private long _timingSeq;
    private long _timingFrames;
    private long _timingTimestamp;
    private long _lastTimingSeqConsumed = -1;
    private int _targetLatencyFrames;
    private int _syncBaseTarget;
    private int _requestedTarget;
    private EndpointSynchronizer? _synchronizer; // only touched by the render thread after Start
    internal int DeviceBufferFrames => _bufferFrames;
    private bool _disposed;

    /// <summary>Creates a pipeline that takes ownership of <paramref name="sink"/>.</summary>
    public EndpointPipeline(IRenderSink sink, BroadcastRing ring, PipelineOptions options)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _ring = ring ?? throw new ArgumentNullException(nameof(ring));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (!(options.Gain is >= 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Gain must be in [0, 1].");
        }

        if (options.WaitTimeoutMilliseconds <= 0 || options.StallFaultMilliseconds <= 0 ||
            options.TimingSampleMilliseconds <= 0 || options.TargetLatencyFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Timing and buffer settings must be positive.");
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
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State != PipelineState.Created)
        {
            throw new InvalidOperationException($"Pipeline is {State}, not Created.");
        }

        try
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
            _sink.Initialize(sampleRate);
            var format = _sink.Format;
            if (!format.IsFloat32 || format.SampleRate != sampleRate)
            {
                throw new InvalidOperationException($"Sink returned unexpected format {format}.");
            }

            var frames = _sink.BufferFrames;
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
            _mapper = new ChannelMapper(_ring.Channels, format.Channels, format.ChannelMask, ChannelMapper.MinusOneDbfs);
            if (!_mapper.SupportsInPlace)
            {
                _readScratch = new float[checked(frames * _ring.Channels)];
            }

            _writeScratch = new float[checked(frames * format.Channels)];

            // The reader must buffer more than one device request plus one source chunk, otherwise every request
            // underruns (review M4). Margin: 30 ms for source packet size and scheduling jitter.
            var minimum = frames + (sampleRate * 30L / 1000);
            _targetLatencyFrames = (int)Math.Min(Math.Max(_options.TargetLatencyFrames, minimum), _ring.MaxTargetLatencyFrames);
            _estimatedStreamLatencyMs = _sink.StreamLatencyMilliseconds;
            _bufferFrames = frames;
            _renderFormat = format;
            SetState(PipelineState.Ready);
            return true;
        }
        catch (Exception ex)
        {
            Fail(PipelineState.Failed, ex);
            return false;
        }
    }

    internal bool ConfigureSynchronization(int commonTargetFrames, int extraFrames)
    {
        var target = (long)commonTargetFrames + extraFrames;
        if (target + 2 > _ring.MaxTargetLatencyFrames)
        {
            Reject("Synchronization delay exceeds the ring capacity. Reduce the delay or increase RingSeconds.");
            return false;
        }

        _syncBaseTarget = commonTargetFrames;
        _targetLatencyFrames = (int)target;
        _requestedTarget = _targetLatencyFrames;
        _synchronizer = new EndpointSynchronizer(_renderFormat!.Value.SampleRate, _targetLatencyFrames);
        return true;
    }

    internal bool TryRequestDelay(int extraFrames)
    {
        if (_synchronizer is null || State is PipelineState.Created or PipelineState.Stopped or
            PipelineState.Failed or PipelineState.Faulted)
        {
            return false;
        }

        var target = (long)_syncBaseTarget + extraFrames;
        if (target + 2 > _ring.MaxTargetLatencyFrames)
        {
            return false;
        }

        Volatile.Write(ref _requestedTarget, (int)target);
        return true;
    }

    /// <summary>Starts the render thread. Only valid in <see cref="PipelineState.Ready"/>.</summary>
    public void Start() => TryStart();

    internal bool TryStart()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State != PipelineState.Ready || _thread is not null || _stopRequested)
        {
            throw new InvalidOperationException($"Pipeline cannot start from its current state ({State}).");
        }

        try
        {
            var thread = new Thread(Run) { IsBackground = true, Name = "Sonicast render " + _sink.DisplayName };
            _reader = _ring.CreateReader(_targetLatencyFrames);
            thread.Start();
            _thread = thread;
            return true;
        }
        catch (Exception ex)
        {
            Fail(PipelineState.Failed, ex);
            return false;
        }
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
    public int TargetLatencyFrames => Volatile.Read(ref _targetLatencyFrames);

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
        if (_synchronizer is null && _drift is null && State is (PipelineState.Running or PipelineState.MutedNative))
        {
            _drift = new DriftEstimator(_renderFormat!.Value.SampleRate);
        }

        if (TryReadTiming(out var frames, out var timestamp, out var seq) && seq != _lastTimingSeqConsumed)
        {
            _lastTimingSeqConsumed = seq;
            _lastRenderTiming = new RenderTiming(frames, timestamp);
            _drift?.AddSample(frames, timestamp);
        }

        var sync = _synchronizer?.GetSnapshot(Stopwatch.GetTimestamp());
        if (sync is { } metrics && State is (PipelineState.Stopped or PipelineState.MutedNative or
            PipelineState.Failed or PipelineState.Faulted))
        {
            sync = metrics with { State = EndpointSyncState.Degraded };
        }
        var drift = sync is { } synchronization ? synchronization.EstimatedDriftPpm : _drift?.DriftPpm;
        var sampleRate = _renderFormat?.SampleRate;
        var pad = Volatile.Read(ref _lastPadding);
        var ringFrames = reader?.AvailableFrames ?? 0;
        var processingTicks = Volatile.Read(ref _lastProcessingTicks);
        return new EndpointSnapshot
        {
            EndpointId = _sink.EndpointId,
            DisplayName = _sink.DisplayName,
            State = State,
            Error = Error,
            RenderFormat = _renderFormat,
            BufferFrames = _bufferFrames,
            EstimatedStreamLatencyMs = _estimatedStreamLatencyMs,
            LastRenderTiming = _lastRenderTiming,
            LastProcessingDuration = processingTicks >= 0 ? Stopwatch.GetElapsedTime(0, processingTicks) : null,
            Synchronization = sync,
            SyncAddedDelayMilliseconds = _synchronizer is not null && sampleRate is { } rate
                ? (Volatile.Read(ref _requestedTarget) - _syncBaseTarget) * 1000d / rate : 0,
            EstimatedQueueMilliseconds = sampleRate is { } queueRate && Interlocked.Read(ref _framesDelivered) > 0
                ? pad * 1000d / queueRate : null,
            EstimatedRingMilliseconds = sampleRate is { } ringRate && reader is not null
                ? ringFrames * 1000d / ringRate : null,
            NextCaptureFrame = _synchronizer is not null ? reader?.NextReadPositionFrames : null,
            FramesDelivered = Interlocked.Read(ref _framesDelivered),
            FramesRead = reader?.FramesRead ?? 0,
            SilenceFrames = reader?.SilenceFrames ?? 0,
            Underruns = reader?.UnderrunCount ?? 0,
            Overruns = reader?.OverrunCount ?? 0,
            DroppedFrames = reader?.DroppedFrames ?? 0,
            RingBufferedFrames = ringFrames,
            DevicePaddingFrames = pad,
            TargetLatencyFrames = TargetLatencyFrames,
            WaitTimeouts = Interlocked.Read(ref _waitTimeouts),
            RealtimeSchedulingEnabled = _realtimeSchedulingEnabled,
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

        _stopRequested = true;
        if (_thread?.IsAlive == true)
        {
            throw new InvalidOperationException("Join the render thread before disposing its sink.");
        }

        _disposed = true;
        _sink.Dispose();
    }

    private void Run()
    {
        try
        {
            if (_stopRequested)
            {
                return;
            }

            _realtimeSchedulingEnabled = _sink.PrepareRenderThread();
            if (_stopRequested)
            {
                return;
            }

            // Pre-fill the device buffer with silence before Start to avoid an initial glitch.
            var prefill = Math.Min(_sink.GetWritableFrames(), _bufferFrames);
            if (prefill > 0)
            {
                var span = _writeScratch.AsSpan(0, prefill * _renderFormat!.Value.Channels);
                span.Clear();
                _sink.Write(span);
            }

            if (_stopRequested)
            {
                return;
            }

            _sink.Start();
            Interlocked.CompareExchange(ref _state, (int)(_muted ? PipelineState.MutedNative : PipelineState.Running), (int)PipelineState.Ready);
            RenderLoop();
        }
        catch (Exception ex)
        {
            Fail(PipelineState.Faulted, ex);
        }
        finally
        {
            try
            {
                _sink.Stop();
            }
            catch (Exception ex)
            {
                Fail(PipelineState.Faulted, ex, append: true);
            }

            if (State != PipelineState.Faulted)
            {
                SetState(PipelineState.Stopped);
            }
        }
    }

    private void RenderLoop()
    {
        var reader = _reader!;
        var mapper = _mapper!;
        var srcChannels = _ring.Channels;
        var dstChannels = _renderFormat!.Value.Channels;
        var inPlace = mapper.SupportsInPlace;
        var timingInterval = Stopwatch.Frequency * _options.TimingSampleMilliseconds / 1000;
        var lastProgress = Stopwatch.GetTimestamp();
        var waitMilliseconds = Math.Min(_options.WaitTimeoutMilliseconds, _options.StallFaultMilliseconds);
        var nextTiming = lastProgress;
        var sync = _synchronizer;
        var nextControl = lastProgress;
        var controlInterval = Math.Max(1L, Stopwatch.Frequency / 10);
        var ratio = 1d;
        var processedSinceControl = 0L;
        var lastUnderrun = 0L;
        var lastOverrun = 0L;

        while (!_stopRequested)
        {
            var requested = _sink.WaitForBufferRequest(waitMilliseconds);
            if (_stopRequested)
            {
                break;
            }

            var writable = requested ? _sink.GetWritableFrames() : 0;
            if (writable <= 0)
            {
                if (!requested)
                {
                    Interlocked.Increment(ref _waitTimeouts);
                }

                if (Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds >= _options.StallFaultMilliseconds)
                {
                    throw new TimeoutException($"Device did not accept audio for {_options.StallFaultMilliseconds} ms.");
                }

                if (requested)
                {
                    // Misbehaving sinks may continuously signal with no space. Only this exceptional path backs off.
                    Thread.Sleep(1);
                }

                continue;
            }

            var now = Stopwatch.GetTimestamp();
            var frames = Math.Min(writable, _bufferFrames);
            var dst = _writeScratch.AsSpan(0, frames * dstChannels);
            var src = inPlace ? dst : _readScratch.AsSpan(0, frames * srcChannels);
            var sampleTiming = now >= nextTiming;
            var processingStart = sampleTiming ? Stopwatch.GetTimestamp() : 0;

            // Always read, even when muted, so the cursor stays current and the ring never laps this reader.
            if (sync is null)
            {
                reader.Read(src);
            }
            else
            {
                if (now >= nextControl)
                {
                    var requestedTarget = Volatile.Read(ref _requestedTarget);
                    if (requestedTarget != _targetLatencyFrames)
                    {
                        reader.SetAdaptiveTargetLatencyFrames(requestedTarget);
                        sync.SetTargetFrames(requestedTarget);
                        Volatile.Write(ref _targetLatencyFrames, requestedTarget);
                    }

                    var rate = _renderFormat.Value.SampleRate;
                    var measuredFill = CaptureTimeline.EstimateBufferedFrames(_ring, reader, rate, now);
                    ratio = sync.Update(measuredFill, processedSinceControl / (double)rate,
                        reader.IsPlaying, now);
                    processedSinceControl = 0;
                    nextControl = now + controlInterval;
                }

                reader.ReadAdaptive(src, ratio);
                var underruns = reader.UnderrunCount;
                var overruns = reader.OverrunCount;
                if (underruns != lastUnderrun || overruns != lastOverrun)
                {
                    // A short reprime or overrun jump can occur between controller samples.
                    sync.Reset();
                    nextControl = now;
                    ratio = 1;
                    lastUnderrun = underruns;
                    lastOverrun = overruns;
                }
            }
            if (_muted)
            {
                dst.Clear();
            }
            else
            {
                mapper.Map(src, dst, frames, _options.Gain);
            }

            if (_stopRequested)
            {
                break;
            }

            _sink.Write(dst);
            if (sync is not null)
            {
                processedSinceControl += frames;
            }

            lastProgress = now;
            if (sampleTiming)
            {
                Volatile.Write(ref _lastProcessingTicks, Stopwatch.GetTimestamp() - processingStart);
            }

            Interlocked.Add(ref _framesDelivered, frames);
            SyncMuteState();
            Volatile.Write(ref _lastPadding, _sink.GetPaddingFrames());

            if (sampleTiming)
            {
                nextTiming = now + timingInterval;
                if (_sink.TryGetTiming(out var timing) && timing.DevicePositionFrames >= 0)
                {
                    PublishTiming(timing.DevicePositionFrames, timing.HostTimestamp);
                    sync?.Observe(timing, Stopwatch.GetTimestamp());
                }
            }
        }
    }

    private void PublishTiming(long frames, long timestamp)
    {
        Interlocked.Increment(ref _timingSeq);          // odd: write in progress
        Volatile.Write(ref _timingFrames, frames);
        Volatile.Write(ref _timingTimestamp, timestamp);
        Interlocked.Increment(ref _timingSeq);          // even: stable
    }

    private bool TryReadTiming(out long frames, out long timestamp, out long seq)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var before = Interlocked.Read(ref _timingSeq);
            frames = Volatile.Read(ref _timingFrames);
            timestamp = Volatile.Read(ref _timingTimestamp);
            var after = Interlocked.Read(ref _timingSeq);
            if (before == after && (before & 1) == 0 && before > 0)
            {
                seq = before;
                return true;
            }
        }

        frames = timestamp = seq = 0;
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

    private void Fail(PipelineState state, Exception ex, bool append = false)
    {
        var hr = ex.HResult != 0 ? $" (HRESULT 0x{ex.HResult:X8})" : string.Empty;
        var detail = $"{ex.GetType().Name}: {ex.Message}{hr}";
        Volatile.Write(ref _error, append && Error is { } original ? $"{original}; stop: {detail}" : detail);
        SetState(state);
    }
}
