using System.Diagnostics;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Tests.Synchronization;

public sealed class EndpointSynchronizerTests
{
    private const int Rate = 48_000;

    [Theory]
    [InlineData(44_100, 225)]
    [InlineData(48_000, -385)]
    [InlineData(96_000, 75)]
    public void ClockEstimatesSignedDriftThroughRepeatedJitterAndOutliers(int rate, int driftPpm)
    {
        var sync = new EndpointSynchronizer(rate, 2048);
        for (int i = 0; i < 160; i++)
        {
            double at = i / 4d;
            // Include a noise term in position observations and an isolated 200ms clock-position outlier.
            long frames = (long)Math.Round((at * rate * (1 + driftPpm / 1e6)) +
                (Math.Sin(i * 2.7) * rate * 0.0003) + (i == 115 ? rate * 0.2 : 0));
            sync.Observe(new RenderTiming(Math.Max(0, frames), Ticks(at)), Ticks(at));
        }

        var snapshot = sync.GetSnapshot(Ticks(40));
        Assert.InRange(snapshot.EstimatedDriftPpm!.Value, driftPpm - 50d, driftPpm + 50d);
        Assert.InRange(snapshot.ObservationAgeMilliseconds!.Value, 249d, 251d);
    }

    [Fact]
    public void ReorderedFutureAndStaleSamplesAreNotUsedAndResetNeedsTwoMeasurements()
    {
        var sync = new EndpointSynchronizer(Rate, 2048);
        for (int i = 0; i <= 80; i++)
        {
            var t = i / 4d;
            sync.Observe(new RenderTiming((long)(t * Rate), Ticks(t)), Ticks(t));
        }

        sync.Observe(new RenderTiming(1, Ticks(19)), Ticks(20));
        sync.Observe(new RenderTiming(2, Ticks(21)), Ticks(20));
        sync.Observe(new RenderTiming(2, Ticks(1)), Ticks(20));
        Assert.InRange(sync.GetSnapshot(Ticks(20)).EstimatedDriftPpm!.Value, -1, 1);
        sync.Observe(new RenderTiming(0, Ticks(20.25)), Ticks(20.25));
        Assert.NotNull(sync.GetSnapshot(Ticks(20.25)).EstimatedDriftPpm);
        sync.Observe(new RenderTiming(12_000, Ticks(20.5)), Ticks(20.5));
        sync.Update(2048, 0.01, true, Ticks(20.5));
        Assert.Null(sync.GetSnapshot(Ticks(20.5)).EstimatedDriftPpm);
        Assert.Equal(EndpointSyncState.Recovering, sync.GetSnapshot(Ticks(20.5)).State);
        for (int i = 3; i <= 80; i++)
        {
            var t = 20 + (i / 4d);
            sync.Observe(new RenderTiming((long)((t - 20.25) * Rate), Ticks(t)), Ticks(t));
        }

        Assert.InRange(sync.GetSnapshot(Ticks(40)).EstimatedDriftPpm!.Value, -1, 1);
        Assert.Null(sync.GetSnapshot(Ticks(43)).EstimatedDriftPpm);
        sync.Observe(new RenderTiming(1_100_000, Ticks(44)), Ticks(44));
        Assert.Null(sync.GetSnapshot(Ticks(44)).EstimatedDriftPpm);
    }

    [Fact]
    public void RatioIsBoundedSlewLimitedAndDoesNotWindUpDuringSaturation()
    {
        var sync = new EndpointSynchronizer(Rate, 2048);
        var previous = 1d;
        for (int i = 1; i <= 3_000; i++)
        {
            double ratio = sync.Update(20_000, 0.02, true, Ticks(i * 0.02));
            Assert.InRange(ratio, previous - 0.0000400000001, previous + 0.0000400000001);
            Assert.InRange(ratio, 0.995, 1.005);
            previous = ratio;
        }

        Assert.Equal(1.005, previous, 8);
        double queue = 2048;
        for (int i = 1; i <= 3000; i++)
        {
            previous = sync.Update(queue, 0.02, true, Ticks(60 + (i * 0.02)));
            queue += Rate * 0.02 * (1 - previous);
        }

        // Closing the loop after a positive queue excursion cannot leave the integrator at saturation.
        Assert.InRange(previous, 0.99995, 1.00005);
        Assert.InRange(queue, 2047, 2049);
        Assert.Equal(previous, sync.Update(double.NaN, 0.02, true, Ticks(121)), 10);
        Assert.Equal(1, sync.Update(0, 0.01, false, Ticks(122)));
        Assert.Equal(EndpointSyncState.Recovering, sync.GetSnapshot(Ticks(122)).State);
        sync.Reset();
        Assert.Null(sync.GetSnapshot(Ticks(122)).EstimatedDriftPpm);
    }

    [Fact]
    public void RetargetChangesDelayGraduallyWithoutResettingRatio()
    {
        var sync = new EndpointSynchronizer(Rate, 2048);
        double occupancy = 2048;
        double prior = 1;
        for (int i = 0; i < 3000; i++)
        {
            double at = i * 0.02;
            if (i == 400)
            {
                sync.SetTargetFrames(3488);
            }

            double ratio = sync.Update(occupancy, 0.02, true, Ticks(at));
            Assert.InRange(ratio - prior, -0.0000400000001, 0.0000400000001);
            occupancy += Rate * 0.02 * (1 - ratio);
            prior = ratio;
        }

        Assert.InRange(occupancy, 3488 - 5d, 3488 + 5d);
        Assert.InRange(prior, 0.99999, 1.00001);
    }

    [Fact]
    public void TrackingAndControlAreAllocationFreeAfterWarmup()
    {
        var sync = new EndpointSynchronizer(Rate, 2880);
        static void Run(EndpointSynchronizer sync, int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                if (i % 10 == 0)
                {
                    sync.Observe(new RenderTiming(i * 1200L, Ticks(i * 0.025)), Ticks(i * 0.025));
                }

                sync.Update(2880 + Math.Sin(i) * 10, 0.025, true, Ticks(i * 0.025));
                _ = sync.GetSnapshot(Ticks(i * 0.025));
            }
        }

        Run(sync, 0, 800);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(sync, 800, 30_000);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    internal static long Ticks(double seconds) => (long)(seconds * Stopwatch.Frequency);
}
