namespace Sonicast.Core.Audio;

/// <summary>Observation of capture publication, not a hardware capture-clock sample.</summary>
/// <param name="PublishedFrames">Absolute exclusive frame position in the broadcast ring.</param>
/// <param name="HostTimestamp">Monotonic host timestamp in Stopwatch ticks at publication.</param>
public readonly record struct CaptureTiming(long PublishedFrames, long HostTimestamp);
