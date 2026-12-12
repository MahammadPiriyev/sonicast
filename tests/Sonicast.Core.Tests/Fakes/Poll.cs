using System.Diagnostics;

namespace Sonicast.Core.Tests.Fakes;

/// <summary>Bounded polling helper: tests wait on observable conditions instead of fixed sleeps.</summary>
internal static class Poll
{
    /// <summary>Default upper bound for any wait; generous so loaded CI machines do not flake.</summary>
    public const int DefaultTimeoutMilliseconds = 10_000;

    /// <summary>Polls <paramref name="condition"/> until it is true or the timeout elapses. Returns the final value.</summary>
    public static bool Until(Func<bool> condition, int timeoutMilliseconds = DefaultTimeoutMilliseconds)
    {
        var sw = Stopwatch.StartNew();
        var spin = new SpinWait();
        while (true)
        {
            if (condition())
            {
                return true;
            }

            if (sw.ElapsedMilliseconds >= timeoutMilliseconds)
            {
                return condition();
            }

            if (spin.Count < 10)
            {
                spin.SpinOnce();
            }
            else
            {
                Thread.Sleep(2);
            }
        }
    }

    /// <summary>Like <see cref="Until"/> but fails the test with <paramref name="what"/> when the timeout elapses.</summary>
    public static void UntilOrFail(Func<bool> condition, string what, int timeoutMilliseconds = DefaultTimeoutMilliseconds)
    {
        if (!Until(condition, timeoutMilliseconds))
        {
            Assert.Fail($"Timed out after {timeoutMilliseconds} ms waiting for: {what}");
        }
    }

    /// <summary>As <see cref="UntilOrFail(Func{bool}, string, int)"/>, appending diagnostics on timeout (review MD-1).</summary>
    public static void UntilOrFail(Func<bool> condition, string what, int timeoutMilliseconds, Func<string> diagnostics)
    {
        if (!Until(condition, timeoutMilliseconds))
        {
            Assert.Fail($"Timed out after {timeoutMilliseconds} ms waiting for: {what}{Environment.NewLine}{diagnostics()}");
        }
    }
}
