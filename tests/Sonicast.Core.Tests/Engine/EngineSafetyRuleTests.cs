using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>Engine-level rules added after code review (R1 at pipeline start, per-role native set, M4 target). SIMULATED.</summary>
[Collection(EngineCollection.Name)]
public class EngineSafetyRuleTests
{
    [Fact]
    public void R1_CapturedEndpoint_IsRejectedAtPipelineStart_OthersRun()
    {
        using var rig = new EngineRig(3, new EngineOptions
        {
            SourceKind = SourceKind.EndpointLoopback,
            CapturedEndpointId = EngineRig.Id(1).ToUpperInvariant(), // comparison is case-insensitive
        });

        Assert.Equal(EngineStartResult.Started, rig.Start());
        var rejected = rig.Engine!.Pipelines[1];
        Assert.Equal(PipelineState.Failed, rejected.State);
        Assert.StartsWith("R1", rejected.Error);
        Assert.Equal(0, rig.Sinks[1].InitializeCount);
        rig.WaitAllRunning_Except(1);
        rig.WaitAllAudible([rig.Sinks[0], rig.Sinks[2]]);
        Assert.Equal(0, rig.Sinks[1].FramesWritten);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fake:0")]
    public void R1_SourceIdentityProtectsCaptureWhenCallerOmitsOrSuppliesDifferentId(string? configuredId)
    {
        var options = new EngineOptions { SourceKind = SourceKind.EndpointLoopback, CapturedEndpointId = configuredId };
        var source = new FakeAudioSource { CapturedEndpointId = "FAKE:1" };
        using var rig = new EngineRig(3, options, source);

        Assert.Equal(EngineStartResult.Started, rig.Start());
        Assert.StartsWith("R1", rig.Engine!.Pipelines[1].Error);
        Assert.Equal(0, rig.Sinks[1].InitializeCount);
        if (configuredId is not null)
        {
            Assert.Equal(0, rig.Sinks[0].InitializeCount);
        }

        rig.WaitAllAudible([rig.Sinks[2]]);
    }

    [Fact]
    public void R1_EndpointLoopbackWithoutIdentity_FailsBeforeAnySinkOpens()
    {
        using var rig = new EngineRig(2, new EngineOptions { SourceKind = SourceKind.EndpointLoopback });

        Assert.Equal(EngineStartResult.CaptureFailed, rig.Start());
        Assert.Contains("R1", rig.Engine!.GetSnapshot().SourceFault, StringComparison.Ordinal);
        Assert.Equal(0, rig.Source.StartCount);
        Assert.Equal(1, rig.Source.DisposeCount);
        Assert.All(rig.Sinks, sink =>
        {
            Assert.Equal(0, sink.InitializeCount);
            Assert.Equal(1, sink.DisposeCount);
        });
    }

    [Fact]
    public void R5_NativeSet_MutesTargetsMatchingEitherRole_AndUnmutesWhenCleared()
    {
        using var rig = new EngineRig(3, new EngineOptions { SourceKind = SourceKind.ProcessLoopback });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();

        // Console default = sink 0, Multimedia default = sink 2: both must be muted, sink 1 untouched.
        var changed = rig.Engine!.OnNativeEndpointsChanged([EngineRig.Id(0), EngineRig.Id(2)]);
        Assert.Equal(2, changed.Count);
        Assert.True(rig.Engine.Pipelines[0].IsMutedNative);
        Assert.False(rig.Engine.Pipelines[1].IsMutedNative);
        Assert.True(rig.Engine.Pipelines[2].IsMutedNative);
        Poll.UntilOrFail(() => rig.Engine.Pipelines[0].State == PipelineState.MutedNative, "sink 0 MutedNative");

        // Re-applying the same set changes nothing (the older single-ID path would have unmuted sink 0).
        Assert.Empty(rig.Engine.OnNativeEndpointsChanged([EngineRig.Id(0), EngineRig.Id(2)]));

        Assert.Equal(2, rig.Engine.OnNativeEndpointsChanged([]).Count);
        Poll.UntilOrFail(() => rig.Engine.Pipelines.All(p => p.State == PipelineState.Running), "all Running again");
    }

    [Fact]
    public void M4_TargetLatency_IsRaisedAboveDeviceBuffer_AndCappedByRing()
    {
        // Configured 20 ms (960 frames) but the device buffer is 4800 frames: target must exceed buffer + 30 ms.
        using var rig = new EngineRig(0, new EngineOptions { TargetLatencyMilliseconds = 20, RingSeconds = 2 });
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(0), bufferFrames: 4800));
        Assert.Equal(EngineStartResult.Started, rig.Start());

        var target = rig.Engine!.Pipelines[0].TargetLatencyFrames;
        Assert.True(target >= 4800 + 1440, $"target {target}");
        Assert.True(target <= 96000 - (96000 / 8), $"target {target}");
        Assert.Equal(target, rig.Engine.GetSnapshot().Endpoints[0].TargetLatencyFrames);
    }
}
