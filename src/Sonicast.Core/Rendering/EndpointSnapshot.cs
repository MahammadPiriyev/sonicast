using Sonicast.Core.Audio;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Rendering;

/// <summary>Immutable diagnostic snapshot of one endpoint pipeline. All timing values are software-visible only.</summary>
public sealed record EndpointSnapshot
{
    /// <summary>Exact endpoint ID.</summary>
    public required string EndpointId { get; init; }
    /// <summary>Display name.</summary>
    public required string DisplayName { get; init; }
    /// <summary>Pipeline state.</summary>
    public required PipelineState State { get; init; }
    /// <summary>Failure or fault reason, if any.</summary>
    public string? Error { get; init; }
    /// <summary>Format written to the render sink.</summary>
    public AudioFormat? RenderFormat { get; init; }
    /// <summary>Device buffer size in frames.</summary>
    public int BufferFrames { get; init; }
    /// <summary>Estimated (OS-reported) stream latency from GetStreamLatency, ms.</summary>
    public double? EstimatedStreamLatencyMs { get; init; }
    /// <summary>Last reported render position and host time, or null if unsupported.</summary>
    public RenderTiming? LastRenderTiming { get; init; }
    /// <summary>Sampled software time in the read, map and write path, excluding device wait.</summary>
    public TimeSpan? LastProcessingDuration { get; init; }
    /// <summary>Adaptive timing state when enabled. Not a statement of acoustic alignment.</summary>
    public EndpointSyncSnapshot? Synchronization { get; init; }
    /// <summary>Requested extra software buffer delay, not a physical measurement.</summary>
    public double SyncAddedDelayMilliseconds { get; init; }
    /// <summary>Software-estimated render queue from device padding when available, excluding transport.</summary>
    public double? EstimatedQueueMilliseconds { get; init; }
    /// <summary>Software ring occupancy converted to time, not capture/transport latency.</summary>
    public double? EstimatedRingMilliseconds { get; init; }
    /// <summary>Next position on this reader's captured frame timeline, not an acoustic presentation position.</summary>
    public double? NextCaptureFrame { get; init; }
    /// <summary>Frames written to the device (real audio and silence).</summary>
    public long FramesDelivered { get; init; }
    /// <summary>Real-audio frames read from the broadcast ring.</summary>
    public long FramesRead { get; init; }
    /// <summary>Silence frames rendered because the ring had no data (priming or underrun).</summary>
    public long SilenceFrames { get; init; }
    /// <summary>Ring starvation episodes while playing.</summary>
    public long Underruns { get; init; }
    /// <summary>Times this reader was lapped by the writer (slow reader).</summary>
    public long Overruns { get; init; }
    /// <summary>Frames skipped by overrun recovery.</summary>
    public long DroppedFrames { get; init; }
    /// <summary>Frames currently buffered for this reader in the ring.</summary>
    public int RingBufferedFrames { get; init; }
    /// <summary>Ring buffering target actually used by this reader (frames).</summary>
    public int TargetLatencyFrames { get; init; }
    /// <summary>Frames queued in the device buffer at the last render cycle.</summary>
    public int DevicePaddingFrames { get; init; }
    /// <summary>Device buffer requests that timed out.</summary>
    public long WaitTimeouts { get; init; }
    /// <summary>True when the backend enabled real-time scheduling for the render thread.</summary>
    public bool RealtimeSchedulingEnabled { get; init; }
    /// <summary>Estimated device clock drift versus the monotonic host clock (ppm), or null until enough data.</summary>
    public double? EstimatedDriftPpm { get; init; }

    /// <summary>
    /// End-to-end latency stages for this endpoint, each labelled with its evidence. Empty when not computed.
    /// Software stages are not acoustic measurements.
    /// </summary>
    public IReadOnlyList<LatencyComponent> Latency { get; init; } = [];

    /// <summary>
    /// Sum of the known stages of <see cref="Latency"/> in milliseconds (capture to presentation), or null when
    /// no stage is known. Unobservable stages are excluded, so this is a lower bound unless calibrated.
    /// </summary>
    public double? PresentationLatencyMilliseconds { get; init; }
}
