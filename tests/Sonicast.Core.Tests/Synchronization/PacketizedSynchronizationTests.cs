using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>Event-driven virtual capture packets plus production fractional ring readers and controllers.</summary>
public sealed class PacketizedSynchronizationTests(ITestOutputHelper output)
{
    [Fact]
    public void IndependentPacketAndRenderCadencesRemainBoundedWithTheRealRing()
    {
        var raw = Run(compensatePublication: false);
        var compensated = Run(compensatePublication: true);
        Assert.InRange(raw.P95, 0, 8);
        Assert.InRange(compensated.P95, 0, 1);
        Assert.True(compensated.P95 < raw.P95);
        output.WriteLine($"real-ring packetized model n=3 65s, calibrated projected spread " +
            $"raw p95={raw.P95:F4}ms peak={raw.Peak:F4}ms; corrected p95={compensated.P95:F4}ms peak={compensated.Peak:F4}ms " +
            "(virtual, known static downstream delay, 5ms capture packets)");
    }

    [Fact]
    public void CapturePhaseExtrapolatesOnlyFromFreshCausalObservationsAndClampsToCapacity()
    {
        int raw = 3000;
        long publishedAt = EndpointSynchronizerTests.Ticks(1);
        var observation = new CaptureTiming(4000, publishedAt);
        long at = EndpointSynchronizerTests.Ticks(1.010);

        double corrected = CaptureTimeline.EstimateBufferedFrames(observation, 1000, raw, 4096, true, 48_000, at);
        Assert.InRange(corrected, 3479.99, 3480.01);
        Assert.Equal(3200, CaptureTimeline.EstimateBufferedFrames(observation, 1000, raw, 3200, true, 48_000, at));
        Assert.Equal(raw, CaptureTimeline.EstimateBufferedFrames(observation, 1000, raw, 4096, false, 48_000, at));
        Assert.Equal(raw, CaptureTimeline.EstimateBufferedFrames(observation, 1000, raw, 4096, true, 48_000, publishedAt - 1));
        Assert.Equal(raw, CaptureTimeline.EstimateBufferedFrames(observation, 1000, raw, 4096, true,
            48_000, EndpointSynchronizerTests.Ticks(1.016)));
        Assert.Equal(raw, CaptureTimeline.EstimateBufferedFrames(null, 1000, raw, 4096, true, 48_000, at));
    }

    private static (double P95, double Peak) Run(bool compensatePublication)
    {
        const int rate = 48_000;
        const int packetFrames = 240;
        const int outputFrames = 480;
        const double captureRate = rate * 1.000092;
        var ring = new BroadcastRing(1, rate);
        int[] offsets = [5_760, 3_360, 1_920];
        double[] outputRates = [rate * 0.99975, rate * 1.00035, rate * 1.00008];
        var readers = offsets.Select(ring.CreateReader).ToArray();
        var controllers = offsets.Select(frames => new EndpointSynchronizer(rate, frames)).ToArray();
        var input = new float[packetFrames];
        var rendered = new float[outputFrames];
        var next = new double[] { 0.0006, 0.0013, 0.0032 };
        var positions = new long[3];
        var prior = new double[3];
        var cursors = new double[3];
        var ratios = new double[3];
        var renderedAt = new double[3];
        var nextControl = new double[3];
        int packets = 0;
        double captureAt = 0;
        CaptureTiming? latestPublication = null;
        double sampleAt = 0.1;
        var spreadMs = new List<double>(1000);
        while (sampleAt < 65)
        {
            int sink = next[0] <= next[1] ? 0 : 1;
            if (next[2] < next[sink])
            {
                sink = 2;
            }

            double when = next[sink];
            if (sampleAt <= Math.Min(when, captureAt))
            {
                if (sampleAt >= 40)
                {
                    // Project three latest source positions back to the modeled presentation instant.
                    // Known downstream delay is complementary to the per-sink queue target.
                    double lo = double.PositiveInfinity;
                    double hi = double.NegativeInfinity;
                    for (int i = 0; i < 3; i++)
                    {
                        double downstream = (offsets[0] - offsets[i]) / (double)rate;
                        double projected = cursors[i] +
                            (sampleAt - renderedAt[i] - downstream) * outputRates[i] * ratios[i];
                        lo = Math.Min(lo, projected);
                        hi = Math.Max(hi, projected);
                    }

                    spreadMs.Add((hi - lo) * 1000 / rate);
                }

                sampleAt += 0.1;
                continue;
            }

            if (captureAt <= when)
            {
                ring.Write(input);
                latestPublication = new CaptureTiming(ring.FramesWritten, EndpointSynchronizerTests.Ticks(captureAt));
                packets++;
                captureAt = (packets * packetFrames / captureRate) + (Math.Sin(packets * 0.06) * 0.0003);
                continue;
            }

            var reader = readers[sink];
            long now = EndpointSynchronizerTests.Ticks(when);
            if (when >= nextControl[sink])
            {
                controllers[sink].Observe(new RenderTiming(positions[sink], now), now);
                double occupancy = compensatePublication
                    ? CaptureTimeline.EstimateBufferedFrames(latestPublication, reader.NextReadPositionFrames,
                        reader.AvailableFrames, ring.CapacityFrames, reader.IsPlaying, rate, now)
                    : reader.AvailableFrames;
                ratios[sink] = controllers[sink].Update(occupancy, when - prior[sink], reader.IsPlaying, now);
                prior[sink] = when;
                nextControl[sink] = when + 0.25;
            }

            cursors[sink] = reader.NextReadPositionFrames;
            renderedAt[sink] = when;
            reader.ReadAdaptive(rendered, ratios[sink]);
            positions[sink] += outputFrames;
            next[sink] += outputFrames / outputRates[sink];
        }

        Assert.All(readers, reader =>
        {
            Assert.True(reader.IsPlaying);
            Assert.Equal(0, reader.UnderrunCount);
            Assert.Equal(0, reader.OverrunCount);
            Assert.Equal(0, reader.DroppedFrames);
        });
        spreadMs.Sort();
        double p95 = spreadMs[(int)Math.Ceiling(spreadMs.Count * 0.95) - 1];
        return (p95, spreadMs[^1]);
    }
}
