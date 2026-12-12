using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Sonicast.Audio.Windows;

/// <summary>Windows system suspend and automatic resume notifications. Callbacks must return promptly.</summary>
public sealed class WindowsPowerEvents : IDisposable
{
    private const uint NotifyCallback = 2;
    private const uint Suspend = 4;
    private const uint ResumeAutomatic = 18;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Notification(nint context, uint reason, nint setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription
    {
        public nint Callback;
        public nint Context;
    }

    // A successful unregistration releases the native reference to this rooted delegate.
    private readonly Notification _callback;
    private nint _handle;

    /// <summary>Registers a callback receiving true on suspend and false on resume.</summary>
    public WindowsPowerEvents(Action<bool> suspended)
    {
        _callback = (_, reason, _) =>
        {
            try
            {
                if (reason is Suspend or ResumeAutomatic)
                {
                    suspended(reason == Suspend);
                }
            }
            catch (Exception)
            {
                // A managed subscriber must never unwind across the native callback.
            }

            return 0;
        };

        var subscription = new Subscription { Callback = Marshal.GetFunctionPointerForDelegate(_callback) };
        var error = PowerRegisterSuspendResumeNotification(NotifyCallback, ref subscription, out _handle);
        if (error != 0)
        {
            throw new Win32Exception((int)error);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
        {
            if (PowerUnregisterSuspendResumeNotification(handle) != 0)
            {
                // Keep the callback callable if Windows retained the registration.
                GCHandle.Alloc(_callback);
            }

            GC.KeepAlive(_callback);
        }
    }

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription recipient, out nint handle);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint handle);
}
