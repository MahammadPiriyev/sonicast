namespace Sonicast.Desktop.Audio;

internal sealed class RecoverySchedule
{
    private static ReadOnlySpan<int> Delays => [250, 500, 1000, 2000, 4000];
    private int _failures;

    public long Due { get; private set; }
    public bool Exhausted => Due == long.MaxValue;

    public void Reset(long now)
    {
        _failures = 0;
        Due = now;
    }

    public void Failed(long now, bool retry)
    {
        Due = retry && _failures < Delays.Length ? now + Delays[_failures++] : long.MaxValue;
    }
}
