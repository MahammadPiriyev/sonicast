using System.Globalization;
using Sonicast.Core.Engine;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>
/// Review finding L8: the steady-state audio path (tone producer → ring → N pipelines → fake sinks) must not
/// allocate. Measured per audio thread, so test-host and runtime allocations do not count. SIMULATED.
/// </summary>
[Collection(EngineCollection.Name)]
public class EngineAllocationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SteadyState_AudioPath_DoesNotAllocate(bool synchronize)
    {
        // Synchronized sessions add the adaptive reader and controller; both paths include the limiter.
        using var rig = new EngineRig(8, new EngineOptions { Synchronize = synchronize });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible();
        Thread.Sleep(300); // warm-up: JIT and first-call paths

        var totalBefore = GC.GetTotalAllocatedBytes(precise: true);
        var threadsBefore = rig.AudioThreadAllocatedBytes();
        var producedBefore = rig.Source.FramesProduced;
        var writesBefore = rig.Sinks.Sum(s => (long)s.WriteCalls);
        Thread.Sleep(1000);
        var total = GC.GetTotalAllocatedBytes(precise: true) - totalBefore;
        var allocated = rig.AudioThreadAllocatedBytes().Zip(threadsBefore, (after, before) => after - before).ToArray();
        var writes = rig.Sinks.Sum(s => (long)s.WriteCalls) - writesBefore;

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"SIMULATED 8 sinks, sync {synchronize}, 1 s steady state: {writes} render cycles, {allocated.Sum()} bytes allocated by the audio threads ({total} process-wide)"));

        Assert.True(writes > 400, $"expected the pipelines to keep rendering, saw {writes} cycles");
        Assert.True(rig.Source.FramesProduced > producedBefore, "expected the producer to keep running");

        // Exactly zero on every render thread and on the producer: no background noise to budget for.
        Assert.Equal(new long[allocated.Length], allocated);
    }
}
