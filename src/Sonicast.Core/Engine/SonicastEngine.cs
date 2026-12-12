using System.Diagnostics;
using System.Runtime.InteropServices;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Engine;

/// <summary>
/// Wires one source to N independent endpoint pipelines through a broadcast ring.
/// Ownership: the engine owns the source and every sink and disposes them on <see cref="Stop"/>.
/// Public methods are called from one control thread. Routing must already be validated (R8).
/// </summary>
public sealed partial class SonicastEngine : IDisposable
{
    private readonly IAudioSource _source;                 // owned
    private readonly Queue<IRenderSink> _pendingSinks;     // owned until a pipeline claims the sink
    private readonly EngineOptions _options;
    private readonly List<EndpointPipeline> _pipelines = [];
    private readonly Dictionary<string, double> _syncDelays;
    private readonly Dictionary<string, double> _outputLatencies;
    private readonly HashSet<string> _measuredOutputLatencies;
    private readonly Dictionary<EndpointPipeline, double> _automaticOffsets = [];
    private double _alignmentNormalizationMs;

    /// <summary>
    /// Ceiling on the extra delay of one managed output: a manual delay, an automatic alignment offset, or both
    /// combined after normalization.
    /// </summary>
    public const double MaximumEndpointDelayMilliseconds = 1000;

    /// <summary>
    /// Hard upper bound on the broadcast ring (channels × rate × seconds floats are preallocated). Options whose
    /// synchronized worst case would need a larger ring are rejected by the constructor.
    /// </summary>
    public const double MaximumRingSeconds = 60;

    /// <summary>Largest common buffering target accepted for a synchronized session.</summary>
    public const double MaximumSynchronizedTargetLatencyMilliseconds = 1000;
    private readonly Stopwatch _clock = new();
    private DriftEstimator? _sourceDrift;
    private long _lastCapturedForDrift = -1;
    private BroadcastRing? _ring;
    private string? _sourceError;
    private readonly List<string> _shutdownErrors = [];
    private AudioFormat? _captureFormat;
    private bool _startAttempted;
    private bool _sourceStartAttempted;
    private bool _stopped;
    private string? _capturedEndpointId;
    private int _initialTargetFrames;
    private int _selectedEndpoints;
    private long _finalFramesCaptured;
    private string? _finalSourceDescription;
    private Exception? _finalSourceFault;
    private int _initialized;

    /// <summary>
    /// Creates an engine. Takes ownership of <paramref name="source"/> and <paramref name="sinks"/> once the
    /// constructor returns; if it throws (invalid options), ownership stays with the caller.
    /// </summary>
    public SonicastEngine(IAudioSource source, IReadOnlyList<IRenderSink> sinks, EngineOptions options)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        ArgumentNullException.ThrowIfNull(sinks);
        _pendingSinks = new Queue<IRenderSink>(sinks);
        _selectedEndpoints = _pendingSinks.Count;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (!(options.RingSeconds is >= 0.5 and <= MaximumRingSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RingSeconds must be in [0.5, 60].");
        }

        if (!(options.TargetLatencyMilliseconds > 0 && options.TargetLatencyMilliseconds * 2 <= options.RingSeconds * 1000))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "TargetLatencyMilliseconds must be positive and at most half the ring length.");
        }

        _syncDelays = new Dictionary<string, double>(options.EndpointDelayMilliseconds, StringComparer.OrdinalIgnoreCase);
        if (_syncDelays.Count != 0 && !options.Synchronize)
        {
            throw new ArgumentException("Endpoint delay requires synchronization to be enabled.", nameof(options));
        }

        foreach (var delay in _syncDelays)
        {
            ValidateDelay(delay.Value);
            if (string.IsNullOrWhiteSpace(delay.Key) ||
                !_pendingSinks.Any(sink => string.Equals(sink.EndpointId, delay.Key, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Every delay must refer to a selected output.", nameof(options));
            }
        }

        _outputLatencies = new Dictionary<string, double>(options.EndpointOutputLatencyMilliseconds, StringComparer.OrdinalIgnoreCase);
        _measuredOutputLatencies = new HashSet<string>(options.MeasuredOutputLatencyEndpointIds, StringComparer.OrdinalIgnoreCase);
        foreach (var latency in _outputLatencies)
        {
            if (string.IsNullOrWhiteSpace(latency.Key) || !(latency.Value is >= 0 and <= 10_000))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Every calibrated output latency must have an endpoint ID and be in [0, 10000] milliseconds.");
            }
        }

        if (options.Synchronize)
        {
            ValidateSynchronizedBudget(options);
        }

        foreach (var gain in options.Gains.Values)
        {
            if (!(gain >= 0f && gain <= 1f))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Every gain must be in [0, 1] (QA-02).");
            }
        }

        if (options.JoinTimeout <= TimeSpan.Zero || options.JoinTimeout.TotalMilliseconds > int.MaxValue || options.StallFaultMilliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "JoinTimeout must be positive and within Thread.Join limits; StallFaultMilliseconds must be positive.");
        }
    }

    /// <summary>Pipelines in target order (read-only view for tests and diagnostics).</summary>
    public IReadOnlyList<EndpointPipeline> Pipelines => _pipelines;

    /// <summary>Teardown errors collected on the control thread. One failed cleanup does not skip others.</summary>
    public IReadOnlyList<string> ShutdownErrors => _shutdownErrors.AsReadOnly();

    /// <summary>
    /// Initializes the source, then every sink independently, then starts capture and finally the pipelines
    /// (start gate, R8). One sink failing does not prevent the others from starting.
    /// </summary>
    public EngineStartResult Start()
    {
        ObjectDisposedException.ThrowIf(_stopped, this);
        if (_startAttempted)
        {
            throw new InvalidOperationException("A session can only be started once. Create a new engine to restart.");
        }

        _startAttempted = true;
        try
        {
            return StartSession();
        }
        catch
        {
            // Unexpected control-side failures must also relinquish everything already acquired.
            Stop();
            throw;
        }
    }

    private EngineStartResult StartSession()
    {
        AudioFormat format;
        try
        {
            _source.Initialize();
            _capturedEndpointId = _source.CapturedEndpointId;
            if (_options.SourceKind == SourceKind.EndpointLoopback &&
                string.IsNullOrWhiteSpace(_capturedEndpointId) && string.IsNullOrWhiteSpace(_options.CapturedEndpointId))
            {
                throw new InvalidOperationException("R1: endpoint loopback requires a captured endpoint ID.");
            }

            format = _source.Format;
            if (!format.IsFloat32 || format.SampleRate <= 0 || format.Channels <= 0)
            {
                throw new InvalidOperationException($"Source delivered non-canonical format {format}.");
            }

            var capacity = RingCapacityFrames(_options, format.SampleRate);
            _initialTargetFrames = Math.Clamp((int)(format.SampleRate * _options.TargetLatencyMilliseconds / 1000), 1, capacity / 2);
            _ring = new BroadcastRing(format.Channels, capacity, format.SampleRate);
            _captureFormat = format;
        }
        catch (Exception ex)
        {
            _sourceError = Describe(ex);
            Stop();
            return EngineStartResult.CaptureFailed;
        }

        while (_pendingSinks.TryPeek(out var sink))
        {
            var gain = _options.Gains.TryGetValue(sink.EndpointId, out var g) ? g : 1f;
            var pipeline = new EndpointPipeline(sink, _ring, new PipelineOptions
            {
                TargetLatencyFrames = _initialTargetFrames,
                Gain = gain,
                StallFaultMilliseconds = _options.StallFaultMilliseconds,
            });
            _pipelines.Add(pipeline);
            _pendingSinks.Dequeue();
            pipeline.SetCalibratedOutputLatency(
                _outputLatencies.TryGetValue(sink.EndpointId, out var output) ? output : null,
                _measuredOutputLatencies.Contains(sink.EndpointId));
            if (IsCapturedEndpoint(sink.EndpointId))
            {
                // R1 at pipeline start: never render into the captured endpoint, whatever the caller validated.
                pipeline.Reject("R1: endpoint is being captured; rendering to it would create recursive feedback.");
                ReleaseRejected(pipeline);
                continue;
            }

            if (IsProtectedNative(sink.EndpointId))
            {
                pipeline.Reject("R3: Windows is already playing directly to this endpoint.");
                ReleaseRejected(pipeline);
                continue;
            }

            if (pipeline.TryInitialize(format.SampleRate))
            {
                _initialized++;
            }
            else
            {
                // A partly opened stream must not stay acquired until session end (review L2).
                ReleaseRejected(pipeline);
            }
        }

        if (_options.Synchronize && _initialized > 0)
        {
            ConfigureSynchronization(format.SampleRate);
        }

        if (_initialized == 0 && !(_options.StartWithoutOutputs && _selectedEndpoints == 0))
        {
            Stop();
            return EngineStartResult.NoUsableEndpoint;
        }

        try
        {
            // Even a failed Start may have acquired a stream or launched a producer.
            _sourceStartAttempted = true;
            _source.Start(_ring);
        }
        catch (Exception ex)
        {
            _sourceError = Describe(ex);
            Stop();
            return EngineStartResult.CaptureFailed;
        }

        _clock.Start();
        _sourceDrift = new DriftEstimator(format.SampleRate);
        var launched = false;
        foreach (var pipeline in _pipelines)
        {
            if (pipeline.State == PipelineState.Ready)
            {
                // Do not short-circuit: healthy outputs must start even when another cannot launch.
                if (pipeline.TryStart())
                {
                    launched = true;
                }
                else
                {
                    ReleaseRejected(pipeline);
                }
            }
        }

        if (!launched && !(_options.StartWithoutOutputs && _selectedEndpoints == 0))
        {
            Stop();
            return EngineStartResult.NoUsableEndpoint;
        }

        return EngineStartResult.Started;
    }

    private void ConfigureSynchronization(int sampleRate)
    {
        // All readers use one captured frame timeline. Precedence (L4): automatic alignment from the software
        // device queue, the OS stream estimate and any calibrated output latency, plus the manual trim; then the
        // minimum is subtracted so the earliest-aligned endpoint gets no extra delay. Each endpoint keeps its own
        // automatic term even when another endpoint has a manual trim.
        var lowLatency = _options.SyncMode == SyncMode.LowLatency;
        var automaticCap = lowLatency
            ? SyncBudget.LowLatencyAutomaticAlignmentCapMilliseconds : MaximumEndpointDelayMilliseconds;
        var candidates = _pipelines.Where(p => p.State == PipelineState.Ready).ToList();
        while (candidates.Count > 0)
        {
            var common = lowLatency
                ? candidates.Max(p => p.DeviceBufferFrames) + SyncBudget.Frames(SyncBudget.LowLatencyMarginMilliseconds, sampleRate)
                : candidates.Max(p => p.TargetLatencyFrames);
            var presentation = candidates.Select(p => p.DeviceBufferFrames * 1000.0 / sampleRate +
                (p.StreamLatencyMilliseconds ?? 0) + _outputLatencies.GetValueOrDefault(p.EndpointId)).ToArray();
            var slowest = presentation.Max();
            var automatic = presentation.Select(a => Math.Min(automaticCap, slowest - a)).ToArray();
            var offsets = candidates.Select((p, i) => automatic[i] + _syncDelays.GetValueOrDefault(p.EndpointId)).ToArray();
            var normalization = offsets.Min();

            // Reject at most one endpoint per round (the one needing the most headroom), then re-plan: removing an
            // endpoint can only lower the common target and the remaining offsets.
            EndpointPipeline? worst = null;
            string? worstReason = null;
            var worstExtra = double.NegativeInfinity;
            for (var i = 0; i < candidates.Count; i++)
            {
                var extraMs = offsets[i] - normalization;
                var reason = extraMs > MaximumEndpointDelayMilliseconds + 1e-9
                    ? FormattableString.Invariant($"Combined alignment and manual delay ({extraMs:F1} ms) exceeds the {MaximumEndpointDelayMilliseconds:F0} ms per-endpoint ceiling. Reduce the manual delay.")
                    : candidates[i].DescribeSyncBudgetViolation(common, DelayFrames(extraMs, sampleRate));
                if (reason is not null && extraMs + candidates[i].DeviceBufferFrames * 1000.0 / sampleRate > worstExtra)
                {
                    worst = candidates[i];
                    worstReason = reason;
                    worstExtra = extraMs + candidates[i].DeviceBufferFrames * 1000.0 / sampleRate;
                }
            }

            if (worst is not null)
            {
                worst.Reject(worstReason!);
                ReleaseRejected(worst);
                _initialized--;
                candidates.Remove(worst);
                continue;
            }

            _alignmentNormalizationMs = normalization;
            for (var i = 0; i < candidates.Count; i++)
            {
                _automaticOffsets[candidates[i]] = automatic[i];
                if (!candidates[i].ConfigureSynchronization(common, DelayFrames(offsets[i] - normalization, sampleRate)))
                {
                    ReleaseRejected(candidates[i]);
                    _initialized--;
                }
            }

            return;
        }
    }

    /// <summary>
    /// Requests a new manual delay trim for an existing synchronized managed endpoint. Control thread only.
    /// The endpoint keeps its automatic alignment term; the session's start-time normalization is reused.
    /// Changes are approached by bounded rate correction, not by rewinding or dropping already-played audio.
    /// Returns false if the endpoint is unavailable, or if the resulting extra delay would be negative, exceed
    /// <see cref="MaximumEndpointDelayMilliseconds"/> or not fit the reader's ring headroom (the endpoint then keeps
    /// its current delay).
    /// </summary>
    public bool TrySetEndpointDelay(string endpointId, double milliseconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        ValidateDelay(milliseconds);
        if (_stopped || !_options.Synchronize || _captureFormat is not { } format)
        {
            return false;
        }

        var endpoint = _pipelines.Find(p => string.Equals(p.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase));
        if (endpoint is null || !_automaticOffsets.TryGetValue(endpoint, out var automatic))
        {
            return false;
        }

        var extraMs = automatic + milliseconds - _alignmentNormalizationMs;
        if (extraMs < -1e-9 || extraMs > MaximumEndpointDelayMilliseconds + 1e-9)
        {
            return false;
        }

        if (!endpoint.TryRequestDelay(DelayFrames(Math.Max(0, extraMs), format.SampleRate)))
        {
            return false;
        }

        _syncDelays[endpoint.EndpointId] = milliseconds;
        return true;
    }

    /// <summary>
    /// Worst-case synchronized reader lag the ring must hold, in milliseconds, before any device is opened:
    /// the largest common target, the largest extra delay the options allow, one device request
    /// (<see cref="SyncBudget.RenderRequestAllowanceMilliseconds"/>) and one capture packet. Zero without sync.
    /// </summary>
    public static double SynchronizedLagMilliseconds(EngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Synchronize)
        {
            return 0;
        }

        var allowance = SyncBudget.RenderRequestAllowanceMilliseconds;
        var margin = SyncBudget.CapturePacketMarginMilliseconds;
        double commonTarget;
        double maximumExtra;
        if (options.SyncMode == SyncMode.LowLatency)
        {
            commonTarget = allowance + SyncBudget.LowLatencyMarginMilliseconds;
            var largestManual = options.EndpointDelayMilliseconds.Count == 0 ? 0 : options.EndpointDelayMilliseconds.Values.Max();
            maximumExtra = Math.Min(MaximumEndpointDelayMilliseconds,
                SyncBudget.LowLatencyAutomaticAlignmentCapMilliseconds + largestManual);
        }
        else
        {
            commonTarget = Math.Max(options.TargetLatencyMilliseconds, allowance + margin);
            maximumExtra = MaximumEndpointDelayMilliseconds;
        }

        return commonTarget + maximumExtra + allowance + margin;
    }

    /// <summary>
    /// Ring capacity in frames for <paramref name="options"/>: the configured <see cref="EngineOptions.RingSeconds"/>,
    /// grown when synchronization needs more so its worst case stays below the reader's overrun threshold.
    /// </summary>
    public static int RingCapacityFrames(EngineOptions options, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        var configured = checked((int)Math.Ceiling(sampleRate * options.RingSeconds));
        if (!options.Synchronize)
        {
            return configured;
        }

        var lagFrames = (long)Math.Ceiling(SynchronizedLagMilliseconds(options) * sampleRate / 1000);
        return checked((int)Math.Max(configured, SyncBudget.CapacityForLag(lagFrames)));
    }

    private static void ValidateSynchronizedBudget(EngineOptions options)
    {
        if (!Enum.IsDefined(options.SyncMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "SyncMode is not a defined value.");
        }

        if (options.TargetLatencyMilliseconds > MaximumSynchronizedTargetLatencyMilliseconds)
        {
            throw new ArgumentOutOfRangeException(nameof(options), FormattableString.Invariant(
                $"Synchronized sessions accept a target latency of at most {MaximumSynchronizedTargetLatencyMilliseconds:F0} ms (requested {options.TargetLatencyMilliseconds:F0} ms)."));
        }

        // Worst-case lag / overrun threshold fraction (7/8) gives the ring length that must be preallocated.
        var ringSeconds = SynchronizedLagMilliseconds(options) * 8 / 7 / 1000;
        if (ringSeconds > MaximumRingSeconds)
        {
            throw new ArgumentException(FormattableString.Invariant(
                $"Synchronization would need a {ringSeconds:F1} s ring, above the {MaximumRingSeconds:F0} s limit. Reduce the target latency or delays."), nameof(options));
        }
    }

    private void ReleaseRejected(EndpointPipeline pipeline)
    {
        try
        {
            pipeline.ReleaseDevice();
        }
        catch (Exception ex)
        {
            _shutdownErrors.Add("Release rejected endpoint " + pipeline.EndpointId + ": " + Describe(ex));
        }
    }

    private static int DelayFrames(double ms, int sampleRate) => (int)Math.Round(ms * sampleRate / 1000);

    private static void ValidateDelay(double ms)
    {
        if (!(ms is >= 0 and <= MaximumEndpointDelayMilliseconds))
        {
            throw new ArgumentOutOfRangeException(nameof(ms), "Endpoint delay must be in [0, 1000] milliseconds.");
        }
    }

    /// <summary>
    /// R5: re-validates the native-endpoint rule against the backend's complete current set of native outputs.
    /// A caller that cannot read the set must retain the current mute state. Applies to pipelines in any non-terminal state,
    /// including ones whose render thread has not reached Running yet. Returns the IDs whose mute flag changed.
    /// </summary>
    public IReadOnlyList<string> OnNativeEndpointsChanged(IReadOnlyCollection<string> nativeEndpointIds)
    {
        ArgumentNullException.ThrowIfNull(nativeEndpointIds);
        _nativeEndpointIds = nativeEndpointIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();
        foreach (var pipeline in _pipelines)
        {
            if (pipeline.State is PipelineState.Failed or PipelineState.Faulted or PipelineState.Stopped)
            {
                continue;
            }

            var mute = IsProtectedNative(pipeline.EndpointId);
            if (mute != pipeline.IsMutedNative)
            {
                pipeline.SetMutedNative(mute);
                changed.Add(pipeline.EndpointId);
            }
        }

        return changed;
    }

    /// <summary>Convenience overload for a single default endpoint (tests).</summary>
    public IReadOnlyList<string> OnDefaultRenderEndpointChanged(string? newDefaultId) =>
        OnNativeEndpointsChanged(newDefaultId is null ? [] : [newDefaultId]);

    /// <summary>True when the source faulted or no pipeline is still rendering.</summary>
    public bool IsDead
    {
        get
        {
            if (_stopped || _source.Fault is not null)
            {
                return true;
            }

            foreach (var p in _pipelines)
            {
                if (p.State is PipelineState.Ready or PipelineState.Running or PipelineState.MutedNative)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Builds a diagnostic snapshot. Control thread only.</summary>
    public EngineSnapshot GetSnapshot()
    {
        var captured = _stopped ? _finalFramesCaptured : _source.FramesProduced;
        if (_sourceDrift is not null && _clock.IsRunning)
        {
            // Loopback sources may deliver nothing during silence; a stalled count is not clock drift (review L6).
            if (captured == _lastCapturedForDrift)
            {
                _sourceDrift.Reset();
            }
            else
            {
                _sourceDrift.AddSample(captured, Stopwatch.GetTimestamp());
            }

            _lastCapturedForDrift = captured;
        }

        var endpoints = new List<EndpointSnapshot>(_pipelines.Count);
        var failed = 0;
        foreach (var p in _pipelines)
        {
            var s = p.GetSnapshot();
            endpoints.Add(s);
            if (s.State is PipelineState.Failed or PipelineState.Faulted)
            {
                failed++;
            }
        }

        var fault = _stopped ? _finalSourceFault : _source.Fault;
        var processUsage = GetProcessUsage();
        var (avOffset, avEvidence) = AudioVideoOffset(endpoints);
        return new EngineSnapshot
        {
            Source = _stopped ? _finalSourceDescription ?? _source.GetType().Name : _source.Description,
            CaptureFormat = _captureFormat,
            FramesCaptured = captured,
            SourceFault = fault is not null ? Describe(fault) : _sourceError,
            RingCapacityFrames = _ring?.CapacityFrames ?? 0,
            RingFramesWritten = _ring?.FramesWritten ?? 0,
            Elapsed = _clock.Elapsed,
            EstimatedSourceDriftPpm = _sourceDrift?.DriftPpm,
            CaptureTiming = _ring?.GetCaptureTiming(),
            ProcessCpuTime = processUsage.CpuTime,
            ProcessWorkingSetBytes = processUsage.WorkingSetBytes,
            ManagedHeapBytes = GC.GetTotalMemory(forceFullCollection: false),
            ShutdownErrors = _shutdownErrors.ToArray(),
            SelectedEndpoints = _selectedEndpoints,
            InitializedEndpoints = _initialized,
            FailedEndpoints = failed,
            Endpoints = endpoints,
            AudioVideoOffsetMilliseconds = avOffset,
            AudioVideoOffsetEvidence = avEvidence,
        };
    }

    /// <summary>
    /// VideoSync only: presentation latency of the slowest active managed endpoint. Calibrated when every active
    /// endpoint has a calibrated output latency, otherwise Estimated (a lower bound). Never Measured: no stage
    /// after the OS stream is observable by this process.
    /// </summary>
    private (double? Milliseconds, LatencyEvidence? Evidence) AudioVideoOffset(List<EndpointSnapshot> endpoints)
    {
        if (!_options.Synchronize || _options.SyncMode != SyncMode.VideoSync)
        {
            return (null, null);
        }

        double? slowest = null;
        var calibrated = true;
        foreach (var endpoint in endpoints)
        {
            if (endpoint.State is not (PipelineState.Ready or PipelineState.Running or PipelineState.MutedNative))
            {
                continue;
            }

            if (endpoint.PresentationLatencyMilliseconds is not { } presentation)
            {
                return (null, null);
            }

            slowest = Math.Max(slowest ?? double.NegativeInfinity, presentation);
            calibrated &= _outputLatencies.ContainsKey(endpoint.EndpointId) &&
                _measuredOutputLatencies.Contains(endpoint.EndpointId);
        }

        return slowest is { } value
            ? (value, calibrated ? LatencyEvidence.Calibrated : LatencyEvidence.Estimated)
            : (null, null);
    }

    /// <summary>
    /// Shutdown order: stop the source, signal all pipelines, join them against one shared deadline, then dispose sinks.
    /// A pipeline that does not exit in time is reported and its sink is NOT disposed (disposing a client still in
    /// use by a hung driver call could crash the process). Hosts may collect it with <see cref="DrainRetiredOutputs"/>.
    /// Returns the IDs of pipelines that did not stop in time. Idempotent.
    /// </summary>
    public IReadOnlyList<string> Stop()
    {
        if (_stopped)
        {
            return [];
        }

        _stopped = true;
        _clock.Stop();
        try
        {
            if (_sourceStartAttempted)
            {
                _source.Stop();
            }
        }
        catch (Exception ex)
        {
            _shutdownErrors.Add("Stop source: " + Describe(ex));
            _sourceError ??= Describe(ex);
        }

        var stopping = _pipelines.Concat(_retiring).ToArray();
        _retiring.Clear();
        foreach (var p in stopping)
        {
            p.RequestStop();
        }

        var hung = new List<string>();
        var deadline = Stopwatch.StartNew();
        foreach (var p in stopping)
        {
            var remaining = _options.JoinTimeout - deadline.Elapsed;
            if (p.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
            {
                TryDispose(p, "Dispose endpoint pipeline");
            }
            else
            {
                hung.Add(p.EndpointId);
                _retiring.Add(p);
            }
        }

        // Sinks that never got a pipeline (Start aborted before creating them) are disposed directly.
        while (_pendingSinks.TryDequeue(out var sink))
        {
            TryDispose(sink, "Dispose uninitialized endpoint");
        }

        FreezeSourceDiagnostics();
        TryDispose(_source, "Dispose source");
        return hung;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void FreezeSourceDiagnostics()
    {
        // Backends may clear the capture client during Dispose. Read after stopping the producer,
        // while the resource still exists, and do not let a diagnostic failure block disposal.
        _finalFramesCaptured = ReadSourceDiagnostic(() => _source.FramesProduced, "frames");
        _finalSourceFault = ReadSourceDiagnostic(() => _source.Fault, "fault");
        _finalSourceDescription = ReadSourceDiagnostic(() => _source.Description, "description");
    }

    private T? ReadSourceDiagnostic<T>(Func<T> read, string name)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            _shutdownErrors.Add("Read final source " + name + ": " + Describe(ex));
            return default;
        }
    }

    private static (TimeSpan? CpuTime, long? WorkingSetBytes) GetProcessUsage()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return (process.TotalProcessorTime, process.WorkingSet64);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or NotSupportedException)
        {
            // Some hosts do not expose process counters. Never make audio diagnostics depend on them.
            return (null, null);
        }
    }

    private void TryDispose(IDisposable owned, string operation)
    {
        try
        {
            owned.Dispose();
        }
        catch (Exception ex)
        {
            _shutdownErrors.Add(operation + ": " + Describe(ex));
        }
    }

    private static string Describe(Exception ex) =>
        ex.HResult != 0 ? $"{ex.GetType().Name}: {ex.Message} (HRESULT 0x{ex.HResult:X8})" : $"{ex.GetType().Name}: {ex.Message}";
}
