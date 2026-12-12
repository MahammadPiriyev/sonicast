using System.Diagnostics;
using Sonicast.Core.Diagnostics;

namespace Sonicast.Core.Tests.Diagnostics;

public class DriftEstimatorTests
{
    private const int Rate = 48_000;

    /// <summary>
    /// Feeds synthetic (frames, ticks) samples of a clock running at <paramref name="ppm"/> relative to QPC,
    /// sampled every <paramref name="intervalSeconds"/>, with optional deterministic timestamp jitter.
    /// </summary>
    private static void Feed(DriftEstimator estimator, double ppm, int samples, double intervalSeconds,
        double jitterSeconds = 0, long startTicks = 1_000_000, long startFrames = 0, int seed = 1)
    {
        var random = new Random(seed);
        double rate = Rate * (1 + (ppm * 1e-6));
        for (int i = 0; i < samples; i++)
        {
            double t = i * intervalSeconds;
            double jitter = jitterSeconds * ((random.NextDouble() * 2) - 1);
            long ticks = startTicks + (long)Math.Round((t + jitter) * Stopwatch.Frequency);
            long frames = startFrames + (long)Math.Round(rate * t);
            estimator.AddSample(frames, ticks);
        }
    }

    [Theory]
    [InlineData(0, 10.0, 600)]
    [InlineData(48_000, 0.0, 600)]
    [InlineData(48_000, -1.0, 600)]
    [InlineData(48_000, double.NaN, 600)]
    [InlineData(48_000, 10.0, 1)]
    public void Constructor_RejectsInvalidArguments(int rate, double window, int maxSamples)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DriftEstimator(rate, window, maxSamples));
    }

    [Theory]
    [InlineData(100.0)]
    [InlineData(-50.0)]
    [InlineData(0.0)]
    public void SyntheticDrift_IsRecoveredWithin1Ppm(double ppm)
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 10, maxSamples: 600);
        Feed(estimator, ppm, samples: 201, intervalSeconds: 0.1); // 20 s window

        Assert.NotNull(estimator.DriftPpm);
        Assert.InRange(estimator.DriftPpm!.Value, ppm - 1, ppm + 1);
    }

    [Theory]
    [InlineData(100.0)]
    [InlineData(-50.0)]
    public void SyntheticDrift_WithTimestampJitter_IsRecoveredWithin1Ppm(double ppm)
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 10, maxSamples: 600);
        Feed(estimator, ppm, samples: 600, intervalSeconds: 0.05, jitterSeconds: 20e-6); // 30 s, +/-20 us

        Assert.InRange(estimator.DriftPpm!.Value, ppm - 1, ppm + 1);
    }

    [Fact]
    public void DriftPpm_IsNullUntilWindowIsFull()
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 10, maxSamples: 600);
        Assert.Null(estimator.DriftPpm);
        Assert.Equal(0, estimator.WindowSeconds);

        Feed(estimator, 100, samples: 100, intervalSeconds: 0.1); // 9.9 s
        Assert.Equal(100, estimator.SampleCount);
        Assert.InRange(estimator.WindowSeconds, 9.89, 9.91);
        Assert.Null(estimator.DriftPpm);

        estimator.AddSample((long)Math.Round(Rate * (1 + 100e-6) * 10.0), 1_000_000 + (10 * Stopwatch.Frequency));
        Assert.NotNull(estimator.DriftPpm);
    }

    [Fact]
    public void SampleCount_IsBounded_AndWindowSlides()
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 1, maxSamples: 50);
        Feed(estimator, -50, samples: 1000, intervalSeconds: 0.1);

        Assert.Equal(50, estimator.SampleCount);
        Assert.InRange(estimator.WindowSeconds, 4.89, 4.91); // 49 intervals
        Assert.InRange(estimator.DriftPpm!.Value, -51, -49);
    }

    [Fact]
    public void WindowTooSmallForMaxSamples_StaysNull()
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 10, maxSamples: 20);
        Feed(estimator, 100, samples: 1000, intervalSeconds: 0.1); // window can only span 1.9 s
        Assert.Null(estimator.DriftPpm);
    }

    [Fact]
    public void PositionGoingBackwards_ResetsWindow()
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 10, maxSamples: 600);
        Feed(estimator, 100, samples: 201, intervalSeconds: 0.1);
        Assert.NotNull(estimator.DriftPpm);

        estimator.AddSample(0, 1_000_000 + (30 * Stopwatch.Frequency)); // stream restarted
        Assert.Equal(1, estimator.SampleCount);
        Assert.Null(estimator.DriftPpm);
    }

    [Fact]
    public void NonIncreasingTimestamp_ResetsWindow()
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 1, maxSamples: 600);
        Feed(estimator, 100, samples: 50, intervalSeconds: 0.1);
        estimator.AddSample(1_000_000, 1_000_000);
        Assert.Equal(1, estimator.SampleCount);
    }

    [Fact]
    public void Reset_ClearsSamples()
    {
        var estimator = new DriftEstimator(Rate, minimumWindowSeconds: 1, maxSamples: 600);
        Feed(estimator, 100, samples: 50, intervalSeconds: 0.1);
        estimator.Reset();
        Assert.Equal(0, estimator.SampleCount);
        Assert.Null(estimator.DriftPpm);
    }
}
