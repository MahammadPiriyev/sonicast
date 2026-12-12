using Sonicast.Core.Audio;
using Sonicast.Core.Rendering;

namespace Sonicast.Core.Engine;

/// <summary>Immutable diagnostic snapshot of the whole engine. Timing values are software-visible only.</summary>
public sealed record EngineSnapshot
{
    /// <summary>Source description.</summary>
    public required string Source { get; init; }
    /// <summary>Canonical capture format (float32).</summary>
    public AudioFormat? CaptureFormat { get; init; }
    /// <summary>Frames produced by the source.</summary>
    public long FramesCaptured { get; init; }
    /// <summary>Source fault, if the producer stopped with an error.</summary>
    public string? SourceFault { get; init; }
    /// <summary>Ring capacity in frames.</summary>
    public int RingCapacityFrames { get; init; }
    /// <summary>Total frames written to the ring.</summary>
    public long RingFramesWritten { get; init; }
    /// <summary>Wall-clock time since start (QPC, measured software time).</summary>
    public TimeSpan Elapsed { get; init; }
    /// <summary>Estimated source clock drift vs QPC (ppm), from frames produced over time.</summary>
    public double? EstimatedSourceDriftPpm { get; init; }
    /// <summary>Selected target count.</summary>
    public int SelectedEndpoints { get; init; }
    /// <summary>Targets that initialized successfully.</summary>
    public int InitializedEndpoints { get; init; }
    /// <summary>Targets that failed to initialize or faulted.</summary>
    public int FailedEndpoints { get; init; }
    /// <summary>Per-endpoint snapshots, in target order.</summary>
    public required IReadOnlyList<EndpointSnapshot> Endpoints { get; init; }
}
