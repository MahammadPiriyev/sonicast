using Sonicast.Core.Diagnostics;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;
using Sonicast.Core.Tests.Fakes;
using Sonicast.Core.Tests.Synchronization;

namespace Sonicast.Core.Tests.Engine;

/// <summary>Sync modes, alignment precedence (review L4), latency breakdown and early release (review L2).</summary>
public sealed class EngineSyncModeTests
{
    private const int Rate = 48_000;
    private const double FrameMs = 1000.0 / Rate;

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    public void MixedManualAndAutomaticEndpointsFollowThePrecedence(int count)
    {
        var buffers = new int[count];
        var os = new double?[count];
        var calibrated = new double?[count];
        var manual = new double[count];
        var delays = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var outputs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var rig = new EngineRig(0);
        for (var i = 0; i < count; i++)
        {
            buffers[i] = 960 + (480 * (i % 4));
            os[i] = i % 3 == 0 ? null : 3.0 + i;
            calibrated[i] = i % 2 == 1 ? 40.0 * i : null;
            manual[i] = i % 3 == 2 ? 7.5 * i : 0;
            rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(i), bufferFrames: buffers[i]) { StreamLatency = os[i] });
            if (manual[i] > 0)
            {
                delays[EngineRig.Id(i)] = manual[i];
            }

            if (calibrated[i] is { } value)
            {
                outputs[EngineRig.Id(i)] = value;
            }
        }

        rig.Options = new EngineOptions
        {
            Synchronize = true,
            EndpointDelayMilliseconds = delays,
            EndpointOutputLatencyMilliseconds = outputs,
        };
        Assert.Equal(EngineStartResult.Started, rig.Start());
        var snapshot = rig.Engine!.GetSnapshot();

        var expected = ExpectedExtras(buffers, os, calibrated, manual, SonicastEngine.MaximumEndpointDelayMilliseconds);
        for (var i = 0; i < count; i++)
        {
            Assert.Equal(expected[i], snapshot.Endpoints[i].SyncAddedDelayMilliseconds, FrameMs / 2);
        }

        Assert.Equal(0, snapshot.Endpoints.Min(e => e.SyncAddedDelayMilliseconds));
        // Every endpoint shares the same common target below its extra delay.
        var bases = snapshot.Endpoints.Select(e => e.TargetLatencyFrames - (int)Math.Round(e.SyncAddedDelayMilliseconds * Rate / 1000)).Distinct();
        Assert.Single(bases);
    }

    [Fact]
    public void ManualTrimOnOneEndpointKeepsAutomaticCompensationOnTheOthers()
    {
        using var rig = new EngineRig(0, new EngineOptions
        {
            Synchronize = true,
            EndpointDelayMilliseconds = new Dictionary<string, double> { [EngineRig.Id(0)] = 5 },
        });
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(0), bufferFrames: 960));
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(1), bufferFrames: 1440));
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(2), bufferFrames: 1920));
        Assert.Equal(EngineStartResult.Started, rig.Start());
        var extras = rig.Engine!.GetSnapshot().Endpoints.Select(e => e.SyncAddedDelayMilliseconds).ToArray();
        // Before L4 any manual delay disabled automatic compensation: 5, 0, 0.
        Assert.Equal([25.0, 10.0, 0.0], extras);
    }

    [Fact]
    public void LowLatencyUsesTheLowestStableTargetAndCapsAutomaticAlignment()
    {
        var calibration = new Dictionary<string, double> { [EngineRig.Id(1)] = 150 };
        var manual = new Dictionary<string, double> { [EngineRig.Id(0)] = 5 };
        var low = StartPair(SyncMode.LowLatency, calibration, manual);
        var synchronized = StartPair(SyncMode.Synchronized, calibration, manual);

        // Common target: largest device buffer (1440) + 20 ms margin, not max(60 ms default, buffer + 30 ms).
        Assert.Equal(1440 + 960, low.Endpoints[1].TargetLatencyFrames);
        Assert.Equal(2880, synchronized.Endpoints[1].TargetLatencyFrames);
        // Automatic alignment is capped at 20 ms in LowLatency (170 ms otherwise); the manual 5 ms trim still applies.
        Assert.Equal(25, low.Endpoints[0].SyncAddedDelayMilliseconds, 9);
        Assert.Equal(175, synchronized.Endpoints[0].SyncAddedDelayMilliseconds, 9);
        Assert.Equal(0, low.Endpoints[1].SyncAddedDelayMilliseconds);
        Assert.Null(low.AudioVideoOffsetMilliseconds);
        Assert.Null(synchronized.AudioVideoOffsetMilliseconds);
    }

    [Fact]
    public void LowLatencyTargetHoldsWithoutUnderrunInThePacketizedModel()
    {
        // LowLatency target = largest device buffer + 20 ms. 10 ms capture packets with ±0.5 ms jitter.
        // Regular 10 ms callbacks with a 20 ms buffer: 40 ms. Bursty 20–40 ms callbacks need a 40 ms buffer: 60 ms.
        var margin = SyncBudget.Frames(SyncBudget.LowLatencyMarginMilliseconds, Rate);
        var regular = BurstyCallbackLockTests.Run(minIntervalMs: 10, maxIntervalMs: 10, noteRequests: true, seed: 9,
            seconds: 60, target: 960 + margin);
        Assert.Equal(0, regular.Underruns + regular.Overruns);
        Assert.True(regular.LockedFraction > 0.95);
        var bursty = BurstyCallbackLockTests.Run(minIntervalMs: 20, maxIntervalMs: 40, noteRequests: true, seed: 9,
            seconds: 60, target: 1920 + margin);
        Assert.Equal(0, bursty.Underruns + bursty.Overruns);
        Assert.True(bursty.LockedFraction > 0.95);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void VideoSyncReportsTheSlowestPresentationWithHonestEvidence(bool calibrateAll, bool measured)
    {
        var calibration = new Dictionary<string, double> { [EngineRig.Id(1)] = 150 };
        if (calibrateAll)
        {
            calibration[EngineRig.Id(0)] = 12;
        }

        var measuredIds = measured ? calibration.Keys.ToHashSet() : [];
        var snapshot = StartPair(SyncMode.VideoSync, calibration, new Dictionary<string, double>(), waitForAudio: true,
            measuredIds);
        Assert.NotNull(snapshot.AudioVideoOffsetMilliseconds);
        Assert.Equal(snapshot.Endpoints.Max(e => e.PresentationLatencyMilliseconds!.Value), snapshot.AudioVideoOffsetMilliseconds!.Value, 9);
        // Calibrated only when every active endpoint has a physically measured output latency.
        Assert.Equal(calibrateAll && measured ? LatencyEvidence.Calibrated : LatencyEvidence.Estimated,
            snapshot.AudioVideoOffsetEvidence);
        Assert.NotEqual(LatencyEvidence.Measured, snapshot.AudioVideoOffsetEvidence);
        // VideoSync aligns exactly like Synchronized.
        Assert.Equal(calibrateAll ? 158 : 170, snapshot.Endpoints[0].SyncAddedDelayMilliseconds, 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LatencyBreakdownLabelsEveryStageAndSumsTheKnownOnes(bool measured)
    {
        var calibration = new Dictionary<string, double> { [EngineRig.Id(1)] = 150 };
        var snapshot = StartPair(SyncMode.Synchronized, calibration, new Dictionary<string, double>(), waitForAudio: true,
            measured ? calibration.Keys.ToHashSet() : []);
        foreach (var endpoint in snapshot.Endpoints)
        {
            Assert.Equal(new[] { "ring", "resampler", "limiter", "sync-offset", "device-buffer", "os-stream", "transport", "acoustic" },
                endpoint.Latency.Select(s => s.Stage));
            var limiter = endpoint.Latency.Single(s => s.Stage == "limiter");
            Assert.Equal(new LatencyComponent("limiter", 1.0, LatencyEvidence.Measured), limiter);
            Assert.Equal(endpoint.SyncAddedDelayMilliseconds, endpoint.Latency.Single(s => s.Stage == "sync-offset").Milliseconds!.Value, 9);
            Assert.Equal(endpoint.Latency.Where(s => s.Milliseconds.HasValue).Sum(s => s.Milliseconds!.Value),
                endpoint.PresentationLatencyMilliseconds!.Value, 9);
            Assert.All(endpoint.Latency, s => Assert.Equal(s.Evidence == LatencyEvidence.Unobservable, s.Milliseconds is null));
        }

        var plain = snapshot.Endpoints[0].Latency;
        Assert.Equal(LatencyEvidence.Estimated, plain.Single(s => s.Stage == "os-stream").Evidence);
        Assert.Equal(LatencyEvidence.Unobservable, plain.Single(s => s.Stage == "transport").Evidence);
        Assert.Equal(LatencyEvidence.Unobservable, plain.Single(s => s.Stage == "acoustic").Evidence);
        Assert.Equal(LatencyEvidence.Measured, plain.Single(s => s.Stage == "device-buffer").Evidence);
        var calibrated = snapshot.Endpoints[1].Latency.Single(s => s.Stage == "transport");
        // A user estimate is never shown as calibrated.
        var outputEvidence = measured ? LatencyEvidence.Calibrated : LatencyEvidence.Estimated;
        Assert.Equal(new LatencyComponent("transport", 150, outputEvidence), calibrated);
        Assert.Equal(outputEvidence, snapshot.Endpoints[1].Latency.Single(s => s.Stage == "acoustic").Evidence);
        // Without synchronization the limiter stage is still reported; it is the same delay on every endpoint.
        using var legacy = new EngineRig(1);
        Assert.Equal(EngineStartResult.Started, legacy.Start());
        Assert.Contains(new LatencyComponent("limiter", 1.0, LatencyEvidence.Measured), legacy.Engine!.GetSnapshot().Endpoints[0].Latency);
    }

    [Fact]
    public void PartialInitializationFailureReleasesTheStreamImmediately()
    {
        using var rig = new EngineRig(3, new EngineOptions { Synchronize = true });
        rig.Sinks[1].FailAfterOpenOnInitialize = true;
        Assert.Equal(EngineStartResult.Started, rig.Start());
        Assert.False(rig.Sinks[1].IsOpen);
        Assert.Equal(1, rig.Sinks[1].DisposeCount);
        Assert.True(rig.Sinks[0].IsOpen);
        rig.WaitAllAudible([rig.Sinks[0], rig.Sinks[2]]);
        Assert.Equal(PipelineState.Failed, rig.Engine!.GetSnapshot().Endpoints[1].State);
        Assert.Empty(rig.Engine.Stop());
        Assert.All(rig.Sinks, sink => Assert.Equal(1, sink.DisposeCount));
        Assert.Empty(rig.Engine.ShutdownErrors);
    }

    [Fact]
    public void FormatMismatchAfterOpenReleasesTheStreamImmediately()
    {
        using var rig = new EngineRig(2);
        rig.Sinks[0].ReportedSampleRateOverride = 44_100;
        Assert.Equal(EngineStartResult.Started, rig.Start());
        Assert.Equal(1, rig.Sinks[0].InitializeCount);
        Assert.Equal(1, rig.Sinks[0].DisposeCount);
        Assert.False(rig.Sinks[0].IsOpen);
        rig.WaitAllAudible([rig.Sinks[1]]);
        Assert.Equal(0, rig.Sinks[1].DisposeCount);
        Assert.Empty(rig.Engine!.Stop());
        Assert.All(rig.Sinks, sink => Assert.Equal(1, sink.DisposeCount));
    }

    [Fact]
    public void RecursiveRouteRejectionReleasesTheSinkWithoutOpeningIt()
    {
        using var rig = new EngineRig(2, new EngineOptions
        {
            SourceKind = SourceKind.EndpointLoopback,
            CapturedEndpointId = EngineRig.Id(0),
        });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        Assert.Equal(0, rig.Sinks[0].InitializeCount);
        Assert.Equal(1, rig.Sinks[0].DisposeCount);
        rig.WaitAllAudible([rig.Sinks[1]]);
        Assert.Empty(rig.Engine!.Stop());
        Assert.Equal(1, rig.Sinks[0].DisposeCount);
    }

    private static EngineSnapshot StartPair(SyncMode mode, Dictionary<string, double> calibration,
        Dictionary<string, double> manual, bool waitForAudio = false, HashSet<string>? measured = null)
    {
        using var rig = new EngineRig(0, new EngineOptions
        {
            Synchronize = true,
            SyncMode = mode,
            EndpointOutputLatencyMilliseconds = calibration,
            MeasuredOutputLatencyEndpointIds = measured ?? [],
            EndpointDelayMilliseconds = manual,
        });
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(0), bufferFrames: 960) { StreamLatency = 5 });
        rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(1), bufferFrames: 1440) { StreamLatency = 15 });
        Assert.Equal(EngineStartResult.Started, rig.Start());
        if (waitForAudio)
        {
            rig.WaitAllAudible();
        }

        return rig.Engine!.GetSnapshot();
    }

    // Independent restatement of the documented precedence.
    private static double[] ExpectedExtras(int[] buffers, double?[] os, double?[] calibrated, double[] manual, double cap)
    {
        var presentation = buffers.Select((b, i) => (b * 1000.0 / Rate) + (os[i] ?? 0) + (calibrated[i] ?? 0)).ToArray();
        var offsets = presentation.Select((a, i) => Math.Min(cap, presentation.Max() - a) + manual[i]).ToArray();
        return offsets.Select(o => Math.Round((o - offsets.Min()) * Rate / 1000) * 1000 / Rate).ToArray();
    }
}
