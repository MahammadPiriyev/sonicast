using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;

namespace Sonicast.Core.Tests.Fakes;

/// <summary>Builds an engine over a fake source and N fake sinks, and disposes it when the test ends.</summary>
internal sealed class EngineRig : IDisposable
{
    public EngineRig(int sinkCount, EngineOptions? options = null, FakeAudioSource? source = null)
    {
        Source = source ?? new FakeAudioSource();
        for (var i = 0; i < sinkCount; i++)
        {
            Sinks.Add(new FakeRenderSink(Id(i)));
        }

        Options = options ?? new EngineOptions();
    }

    public static string Id(int i) => $"fake:{i}";

    public FakeAudioSource Source { get; }

    public List<FakeRenderSink> Sinks { get; } = [];

    public EngineOptions Options { get; set; }

    public SonicastEngine? Engine { get; private set; }

    public SonicastEngine Create()
    {
        Engine = new SonicastEngine(Source, Sinks.ToArray(), Options);
        return Engine;
    }

    public EngineStartResult Start() => (Engine ?? Create()).Start();

    public void WaitAllRunning()
    {
        var engine = Engine!;
        Poll.UntilOrFail(() => engine.Pipelines.All(p => p.State == PipelineState.Running), "all pipelines Running");
    }

    public void WaitAllRunning_Except(params int[] excluded)
    {
        var engine = Engine!;
        Poll.UntilOrFail(() => engine.Pipelines.Where((_, i) => !excluded.Contains(i)).All(p => p.State == PipelineState.Running),
            "non-excluded pipelines Running");
    }

    /// <summary>Waits until every sink has received non-silent audio (priming finished).</summary>
    public void WaitAllAudible(IEnumerable<FakeRenderSink>? sinks = null)
    {
        var list = (sinks ?? Sinks).ToArray();
        Poll.UntilOrFail(() => list.All(s => s.NonSilentSamples > 0), "all sinks received non-silent audio");
    }

    /// <summary>Waits for <paramref name="writes"/> further Write calls on a sink.</summary>
    public static void WaitWrites(FakeRenderSink sink, int writes)
    {
        var target = sink.WriteCalls + writes;
        Poll.UntilOrFail(() => sink.WriteCalls >= target, $"{sink.EndpointId} to receive {writes} more writes");
    }

    /// <summary>
    /// Allocation counters of the audio threads only: one per sink in <see cref="Sinks"/> order, then the producer.
    /// Process-wide counters also see the test host, which reports earlier results while a test is running.
    /// </summary>
    public long[] AudioThreadAllocatedBytes() =>
        [.. Sinks.Select(s => s.RenderThreadAllocatedBytes), Source.ProducerThreadAllocatedBytes];

    public void Dispose() => Engine?.Dispose();
}
