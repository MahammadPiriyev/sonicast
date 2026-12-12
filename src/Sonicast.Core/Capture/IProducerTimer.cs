using System.Diagnostics;

namespace Sonicast.Core.Capture;

/// <summary>
/// Waits on a producer thread until a host <see cref="Stopwatch"/> timestamp. A generated source paces its blocks
/// with it so publications look like a capture device (fixed blocks at a steady rate) instead of timer bursts.
/// </summary>
public interface IProducerTimer : IDisposable
{
    /// <summary>Blocks until <paramref name="timestamp"/> or slightly later. Returns immediately if it has passed.</summary>
    void WaitUntil(long timestamp);
}

/// <summary>
/// Portable fallback: sleeps in 1 ms steps. Precise where the OS timer is fine-grained; on Windows the default timer
/// tick is about 15.6 ms, so the Windows backend supplies a high-resolution timer instead.
/// </summary>
public sealed class SleepProducerTimer : IProducerTimer
{
    /// <inheritdoc />
    public void WaitUntil(long timestamp)
    {
        while (Stopwatch.GetTimestamp() < timestamp)
        {
            Thread.Sleep(1);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
