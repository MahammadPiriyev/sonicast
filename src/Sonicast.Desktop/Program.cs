using Avalonia;

namespace Sonicast.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Sonicast.Desktop.Activate.v1");
        using var instance = new Mutex(false, @"Local\Sonicast.Desktop.v1");
        bool owned;
        try
        {
            owned = instance.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }

        if (!owned)
        {
            activation.Set();
            return 0;
        }

        try
        {
            return AppBuilder.Configure(() => new App(activation)).UsePlatformDetect()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }
}
