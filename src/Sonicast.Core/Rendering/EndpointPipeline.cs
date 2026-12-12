using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Dsp;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Rendering;

/// <summary>
/// One independent render pipeline: ring reader → channel map + gain → sample-peak limiter (−1 dBFS, fixed look-ahead
/// delay) → final clamp → render sink, on its own thread.
/// Any exception is contained here (state <see cref="PipelineState.Faulted"/>); it never reaches the capture
/// or other pipelines. The steady-state loop performs no allocations, locks, or logging.
/// Call initialization, start, diagnostics and disposal on the owning control thread.
/// </summary>
public sealed class EndpointPipeline : IDisposable
{
    private readonly IRenderSink _sink;               // owned: disposed in Dispose or ReleaseDevice
    private readonly string _endpointId;
    private readonly BroadcastRing _ring;             // not owned
    private readonly PipelineOptions _options;
    private DriftEstimator? _drift;                   // control-thread only; created lazily
    private RingReader? _reader;
    private ChannelMapper? _mapper;
    private SamplePeakLimiter? _limiter;              // render thread only after Start
    private double? _calibratedOutputLatencyMs;
    private bool _outputLatencyMeasured;
    private AudioFormat? _renderFormat;
    private double? _estimatedStreamLatencyMs;
    private float[] _readScratch = [];
    private float[] _writeScratch = [];
    private Thread? _thread;
    private volatile bool _stopRequested;
    private volatile bool _muted;
    private volatile bool _realtimeSchedulingEnabled;
    private float _requestedGain;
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
    internal int InitialReaderTargetFrames { get; private set; }
    private bool _disposed;
    private bool _sinkReleased;

    /// <summary>Creates a pipeline that takes ownership of <paramref name="sink"/>.</summary>
    public EndpointPipeline(IRenderSink sink, BroadcastRing ring, PipelineOptions options)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _ring = ring ?? throw new ArgumentNullException(nameof(ring));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _endpointId = sink.EndpointId;
        if (!(options.Gain is >= 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Gain must be in [0, 1].");
        }
        _requestedGain = options.Gain;

        if (options.WaitTimeoutMilliseconds <= 0 || options.StallFaultMilliseconds <= 0 ||
            options.TimingSampleMilliseconds <= 0 || options.TargetLatencyFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Timing and buffer settings must be positive.");
        }
    }

    /// <summary>Exact endpoint ID.</summary>
    public string EndpointId => _endpointId;

    /// <summary>Requests a normalized gain. The render thread ramps changes on its next audible block.</summary>
    public void SetGain(float gain)
    {
        if (!(gain is >= 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(gain));
        }

        Volatile.Write(ref _requestedGain, gain);
    }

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
            // The mapper only applies routing and gain; the limiter owns the −1 dBFS ceiling and must see real overs.
            _mapper = ChannelMapper.CreateForLimiter(_ring.Channels, format.Channels, format.ChannelMask);
            _limiter = new SamplePeakLimiter(format.Channels, sampleRate, ChannelMapper.MinusOneDbfs);
            if (!_mapper.SupportsInPlace)
            {
                _readScratch = new float[checked(frames * _ring.Channels)];
            }

            _writeScratch = new float[checked(frames * format.Channels)];

            // The reader must buffer more than one device request plus one source chunk, otherwise every request
            // underruns (review M4). Margin: 30 ms for source packet size and scheduling jitter.
            var minimum = frames + (sampleRate * 30L / 1000);
            _targetLatencyFrames = (int)Math.Min(Math.Max(_options.TargetLatencyFrames, minimum), _ring.MaxTargetLatencyFrames);
            InitialReaderTargetFrames = _targetLatencyFrames;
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

    /// <summary>OS-reported stream latency captured at initialization (Estimated), or null.</summary>
    internal double? StreamLatencyMilliseconds => _estimatedStreamLatencyMs;

    /// <summary>Fixed limiter look-ahead delay in milliseconds (identical for every endpoint at one sample rate).</summary>
    internal double LimiterLatencyMilliseconds => _limiter?.LatencyMilliseconds ?? 0;

    /// <summary>Calibrated output latency beyond the OS stream (transport through acoustic), or null if unknown.</summary>
    internal void SetCalibratedOutputLatency(double? milliseconds, bool measured = false)
    {
        _calibratedOutputLatencyMs = milliseconds;
        _outputLatencyMeasured = milliseconds is not null && measured;
    }

    /// <summary>
    /// Explains why a synchronized target does not fit, or returns null when it fits. Uses the reader's own
    /// overrun threshold (<see cref="BroadcastRing.OverrunThresholdFrames"/>) through <see cref="SyncBudget"/>.
    /// </summary>
    internal string? DescribeSyncBudgetViolation(long commonTargetFrames, long extraFrames)
    {
        var rate = _renderFormat!.Value.SampleRate;
        var lag = SyncBudget.RequiredLagFrames(commonTargetFrames + extraFrames, _bufferFrames, rate);
        if (extraFrames >= 0 && lag <= _ring.OverrunThresholdFrames)
        {
            return null;
        }

        return FormattableString.Invariant(
            $"Synchronization needs {Ms(lag, rate):F1} ms of ring headroom (common target {Ms(commonTargetFrames, rate):F1} ms + delay {Ms(extraFrames, rate):F1} ms + device buffer {Ms(_bufferFrames, rate):F1} ms + capture margin {SyncBudget.CapturePacketMarginMilliseconds:F0} ms), but the ring capacity allows {Ms(_ring.OverrunThresholdFrames, rate):F1} ms. Reduce the delay or use a smaller device buffer.");

        static double Ms(long frames, int rate) => frames * 1000.0 / rate;
    }

    internal bool ConfigureSynchronization(int commonTargetFrames, int extraFrames)
    {
        var target = (long)commonTargetFrames + extraFrames;
        if (DescribeSyncBudgetViolation(commonTargetFrames, extraFrames) is { } reason)
        {
            Reject(reason);
            return false;
        }

        _syncBaseTarget = commonTargetFrames;
        _targetLatencyFrames = (int)target;
        _requestedTarget = _targetLatencyFrames;
        _synchronizer = new EndpointSynchronizer(_renderFormat!.Value.SampleRate, _targetLatencyFrames);
        return true;
    }

    internal bool TryRequestDelay(int extraFrames)
        => TryRequestSynchronization(_syncBaseTarget, extraFrames);

    internal bool TryRequestSynchronization(int commonTargetFrames, int extraFrames)
    {
        if (_synchronizer is null || State is PipelineState.Created or PipelineState.Stopped or
            PipelineState.Failed or PipelineState.Faulted)
        {
            return false;
        }

        var target = (long)commonTargetFrames + extraFrames;
        if (DescribeSyncBudgetViolation(commonTargetFrames, extraFrames) is not null)
        {
            return false;
        }

        _syncBaseTarget = commonTargetFrames;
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

    /// <summary>
    /// Releases the render sink (and its device stream) of a pipeline that will never start, immediately and
    /// deterministically instead of at session end. Only valid before <see cref="Start"/> launched a thread.
    /// Idempotent; a later <see cref="Dispose"/> does not dispose the sink again.
    /// </summary>
    internal void ReleaseDevice()
    {
        if (_thread is not null)
        {
            throw new InvalidOperationException("Pipeline already started; stop and join it instead.");
        }

        if (_sinkReleased)
        {
            return;
        }

        _sinkReleased = true;
        _sink.Dispose();
    }

    /// <summary>True when the sink was released (disposed) before session end.</summary>
    internal bool IsDeviceReleased => _sinkReleased;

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
        var latency = BuildLatency(sync, pad, sampleRate);
        return new EndpointSnapshot
        {
            EndpointId = _endpointId,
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
            Latency = latency,
            PresentationLatencyMilliseconds = SumKnown(latency),
        };
    }

    private LatencyComponent[] BuildLatency(EndpointSyncSnapshot? sync, int padding, int? sampleRate)
    {
        if (sampleRate is not { } rate || State is PipelineState.Created or PipelineState.Failed)
        {
            return [];
        }

        // A locked controller holds the ring at its target within 0.5 ms; otherwise the target is a set point only.
        var queueEvidence = sync is { State: EndpointSyncState.SoftwareLocked }
            ? LatencyEvidence.Measured : LatencyEvidence.Estimated;
        var adopted = TargetLatencyFrames;
        var baseTarget = _synchronizer is not null ? _syncBaseTarget : adopted;
        var delivered = Interlocked.Read(ref _framesDelivered) > 0;
        var calibrated = _calibratedOutputLatencyMs;
        // Only a physically measured value is Calibrated; a user-supplied estimate stays Estimated.
        var outputEvidence = _outputLatencyMeasured ? LatencyEvidence.Calibrated : LatencyEvidence.Estimated;
        return
        [
            new("ring", baseTarget * 1000.0 / rate, queueEvidence),
            // Fractional reads interpolate around the current cursor from data already inside the ring target.
            new("resampler", 0, LatencyEvidence.Measured),
            new("limiter", LimiterLatencyMilliseconds, LatencyEvidence.Measured),
            new("sync-offset", (adopted - baseTarget) * 1000.0 / rate,
                _synchronizer is null ? LatencyEvidence.Measured : queueEvidence),
            delivered
                ? new("device-buffer", padding * 1000.0 / rate, LatencyEvidence.Measured)
                : new("device-buffer", _bufferFrames * 1000.0 / rate, LatencyEvidence.Estimated),
            _estimatedStreamLatencyMs is { } os
                ? new("os-stream", os, LatencyEvidence.Estimated)
                : new("os-stream", null, LatencyEvidence.Unobservable),
            // A calibration covers everything after the OS stream; it is reported once, under transport.
            calibrated is { } output
                ? new("transport", output, outputEvidence)
                : new("transport", null, LatencyEvidence.Unobservable),
            calibrated is not null
                ? new("acoustic", 0, outputEvidence)
                : new("acoustic", null, LatencyEvidence.Unobservable),
        ];
    }

    private static double? SumKnown(LatencyComponent[] stages)
    {
        double? total = null;
        foreach (var stage in stages)
        {
            if (stage.Milliseconds is { } value)
            {
                total = (total ?? 0) + value;
            }
        }

        return total;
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
        if (!_sinkReleased)
        {
            _sinkReleased = true;
            _sink.Dispose();
        }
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
        var appliedGain = Volatile.Read(ref _requestedGain);
        var reader = _reader!;
        var mapper = _mapper!;
        var limiter = _limiter!;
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
        // Render-request timeline filter: removes this thread's wake jitter from the controller's sampling instant.
        var renderClock = sync is not null ? new StreamClockFilter(_renderFormat.Value.SampleRate) : null;
        var requestedFrames = 0L;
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
                sync.NoteRequestFrames(frames);
                requestedFrames += frames;
                renderClock!.Observe(requestedFrames, now);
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
                    var requestTime = renderClock.Read() is { } rt ? rt.TimestampOf(requestedFrames) : now;
                    var measuredFill = CaptureTimeline.EstimateBufferedFrames(_ring, reader, rate, now, requestTime);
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
                    // A short reprime or overrun jump can occur between controller samples. It does not move the
                    // render clock, so keep its tracking; a real clock discontinuity is detected by Observe.
                    sync.ResetQueue();
                    nextControl = now;
                    ratio = 1;
                    lastUnderrun = underruns;
                    lastOverrun = overruns;
                }
            }
            if (_muted)
            {
                appliedGain = Volatile.Read(ref _requestedGain);
                // Keep the limiter's fixed delay line flowing so unmuting never replays stale audio.
                dst.Clear();
                limiter.Process(dst, frames);
                dst.Clear();
            }
            else
            {
                var gain = Volatile.Read(ref _requestedGain);
                if (gain == appliedGain)
                {
                    mapper.Map(src, dst, frames, gain);
                }
                else
                {
                    mapper.Map(src, dst, frames, 1f);
                    RampGain(dst, frames, dstChannels, appliedGain, gain);
                    appliedGain = gain;
                }

                limiter.Process(dst, frames);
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

    private static void RampGain(Span<float> samples, int frames, int channels, float from, float to)
    {
        var step = (to - from) / frames;
        for (var frame = 0; frame < frames; frame++)
        {
            var gain = frame == frames - 1 ? to : from + step * (frame + 1);
            var offset = frame * channels;
            for (var channel = 0; channel < channels; channel++)
            {
                samples[offset + channel] *= gain;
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
