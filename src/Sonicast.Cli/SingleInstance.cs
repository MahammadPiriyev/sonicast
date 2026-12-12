namespace Sonicast.Cli;

/// <summary>
/// Rule R7: only one Sonicast engine (start/diagnose capture) per user session, so one instance never captures
/// another instance's output.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Sonicast.Engine.v1";
    private readonly Mutex _mutex;   // owned
    private bool _held;

    private SingleInstance(Mutex mutex, bool held)
    {
        _mutex = mutex;
        _held = held;
    }

    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(false, MutexName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            acquired = true; // previous instance crashed; ownership transfers to us
        }

        if (!acquired)
        {
            mutex.Dispose();
            return null;
        }

        return new SingleInstance(mutex, true);
    }

    public void Dispose()
    {
        if (_held)
        {
            _mutex.ReleaseMutex();
            _held = false;
        }

        _mutex.Dispose();
    }
}
