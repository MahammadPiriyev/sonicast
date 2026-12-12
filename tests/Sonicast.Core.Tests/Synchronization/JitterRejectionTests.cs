using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>
/// Virtual model of the measured Windows timing: capture publications that arrive in timer-tick bursts or with late
/// packets, and render threads that wake up to about a millisecond after the device asked. Compares the former packet
/// extrapolation with the filtered capture and render timelines as controller input. Deterministic; no hardware.
/// </summary>
public sealed class JitterRejectionTests(ITestOutputHelper output)
{
    private const int Rate = 48_000;

    public enum Capture
    {
        /// <summary>The former tone producer: ~15.6 ms timer ticks, every due 240-frame block written at once.</summary>
        TimerBursts,
        /// <summary>Loopback-like 10 ms packets, up to 0.5 ms late, plus one 28 ms stall every 7 s.</summary>
        LatePackets,
    }

    [Theory]
    [InlineData(Capture.TimerBursts)]
    [InlineData(Capture.LatePackets)]
    public void FilteredTimelinesLockAndStopTheCorrectionFromFollowingJitter(Capture capture)
    {
        var packet = Run(capture, filtered: false, seed: 9);
        var filtered = Run(capture, filtered: true, seed: 9);
        output.WriteLine($"{capture}, packet estimate: {packet}");
        output.WriteLine($"{capture}, filtered timelines: {filtered}");

        Assert.True(filtered.LockedFraction > 0.95, "lock is reached and held with the real lock tolerance");
        // Late packets are the shape of real loopback capture. Timer-tick bursts (15.6 ms, whole blocks) are no longer
        // produced by the paced tone; they remain the harshest input and are still reduced more than tenfold.
        Assert.True(filtered.CorrectionExcessP95Ppm < (capture == Capture.LatePackets ? 60 : 160),
            "the correction follows the clocks, not the scheduling jitter");
        Assert.True(filtered.CorrectionExcessP95Ppm < packet.CorrectionExcessP95Ppm / (capture == Capture.LatePackets ? 4 : 10));
        Assert.InRange(filtered.MeanCorrectionPpm, filtered.TrueRelativePpm - 15, filtered.TrueRelativePpm + 15);
        Assert.Equal(0, filtered.Underruns + filtered.Overruns);
        if (capture == Capture.TimerBursts)
        {
            Assert.True(packet.LockedFraction < 0.5, "the former estimate could not lock on timer-tick bursts");
        }
    }

    internal readonly record struct Result(double LockedFraction, double CorrectionExcessP95Ppm, double MeanCorrectionPpm,
        double TrueRelativePpm, long Underruns, long Overruns)
    {
        public override string ToString() =>
            $"locked {LockedFraction:P1}, correction mean {MeanCorrectionPpm:+0.0;-0.0} ppm (clocks {TrueRelativePpm:+0.0;-0.0}), " +
            $"|correction - mean| p95 {CorrectionExcessP95Ppm:F1} ppm, under/over {Underruns}/{Overruns}";
    }

    internal static Result Run(Capture capture, bool filtered, int seed, double seconds = 90, int target = 2_880)
    {
        const double capturePpm = +60;
        const double devicePpm = -40;
        double captureRate = Rate * (1 + (capturePpm / 1e6));
        double deviceRate = Rate * (1 + (devicePpm / 1e6));
        var random = new Random(seed);
        var ring = new BroadcastRing(1, Rate * 2);
        var reader = ring.CreateReader(target);
        var sync = new EndpointSynchronizer(Rate, target);
        var captureClock = new StreamClockFilter(Rate);
        var renderClock = new StreamClockFilter(Rate);
        var block = new float[Rate];
        var chunk = new float[Rate];

        double nextCaptureEvent = 0.0105;
        long produced = 0;
        CaptureTiming? published = null;
        long callback = 0;
        long requested = 0;
        double nextControl = 0;
        double nextTiming = 0;
        long processedSinceControl = 0;
        double ratio = 1;
        int locked = 0;
        int samples = 0;
        var corrections = new List<double>();
        while (true)
        {
            double deviceTime = 0.0137 + (callback * 480 / deviceRate);
            if (deviceTime >= seconds)
            {
                break;
            }

            double wake = deviceTime + (Math.Abs(Gaussian(random)) * 0.0003);
            if (nextCaptureEvent <= wake)
            {
                int frames;
                double publishAt = nextCaptureEvent;
                if (capture == Capture.TimerBursts)
                {
                    long due = (long)((publishAt + 0.010) * captureRate);
                    frames = (int)Math.Max(0, ((due - produced) / 240) * 240);
                    nextCaptureEvent += 0.0156 + (random.NextDouble() * 0.002);
                }
                else
                {
                    frames = 480;
                    long packetIndex = (produced / 480) + 1;
                    double ideal = packetIndex * 480 / captureRate;
                    nextCaptureEvent = ((packetIndex + 1) * 480 / captureRate) + (random.NextDouble() * 0.0005) +
                        ((packetIndex + 1) % 700 == 0 ? 0.028 : 0);
                    publishAt = Math.Max(publishAt, ideal);
                }

                if (frames > 0)
                {
                    ring.Write(chunk.AsSpan(0, frames));
                    produced += frames;
                    published = new CaptureTiming(produced, EndpointSynchronizerTests.Ticks(publishAt));
                    captureClock.Observe(produced, EndpointSynchronizerTests.Ticks(publishAt));
                }

                continue;
            }

            long now = EndpointSynchronizerTests.Ticks(wake);
            const int request = 480;
            sync.NoteRequestFrames(request);
            requested += request;
            renderClock.Observe(requested, now);
            if (wake >= nextControl)
            {
                double? fill = null;
                if (filtered && renderClock.Read() is { } rt)
                {
                    fill = CaptureTimeline.EstimateFromFilteredTimeline(captureClock.Read(), reader.NextReadPositionFrames,
                        ring.CapacityFrames, reader.IsPlaying, now, rt.TimestampOf(requested));
                }

                fill ??= CaptureTimeline.EstimateBufferedFrames(published, reader.NextReadPositionFrames,
                    reader.AvailableFrames, ring.CapacityFrames, reader.IsPlaying, Rate, now);
                ratio = sync.Update(fill.Value, processedSinceControl / (double)Rate, reader.IsPlaying, now);
                processedSinceControl = 0;
                nextControl = wake + 0.1;
                if (wake >= 20)
                {
                    var snapshot = sync.GetSnapshot(now);
                    samples++;
                    locked += snapshot.State == EndpointSyncState.SoftwareLocked ? 1 : 0;
                    corrections.Add(snapshot.CorrectionPpm);
                }
            }

            reader.ReadAdaptive(block.AsSpan(0, request), ratio);
            processedSinceControl += request;
            if (wake >= nextTiming)
            {
                sync.Observe(new RenderTiming(callback * 480, EndpointSynchronizerTests.Ticks(deviceTime)), now);
                nextTiming = wake + 0.25;
            }

            callback++;
        }

        double mean = corrections.Average();
        var excess = corrections.Select(c => Math.Abs(c - mean)).OrderBy(x => x).ToList();
        double trueRelative = ((captureRate / deviceRate) - 1) * 1e6;
        return new Result(locked / (double)samples, excess[(int)Math.Ceiling(excess.Count * 0.95) - 1], mean, trueRelative,
            reader.UnderrunCount, reader.OverrunCount);
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
