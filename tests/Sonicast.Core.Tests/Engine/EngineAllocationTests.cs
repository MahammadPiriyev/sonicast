using System.Globalization;
using Sonicast.Core.Engine;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>
/// Review finding L8: the steady-state audio path (tone producer → ring → N pipelines → fake sinks) must not
/// allocate. Measured process-wide while only the engine threads are busy (serial collection). SIMULATED.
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

        var before = GC.GetTotalAllocatedBytes(precise: true);
        var writesBefore = rig.Sinks.Sum(s => (long)s.WriteCalls);
        Thread.Sleep(1000);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var writes = rig.Sinks.Sum(s => (long)s.WriteCalls) - writesBefore;

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"SIMULATED 8 sinks, sync {synchronize}, 1 s steady state: {writes} render cycles, {allocated} bytes allocated process-wide"));

        Assert.True(writes > 400, $"expected the pipelines to keep rendering, saw {writes} cycles");

        // Budget for test-host/runtime background noise only; any per-cycle allocation would exceed it by far
        // (even 24 bytes per cycle would be > 19 KB).
        Assert.True(allocated < 16 * 1024, $"steady-state audio path allocated {allocated} bytes in 1 s");
    }
}
