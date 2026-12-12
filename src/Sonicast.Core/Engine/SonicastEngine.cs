using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;

namespace Sonicast.Core.Engine;

/// <summary>
/// Wires one source to N independent endpoint pipelines through a broadcast ring.
/// Ownership: the engine owns the source and every sink and disposes them on <see cref="Stop"/>.
/// Public methods are called from one control thread. Routing must already be validated (R8).
/// </summary>
public sealed class SonicastEngine : IDisposable
{
    private readonly IAudioSource _source;                 // owned
    private readonly IReadOnlyList<IRenderSink> _sinks;     // owned (through pipelines)
    private readonly EngineOptions _options;
    private readonly List<EndpointPipeline> _pipelines = [];
    private readonly Stopwatch _clock = new();
    private DriftEstimator? _sourceDrift;
    private long _lastCapturedForDrift = -1;
    private BroadcastRing? _ring;
    private string? _sourceError;
    private bool _sourceStarted;
    private bool _stopped;
    private int _initialized;

    /// <summary>
    /// Creates an engine. Takes ownership of <paramref name="source"/> and <paramref name="sinks"/> once the
    /// constructor returns; if it throws (invalid options), ownership stays with the caller.
    /// </summary>
    public SonicastEngine(IAudioSource source, IReadOnlyList<IRenderSink> sinks, EngineOptions options)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _sinks = sinks ?? throw new ArgumentNullException(nameof(sinks));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (!(options.RingSeconds is >= 0.5 and <= 60))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RingSeconds must be in [0.5, 60].");
        }

        if (!(options.TargetLatencyMilliseconds > 0 && options.TargetLatencyMilliseconds * 2 <= options.RingSeconds * 1000))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "TargetLatencyMilliseconds must be positive and at most half the ring length.");
        }

        foreach (var gain in options.Gains.Values)
        {
            if (!(gain >= 0f && gain <= 1f))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Every gain must be in [0, 1] (QA-02).");
            }
        }

        if (options.JoinTimeout <= TimeSpan.Zero || options.StallFaultMilliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "JoinTimeout and StallFaultMilliseconds must be positive.");
        }
    }

    /// <summary>Pipelines in target order (read-only view for tests and diagnostics).</summary>
    public IReadOnlyList<EndpointPipeline> Pipelines => _pipelines;

    /// <summary>
    /// Initializes the source, then every sink independently, then starts capture and finally the pipelines
    /// (start gate, R8). One sink failing does not prevent the others from starting.
    /// </summary>
    public EngineStartResult Start()
    {
        ObjectDisposedException.ThrowIf(_stopped, this);
        AudioFormat format;
        try
        {
            _source.Initialize();
            format = _source.Format;
            if (!format.IsFloat32)
            {
                throw new InvalidOperationException($"Source delivered non-canonical format {format}.");
            }
        }
        catch (Exception ex)
        {
            _sourceError = Describe(ex);
            Stop();
            return EngineStartResult.CaptureFailed;
        }

        var capacity = checked((int)Math.Ceiling(format.SampleRate * _options.RingSeconds));
        var target = Math.Clamp((int)(format.SampleRate * _options.TargetLatencyMilliseconds / 1000), 1, capacity / 2);
        _ring = new BroadcastRing(format.Channels, capacity);

        foreach (var sink in _sinks)
        {
            var gain = _options.Gains.TryGetValue(sink.EndpointId, out var g) ? g : 1f;
            var pipeline = new EndpointPipeline(sink, _ring, new PipelineOptions
            {
                TargetLatencyFrames = target,
                Gain = gain,
                RegisterMmcss = _options.RegisterMmcss,
                StallFaultMilliseconds = _options.StallFaultMilliseconds,
            });
            _pipelines.Add(pipeline);
            if (IsCapturedEndpoint(sink.EndpointId))
            {
                // R1 at pipeline start: never render into the captured endpoint, whatever the caller validated.
                pipeline.Reject("R1: endpoint is being captured; rendering to it would create recursive feedback.");
                continue;
            }

            if (pipeline.TryInitialize(format.SampleRate))
            {
                _initialized++;
            }
        }

        if (_initialized == 0)
        {
            Stop();
            return EngineStartResult.NoUsableEndpoint;
        }

        try
        {
            _source.Start(_ring);
            _sourceStarted = true;
        }
        catch (Exception ex)
        {
            _sourceError = Describe(ex);
            Stop();
            return EngineStartResult.CaptureFailed;
        }

        _clock.Start();
        _sourceDrift = new DriftEstimator(format.SampleRate);
        foreach (var pipeline in _pipelines)
        {
            if (pipeline.State == PipelineState.Ready)
            {
                pipeline.Start();
            }
        }

        return EngineStartResult.Started;
    }

    /// <summary>
    /// R5: re-validates the native-endpoint rule. <paramref name="nativeEndpointIds"/> must contain the current
    /// default render endpoints of BOTH the Console and Multimedia roles (re-read on the control thread after every
    /// default-change notification and once right after start). Applies to pipelines in any non-terminal state,
    /// including ones whose render thread has not reached Running yet. Returns the IDs whose mute flag changed.
    /// </summary>
    public IReadOnlyList<string> OnNativeEndpointsChanged(IReadOnlyCollection<string> nativeEndpointIds)
    {
        ArgumentNullException.ThrowIfNull(nativeEndpointIds);
        var changed = new List<string>();
        foreach (var pipeline in _pipelines)
        {
            if (pipeline.State is PipelineState.Failed or PipelineState.Faulted or PipelineState.Stopped)
            {
                continue;
            }

            var mute = false;
            foreach (var nativeId in nativeEndpointIds)
            {
                mute |= RoutingValidator.MustMuteAfterDefaultChange(_options.SourceKind, pipeline.EndpointId, nativeId, _options.AllowNative);
            }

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
            if (_source.Fault is not null)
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
        var captured = _source.FramesProduced;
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

        var fault = _source.Fault;
        return new EngineSnapshot
        {
            Source = _source.Description,
            CaptureFormat = _ring is null ? null : _source.Format,
            FramesCaptured = captured,
            SourceFault = fault is not null ? Describe(fault) : _sourceError,
            RingCapacityFrames = _ring?.CapacityFrames ?? 0,
            RingFramesWritten = _ring?.FramesWritten ?? 0,
            Elapsed = _clock.Elapsed,
            EstimatedSourceDriftPpm = _sourceDrift?.DriftPpm,
            SelectedEndpoints = _sinks.Count,
            InitializedEndpoints = _initialized,
            FailedEndpoints = failed,
            Endpoints = endpoints,
        };
    }

    /// <summary>
    /// Shutdown order: stop the source, signal all pipelines, join them against one shared deadline, then dispose sinks.
    /// A pipeline that does not exit in time is reported and its sink is NOT disposed (disposing a client still in
    /// use by a hung driver call could crash the process); it is leaked until process exit.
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
            if (_sourceStarted)
            {
                _source.Stop();
            }
        }
        catch (Exception ex)
        {
            _sourceError ??= Describe(ex);
        }

        foreach (var p in _pipelines)
        {
            p.RequestStop();
        }

        var hung = new List<string>();
        var deadline = Stopwatch.StartNew();
        foreach (var p in _pipelines)
        {
            var remaining = _options.JoinTimeout - deadline.Elapsed;
            if (p.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
            {
                p.Dispose();
            }
            else
            {
                hung.Add(p.EndpointId);
            }
        }

        // Sinks that never got a pipeline (Start aborted before creating them) are disposed directly.
        for (var i = _pipelines.Count; i < _sinks.Count; i++)
        {
            _sinks[i].Dispose();
        }

        _source.Dispose();
        return hung;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>
    /// R1 at pipeline start. The captured endpoint comes from the options AND from the source itself, so a caller
    /// that forgets <see cref="EngineOptions.CapturedEndpointId"/> is still protected (review L-A).
    /// </summary>
    private bool IsCapturedEndpoint(string endpointId)
    {
        var fromSource = (_source as Capture.EndpointLoopbackSource)?.EndpointId;
        return string.Equals(_options.CapturedEndpointId, endpointId, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fromSource, endpointId, StringComparison.OrdinalIgnoreCase);
    }

    private static string Describe(Exception ex) =>
        ex.HResult != 0 ? $"{ex.GetType().Name}: {ex.Message} (HRESULT 0x{ex.HResult:X8})" : $"{ex.GetType().Name}: {ex.Message}";
}
