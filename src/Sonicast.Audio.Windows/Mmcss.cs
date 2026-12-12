using System.Runtime.InteropServices;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Multimedia Class Scheduler Service registration for audio threads.
/// Uses avrt.dll (AvSetMmThreadCharacteristicsW / AvRevertMmThreadCharacteristics):
/// https://learn.microsoft.com/windows/win32/procthread/multimedia-class-scheduler-service
/// Registration failure is non-fatal (D-015): the thread keeps running at normal priority.
/// </summary>
internal static class Mmcss
{
    /// <summary>
    /// Registers the calling thread with MMCSS under <paramref name="taskName"/> (e.g. "Audio").
    /// Returns the task handle to pass to <see cref="Revert"/>, or <see cref="IntPtr.Zero"/> on failure.
    /// </summary>
    /// <param name="taskName">MMCSS task name.</param>
    /// <param name="win32Error">0 on success; otherwise the Win32 error code.</param>
    public static IntPtr TryRegister(string taskName, out int win32Error)
    {
        uint taskIndex = 0;
        var handle = AvSetMmThreadCharacteristicsW(taskName, ref taskIndex);
        win32Error = handle == IntPtr.Zero ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    /// <summary>Reverts a registration returned by <see cref="TryRegister"/>. Ignores a zero handle and never throws.</summary>
    public static void Revert(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AvRevertMmThreadCharacteristics(handle);
        }
        catch (Exception)
        {
            // Best effort: nothing useful can be done on an audio thread teardown path.
        }
    }

    // DllImport instead of LibraryImport: the LibraryImport generator requires AllowUnsafeBlocks (SYSLIB1062),
    // which the repository disables. The classic stub is safe-code only; this is one non-hot-path call per thread.
#pragma warning disable SYSLIB1054
    [DllImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [DllImport("avrt.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);
#pragma warning restore SYSLIB1054
}
