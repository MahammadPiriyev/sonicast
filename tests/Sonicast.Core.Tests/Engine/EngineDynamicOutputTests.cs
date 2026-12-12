using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

[Collection(EngineCollection.Name)]
public sealed class EngineDynamicOutputTests
{
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The attachment API owns the new sink.")]
    public void DynamicAttachmentRejectsTheCapturedEndpointBeforeInitialization()
    {
        using var rig = new EngineRig(0, new EngineOptions { SourceKind = SourceKind.EndpointLoopback, StartWithoutOutputs = true },
            new FakeAudioSource { CapturedEndpointId = "FAKE:CAPTURE" });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        var sink = new FakeRenderSink("fake:capture");
        Assert.False(rig.Engine!.TryAttachOutput(sink, new OutputAttachment(), out var error));
        Assert.Contains("protected", error);
        Assert.Equal(0, sink.InitializeCount);
        Assert.Equal(1, sink.DisposeCount);
        Assert.Equal(1, rig.Source.StartCount);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The attachment API owns the new sink.")]
    public void OversizedDynamicAlignmentKeepsTheExistingPipelineAndItsBufferTarget()
    {
        using var rig = new EngineRig(1, new EngineOptions { Synchronize = true });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        var original = Assert.Single(rig.Engine!.Pipelines);
        var target = original.TargetLatencyFrames;
        var sink = new FakeRenderSink("fake:large", bufferFrames: 120_000);
        Assert.False(rig.Engine.TryAttachOutput(sink, new OutputAttachment(), out var error));
        Assert.NotNull(error);
        Assert.Same(original, Assert.Single(rig.Engine.Pipelines));
        Assert.Equal(target, original.TargetLatencyFrames);
        Assert.Equal(1, sink.DisposeCount);
        Assert.Equal(0, rig.Source.StopCount);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The attachment API owns the replacement sink.")]
    public void RetiringAnOutputDoesNotCloseItsClientWhileItIsBlockedOrStopHealthyOutputs()
    {
        using var rig = new EngineRig(2);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        var hung = rig.Sinks[0];
        var healthy = rig.Sinks[1];
        hung.BeginStall(StallMode.Block);
        try
        {
            var writes = healthy.WriteCalls;
            Poll.UntilOrFail(() => healthy.WriteCalls > writes + 4, "the healthy stream kept rendering");
            Assert.True(rig.Engine!.DetachOutput(hung.EndpointId));
            Assert.False(rig.Engine.DrainRetiredOutputs());
            Assert.Equal(0, hung.DisposeCount);
            var replacement = new FakeRenderSink(hung.EndpointId);
            Assert.False(rig.Engine.TryAttachOutput(replacement, new OutputAttachment(), out _));
            Assert.Equal(1, replacement.DisposeCount);
            Assert.Equal(0, healthy.StopCount);
        }
        finally
        {
            hung.EndStall();
        }

        Poll.UntilOrFail(rig.Engine!.DrainRetiredOutputs, "the retired stream was drained");
        Assert.Equal(1, hung.DisposeCount);
        Assert.Equal(PipelineState.Running, Assert.Single(rig.Engine.Pipelines).State);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The attachment API owns every joining sink.")]
    public void RepeatedOutputReplacementClosesEveryClientAndKeepsTheOriginalCapture()
    {
        using var rig = new EngineRig(1, new EngineOptions { Synchronize = true });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        var engine = rig.Engine!;
        var healthy = rig.Sinks[0];
        var initialWrites = healthy.WriteCalls;
        for (var cycle = 0; cycle < 32; cycle++)
        {
            var temporary = new FakeRenderSink("fake:temporary");
            Assert.True(engine.TryAttachOutput(temporary, new OutputAttachment(), out var error), error);
            Assert.True(engine.DetachOutput(temporary.EndpointId));
            Poll.UntilOrFail(engine.DrainRetiredOutputs, "the replaced output was drained");
            Assert.Equal(1, temporary.DisposeCount);
        }

        Assert.Equal(1, rig.Source.StartCount);
        Assert.Equal(1, healthy.StartCount);
        Assert.Equal(0, healthy.StopCount);
        Poll.UntilOrFail(() => healthy.WriteCalls > initialWrites, "the original route kept rendering");
        Assert.Empty(engine.ShutdownErrors);
    }

    [Fact]
    public void ShutdownReportsOutstandingCaptureEvenWhenAllRenderThreadsHaveClosed()
    {
        using var rig = new EngineRig(1);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        var engine = rig.Engine!;
        rig.Source.ShutdownPending = true;

        Assert.Empty(engine.Stop());
        Assert.Equal(1, rig.Sinks[0].DisposeCount);
        Assert.False(engine.TryCompleteShutdown());
        rig.Source.ShutdownPending = false;
        Assert.True(engine.TryCompleteShutdown());
    }
}
