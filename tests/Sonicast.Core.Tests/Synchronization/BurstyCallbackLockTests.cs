using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>
/// Virtual packetized model of irregular render callbacks (S2): production ring, fractional reader and controller,
/// 10 ms capture packets, and device callbacks whose interval and request size vary. Deterministic seeds; no hardware.
/// </summary>
public sealed class BurstyCallbackLockTests(ITestOutputHelper output)
{
    private const int Rate = 48_000;

    [Fact]
    public void BurstyCallbacksLockOnlyWhenRequestAliasIsRemoved()
    {
        var before = Run(minIntervalMs: 20, maxIntervalMs: 40, noteRequests: false, seed: 7);
        var after = Run(minIntervalMs: 20, maxIntervalMs: 40, noteRequests: true, seed: 7);
        output.WriteLine($"bursty 20-40 ms, raw pre-read fill (before): locked {before.LockedFraction:P1}, " +
            $"|filtered error| p95 {before.P95ErrorMs:F3} ms, max {before.MaxErrorMs:F3} ms, tolerance {before.ToleranceMs:F3} ms, " +
            $"presentation p2p {before.PresentationSpreadMs:F3} ms");
        output.WriteLine($"bursty 20-40 ms, request-alias compensation (after): locked {after.LockedFraction:P1}, " +
            $"|filtered error| p95 {after.P95ErrorMs:F3} ms, max {after.MaxErrorMs:F3} ms, tolerance {after.ToleranceMs:F3} ms, " +
            $"presentation p2p {after.PresentationSpreadMs:F3} ms");

        Assert.True(before.LockedFraction < 0.5, "the fixed 0.5 ms tolerance is not reliably reached with bursty callbacks");
        Assert.True(after.LockedFraction > 0.95, "lock is held once the request alias is removed");
        Assert.Equal(0.5, after.ToleranceMs, 9);
        Assert.True(after.PresentationSpreadMs < before.PresentationSpreadMs / 4,
            "removing the sampling alias also stops the controller from modulating the presentation timeline");
        Assert.InRange(after.PresentationSpreadMs, 0, 1);
        Assert.Equal(0, after.Underruns + after.Overruns);
    }

    [Fact]
    public void RegularCallbacksKeepTheHalfMillisecondTolerance()
    {
        var regular = Run(minIntervalMs: 10, maxIntervalMs: 10, noteRequests: true, seed: 3);
        output.WriteLine($"regular 10 ms: locked {regular.LockedFraction:P1}, |filtered error| p95 {regular.P95ErrorMs:F3} ms, " +
            $"tolerance {regular.ToleranceMs:F3} ms");
        Assert.True(regular.LockedFraction > 0.95);
        Assert.InRange(regular.ToleranceMs, 0.5, 0.5 + 1e-9);
    }

    internal readonly record struct LockResult(double LockedFraction, double P95ErrorMs, double MaxErrorMs,
        double ToleranceMs, double PresentationSpreadMs, long Underruns, long Overruns);

    internal static LockResult Run(double minIntervalMs, double maxIntervalMs, bool noteRequests, int seed,
        double seconds = 120, int target = 5_760)
    {
        const int packetFrames = 480;
        const double captureRate = Rate * 1.000050;
        const double deviceRate = Rate * 0.999820;
        var random = new Random(seed);
        var ring = new BroadcastRing(1, Rate * 2);
        var reader = ring.CreateReader(target);
        var sync = new EndpointSynchronizer(Rate, target);
        var packet = new float[packetFrames];
        var block = new float[Rate];
        double captureAt = 0.010;
        long packets = 0;
        CaptureTiming? published = null;
        double renderAt = 0.0137;
        double lastRender = 0;
        double deviceDebt = 0;
        long devicePosition = 0;
        double nextControl = 0;
        double nextTiming = 0;
        long processedSinceControl = 0;
        double ratio = 1;
        int locked = 0;
        int samples = 0;
        var errors = new List<double>();
        var presentation = new List<double>();
        while (renderAt < seconds)
        {
            if (captureAt <= renderAt)
            {
                ring.Write(packet);
                packets++;
                published = new CaptureTiming(ring.FramesWritten, EndpointSynchronizerTests.Ticks(captureAt));
                captureAt = (packets + 1) * packetFrames / captureRate + (random.NextDouble() - 0.5) * 0.001;
                continue;
            }

            long now = EndpointSynchronizerTests.Ticks(renderAt);
            deviceDebt += (renderAt - lastRender) * deviceRate;
            int request = Math.Clamp((int)deviceDebt, 1, block.Length);
            deviceDebt -= request;
            lastRender = renderAt;
            if (noteRequests)
            {
                sync.NoteRequestFrames(request);
            }

            if (renderAt >= nextControl)
            {
                double fill = CaptureTimeline.EstimateBufferedFrames(published, reader.NextReadPositionFrames,
                    reader.AvailableFrames, ring.CapacityFrames, reader.IsPlaying, Rate, now);
                ratio = sync.Update(fill, processedSinceControl / (double)Rate, reader.IsPlaying, now);
                processedSinceControl = 0;
                nextControl = renderAt + 0.1;
                if (renderAt >= 20)
                {
                    var snapshot = sync.GetSnapshot(now);
                    samples++;
                    locked += snapshot.State == EndpointSyncState.SoftwareLocked ? 1 : 0;
                    errors.Add(Math.Abs(snapshot.BufferErrorFrames) * 1000 / Rate);
                }
            }

            // Modeled presentation: the device refills to a constant depth, so the first frame of this block is heard
            // after the frames still queued (constant depth minus what was consumed since the last write).
            if (renderAt >= 20 && reader.IsPlaying)
            {
                double captureTimeOfFrame = reader.NextReadPositionFrames / captureRate;
                double presentedAt = renderAt - (request / deviceRate);
                presentation.Add((presentedAt - captureTimeOfFrame) * 1000);
            }

            reader.ReadAdaptive(block.AsSpan(0, request), ratio);
            processedSinceControl += request;
            devicePosition += request;
            if (renderAt >= nextTiming)
            {
                sync.Observe(new RenderTiming(devicePosition, now), now);
                nextTiming = renderAt + 0.25;
            }

            renderAt += (minIntervalMs + random.NextDouble() * (maxIntervalMs - minIntervalMs)) / 1000;
        }

        errors.Sort();
        presentation.Sort();
        return new LockResult(
            locked / (double)samples,
            errors[(int)Math.Ceiling(errors.Count * 0.95) - 1],
            errors[^1],
            sync.LockToleranceFrames * 1000 / Rate,
            presentation.Count == 0 ? double.NaN : presentation[^1] - presentation[0],
            reader.UnderrunCount,
            reader.OverrunCount);
    }
}
