namespace Sonicast.Core.Rendering;

/// <summary>
/// A software-visible clock sample from a render endpoint (IAudioClock). Not acoustic time.
/// </summary>
/// <param name="DevicePositionFrames">Device playback position converted to frames of the sink format.</param>
/// <param name="QpcTicks">QueryPerformanceCounter value (Stopwatch ticks) when the position was sampled.</param>
public readonly record struct RenderTiming(long DevicePositionFrames, long QpcTicks);
