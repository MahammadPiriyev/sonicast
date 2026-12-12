namespace Sonicast.Core.Diagnostics;

/// <summary>How a latency figure was obtained. Never present an estimate as a measurement.</summary>
public enum LatencyEvidence
{
    /// <summary>Observed directly by this process (for example padding or a configured, exactly applied delay).</summary>
    Measured,

    /// <summary>Derived from nominal sizes, OS-reported values or models; may differ from the physical value.</summary>
    Estimated,

    /// <summary>Supplied by a user calibration profile or manual offset, with its own uncertainty.</summary>
    Calibrated,

    /// <summary>Not observable through the APIs in use; the value is unknown.</summary>
    Unobservable,
}

/// <summary>One stage of an endpoint's end-to-end latency.</summary>
/// <param name="Stage">Stable stage name, for example <c>ring</c>, <c>resampler</c>, <c>limiter</c>, <c>sync-offset</c>,
/// <c>device-buffer</c>, <c>os-stream</c>, <c>transport</c>, <c>acoustic</c>.</param>
/// <param name="Milliseconds">Value in milliseconds, or <see langword="null"/> when <see cref="LatencyEvidence.Unobservable"/>.</param>
/// <param name="Evidence">How the value was obtained.</param>
public readonly record struct LatencyComponent(string Stage, double? Milliseconds, LatencyEvidence Evidence);
