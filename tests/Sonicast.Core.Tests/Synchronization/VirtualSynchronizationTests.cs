using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;
using Xunit;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>
/// Closed-loop virtual-time queue model: independent continuous capture and output clocks, observed positions
/// rounded to a frame, playback-rate-dependent FIFO drain and a known per-output downstream delay.
/// Tests the production controller, not the scheduling or transport implementation.
/// </summary>
public sealed class VirtualSynchronizationTests(ITestOutputHelper output)
{
    private const int Rate = 48_000;
    private const double Step = 0.02;
    private const int ReferenceDelay = 12_000;

    [Theory]
    [InlineData(2, 180)]
    [InlineData(3, 180)]
    [InlineData(5, 180)]
    [InlineData(8, 180)]
    [InlineData(10, 180)]
    [InlineData(32, 180)]
    [InlineData(64, 3600)]
    public void IndependentVirtualClocksConvergeAndRemainBounded(int endpointCount, int seconds)
    {
        var endpoints = new ModelEndpoint[endpointCount];
        for (int i = 0; i < endpointCount; i++)
        {
            endpoints[i] = new ModelEndpoint(i);
        }

        var steady = new List<double>(seconds);
        var convergence = -1d;
        var maximum = 0d;
        var maxDriftError = 0d;
        var maxAbsolutePpm = 0d;
        var initial = 0d;
        const double sourcePpm = 92; // Reference capture may differ from both the host and every output clock.
        const int stepsPerSecond = 50;
        const int disturbanceAt = 55 * stepsPerSecond;
        for (int block = 0; block < seconds * stepsPerSecond; block++)
        {
            double time = block * Step;
            long now = EndpointSynchronizerTests.Ticks(time);
            double min = double.PositiveInfinity;
            double max = double.NegativeInfinity;

            foreach (var endpoint in endpoints)
            {
                // One sink's synthetic stall and clock epoch reset. Reprime that endpoint only.
                if (endpoint.Index == endpointCount - 1 && block >= disturbanceAt && block < disturbanceAt + 100)
                {
                    endpoint.Controller.Update(0, Step, false, now);
                    continue;
                }

                if (endpoint.Index == endpointCount - 1 && block == disturbanceAt + 100)
                {
                    endpoint.Occupancy = endpoint.Target + 55;
                    endpoint.DevicePosition = 0;
                    endpoint.Controller.Reset();
                }

                double dtFrames = Rate * Step;
                if (block % 13 == 0)
                {
                    var jitter = Math.Sin((block * 0.37) + endpoint.Index) * Rate * 0.00015;
                    var actualClock = (long)Math.Round(endpoint.DevicePosition + jitter);
                    endpoint.Controller.Observe(new RenderTiming(Math.Max(0, actualClock), now), now);
                }

                double occupancyNoise = (Math.Sin((block * 0.67) + endpoint.Index) * 12) +
                    (Math.Cos((block * 0.13) - endpoint.Index) * 10);
                double ratio = endpoint.Controller.Update(endpoint.Occupancy + occupancyNoise, Step, true, now);
                double consumed = dtFrames * (1 + endpoint.DriftPpm / 1e6);
                endpoint.DevicePosition += consumed;
                endpoint.Occupancy += (dtFrames * (1 + sourcePpm / 1e6)) - (consumed * ratio);
                min = Math.Min(min, endpoint.Occupancy + endpoint.DeviceDelay);
                max = Math.Max(max, endpoint.Occupancy + endpoint.DeviceDelay);
                maxAbsolutePpm = Math.Max(maxAbsolutePpm, Math.Abs((ratio - 1d) * 1e6));

                if (endpoint.Occupancy is < 960 or > 24_000)
                {
                    throw new InvalidOperationException($"Virtual buffer left its safe window: {endpoint.Occupancy} frames.");
                }
            }

            double spreadMs = (max - min) / (Rate / 1000d);
            maximum = Math.Max(maximum, spreadMs);
            if (block == 0)
            {
                initial = spreadMs;
            }

            if (block % stepsPerSecond == 0)
            {
                if (convergence < 0 && spreadMs < 0.5)
                {
                    convergence = time;
                }

                if (time > 100)
                {
                    steady.Add(spreadMs);
                    foreach (var endpoint in endpoints)
                    {
                        var snapshot = endpoint.Controller.GetSnapshot(now);
                        if (snapshot.EstimatedDriftPpm is { } drift)
                        {
                            maxDriftError = Math.Max(maxDriftError, Math.Abs(drift - endpoint.DriftPpm));
                        }
                    }
                }
            }
        }

        steady.Sort();
        double p95 = Percentile(steady, 0.95);
        double p99 = Percentile(steady, 0.99);
        foreach (var endpoint in endpoints)
        {
            Assert.Equal(EndpointSyncState.SoftwareLocked, endpoint.Controller.GetSnapshot(EndpointSynchronizerTests.Ticks(seconds)).State);
        }

        Assert.InRange(maximum, 0, 8);
        Assert.InRange(convergence, 0, 32);
        Assert.InRange(p95, 0, 0.2);
        Assert.InRange(p99, 0, 0.3);
        Assert.InRange(maxDriftError, 0, 80);
        Assert.InRange(maxAbsolutePpm, 0, 5000.0001);
        output.WriteLine($"n={endpointCount}, seconds={seconds}, initial_ms={initial:F4}, max_ms={maximum:F4}, " +
            $"steady_mean_ms={steady.Average():F4}, p95_ms={p95:F4}, p99_ms={p99:F4}, first_sub_half_ms_sec={convergence:F1}, " +
            $"max_drift_error_ppm={maxDriftError:F2}, max_correction_ppm={maxAbsolutePpm:F2}");
    }

    private static double Percentile(IReadOnlyList<double> sorted, double fraction) =>
        sorted[(int)Math.Ceiling(sorted.Count * fraction) - 1];

    private sealed class ModelEndpoint(int index)
    {
        public int Index { get; } = index;
        public int DeviceDelay { get; } = 720 + ((index * 1181) % 6300);
        public int DriftPpm { get; } = -350 + ((index * 199) % 760);
        public int Target { get; } = ReferenceDelay - (720 + ((index * 1181) % 6300));
        public double Occupancy { get; set; } = ReferenceDelay - (720 + ((index * 1181) % 6300)) + (-95 + ((index * 55) % 190));
        public double DevicePosition { get; set; }
        public EndpointSynchronizer Controller { get; } =
            new(Rate, ReferenceDelay - (720 + ((index * 1181) % 6300)));
    }
}
