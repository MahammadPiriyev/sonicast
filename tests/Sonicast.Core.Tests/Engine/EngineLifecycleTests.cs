using System.Diagnostics;
using System.Globalization;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>Cancellation, disposal and leak checks (SIMULATED: fake source and sinks, no real devices).</summary>
[Collection(EngineCollection.Name)]
public class EngineLifecycleTests(ITestOutputHelper output)
{
    [Fact]
    public void Stop_IsIdempotent_ReturnsPromptly_AndDisposesEverythingExactlyOnce()
    {
        using var rig = new EngineRig(4, new EngineOptions { JoinTimeout = TimeSpan.FromSeconds(3) });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible();

        var sw = Stopwatch.StartNew();
        var hung = rig.Engine!.Stop();
        sw.Stop();
        var second = rig.Engine.Stop();
        rig.Engine.Dispose();

        Assert.Empty(hung);
        Assert.Empty(second);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"Stop took {sw.ElapsedMilliseconds} ms (JoinTimeout 3000 ms)");
        Assert.All(rig.Sinks, s =>
        {
            Assert.Equal(1, s.DisposeCount);
            Assert.Equal(1, s.StartCount);
            Assert.True(s.StopCount >= 1);
        });
        Assert.Equal(1, rig.Source.StopCount);
        Assert.Equal(1, rig.Source.DisposeCount);
        Assert.All(rig.Engine.Pipelines, p => Assert.Equal(PipelineState.Stopped, p.State));
    }

    [Fact]
    public void NoWritesReachSinks_AfterStopReturns()
    {
        using var rig = new EngineRig(3);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();

        rig.Engine!.Stop();
        var counts = rig.Sinks.Select(s => s.WriteCalls).ToArray();
        var produced = rig.Source.FramesProduced;
        Thread.Yield();

        Assert.Equal(counts, rig.Sinks.Select(s => s.WriteCalls));
        Assert.Equal(produced, rig.Source.FramesProduced);
    }

    [Fact]
    public void StopBeforeStart_DisposesSourceAndSinks_AndStartAfterStopThrows()
    {
        using var rig = new EngineRig(2);
        var engine = rig.Create();

        var hung = engine.Stop();

        Assert.Empty(hung);
        Assert.All(rig.Sinks, s => Assert.Equal(1, s.DisposeCount));
        Assert.Equal(1, rig.Source.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => engine.Start());
    }

    [Fact]
    public void StallingSink_DoesNotDelayShutdownBeyondItsWaitTimeout()
    {
        using var rig = new EngineRig(2, new EngineOptions { StallFaultMilliseconds = 10_000, JoinTimeout = TimeSpan.FromSeconds(3) });
        rig.Sinks[0].StallAfterNWrites = 5;
        rig.Sinks[0].StallKind = StallMode.ReturnFalse;
        Assert.Equal(EngineStartResult.Started, rig.Start());
        Poll.UntilOrFail(() => rig.Sinks[0].WriteCalls >= 5, "sink 0 to reach its stall");

        var sw = Stopwatch.StartNew();
        var hung = rig.Engine!.Stop();
        sw.Stop();

        Assert.Empty(hung);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"Stop took {sw.ElapsedMilliseconds} ms");
        Assert.All(rig.Sinks, s => Assert.Equal(1, s.DisposeCount));
    }

    [Fact]
    public void HungSink_IsReportedAfterJoinTimeout_AndItsSinkIsNotDisposed_OthersAre()
    {
        using var rig = new EngineRig(3, new EngineOptions { JoinTimeout = TimeSpan.FromMilliseconds(300) });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        rig.Sinks[1].BeginStall(StallMode.Block);   // simulates a hung driver call that ignores the wait timeout
        // A write already in flight when the stall begins can still complete, so wait until the counter stops
        // moving (two samples 100 ms apart) instead of comparing with a value read right after BeginStall.
        var last = -1L;
        Poll.UntilOrFail(
            () =>
            {
                var now = rig.Sinks[1].WriteCalls;
                var stable = now == last;
                last = now;
                if (!stable)
                {
                    Thread.Sleep(100);
                }

                return stable && rig.Engine!.Pipelines[1].State == PipelineState.Running;
            },
            "sink 1 to be blocked");

        var sw = Stopwatch.StartNew();
        var hung = rig.Engine!.Stop();
        sw.Stop();

        Assert.Equal([EngineRig.Id(1)], hung);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"Stop took {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0, rig.Sinks[1].DisposeCount);   // never dispose a client a hung thread may still use
        Assert.Equal(1, rig.Sinks[0].DisposeCount);
        Assert.Equal(1, rig.Sinks[2].DisposeCount);

        rig.Sinks[1].EndStall();                       // let the leaked thread exit so it does not outlive the test
        Poll.UntilOrFail(() => rig.Engine.Pipelines[1].Join(TimeSpan.Zero), "released thread to exit");
        rig.Sinks[1].Dispose();
    }

    [Fact]
    public void StartStop_50Cycles_ThreadAndHandleCountsReturnNearBaseline()
    {
        const int cycles = 50;
        RunCycle(1);   // warm-up: JIT, thread pool, one-time allocations
        RunCycle(1);
        var (threadsBefore, handlesBefore) = Measure();

        for (var i = 0; i < cycles; i++)
        {
            RunCycle(3);
        }

        var (threadsAfter, handlesAfter) = Measure();
        var handlesReport = "unavailable";
        if (handlesBefore is int before && handlesAfter is int after)
        {
            handlesReport = string.Create(CultureInfo.InvariantCulture, $"{before}->{after}");
            Assert.True(after <= (before * 1.05) + 10, $"handle leak: {handlesReport}");
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"SIMULATED {cycles} start/stop cycles (3 sinks): threads {threadsBefore}->{threadsAfter}, handles {handlesReport}"));

        // Plan acceptance: handle count within +-5 % of baseline (plus a few for runtime noise); threads within a small constant.
        Assert.True(threadsAfter <= threadsBefore + 3, $"thread leak: {threadsBefore} -> {threadsAfter}");

        static (int Threads, int? Handles) Measure()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(100);   // let exited threads be reaped by the OS; a measurement settle, not synchronization
            using var p = Process.GetCurrentProcess();
            // .NET supplies a handle or file-descriptor count on Windows and Linux.
            var handles = OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ? (int?)p.HandleCount : null;
            return (p.Threads.Count, handles);
        }

        static void RunCycle(int sinks)
        {
            using var rig = new EngineRig(sinks);
            if (rig.Start() != EngineStartResult.Started)
            {
                Assert.Fail("engine did not start");
            }

            rig.WaitAllRunning();
            Poll.UntilOrFail(() => rig.Sinks.All(s => s.WriteCalls >= 3), "sinks to receive writes");
            var hung = rig.Engine!.Stop();
            Assert.Empty(hung);
            Assert.All(rig.Sinks, s => Assert.Equal(1, s.DisposeCount));
        }
    }

    [Fact]
    public void Snapshot_ReportsSourceAndRingInformation()
    {
        using var rig = new EngineRig(2, new EngineOptions { RingSeconds = 1.0 });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();

        var s = rig.Engine!.GetSnapshot();

        Assert.Equal(48000, s.RingCapacityFrames);
        Assert.True(s.RingFramesWritten > 0);
        Assert.True(s.FramesCaptured > 0);
        Assert.True(s.Elapsed > TimeSpan.Zero);
        Assert.True(s.CaptureFormat?.IsFloat32);
        Assert.StartsWith("[FAKE]", s.Source, StringComparison.Ordinal);
        Assert.Equal(2, s.Endpoints.Count);
    }
}
