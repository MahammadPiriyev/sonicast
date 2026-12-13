using System.Diagnostics;
using System.Globalization;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>
/// Eight synchronized endpoints with the limiter in the path: allocation freedom per sync mode with manual and
/// calibrated offsets active, and cancellation or disposal while the control thread is busy. SIMULATED: fake
/// source and sinks, real threads, no devices.
/// </summary>
[Collection(EngineCollection.Name)]
public sealed class EngineSyncLoadTests(ITestOutputHelper output)
{
    private const int Endpoints = 8;

    [Theory]
    [InlineData(SyncMode.Synchronized)]
    [InlineData(SyncMode.LowLatency)]
    [InlineData(SyncMode.VideoSync)]
    public void SteadyStateWithSyncOffsetsAndLimiterDoesNotAllocate(SyncMode mode)
    {
        using var rig = NewRig(mode);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible();
        Thread.Sleep(300); // JIT and first-call paths

        // The extra delays are real: at least two endpoints are being delayed beyond the earliest one.
        var snapshot = rig.Engine!.GetSnapshot();
        Assert.True(snapshot.Endpoints.Count(e => e.SyncAddedDelayMilliseconds > 0) >= 2);

        var totalBefore = GC.GetTotalAllocatedBytes(precise: true);
        var threadsBefore = rig.AudioThreadAllocatedBytes();
        var producedBefore = rig.Source.FramesProduced;
        var writesBefore = rig.Sinks.Sum(s => s.WriteCalls);
        Thread.Sleep(1500);
        var total = GC.GetTotalAllocatedBytes(precise: true) - totalBefore;
        var allocated = rig.AudioThreadAllocatedBytes().Zip(threadsBefore, (after, before) => after - before).ToArray();
        var writes = rig.Sinks.Sum(s => s.WriteCalls) - writesBefore;

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"SIMULATED 8 sinks, {mode}, 1.5 s steady state: {writes} render cycles, {allocated.Sum()} bytes allocated by the audio threads ({total} process-wide)"));
        Assert.True(writes > 8 * 100, $"expected the pipelines to keep rendering, saw {writes} cycles");
        Assert.True(rig.Source.FramesProduced > producedBefore, "expected the producer to keep running");
        // Exactly zero on every render thread and on the producer (one entry per thread, sinks first).
        Assert.Equal(new long[allocated.Length], allocated);
        Assert.All(rig.Sinks, sink => Assert.Equal(0, sink.OverWrites));
    }

    [Fact]
    public void DisposalWhileControlThreadsHammerSnapshotsAndDelaysIsCleanAndComplete()
    {
        using var rig = NewRig(SyncMode.VideoSync);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible();
        var engine = rig.Engine!;

        int stop = 0;
        long snapshots = 0, delayCalls = 0;
        var failures = new List<string>();
        Thread Spawn(string name, Action body) => new(() =>
        {
            try
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    body();
                }
            }
            catch (Exception ex)
            {
                lock (failures)
                {
                    failures.Add($"{name}: {ex.GetType().Name}: {ex.Message}");
                }
            }
        })
        { IsBackground = true, Name = name };

        // The engine's control surface is single-threaded by contract: one control thread alternates snapshots and
        // delay changes while the shutdown arrives from another thread, as a UI timer racing a window close would.
        var control = Spawn("control", () =>
        {
            var s = engine.GetSnapshot();
            Assert.Equal(Endpoints, s.Endpoints.Count);
            Interlocked.Increment(ref snapshots);
            var n = Interlocked.Increment(ref delayCalls);
            engine.TrySetEndpointDelay(EngineRig.Id((int)(n % Endpoints)), 5 + (n % 7));
            Thread.Sleep(1);
        });
        control.Start();
        Poll.UntilOrFail(() => Volatile.Read(ref snapshots) > 20, "control load running");

        var sw = Stopwatch.StartNew();
        var hung = engine.Stop();
        sw.Stop();
        Volatile.Write(ref stop, 1);
        Assert.True(control.Join(5000), "control thread did not exit");

        output.WriteLine($"SIMULATED stop under control load: {sw.ElapsedMilliseconds} ms, {snapshots} snapshots, {delayCalls} delay calls");
        Assert.Empty(failures);
        Assert.Empty(hung);
        Assert.Empty(engine.ShutdownErrors);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"Stop took {sw.ElapsedMilliseconds} ms");
        Assert.All(rig.Sinks, sink =>
        {
            Assert.Equal(1, sink.DisposeCount);
            Assert.Equal(1, sink.StartCount);
            Assert.True(sink.StopCount >= 1);
        });
        Assert.Equal(1, rig.Source.DisposeCount);
        Assert.All(engine.Pipelines, p => Assert.Equal(PipelineState.Stopped, p.State));
        var counts = rig.Sinks.Select(s => s.WriteCalls).ToArray();
        Thread.Yield();
        Assert.Equal(counts, rig.Sinks.Select(s => s.WriteCalls));
        Assert.False(engine.TrySetEndpointDelay(EngineRig.Id(0), 5), "delay changes must be refused after Stop");
    }

    [Fact]
    public void OneHungEndpointDoesNotBlockTheOthersOrTheDeadline()
    {
        using var rig = NewRig(SyncMode.Synchronized, joinTimeout: TimeSpan.FromMilliseconds(600));
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        rig.Sinks[3].BeginStall(StallMode.Block);
        try
        {
            Thread.Sleep(50);
            var sw = Stopwatch.StartNew();
            var hung = rig.Engine!.Stop();
            sw.Stop();
            Assert.Equal([EngineRig.Id(3)], hung);
            // One shared deadline: the hung endpoint costs at most the join timeout once, not per endpoint.
            Assert.True(sw.ElapsedMilliseconds < 2500, $"Stop took {sw.ElapsedMilliseconds} ms");
            for (var i = 0; i < Endpoints; i++)
            {
                Assert.Equal(i == 3 ? 0 : 1, rig.Sinks[i].DisposeCount);
            }
        }
        finally
        {
            rig.Sinks[3].EndStall();
        }

        // Once the stall ends the leaked pipeline thread exits on its own; the engine never disposed its sink.
        Poll.UntilOrFail(() => rig.Sinks[3].StopCount >= 1, "hung pipeline thread to exit after the stall ended");
    }

    private static EngineRig NewRig(SyncMode mode, TimeSpan? joinTimeout = null)
    {
        var delays = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var outputs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var rig = new EngineRig(0, source: new FakeAudioSource(amplitude: 0.5f));
        for (var i = 0; i < Endpoints; i++)
        {
            rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(i), bufferFrames: 960 + (480 * (i % 3)))
            {
                StreamLatency = i % 2 == 0 ? 4 + i : null,
            });
            if (i % 3 == 1)
            {
                outputs[EngineRig.Id(i)] = 40 + (30 * i);
            }

            if (i % 4 == 2)
            {
                delays[EngineRig.Id(i)] = 6 + i;
            }
        }

        rig.Options = new EngineOptions
        {
            Synchronize = true,
            SyncMode = mode,
            EndpointDelayMilliseconds = delays,
            EndpointOutputLatencyMilliseconds = outputs,
            JoinTimeout = joinTimeout ?? TimeSpan.FromSeconds(3),
        };
        return rig;
    }
}
