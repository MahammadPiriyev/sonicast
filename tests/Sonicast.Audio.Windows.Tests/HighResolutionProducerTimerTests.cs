using System.Diagnostics;
using Sonicast.Cli;
using Sonicast.Cli.Commands;

namespace Sonicast.Audio.Windows.Tests;

public sealed class HighResolutionProducerTimerTests(ITestOutputHelper output)
{
    // Wall-clock timing on the local machine; kept out of hosted CI runs with the hardware tests.
    [Fact]
    [Trait("Category", "Hardware")]
    public void WaitsForTenMillisecondBlocksWithoutTimerTickBursts()
    {
        using var timer = new HighResolutionProducerTimer();
        Assert.True(timer.IsHighResolution, "Windows 10 1803+ provides the high-resolution waitable timer");
        var lateness = new List<double>();
        long start = Stopwatch.GetTimestamp();
        for (int i = 1; i <= 100; i++)
        {
            long due = start + (Stopwatch.Frequency * i / 100);
            timer.WaitUntil(due);
            long now = Stopwatch.GetTimestamp();
            Assert.True(now >= due, "never wakes early");
            lateness.Add((now - due) * 1000.0 / Stopwatch.Frequency);
        }

        lateness.Sort();
        output.WriteLine($"lateness p50 {lateness[50]:F2} ms, p95 {lateness[95]:F2} ms, max {lateness[^1]:F2} ms");
        // A 15.6 ms timer tick would make the median lateness several milliseconds.
        Assert.True(lateness[50] < 2.0, $"median lateness {lateness[50]:F2} ms");
    }

    [Fact]
    public void PastDeadlineReturnsImmediatelyAndDisposeIsIdempotent()
    {
        var timer = new HighResolutionProducerTimer();
        long before = Stopwatch.GetTimestamp();
        timer.WaitUntil(before - Stopwatch.Frequency);
        Assert.True(Stopwatch.GetTimestamp() - before < Stopwatch.Frequency / 100);
        timer.Dispose();
        timer.Dispose();
        Assert.False(timer.IsHighResolution);
        timer.WaitUntil(Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 500)); // falls back to sleeping
    }

    [Theory]
    [InlineData("--source", "process", "--targets", "1", "--beep")]
    [InlineData("--source", "tone", "--targets", "1", "--beep-ms", "30")]
    [InlineData("--source", "tone", "--targets", "1", "--beep-interval-ms", "500")]
    [InlineData("--source", "tone", "--targets", "1", "--beep", "--beep-ms", "300", "--beep-interval-ms", "200")]
    [InlineData("--source", "tone", "--targets", "1", "--beep", "--beep-ms", "1")]
    public void InvalidBeepOptionsAreUsageErrors(params string[] args) =>
        Assert.Throws<UsageException>(() => StartCommand.Run(ParsedArgs.Parse(["start", .. args]), new WindowsAudioBackend()));
}
