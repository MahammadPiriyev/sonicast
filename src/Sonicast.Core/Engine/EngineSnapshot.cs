using Sonicast.Core.Audio;
using Sonicast.Core.Diagnostics;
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
    /// <summary>Elapsed monotonic time since start.</summary>
    public TimeSpan Elapsed { get; init; }
    /// <summary>Estimated source clock drift versus the monotonic host clock (ppm).</summary>
    public double? EstimatedSourceDriftPpm { get; init; }
    /// <summary>Most recent capture publication to the ring (software observation, not a device clock).</summary>
    public CaptureTiming? CaptureTiming { get; init; }
    /// <summary>Cumulative CPU time of the hosting process, when available (not just this session).</summary>
    public TimeSpan? ProcessCpuTime { get; init; }
    /// <summary>Current process working set in bytes, when available.</summary>
    public long? ProcessWorkingSetBytes { get; init; }
    /// <summary>Approximate live managed bytes for the hosting process.</summary>
    public long ManagedHeapBytes { get; init; }
    /// <summary>Control-thread cleanup failures; these do not mask a primary source/endpoint fault.</summary>
    public IReadOnlyList<string> ShutdownErrors { get; init; } = [];
    /// <summary>Selected target count.</summary>
    public int SelectedEndpoints { get; init; }
    /// <summary>Targets that initialized successfully.</summary>
    public int InitializedEndpoints { get; init; }
    /// <summary>Targets that failed to initialize or faulted.</summary>
    public int FailedEndpoints { get; init; }
    /// <summary>Per-endpoint snapshots, in target order.</summary>
    public required IReadOnlyList<EndpointSnapshot> Endpoints { get; init; }

    /// <summary>
    /// <see cref="Synchronization.SyncMode.VideoSync"/> only: audio offset in milliseconds that a media player should
    /// apply so its video matches the slowest managed endpoint's presentation (positive = audio is late by this much).
    /// Null when unavailable. Sonicast cannot delay an application's video itself.
    /// </summary>
    public double? AudioVideoOffsetMilliseconds { get; init; }

    /// <summary>Evidence behind <see cref="AudioVideoOffsetMilliseconds"/>.</summary>
    public LatencyEvidence? AudioVideoOffsetEvidence { get; init; }
}
