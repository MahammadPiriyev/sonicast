using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>Deterministic virtual-time checks of the stream timeline filter (no threads, no hardware).</summary>
public sealed class StreamClockFilterTests(ITestOutputHelper output)
{
    private const int Rate = 48_000;

    private static long Ticks(double seconds) => EndpointSynchronizerTests.Ticks(seconds);

    private static double DeviationFrames(FilteredTimeline timeline, long frames, double trueSeconds) =>
        (timeline.TimestampOf(frames) - Ticks(trueSeconds)) / (double)System.Diagnostics.Stopwatch.Frequency * Rate;

    [Theory]
    [InlineData(0.0)]
    [InlineData(+300.0)]
    [InlineData(-300.0)]
    public void JitteredPacketsConvergeToTheTrueTimelineAndRate(double ppm)
    {
        var filter = new StreamClockFilter(Rate);
        var random = new Random(11);
        double rate = Rate * (1 + (ppm / 1e6));
        var deviations = new List<double>();
        long frames = 0;
        for (int packet = 0; packet < 3000; packet++)
        {
            frames += 480;
            double trueTime = 1 + (frames / rate);
            double jitter = Math.Abs(Gaussian(random)) * 0.0005; // late wake-ups only
            filter.Observe(frames, Ticks(trueTime + jitter));
            if (packet > 1000)
            {
                var timeline = Assert.IsType<FilteredTimeline>(filter.Read());
                deviations.Add(Math.Abs(DeviationFrames(timeline, frames, trueTime) - MeanLate()));
            }
        }

        var final = Assert.IsType<FilteredTimeline>(filter.Read());
        double rateError = final.RatePpm(Rate) - ppm;
        deviations.Sort();
        output.WriteLine($"{ppm:+0;-0} ppm: rate error {rateError:F2} ppm, |deviation| p99 {deviations[(int)(deviations.Count * 0.99)]:F2} frames");
        Assert.InRange(rateError, -10, 10);
        // Raw jitter is up to ~1.5 ms (72 frames); the filtered timeline stays within a few frames of the true line.
        Assert.True(deviations[(int)(deviations.Count * 0.99)] < 4, "filtered timeline follows the clock, not the jitter");
        Assert.Equal(0, filter.Restarts);

        // Mean of |N(0, 0.5 ms)| in frames: the constant part of one-sided lateness is an offset, not an error.
        static double MeanLate() => 0.0005 * Math.Sqrt(2 / Math.PI) * Rate;
    }

    [Fact]
    public void TimerTickBurstsAreSmoothedToTheProducerTimeline()
    {
        // The former tone producer: woken by a ~15.6 ms timer tick, it wrote every due 240-frame block at once.
        var filter = new StreamClockFilter(Rate);
        var random = new Random(5);
        long frames = 0;
        double wake = 0.5;
        var raw = new List<double>();
        var filtered = new List<double>();
        while (wake < 60)
        {
            wake += 0.0156 + (random.NextDouble() * 0.002);
            long due = (long)((wake - 0.5 + 0.010) * Rate);
            // What a reader sampling just before this wake sees: the previous burst, short of the producer timeline.
            raw.Add(due - frames);
            while (frames + 240 <= due)
            {
                frames += 240;
            }

            filter.Observe(frames, Ticks(wake));
            double trueTime = 0.5 + (frames / (double)Rate) - 0.010;
            if (wake > 20 && filter.Read() is { } timeline)
            {
                filtered.Add(DeviationFrames(timeline, frames, trueTime));
            }
        }

        double mean = filtered.Average();
        double spread = filtered.Max(d => Math.Abs(d - mean));
        output.WriteLine($"raw staircase max {raw.Max():F0} frames; filtered spread around its offset {spread:F2} frames");
        Assert.True(raw.Max() > 600, "the raw publication staircase moves by whole bursts");
        Assert.True(spread < 25, "the filtered timeline moves by well under one burst");
    }

    [Fact]
    public void OneLateWakeMovesTheTimelineByABoundedAmount()
    {
        var filter = new StreamClockFilter(Rate);
        var random = new Random(3);
        long frames = 0;
        double maxShift = 0;
        for (int packet = 0; packet < 2000; packet++)
        {
            frames += 480;
            double trueTime = 1 + (frames / (double)Rate);
            double late = packet == 1500 ? 0.028 : random.NextDouble() * 0.0005;
            filter.Observe(frames, Ticks(trueTime + late));
            if (packet >= 1400 && filter.Read() is { } timeline)
            {
                maxShift = Math.Max(maxShift, Math.Abs(DeviationFrames(timeline, frames, trueTime) - (0.00025 * Rate)));
            }
        }

        output.WriteLine($"28 ms late wake: max timeline shift {maxShift:F2} frames");
        // Without the bound the 28 ms error would enter the loop at full weight (about 12 frames, ringing for seconds).
        Assert.True(maxShift < 3, "a single late wake is limited to the running error bound");
        Assert.Equal(0, filter.Restarts);
    }

    [Fact]
    public void GapsRestartTheLoopAndReadWaitsUntilItSettles()
    {
        var filter = new StreamClockFilter(Rate);
        Assert.Null(filter.Read());
        long frames = 0;
        double t = 1;
        for (int i = 0; i < 50; i++)
        {
            frames += 480;
            t += 0.010;
            filter.Observe(frames, Ticks(t));
        }

        Assert.Null(filter.Read()); // 0.5 s observed, not settled
        for (int i = 0; i < 100; i++)
        {
            frames += 480;
            t += 0.010;
            filter.Observe(frames, Ticks(t));
        }

        Assert.NotNull(filter.Read());

        // A 500 ms capture gap: the next packet arrives far later than its frames predict.
        t += 0.5;
        frames += 480;
        filter.Observe(frames, Ticks(t));
        Assert.Equal(1, filter.Restarts);
        Assert.Null(filter.Read());

        // A position that does not advance (a reset stream) also restarts.
        filter.Observe(frames, Ticks(t + 0.01));
        Assert.Equal(2, filter.Restarts);
    }

    [Theory]
    [InlineData(0.060)]
    [InlineData(0.090)]
    public void AGapLongerThanTheFreshnessLimitRestartsInsteadOfBendingTheTimeline(double gap)
    {
        // Endpoint loopback publishes nothing while nothing plays: a short gap must not enter the loop as jitter.
        var filter = new StreamClockFilter(Rate);
        long frames = 0;
        double t = 1;
        for (int i = 0; i < 500; i++)
        {
            frames += 480;
            t += 0.010;
            filter.Observe(frames, Ticks(t));
        }

        t += gap;
        frames += 480;
        filter.Observe(frames, Ticks(t));
        Assert.Equal(1, filter.Restarts);
        Assert.Null(filter.Read());
    }

    [Fact]
    public void ObserveAndReadDoNotAllocate()
    {
        var filter = new StreamClockFilter(Rate);
        long frames = 0;
        for (int i = 0; i < 500; i++)
        {
            frames += 480;
            filter.Observe(frames, Ticks(1 + (i * 0.01)));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 500; i < 5000; i++)
        {
            frames += 480;
            filter.Observe(frames, Ticks(1 + (i * 0.01)));
            _ = filter.Read();
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void FilteredFillUsesTheRequestTimeAndRejectsStaleCapture()
    {
        var timeline = new FilteredTimeline(48_000, Ticks(10), 1.0 / Rate, Ticks(10));
        // 5 ms after the anchor the capture position is 48 240; with the cursor at 46 000 the fill is 2 240 frames.
        Assert.Equal(2240, CaptureTimeline.EstimateFromFilteredTimeline(timeline, 46_000, 96_000, true, Ticks(10.005), Ticks(10.005))!.Value, 6);
        // The request time, not the wake time, is the sampling instant.
        Assert.Equal(2000, CaptureTimeline.EstimateFromFilteredTimeline(timeline, 46_000, 96_000, true, Ticks(10.008), Ticks(10))!.Value, 6);
        Assert.Null(CaptureTimeline.EstimateFromFilteredTimeline(timeline, 46_000, 96_000, true, Ticks(10.2), Ticks(10.2)));
        Assert.Null(CaptureTimeline.EstimateFromFilteredTimeline(timeline, 46_000, 96_000, false, Ticks(10.005), Ticks(10.005)));
        Assert.Null(CaptureTimeline.EstimateFromFilteredTimeline(null, 46_000, 96_000, true, Ticks(10.005), Ticks(10.005)));
        Assert.Equal(0, CaptureTimeline.EstimateFromFilteredTimeline(timeline, 60_000, 96_000, true, Ticks(10.005), Ticks(10.005))!.Value);
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
