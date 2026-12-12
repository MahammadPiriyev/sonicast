namespace Sonicast.Core.Engine;

/// <summary>Current gain and validated timing inputs for a newly opened output.</summary>
/// <param name="Gain">Normalized gain in [0, 1].</param>
/// <param name="DelayMilliseconds">Manual synchronization trim.</param>
/// <param name="OutputLatencyMilliseconds">Optional latency beyond the observable stream.</param>
/// <param name="OutputLatencyMeasured">Whether that extra latency came from a physical measurement.</param>
public sealed record OutputAttachment(float Gain = 1, double DelayMilliseconds = 0,
    double? OutputLatencyMilliseconds = null, bool OutputLatencyMeasured = false);
