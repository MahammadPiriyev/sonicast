using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;

namespace Sonicast.Core.Synchronization;

/// <summary>Estimates continuous capture phase between publication packets for controller feedback only.</summary>
public static class CaptureTimeline
{
    private const double MaximumExtrapolationSeconds = 0.015;
    private const double MaximumFilteredAgeSeconds = 0.05;

    /// <summary>
    /// Estimates ring occupancy at the render request's monotonic timestamp. Returns raw occupancy while priming
    /// or when no recent coherent capture observation is available. The estimate never makes samples readable.
    /// </summary>
    public static double EstimateBufferedFrames(BroadcastRing ring, RingReader reader, int sampleRate, long nowTicks) =>
        EstimateBufferedFrames(ring, reader, sampleRate, nowTicks, nowTicks);

    /// <summary>
    /// As <see cref="EstimateBufferedFrames(BroadcastRing, RingReader, int, long)"/>, evaluating the filtered capture
    /// timeline at <paramref name="requestTimestamp"/> (the de-jittered time of the render request, see
    /// <see cref="StreamClockFilter"/>) instead of the raw wake time <paramref name="nowTicks"/>.
    /// </summary>
    public static double EstimateBufferedFrames(BroadcastRing ring, RingReader reader, int sampleRate, long nowTicks,
        double requestTimestamp)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(reader);
        if (EstimateFromFilteredTimeline(ring.GetFilteredCaptureTimeline(), reader.NextReadPositionFrames,
                ring.CapacityFrames, reader.IsPlaying, nowTicks, requestTimestamp) is { } filtered)
        {
            return filtered;
        }

        return EstimateBufferedFrames(ring.GetCaptureTiming(), reader.NextReadPositionFrames, reader.AvailableFrames,
            ring.CapacityFrames, reader.IsPlaying, sampleRate, nowTicks);
    }

    /// <summary>
    /// Occupancy from the jitter-filtered capture timeline: filtered capture position at
    /// <paramref name="requestTimestamp"/> minus the read cursor. Null (use the packet estimate) while priming, before
    /// the filter settles, when the latest publication is more than 50 ms from <paramref name="nowTicks"/> (a capture
    /// gap must not be extrapolated), or when the request time is implausibly far from the wake time.
    /// </summary>
    internal static double? EstimateFromFilteredTimeline(FilteredTimeline? timeline, double nextReadPositionFrames,
        int capacityFrames, bool playing, long nowTicks, double requestTimestamp)
    {
        if (!playing || timeline is not { } t || capacityFrames <= 0 || !double.IsFinite(nextReadPositionFrames) ||
            nextReadPositionFrames < 0 || !double.IsFinite(requestTimestamp) ||
            Math.Abs(nowTicks - t.LastObservationTimestamp) / (double)Stopwatch.Frequency > MaximumFilteredAgeSeconds ||
            Math.Abs(requestTimestamp - nowTicks) / Stopwatch.Frequency > MaximumFilteredAgeSeconds)
        {
            return null;
        }

        double fill = t.PositionAt(requestTimestamp) - nextReadPositionFrames;
        return double.IsFinite(fill) ? Math.Clamp(fill, 0, capacityFrames) : null;
    }

    internal static double EstimateBufferedFrames(CaptureTiming? timing, double nextReadPositionFrames,
        int rawAvailableFrames, int capacityFrames, bool playing, int sampleRate, long nowTicks)
    {
        if (!playing || timing is not { } sample || sample.PublishedFrames <= 0 || sample.HostTimestamp < 0 ||
            nowTicks < sample.HostTimestamp || sampleRate <= 0 || !double.IsFinite(nextReadPositionFrames) ||
            nextReadPositionFrames < 0 || capacityFrames <= 0)
        {
            return rawAvailableFrames;
        }

        double age = (nowTicks - sample.HostTimestamp) / (double)Stopwatch.Frequency;
        if (age > MaximumExtrapolationSeconds)
        {
            return rawAvailableFrames;
        }

        // Capture writes whole packets. Advance a bounded continuous phase between observations to reduce
        // schedule-dependent bias when render requests sample different parts of the same publication staircase.
        return Math.Clamp((sample.PublishedFrames - nextReadPositionFrames) + age * sampleRate, 0, capacityFrames);
    }
}
