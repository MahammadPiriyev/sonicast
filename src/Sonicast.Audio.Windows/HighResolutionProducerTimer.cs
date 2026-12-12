using System.Diagnostics;
using System.Runtime.InteropServices;
using Sonicast.Core.Capture;

namespace Sonicast.Audio.Windows;

/// <summary>
/// High-resolution waitable timer (Windows 10 1803+) for paced generated sources. It waits with about 1 ms precision
/// without raising the system-wide timer resolution. Falls back to 1 ms sleeps when the timer cannot be created.
/// </summary>
public sealed class HighResolutionProducerTimer : IProducerTimer
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private nint _handle; // owned; closed in Dispose

    /// <summary>Creates the timer.</summary>
    public HighResolutionProducerTimer()
    {
        _handle = CreateWaitableTimerExW(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
    }

    /// <summary>True when the high-resolution timer is in use; false when falling back to sleeps.</summary>
    public bool IsHighResolution => _handle != 0;

    /// <inheritdoc />
    public void WaitUntil(long timestamp)
    {
        while (true)
        {
            long remaining = timestamp - Stopwatch.GetTimestamp();
            if (remaining <= 0)
            {
                return;
            }

            if (_handle == 0)
            {
                Thread.Sleep(1);
                continue;
            }

            // Negative due time: relative, in 100 ns units.
            long due = -Math.Max(1, (long)(remaining * (10_000_000.0 / Stopwatch.Frequency)));
            if (!SetWaitableTimer(_handle, ref due, 0, 0, 0, false) || WaitForSingleObject(_handle, Infinite) != 0)
            {
                Thread.Sleep(1);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var handle = _handle;
        _handle = 0;
        if (handle != 0)
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint completion, nint argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
