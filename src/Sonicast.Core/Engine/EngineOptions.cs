using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Engine;

/// <summary>Engine settings. There is deliberately no endpoint-count limit (D-013).</summary>
public sealed record EngineOptions
{
    /// <summary>Source mode (used for runtime feedback re-validation, R5).</summary>
    public SourceKind SourceKind { get; init; } = SourceKind.Tone;

    /// <summary>
    /// Endpoint captured by endpoint loopback, or null. Rule R1 is enforced again at pipeline start: a sink with
    /// this ID is rejected whatever the caller validated (review M3).
    /// </summary>
    public string? CapturedEndpointId { get; init; }

    /// <summary>Opt-in to render to the native endpoint under process loopback (D-010).</summary>
    public bool AllowNative { get; init; }

    /// <summary>Allows a host to start capture with zero initial sinks and attach outputs on the control thread.</summary>
    public bool StartWithoutOutputs { get; init; }

    /// <summary>
    /// Broadcast ring length in seconds (bounded memory: channels × rate × seconds floats), in [0.5, 60]. A synchronized
    /// session grows the ring when needed so its worst-case delay budget fits (see
    /// <see cref="SonicastEngine.RingCapacityFrames"/>).
    /// </summary>
    public double RingSeconds { get; init; } = 2.0;

    /// <summary>
    /// Per-reader buffered latency target in milliseconds (jitter margin, not synchronization). Synchronized sessions
    /// accept at most 1000 ms; <see cref="SyncMode.LowLatency"/> replaces it with the largest device buffer plus 20 ms.
    /// </summary>
    public double TargetLatencyMilliseconds { get; init; } = 60;

    /// <summary>Opt in to adaptive software timing and nonnegative delay on managed outputs.</summary>
    public bool Synchronize { get; init; }

    /// <summary>Latency/alignment trade-off when <see cref="Synchronize"/> is true.</summary>
    public SyncMode SyncMode { get; init; } = SyncMode.Synchronized;

    /// <summary>Extra delay in milliseconds, keyed by endpoint ID, not a measured acoustic latency.</summary>
    public IReadOnlyDictionary<string, double> EndpointDelayMilliseconds { get; init; } =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Calibrated output latency per endpoint ID in milliseconds beyond what the OS stream reports (for example
    /// Bluetooth transport, codec, DAC and acoustic path). Used for automatic alignment and the A/V offset;
    /// evidence <see cref="Diagnostics.LatencyEvidence.Calibrated"/>. Missing endpoints are treated as unknown.
    /// </summary>
    public IReadOnlyDictionary<string, double> EndpointOutputLatencyMilliseconds { get; init; } =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Endpoint IDs whose <see cref="EndpointOutputLatencyMilliseconds"/> value came from a physical measurement.
    /// Other supplied values are user estimates and are labelled <see cref="Diagnostics.LatencyEvidence.Estimated"/>.
    /// </summary>
    public IReadOnlySet<string> MeasuredOutputLatencyEndpointIds { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional per-endpoint gain in [0, 1], keyed by exact endpoint ID; default 1.</summary>
    public IReadOnlyDictionary<string, float> Gains { get; init; } = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Maximum total time to wait for all render threads on shutdown (one shared deadline).</summary>
    public TimeSpan JoinTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Device-stall fault threshold per pipeline.</summary>
    public int StallFaultMilliseconds { get; init; } = 2000;
}
