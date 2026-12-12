namespace Sonicast.Core.Synchronization;

/// <summary>
/// Shared buffering budget for synchronized readers. Ring sizing, start-time admission and live delay changes all
/// use these definitions so an accepted configuration cannot sit permanently above the reader's overrun threshold.
/// </summary>
public static class SyncBudget
{
    /// <summary>
    /// Margin for one capture packet plus scheduling jitter in <see cref="SyncMode.Synchronized"/> and
    /// <see cref="SyncMode.VideoSync"/>. Between two reads the producer can publish one packet (WASAPI loopback:
    /// typically one 10 ms engine period, larger after a late wake-up).
    /// </summary>
    public const double CapturePacketMarginMilliseconds = 30;

    /// <summary>
    /// <see cref="SyncMode.LowLatency"/> margin above the device request: one 10 ms capture packet plus 10 ms of
    /// scheduling jitter. Smaller than <see cref="CapturePacketMarginMilliseconds"/> by design; it trades underrun
    /// tolerance for latency.
    /// </summary>
    public const double LowLatencyMarginMilliseconds = 20;

    /// <summary>
    /// <see cref="SyncMode.LowLatency"/> cap on the automatic alignment offset. It still absorbs typical
    /// shared-mode buffer differences between wired outputs (about one or two 10 ms periods) but stops a slow
    /// endpoint, such as Bluetooth with 100–300 ms of transport delay, from delaying every other output.
    /// </summary>
    public const double LowLatencyAutomaticAlignmentCapMilliseconds = 20;

    /// <summary>
    /// Device request size assumed when the ring is sized before any device is opened. Larger device buffers are
    /// still admitted when the exact per-endpoint check fits; otherwise only that endpoint is rejected.
    /// </summary>
    public const double RenderRequestAllowanceMilliseconds = 200;

    /// <summary>Converts milliseconds to whole frames (rounded to nearest).</summary>
    public static int Frames(double milliseconds, int sampleRate) => (int)Math.Round(milliseconds * sampleRate / 1000);

    /// <summary>
    /// Worst-case unread lag of a synchronized reader at the start of a read: the configured target (common target
    /// plus extra delay), one full device request that may arrive late, and one capture packet.
    /// Admission requires this to be at most the ring's overrun threshold.
    /// </summary>
    public static long RequiredLagFrames(long targetFrames, int deviceBufferFrames, int sampleRate) =>
        targetFrames + deviceBufferFrames + Frames(CapturePacketMarginMilliseconds, sampleRate);

    /// <summary>Smallest ring capacity whose overrun threshold (capacity minus capacity / 8) covers <paramref name="lagFrames"/>.</summary>
    public static long CapacityForLag(long lagFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(lagFrames);
        // The threshold is not strictly monotonic (capacity / 8 steps), so start below the estimate and walk up.
        long capacity = Math.Max(2, (lagFrames * 8 / 7) - 8);
        while (capacity - Math.Max(1, capacity / 8) < lagFrames)
        {
            capacity++;
        }

        return Math.Max(2, capacity);
    }
}
