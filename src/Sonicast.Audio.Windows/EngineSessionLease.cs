namespace Sonicast.Audio.Windows;

/// <summary>
/// Rule R7: only one Sonicast engine (start/diagnose capture) per user session, so one instance never captures
/// another instance's output. Acquire and dispose on the same control thread.
/// </summary>
public sealed class EngineSessionLease : IDisposable
{
    private const string MutexName = @"Local\Sonicast.Engine.v1";
    private readonly Mutex _mutex;   // owned
    private bool _held;

    private EngineSessionLease(Mutex mutex, bool held)
    {
        _mutex = mutex;
        _held = held;
    }

    /// <summary>Acquires the engine lease for this Windows session, or returns null if it is held.</summary>
    public static EngineSessionLease? TryAcquire() => TryAcquire(MutexName);

    internal static EngineSessionLease? TryAcquire(string name)
    {
        var mutex = new Mutex(false, name);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            acquired = true; // previous instance crashed; ownership transfers to us
        }
        catch
        {
            mutex.Dispose();
            throw;
        }

        if (!acquired)
        {
            mutex.Dispose();
            return null;
        }

        return new EngineSessionLease(mutex, true);
    }

    /// <inheritdoc />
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
