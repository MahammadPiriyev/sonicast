using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>Review M1: synchronized targets must fit below the reader's real overrun threshold.</summary>
public sealed class RingHeadroomTests(ITestOutputHelper output)
{
    private const int Rate = 48_000;

    [Fact]
    public void AdmissionUsesTheReaderOverrunThresholdAtTheExactBoundary()
    {
        var ring = new BroadcastRing(2, Rate);
        var margin = SyncBudget.Frames(SyncBudget.CapturePacketMarginMilliseconds, Rate);
        Assert.Equal(ring.CapacityFrames - ring.OverrunGuardFrames, ring.OverrunThresholdFrames);
        Assert.Equal(ring.OverrunThresholdFrames, ring.MaxTargetLatencyFrames);

        using var fits = Initialized(ring, "fake:fits");
        using var over = Initialized(ring, "fake:over");
        const int common = 4000;
        var justFits = ring.OverrunThresholdFrames - common - fits.DeviceBufferFrames - margin;
        Assert.Equal(ring.OverrunThresholdFrames, SyncBudget.RequiredLagFrames(common + justFits, fits.DeviceBufferFrames, Rate));
        Assert.True(fits.ConfigureSynchronization(common, justFits));
        Assert.Equal(PipelineState.Ready, fits.State);
        Assert.Equal(common + justFits, fits.TargetLatencyFrames);

        Assert.False(over.ConfigureSynchronization(common, justFits + 1));
        Assert.Equal(PipelineState.Failed, over.State);
        Assert.Contains("ring headroom", over.Error);

        // Live requests use the same boundary and leave the running target untouched when rejected.
        Assert.False(fits.TryRequestDelay(justFits + 1));
        Assert.True(fits.TryRequestDelay(justFits));
        Assert.True(fits.TryRequestDelay(0));
    }

    [Fact]
    public void CapacityForLagIsTheSmallestRingWhoseThresholdCoversTheLag()
    {
        foreach (var lag in new long[] { 0, 1, 7, 8, 1000, 70_080, 70_081, 107_040 })
        {
            var capacity = SyncBudget.CapacityForLag(lag);
            var ring = new BroadcastRing(1, (int)capacity);
            Assert.True(ring.OverrunThresholdFrames >= lag);
            if (capacity > 2)
            {
                Assert.True(new BroadcastRing(1, (int)capacity - 1).OverrunThresholdFrames < lag);
            }
        }
    }

    [Fact]
    public void EngineConstructorRejectsSynchronizedOptionsBeyondTheHardBound()
    {
        // A throwing constructor does not take ownership, so the caller disposes the source.
        using var source = new FakeAudioSource();
        var error = Assert.ThrowsAny<ArgumentException>(() => new SonicastEngine(source, [],
            new EngineOptions { Synchronize = true, TargetLatencyMilliseconds = 1500, RingSeconds = 4 }));
        Assert.Contains("at most 1000 ms", error.Message);
        Assert.ThrowsAny<ArgumentException>(() => new SonicastEngine(source, [],
            new EngineOptions { Synchronize = true, SyncMode = (SyncMode)42 }));

        // Sync worst case: 1000 ms target + 1000 ms delay + 200 ms request allowance + 30 ms capture margin.
        var largest = new EngineOptions { Synchronize = true, TargetLatencyMilliseconds = 1000, RingSeconds = 2 };
        Assert.Equal(2230, SonicastEngine.SynchronizedLagMilliseconds(largest), 9);
        var capacity = SonicastEngine.RingCapacityFrames(largest, Rate);
        Assert.True(new BroadcastRing(1, capacity).OverrunThresholdFrames >= 2230 * 48);
        Assert.Equal(96_000, SonicastEngine.RingCapacityFrames(new EngineOptions { RingSeconds = 2 }, Rate));
    }

    [Fact]
    public void LiveDelayBeyondTheRingHeadroomIsRejectedAndTheEndpointKeepsRunning()
    {
        // LowLatency without manual delays sizes the ring for at most 20 ms of extra delay.
        using var rig = new EngineRig(2, new EngineOptions
        {
            Synchronize = true,
            SyncMode = SyncMode.LowLatency,
            RingSeconds = 0.5,
        });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var engine = rig.Engine!;
        Assert.False(engine.TrySetEndpointDelay(EngineRig.Id(0), 1000));
        var snapshot = engine.GetSnapshot();
        Assert.Equal(0, snapshot.Endpoints[0].SyncAddedDelayMilliseconds);
        Assert.All(snapshot.Endpoints, endpoint => Assert.Equal(PipelineState.Running, endpoint.State));
        Assert.True(engine.TrySetEndpointDelay(EngineRig.Id(0), 100));
        Assert.Equal(100, engine.GetSnapshot().Endpoints[0].SyncAddedDelayMilliseconds, 9);
    }

    [Fact]
    public void MaximumAllowedTargetRunsWithoutOverrunWhileTheOldLimitLoops()
    {
        const int capacity = Rate;
        const int deviceBuffer = 1920;
        var ring = new BroadcastRing(1, capacity);
        var margin = SyncBudget.Frames(SyncBudget.CapturePacketMarginMilliseconds, Rate);
        int maximum = ring.OverrunThresholdFrames - deviceBuffer - margin;
        var admitted = Run(maximum, deviceBuffer);
        var formerLimit = Run(ring.MaxTargetLatencyFrames - 2, deviceBuffer);
        output.WriteLine($"capacity {capacity}, threshold {ring.OverrunThresholdFrames}, device buffer {deviceBuffer}: " +
            $"admitted maximum target {maximum} -> overruns {admitted.Overruns}, underruns {admitted.Underruns}; " +
            $"former limit {ring.MaxTargetLatencyFrames - 2} -> overruns {formerLimit.Overruns}, dropped {formerLimit.Dropped} (120 virtual s)");
        Assert.Equal(0, admitted.Overruns);
        Assert.Equal(0, admitted.Underruns);
        Assert.Equal(0, admitted.Dropped);
        Assert.True(formerLimit.Overruns > 10, "the previous admission limit repeatedly overran");
    }

    private static (long Overruns, long Underruns, long Dropped) Run(int target, int deviceBuffer)
    {
        const int packetFrames = 480;
        const double captureRate = Rate * 1.0001;
        const double deviceRate = Rate * 0.9998;
        var random = new Random(17);
        var ring = new BroadcastRing(1, Rate);
        var reader = ring.CreateReader(target);
        var sync = new EndpointSynchronizer(Rate, target);
        var packet = new float[packetFrames];
        var block = new float[deviceBuffer];
        double captureAt = 0.01;
        long packets = 0;
        CaptureTiming? published = null;
        double renderAt = 0.0071;
        double lastRender = 0;
        double debt = 0;
        double nextControl = 0;
        long processed = 0;
        double ratio = 1;
        long lastUnderrun = 0;
        long lastOverrun = 0;
        while (renderAt < 120)
        {
            if (captureAt <= renderAt)
            {
                ring.Write(packet);
                packets++;
                published = new CaptureTiming(ring.FramesWritten, EndpointSynchronizerTests.Ticks(captureAt));
                captureAt = ((packets + 1) * packetFrames / captureRate) + ((random.NextDouble() - 0.5) * 0.002);
                continue;
            }

            long now = EndpointSynchronizerTests.Ticks(renderAt);
            debt += (renderAt - lastRender) * deviceRate;
            int request = Math.Clamp((int)debt, 1, deviceBuffer);
            debt -= request;
            lastRender = renderAt;
            sync.NoteRequestFrames(request);
            if (renderAt >= nextControl)
            {
                double fill = CaptureTimeline.EstimateBufferedFrames(published, reader.NextReadPositionFrames,
                    reader.AvailableFrames, ring.CapacityFrames, reader.IsPlaying, Rate, now);
                ratio = sync.Update(fill, processed / (double)Rate, reader.IsPlaying, now);
                processed = 0;
                nextControl = renderAt + 0.1;
            }

            reader.ReadAdaptive(block.AsSpan(0, request), ratio);
            processed += request;
            if (reader.UnderrunCount != lastUnderrun || reader.OverrunCount != lastOverrun)
            {
                sync.ResetQueue();
                ratio = 1;
                lastUnderrun = reader.UnderrunCount;
                lastOverrun = reader.OverrunCount;
            }

            // Bursty callbacks: 20–40 ms apart, never asking for more than the device buffer.
            renderAt += 0.020 + (random.NextDouble() * 0.020);
        }

        return (reader.OverrunCount, reader.UnderrunCount, reader.DroppedFrames);
    }

    private static EndpointPipeline Initialized(BroadcastRing ring, string id)
    {
#pragma warning disable CA2000 // The pipeline owns the sink and disposes it.
        var pipeline = new EndpointPipeline(new FakeRenderSink(id), ring, new PipelineOptions());
#pragma warning restore CA2000
        Assert.True(pipeline.TryInitialize(Rate));
        return pipeline;
    }
}
