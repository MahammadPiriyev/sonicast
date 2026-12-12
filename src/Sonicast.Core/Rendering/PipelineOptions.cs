namespace Sonicast.Core.Rendering;

/// <summary>Per-pipeline settings.</summary>
public sealed record PipelineOptions
{
    /// <summary>Frames the reader keeps buffered in the ring before rendering (priming / jitter margin).</summary>
    public int TargetLatencyFrames { get; init; } = 4800;

    /// <summary>Software gain in [0, 1] applied before the safety clamp.</summary>
    public float Gain { get; init; } = 1f;

    /// <summary>Register the render thread with MMCSS "Audio". Disabled for fake sinks in tests.</summary>
    public bool RegisterMmcss { get; init; }

    /// <summary>Timeout for one device buffer request.</summary>
    public int WaitTimeoutMilliseconds { get; init; } = 200;

    /// <summary>The pipeline faults when the device has not requested data for this long.</summary>
    public int StallFaultMilliseconds { get; init; } = 2000;

    /// <summary>How often the render thread samples the device clock for drift observation.</summary>
    public int TimingSampleMilliseconds { get; init; } = 250;
}
