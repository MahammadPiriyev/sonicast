using System.Diagnostics;
using System.Globalization;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Tests.Fakes;
using Xunit;

namespace Sonicast.Core.Tests.Engine;

/// <summary>
/// SIM-01 / SIM-02: N fake sinks, each paced at ~real time (10 ms period). SIMULATED: validates fan-out, threading and
/// failure-free operation in software only; it says nothing about real drivers, Bluetooth, or acoustic behaviour.
/// </summary>
[Collection(EngineCollection.Name)]
public class EngineScalabilityTests(ITestOutputHelper output)
{
    private static readonly object FileLock = new();

    private static readonly Lazy<bool> WarmUp = new(() =>
    {
        using var rig = new EngineRig(2);
        rig.Start();
        rig.WaitAllAudible();
        EngineRig.WaitWrites(rig.Sinks[0], 20);
        rig.Engine!.GetSnapshot();
        return true;
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(32)]
    [InlineData(64)]
    public void Simulated_NFakeSinks_AllRunAndReceiveFrames(int n)
    {
        WarmUp.Value.ToString();   // keep JIT cost out of the CPU measurement
        using var process = Process.GetCurrentProcess();
        var threadsBefore = process.Threads.Count;
        var cpuBefore = process.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        using var rig = new EngineRig(n, new EngineOptions { RingSeconds = 2.0 });

        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible();

        // Measurement window: 50 further writes per sink (~0.5 s of real-time rendering).
        var targets = rig.Sinks.Select(s => s.WriteCalls + 50).ToArray();
        Poll.UntilOrFail(
            () => rig.Sinks.Select((s, i) => s.WriteCalls >= targets[i]).All(x => x),
            "50 more writes on every sink",
            20_000,
            () => DescribeState(rig, targets));

        var snapshot = rig.Engine!.GetSnapshot();
        process.Refresh();
        var threadsRunning = process.Threads.Count;
        var workingSetMb = process.WorkingSet64 / (1024.0 * 1024.0);
        var failed = snapshot.Endpoints.Count(e => e.State is PipelineState.Faulted or PipelineState.Failed);
        var underruns = snapshot.Endpoints.Sum(e => e.Underruns);
        var overruns = snapshot.Endpoints.Sum(e => e.Overruns);

        Assert.Equal(n, snapshot.SelectedEndpoints);
        Assert.Equal(n, snapshot.InitializedEndpoints);
        Assert.Equal(0, snapshot.FailedEndpoints);
        Assert.Null(snapshot.SourceFault);
        Assert.False(rig.Engine.IsDead);
        Assert.All(snapshot.Endpoints, e =>
        {
            Assert.Equal(PipelineState.Running, e.State);
            Assert.True(e.FramesDelivered > 0);
            Assert.True(e.FramesRead > 0);
        });
        Assert.All(rig.Sinks, s =>
        {
            Assert.True(s.FramesWritten > 0);
            Assert.True(s.NonSilentSamples > 0);
            Assert.Equal(1, s.StartCount);
            Assert.Equal(0, s.OverWrites);
        });

        var hung = rig.Engine.Stop();
        wall.Stop();
        process.Refresh();
        var cpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds;

        Assert.Empty(hung);
        Assert.All(rig.Sinks, s => Assert.Equal(1, s.DisposeCount));

        var line = string.Create(CultureInfo.InvariantCulture,
            $"SIMULATED N={n,3} elapsed={wall.Elapsed.TotalSeconds,5:0.00}s cpu={cpuMs,7:0}ms " +
            $"cpu%={(cpuMs / wall.Elapsed.TotalMilliseconds * 100),5:0.0} ws={workingSetMb,6:0.0}MB threads {threadsBefore}->{threadsRunning} " +
            $"underruns={underruns} overruns={overruns} failures={failed}");
        output.WriteLine(line);
        lock (FileLock)
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "scalability-simulated.txt"), line + Environment.NewLine);
        }
    }

    [Fact]
    public void Simulated_MixedChannelLayoutsAndOddSampleRate_AllReceiveFrames()
    {
        var source = new FakeAudioSource(sampleRate: 44100);
        using var rig = new EngineRig(0, source: source);
        rig.Sinks.Add(new FakeRenderSink("fake:mono", channels: 1, channelMask: 0x4));
        rig.Sinks.Add(new FakeRenderSink("fake:stereo"));
        rig.Sinks.Add(new FakeRenderSink("fake:5.1", channels: 6, channelMask: 0x3F));
        rig.Sinks.Add(new FakeRenderSink("fake:7.1", channels: 8, channelMask: 0x63F));
        rig.Sinks.Add(new FakeRenderSink("fake:unknownmask", channels: 4, channelMask: 0));

        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible();

        Assert.All(rig.Sinks, s =>
        {
            Assert.Equal(44100, s.Format.SampleRate);
            Assert.Equal(0, s.OverWrites);
        });
        Assert.Equal(0, rig.Engine!.GetSnapshot().FailedEndpoints);
    }

    [Fact]
    public void Simulated_ConsumptionRate_IsApproximatelyRealTime()
    {
        using var rig = new EngineRig(2);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var sink = rig.Sinks[0];
        var startFrames = sink.FramesWritten;
        var sw = Stopwatch.StartNew();

        Poll.UntilOrFail(() => sink.FramesWritten - startFrames >= 48000, "1 s of frames");
        sw.Stop();

        var seconds = sw.Elapsed.TotalSeconds;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"SIMULATED 48000 frames consumed in {seconds:0.000} s"));
        Assert.InRange(seconds, 0.7, 1.6);
    }

    private static string DescribeState(EngineRig rig, long[] targets)
    {
        var snapshot = rig.Engine!.GetSnapshot();
        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture,
                $"elapsed {snapshot.Elapsed.TotalSeconds:0.0} s, source frames {snapshot.FramesCaptured}, fault {snapshot.SourceFault ?? "none"}, ring written {snapshot.RingFramesWritten}"),
        };
        for (var i = 0; i < rig.Sinks.Count; i++)
        {
            var e = snapshot.Endpoints[i];
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"sink {i}: writes {rig.Sinks[i].WriteCalls}/{targets[i]}, state {e.State}, error {e.Error ?? "none"}, timeouts {e.WaitTimeouts}, read {e.FramesRead}, silence {e.SilenceFrames}, underruns {e.Underruns}"));
        }

        return string.Join(Environment.NewLine, lines);
    }
}
