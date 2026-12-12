using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

public sealed class EngineSynchronizationTests
{
    [Fact]
    public void DisabledEngineDoesNotApplySynchronization()
    {
        using var rig = new EngineRig(2);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        Assert.All(rig.Engine!.GetSnapshot().Endpoints, endpoint =>
        {
            Assert.Null(endpoint.Synchronization);
            Assert.Null(endpoint.NextCaptureFrame);
            Assert.Equal(0, endpoint.SyncAddedDelayMilliseconds);
        });
    }

    [Fact]
    public void ManualOffsetAppliesOnlyToManagedTargetAndCanSlewWithoutRestart()
    {
        using var rig = new EngineRig(2, new EngineOptions
        {
            Synchronize = true,
            EndpointDelayMilliseconds = new Dictionary<string, double> { [EngineRig.Id(0)] = 75 },
        });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var engine = rig.Engine!;
        var snapshot = engine.GetSnapshot();
        var delayed = snapshot.Endpoints[0];
        var normal = snapshot.Endpoints[1];
        Assert.Equal(75, delayed.SyncAddedDelayMilliseconds);
        Assert.Equal(0, normal.SyncAddedDelayMilliseconds);
        Assert.Equal(3600, delayed.TargetLatencyFrames - normal.TargetLatencyFrames);
        Assert.All(snapshot.Endpoints, endpoint => Assert.NotNull(endpoint.Synchronization));

        Assert.True(engine.TrySetEndpointDelay(EngineRig.Id(0), 80));
        Poll.UntilOrFail(() => engine.GetSnapshot().Endpoints[0].TargetLatencyFrames == normal.TargetLatencyFrames + 3840,
            "render thread adopts updated target");
        Assert.All(rig.Sinks, sink => Assert.Equal(1, sink.StartCount));
        Assert.False(engine.TrySetEndpointDelay("fake:missing", 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.TrySetEndpointDelay(EngineRig.Id(0), -1));
        Assert.Empty(engine.Stop());
    }

    [Fact]
    public void NominalQueueCompensationAlignsSoftwareTargetsWithoutManualProfile()
    {
        using var rig = new EngineRig(1, new EngineOptions { Synchronize = true });
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(1), bufferFrames: 1440));
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var snapshot = rig.Engine!.GetSnapshot();
        Assert.Equal(10, snapshot.Endpoints[0].SyncAddedDelayMilliseconds);
        Assert.Equal(0, snapshot.Endpoints[1].SyncAddedDelayMilliseconds);
        Assert.Equal(480, snapshot.Endpoints[0].TargetLatencyFrames - snapshot.Endpoints[1].TargetLatencyFrames);
    }

    [Fact]
    public void MaximumManualDelaySizesTheRingInsteadOfFailingAtRuntime()
    {
        // Review M1: a 1000 ms delay with a 0.5 s ring used to be accepted up to the old limit and then overrun.
        // The ring is now sized from the options so the bounded worst case always fits before anything starts.
        var options = new EngineOptions
        {
            Synchronize = true,
            RingSeconds = 0.5,
            EndpointDelayMilliseconds = new Dictionary<string, double> { [EngineRig.Id(0)] = 1000 },
        };
        using var rig = new EngineRig(2, options);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible([rig.Sinks[1]]);
        var snapshot = rig.Engine!.GetSnapshot();
        Assert.Equal(SonicastEngine.RingCapacityFrames(options, 48_000), snapshot.RingCapacityFrames);
        Assert.True(snapshot.RingCapacityFrames > 24_000);
        Assert.All(snapshot.Endpoints, endpoint => Assert.Equal(PipelineState.Running, endpoint.State));
        Assert.Equal(48_000, snapshot.Endpoints[0].TargetLatencyFrames - snapshot.Endpoints[1].TargetLatencyFrames);
    }

    [Fact]
    public void DeviceBufferBeyondRingHeadroomRejectsOneTargetWithoutGrowingRingOrStoppingOtherOutput()
    {
        var options = new EngineOptions { Synchronize = true, RingSeconds = 0.5 };
        using var rig = new EngineRig(0, options);
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(0), bufferFrames: 72_000));
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(1)));
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible([rig.Sinks[1]]);
        var snapshot = rig.Engine!.GetSnapshot();
        Assert.Equal(SonicastEngine.RingCapacityFrames(options, 48_000), snapshot.RingCapacityFrames);
        Assert.Equal(PipelineState.Failed, snapshot.Endpoints[0].State);
        Assert.Contains("ring headroom", snapshot.Endpoints[0].Error);
        Assert.Contains("device buffer 1500.0 ms", snapshot.Endpoints[0].Error);
        Assert.Equal(1, rig.Sinks[0].DisposeCount); // released at rejection, not at session end (review L2)
        Assert.Equal(PipelineState.Running, snapshot.Endpoints[1].State);
        Assert.Equal(0, snapshot.Endpoints[1].SyncAddedDelayMilliseconds);
    }

    [Fact]
    public void SyncCannotOverrideEndpointLoopbackInRecursiveRoute()
    {
        using var rig = new EngineRig(2, new EngineOptions
        {
            SourceKind = SourceKind.EndpointLoopback,
            CapturedEndpointId = EngineRig.Id(0),
            Synchronize = true,
        });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible([rig.Sinks[1]]);
        Assert.Equal(PipelineState.Failed, rig.Engine!.GetSnapshot().Endpoints[0].State);
        Assert.Equal(0, rig.Sinks[0].InitializeCount);
    }
}
