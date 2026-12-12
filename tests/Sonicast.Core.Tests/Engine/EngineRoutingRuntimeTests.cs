using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

/// <summary>Runtime re-validation (R5) on default-device change, and per-endpoint gain (SIMULATED).</summary>
[Collection(EngineCollection.Name)]
public class EngineRoutingRuntimeTests
{
    private static EngineRig Started(SourceKind kind, bool allowNative = false, int sinks = 2, IReadOnlyDictionary<string, float>? gains = null,
        float amplitude = 0.4f, int audibleFrom = 0)
    {
        var options = new EngineOptions { SourceKind = kind, AllowNative = allowNative };
        if (gains is not null)
        {
            options = options with { Gains = gains };
        }

        var source = new FakeAudioSource(amplitude: amplitude)
        {
            CapturedEndpointId = kind == SourceKind.EndpointLoopback ? "fake:capture" : null,
        };
        var rig = new EngineRig(sinks, options, source);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllRunning();
        rig.WaitAllAudible(rig.Sinks.Skip(audibleFrom));
        return rig;
    }

    /// <summary>Waits so that any write in flight before a state change has completed, then clears the peak.</summary>
    private static void SettleAndReset(params FakeRenderSink[] sinks)
    {
        foreach (var s in sinks)
        {
            EngineRig.WaitWrites(s, 3);
            s.ResetPeak();
        }

        foreach (var s in sinks)
        {
            EngineRig.WaitWrites(s, 15);
        }
    }

    [Fact]
    public void ProcessLoopback_TargetBecomingDefault_IsMutedToSilence_OthersKeepAudio()
    {
        using var rig = Started(SourceKind.ProcessLoopback);
        var engine = rig.Engine!;

        var changed = engine.OnDefaultRenderEndpointChanged(EngineRig.Id(0));

        Assert.Equal([EngineRig.Id(0)], changed);
        Assert.Equal(PipelineState.MutedNative, engine.Pipelines[0].State);
        Assert.Equal(PipelineState.Running, engine.Pipelines[1].State);
        SettleAndReset(rig.Sinks[0], rig.Sinks[1]);
        Assert.Equal(0f, rig.Sinks[0].Peak);
        Assert.True(rig.Sinks[1].Peak > 0.3f, $"healthy sink peak {rig.Sinks[1].Peak}");
        Assert.All(rig.Sinks[0].CopyLastSamples(), x => Assert.Equal(0f, x));
        Assert.Equal(PipelineState.MutedNative, engine.GetSnapshot().Endpoints[0].State);
    }

    [Fact]
    public void ProcessLoopback_DefaultMovesAway_UnmutesAndAudioReturns()
    {
        using var rig = Started(SourceKind.ProcessLoopback);
        var engine = rig.Engine!;
        engine.OnDefaultRenderEndpointChanged(EngineRig.Id(0));

        var changed = engine.OnDefaultRenderEndpointChanged(EngineRig.Id(1));

        Assert.Equal([EngineRig.Id(0), EngineRig.Id(1)], changed.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(PipelineState.Running, engine.Pipelines[0].State);
        Assert.Equal(PipelineState.MutedNative, engine.Pipelines[1].State);
        SettleAndReset(rig.Sinks[0], rig.Sinks[1]);
        Assert.True(rig.Sinks[0].Peak > 0.3f, $"unmuted sink peak {rig.Sinks[0].Peak}");
        Assert.Equal(0f, rig.Sinks[1].Peak);

        engine.OnDefaultRenderEndpointChanged(null);
        Assert.All(engine.Pipelines, p => Assert.Equal(PipelineState.Running, p.State));
    }

    [Fact]
    public void ProcessLoopback_SameDefaultTwice_ChangesNothingSecondTime_AndMatchIsCaseInsensitive()
    {
        using var rig = Started(SourceKind.ProcessLoopback);
        var engine = rig.Engine!;

        var first = engine.OnDefaultRenderEndpointChanged(EngineRig.Id(0).ToUpperInvariant());
        var second = engine.OnDefaultRenderEndpointChanged(EngineRig.Id(0));

        Assert.Single(first);
        Assert.Empty(second);
        Assert.Equal(PipelineState.MutedNative, engine.Pipelines[0].State);
    }

    [Fact]
    public void ProcessLoopback_UnrelatedDefault_MutesNothing()
    {
        using var rig = Started(SourceKind.ProcessLoopback);

        var changed = rig.Engine!.OnDefaultRenderEndpointChanged("some-other-endpoint");

        Assert.Empty(changed);
        Assert.All(rig.Engine.Pipelines, p => Assert.Equal(PipelineState.Running, p.State));
    }

    [Fact]
    public void AllowNative_NeverMutes()
    {
        using var rig = Started(SourceKind.ProcessLoopback, allowNative: true);

        var changed = rig.Engine!.OnDefaultRenderEndpointChanged(EngineRig.Id(0));

        Assert.Empty(changed);
        SettleAndReset(rig.Sinks[0]);
        Assert.Equal(PipelineState.Running, rig.Engine.Pipelines[0].State);
        Assert.True(rig.Sinks[0].Peak > 0.3f);
    }

    [Fact]
    public void ToneSource_NeverMutes()
    {
        using var rig = Started(SourceKind.Tone);

        var changed = rig.Engine!.OnDefaultRenderEndpointChanged(EngineRig.Id(0));

        Assert.Empty(changed);
        Assert.Equal(PipelineState.Running, rig.Engine.Pipelines[0].State);
    }

    [Fact]
    public void EndpointLoopback_DoesNotMuteOnDefaultChange()
    {
        // R1 (validator) already forbids the captured endpoint as a target; R5 mute applies to process loopback only.
        using var rig = Started(SourceKind.EndpointLoopback);

        Assert.Empty(rig.Engine!.OnDefaultRenderEndpointChanged(EngineRig.Id(1)));
    }

    [Fact]
    public void FaultedPipeline_IsIgnoredByDefaultChange()
    {
        using var rig = new EngineRig(2, new EngineOptions { SourceKind = SourceKind.ProcessLoopback });
        rig.Sinks[0].ThrowAfterNWrites = 4;
        Assert.Equal(EngineStartResult.Started, rig.Start());
        Poll.UntilOrFail(() => rig.Engine!.Pipelines[0].State == PipelineState.Faulted, "pipeline 0 to fault");

        var changed = rig.Engine!.OnDefaultRenderEndpointChanged(EngineRig.Id(0));

        Assert.Empty(changed);
        Assert.Equal(PipelineState.Faulted, rig.Engine.Pipelines[0].State);
    }

    [Fact]
    public void Gain_Half_ScalesOnlyThatSink()
    {
        var gains = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { [EngineRig.Id(1)] = 0.5f };
        using var rig = Started(SourceKind.Tone, gains: gains, amplitude: 0.4f);

        SettleAndReset(rig.Sinks[0], rig.Sinks[1]);

        var full = rig.Sinks[0].Peak;
        var half = rig.Sinks[1].Peak;
        Assert.InRange(full, 0.38f, 0.4001f);
        Assert.InRange(half, 0.19f, 0.2001f);
        Assert.InRange(half / full, 0.49f, 0.51f);
    }

    [Fact]
    public void Gain_Zero_IsSilent()
    {
        var gains = new Dictionary<string, float> { [EngineRig.Id(0)] = 0f };
        using var rig = Started(SourceKind.Tone, gains: gains, sinks: 2, audibleFrom: 1);

        SettleAndReset(rig.Sinks[0], rig.Sinks[1]);

        Assert.Equal(0f, rig.Sinks[0].Peak);
        Assert.True(rig.Sinks[1].Peak > 0.3f);
    }

    [Fact]
    public void Gain_OutOfRange_IsRejectedByEngineConstructor()
    {
        // QA-02 fix: invalid gains are rejected before anything is opened. When the constructor throws, ownership of
        // the source and sinks is NOT transferred, so nothing was initialized or disposed by the engine.
        var gains = new Dictionary<string, float> { [EngineRig.Id(0)] = 1.5f };
        using var rig = new EngineRig(1, new EngineOptions { Gains = gains });

        Assert.Throws<ArgumentOutOfRangeException>(() => rig.Start());
        Assert.Null(rig.Engine);
        Assert.Equal(0, rig.Sinks[0].InitializeCount);
        Assert.Equal(0, rig.Sinks[0].DisposeCount);
        Assert.Equal(0, rig.Source.DisposeCount);
    }
}
