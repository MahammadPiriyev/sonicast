using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>One endpoint failing, throwing, stalling or lagging must never affect the other endpoints (SIMULATED).</summary>
[Collection(EngineCollection.Name)]
public class EngineFailureIsolationTests
{
    private static void AssertOthersKeepRendering(EngineRig rig, params int[] excluded)
    {
        var others = rig.Sinks.Where((_, i) => !excluded.Contains(i)).ToArray();
        var before = others.Select(s => s.FramesWritten).ToArray();
        Poll.UntilOrFail(() => others.Select((s, i) => s.FramesWritten >= before[i] + (480 * 10)).All(x => x),
            "healthy sinks to keep receiving frames after the failure");
        var snapshot = rig.Engine!.GetSnapshot();
        foreach (var sink in others)
        {
            var e = snapshot.Endpoints.Single(x => x.EndpointId == sink.EndpointId);
            Assert.Equal(PipelineState.Running, e.State);
        }

        Assert.False(rig.Engine.IsDead);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void RenderThreadPreparesBeforePrefillAndCleansUpOnTheSameThread(bool schedulingEnabled, bool failPrefill)
    {
        using var rig = new EngineRig(2);
        var sink = rig.Sinks[0];
        if (failPrefill)
        {
            sink.ThrowAfterNWrites = 0;
        }

        var prepareThread = 0;
        var stopThread = 0;
        var writesAtPrepare = -1L;
        sink.OnPrepareRenderThread = () =>
        {
            writesAtPrepare = sink.WriteCalls;
            prepareThread = Environment.CurrentManagedThreadId;
            return schedulingEnabled;
        };
        sink.OnStop = () => stopThread = Environment.CurrentManagedThreadId;

        Assert.Equal(EngineStartResult.Started, rig.Start());
        if (failPrefill)
        {
            Poll.UntilOrFail(() => rig.Engine!.Pipelines[0].State == PipelineState.Faulted, "prefill failure");
            Assert.Equal(0, sink.StartCount);
            rig.WaitAllAudible([rig.Sinks[1]]);
        }
        else
        {
            rig.WaitAllAudible();
        }

        Assert.Equal(schedulingEnabled, rig.Engine!.GetSnapshot().Endpoints[0].RealtimeSchedulingEnabled);
        Assert.Empty(rig.Engine.Stop());
        Assert.Equal(0, writesAtPrepare);
        Assert.NotEqual(0, prepareThread);
        Assert.NotEqual(Environment.CurrentManagedThreadId, prepareThread);
        Assert.Equal(prepareThread, stopThread);
        Assert.Equal(1, sink.DisposeCount);
    }

    [Fact]
    public void SinkFailingInitialize_OthersStart_AndErrorIsReported()
    {
        using var rig = new EngineRig(4);
        rig.Sinks[2].FailOnInitialize = true;

        var result = rig.Start();
        rig.WaitAllRunning_Except(2);
        var snapshot = rig.Engine!.GetSnapshot();

        Assert.Equal(EngineStartResult.Started, result);
        Assert.Equal(4, snapshot.SelectedEndpoints);
        Assert.Equal(3, snapshot.InitializedEndpoints);
        Assert.Equal(1, snapshot.FailedEndpoints);
        var failed = snapshot.Endpoints[2];
        Assert.Equal(PipelineState.Failed, failed.State);
        Assert.Contains("FailOnInitialize", failed.Error, StringComparison.Ordinal);
        Assert.Null(failed.RenderFormat);
        Assert.Equal(0, rig.Sinks[2].StartCount);
        rig.WaitAllAudible(rig.Sinks.Where((_, i) => i != 2));
    }

    [Fact]
    public void SinkReportingWrongSampleRate_IsFailed_NotRendered()
    {
        using var rig = new EngineRig(2);
        rig.Sinks[0].ReportedSampleRateOverride = 44100;

        Assert.Equal(EngineStartResult.Started, rig.Start());

        var snapshot = rig.Engine!.GetSnapshot();
        Assert.Equal(PipelineState.Failed, snapshot.Endpoints[0].State);
        Assert.Contains("unexpected format", snapshot.Endpoints[0].Error, StringComparison.Ordinal);
        Assert.Equal(0, rig.Sinks[0].StartCount);
    }

    [Fact]
    public void SinkThrowingMidStream_IsFaulted_AndOthersContinue()
    {
        using var rig = new EngineRig(4);
        rig.Sinks[1].ThrowAfterNWrites = 8;

        Assert.Equal(EngineStartResult.Started, rig.Start());
        Poll.UntilOrFail(() => rig.Engine!.Pipelines[1].State == PipelineState.Faulted, "pipeline 1 to fault");

        var faulted = rig.Engine!.GetSnapshot().Endpoints[1];
        Assert.Contains("COMException", faulted.Error, StringComparison.Ordinal);
        Assert.Contains("0x88890004", faulted.Error, StringComparison.Ordinal);
        AssertOthersKeepRendering(rig, 1);
        var snapshot = rig.Engine.GetSnapshot();
        Assert.Equal(1, snapshot.FailedEndpoints);
        Assert.Equal(3, snapshot.Endpoints.Count(e => e.State == PipelineState.Running));
        Assert.True(rig.Sinks[1].StopCount >= 1, "faulted pipeline must still stop its sink");
    }

    [Fact]
    public void SinkThatStopsRequestingData_IsFaultedAfterStallThreshold_AndOthersContinue()
    {
        using var rig = new EngineRig(3, new EngineOptions { StallFaultMilliseconds = 200 });
        rig.Sinks[0].StallAfterNWrites = 6;
        rig.Sinks[0].StallKind = StallMode.ReturnFalse;

        Assert.Equal(EngineStartResult.Started, rig.Start());
        Poll.UntilOrFail(() => rig.Engine!.Pipelines[0].State == PipelineState.Faulted, "stalled pipeline to fault");

        var snapshot = rig.Engine!.GetSnapshot();
        Assert.Contains("TimeoutException", snapshot.Endpoints[0].Error, StringComparison.Ordinal);
        Assert.True(snapshot.Endpoints[0].WaitTimeouts >= 1);
        AssertOthersKeepRendering(rig, 0);
    }

    [Fact]
    public void AllSinksFailingInitialize_ReturnsNoUsableEndpoint_AndDisposesEverything()
    {
        using var rig = new EngineRig(3);
        foreach (var s in rig.Sinks)
        {
            s.FailOnInitialize = true;
        }

        var result = rig.Start();

        Assert.Equal(EngineStartResult.NoUsableEndpoint, result);
        Assert.All(rig.Sinks, s =>
        {
            Assert.Equal(1, s.DisposeCount);
            Assert.Equal(0, s.StartCount);
        });
        Assert.Equal(0, rig.Source.StartCount);
        Assert.Equal(1, rig.Source.DisposeCount);
    }

    [Fact]
    public void NoSinksAtAll_ReturnsNoUsableEndpoint()
    {
        using var rig = new EngineRig(0);

        Assert.Equal(EngineStartResult.NoUsableEndpoint, rig.Start());
        Assert.Equal(1, rig.Source.DisposeCount);
    }

    [Fact]
    public void SourceFailingInitialize_ReturnsCaptureFailed_AndDisposesAllSinksOnce()
    {
        using var rig = new EngineRig(3);
        rig.Source.FailOnInitialize = true;

        var result = rig.Start();

        Assert.Equal(EngineStartResult.CaptureFailed, result);
        Assert.All(rig.Sinks, s =>
        {
            Assert.Equal(1, s.DisposeCount);
            Assert.Equal(0, s.InitializeCount);
            Assert.Equal(0, s.StartCount);
        });
        Assert.Equal(1, rig.Source.DisposeCount);
        Assert.Contains("FailOnInitialize", rig.Engine!.GetSnapshot().SourceFault, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceFailingStart_ReturnsCaptureFailed_AndDisposesAllSinksOnce_WithoutRendering()
    {
        using var rig = new EngineRig(3);
        rig.Source.FailOnStart = true;

        var result = rig.Start();

        Assert.Equal(EngineStartResult.CaptureFailed, result);
        Assert.All(rig.Sinks, s =>
        {
            Assert.Equal(1, s.InitializeCount);
            Assert.Equal(1, s.DisposeCount);
            Assert.Equal(0, s.StartCount);
            Assert.Equal(0, s.WriteCalls);
        });
        Assert.Equal(1, rig.Source.DisposeCount);
    }

    [Fact]
    public void SourceFaultMidStream_MarksEngineDead()
    {
        using var rig = new EngineRig(2);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        Assert.False(rig.Engine!.IsDead);

        rig.Source.SimulateFault(new InvalidOperationException("capture device lost"));

        Assert.True(rig.Engine.IsDead);
        Assert.Contains("capture device lost", rig.Engine.GetSnapshot().SourceFault, StringComparison.Ordinal);
    }

    [Fact]
    public void AllPipelinesFaulted_MarksEngineDead()
    {
        using var rig = new EngineRig(2);
        foreach (var s in rig.Sinks)
        {
            s.ThrowAfterNWrites = 5;
        }

        Assert.Equal(EngineStartResult.Started, rig.Start());

        Poll.UntilOrFail(() => rig.Engine!.IsDead, "engine to report dead after all sinks failed");
        Assert.All(rig.Engine!.Pipelines, p => Assert.Equal(PipelineState.Faulted, p.State));
    }

    [Fact]
    public void SlowReader_IsOverrun_WhileHealthySinkIsNot()
    {
        // Small ring (0.5 s) so a short pause laps the slow reader; the healthy sink is never paused.
        using var rig = new EngineRig(2, new EngineOptions { RingSeconds = 0.5, TargetLatencyMilliseconds = 20 });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var slow = rig.Sinks[0];
        EngineRig.WaitWrites(slow, 5);

        slow.BeginStall(StallMode.Block);
        var writtenAtPause = rig.Engine!.GetSnapshot().RingFramesWritten;
        var capacity = rig.Engine.GetSnapshot().RingCapacityFrames;
        Poll.UntilOrFail(() => rig.Engine.GetSnapshot().RingFramesWritten - writtenAtPause > capacity * 1.5, "writer to lap the paused reader");
        slow.EndStall();
        Poll.UntilOrFail(() => rig.Engine.GetSnapshot().Endpoints[0].Overruns > 0, "slow reader overrun to be recorded");

        var snapshot = rig.Engine.GetSnapshot();
        Assert.True(snapshot.Endpoints[0].Overruns > 0);
        Assert.True(snapshot.Endpoints[0].DroppedFrames > 0);
        Assert.Equal(PipelineState.Running, snapshot.Endpoints[0].State);   // recovers instead of faulting
        Assert.Equal(0, snapshot.Endpoints[1].Overruns);
        Assert.Equal(0, snapshot.Endpoints[1].DroppedFrames);
        Assert.Equal(PipelineState.Running, snapshot.Endpoints[1].State);
        // The slow sink keeps receiving data after recovery.
        var after = slow.FramesWritten;
        Poll.UntilOrFail(() => slow.FramesWritten > after + 480, "slow sink to resume rendering");
    }

    [Fact]
    public void ManySinksFailingDifferently_RemainingSinkKeepsRendering()
    {
        using var rig = new EngineRig(6, new EngineOptions { StallFaultMilliseconds = 200 });
        rig.Sinks[0].FailOnInitialize = true;
        rig.Sinks[1].ThrowAfterNWrites = 5;
        rig.Sinks[2].StallAfterNWrites = 5;
        rig.Sinks[3].ReportedSampleRateOverride = 22050;

        Assert.Equal(EngineStartResult.Started, rig.Start());
        Poll.UntilOrFail(() => rig.Engine!.Pipelines[1].State == PipelineState.Faulted &&
                               rig.Engine.Pipelines[2].State == PipelineState.Faulted, "pipelines 1 and 2 to fault");

        AssertOthersKeepRendering(rig, 0, 1, 2, 3);
        Assert.Equal(4, rig.Engine!.GetSnapshot().FailedEndpoints);
    }
}
