using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;

namespace Sonicast.Core.Synchronization;

/// <summary>Estimates continuous capture phase between publication packets for controller feedback only.</summary>
public static class CaptureTimeline
{
    private const double MaximumExtrapolationSeconds = 0.015;

    /// <summary>
    /// Estimates ring occupancy at the render request's monotonic timestamp. Returns raw occupancy while priming
    /// or when no recent coherent capture observation is available. The estimate never makes samples readable.
    /// </summary>
    public static double EstimateBufferedFrames(BroadcastRing ring, RingReader reader, int sampleRate, long nowTicks)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(reader);
        return EstimateBufferedFrames(ring.GetCaptureTiming(), reader.NextReadPositionFrames, reader.AvailableFrames,
            ring.CapacityFrames, reader.IsPlaying, sampleRate, nowTicks);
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
