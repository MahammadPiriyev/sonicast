using Sonicast.Core.Diagnostics;
using Sonicast.Core.Synchronization;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>
/// Scenario matrix on the virtual-clock session model: the production ring, adaptive reader and controller with
/// independent simulated device clocks, and the production engine's alignment plan. Every number is SIMULATED
/// (virtual model), never a hardware measurement. Skew is the spread, in milliseconds, of the modelled source
/// position each live endpoint is presenting at the same instant.
/// </summary>
public sealed class SyncScenarioMatrixTests(ITestOutputHelper output)
{
    public static TheoryData<int> EndpointCounts => [2, 3, 5, 8, 10, 32, 64];

    [Theory]
    [MemberData(nameof(EndpointCounts))]
    public void MixedDevicesAtEveryEndpointCountStayAlignedAndBounded(int count)
    {
        var scenario = new VirtualScenario
        {
            Name = $"mixed-{count}",
            Endpoints = Enumerable.Range(0, count).Select(i => Mixed(i)).ToArray(),
            Seconds = count >= 32 ? 120 : 150,
            SettleSeconds = 70,
            Seed = count,
        };
        var result = Report(scenario);
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);
        Assert.Equal(0, result.Underruns + result.Overruns);
        Assert.Equal(0, result.DroppedFrames);
        Assert.InRange(result.PeakLagFraction, 0, 1.0);
        Assert.InRange(result.MaxCorrectionPpm, 0, 5000.0001);
    }

    [Fact]
    public void PositiveAndNegativeDriftExtremesWithSourceRunningFastOrSlow()
    {
        foreach (var sourcePpm in new[] { -150, 0, 150 })
        {
            var scenario = new VirtualScenario
            {
                Name = $"drift-extremes-source{sourcePpm:+0;-0;0}ppm",
                Endpoints = new[] { -300, 300, -100, 100, 0, 250, -250 }
                    .Select((ppm, i) => Mixed(i) with { DriftPpm = ppm }).ToArray(),
                SourcePpm = sourcePpm,
                Seed = 11,
            };
            var result = Report(scenario);
            AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);
            Assert.Equal(0, result.Underruns + result.Overruns);
            // The controller must offset each device's drift against the source: correction mean = source - device.
            for (int i = 0; i < result.MeanCorrectionPpm.Length; i++)
            {
                double expected = sourcePpm - scenario.Endpoints[i].DriftPpm;
                Assert.InRange(result.MeanCorrectionPpm[i], expected - 40, expected + 40);
            }
        }
    }

    [Fact]
    public void WiredFiveMillisecondsAgainstBluetoothTwoFiftyAreAlignedUsingTheCalibration()
    {
        var wired = new VirtualEndpoint { DriftPpm = 120, BufferFrames = 480, OsLatencyMs = 5 };
        var bluetooth = new VirtualEndpoint
        {
            DriftPpm = -200, BufferFrames = 2400, JitterMs = 4, OsLatencyMs = 15, OutputLatencyMs = 250,
        };
        var result = Report(new VirtualScenario { Name = "wired5-vs-bt250", Endpoints = [wired, bluetooth] });
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);
        // The wired endpoint carries the whole difference as software delay.
        var plan = VirtualSession.Plan(new VirtualScenario { Name = "plan", Endpoints = [wired, bluetooth] });
        Assert.Equal(0, plan.ExtraMs[1]);
        Assert.InRange(plan.ExtraMs[0], 250 + 15 + 50 - 10 - 5 - 1, 250 + 15 + 50 - 10 - 5 + 1);
    }

    [Fact]
    public void HeavyCallbackJitterOnBluetoothLikeEndpointsKeepsAlignment()
    {
        var endpoints = Enumerable.Range(0, 4).Select(i => new VirtualEndpoint
        {
            DriftPpm = (i * 170) - 250,
            BufferFrames = 3000,
            JitterMs = 8,
            OsLatencyMs = 10 + i,
            OutputLatencyMs = 160 + (i * 30),
        }).Append(new VirtualEndpoint { DriftPpm = 60, OsLatencyMs = 4 }).ToArray();
        var result = Report(new VirtualScenario { Name = "bt-jitter-8ms", Endpoints = endpoints, Seed = 21 });
        AssertAligned(result, p99: 1.0, max: 3.0, lockedAtLeast: 0.8);
        Assert.Equal(0, result.Underruns + result.Overruns);
    }

    [Fact]
    public void LoopbackSilenceThreeSecondsReprimesAllEndpointsAndRealigns()
    {
        var result = Report(EventScenario("loopback-silence-3s", gaps: [(45, 48)]));
        AssertRecovered(result);
        // Every reader starves exactly once (one episode, not one per callback).
        Assert.All(result.EndpointUnderruns, u => Assert.Equal(1, u));
        Assert.Equal(0, result.Overruns);
    }

    [Fact]
    public void SourcePauseAndResumeShortGapRealigns()
    {
        var result = Report(EventScenario("source-pause-0.4s", gaps: [(45, 45.4)]));
        AssertRecovered(result);
        Assert.Equal(0, result.Overruns);
    }

    [Fact]
    public void SourceTimelineJumpOfQuarterSecondIsSlewedAwayWithoutEndpointSkew()
    {
        // The capture delivers 250 ms of audio at once while every reader is playing: each reader's lag grows by
        // 250 ms (inside the headroom), so recovery is the bounded 5000 ppm slew, identical on all endpoints.
        var result = Report(EventScenario("source-jump-250ms", gaps: [], bursts: [(45, 250)]) with { Seconds = 260, SettleSeconds = 200 });
        AssertRecovered(result);
        Assert.Equal(0, result.Overruns + result.Underruns);
        Assert.All(result.FinalLagErrorMs, error => Assert.InRange(error, -25, 25));
    }

    [Fact]
    public void SourceTimelineJumpBeyondEveryReadersHeadroomOverrunsEachOnceAndRealigns()
    {
        var result = Report(EventScenario("source-jump-2.5s", gaps: [], bursts: [(45, 2500)]));
        AssertRecovered(result);
        Assert.All(result.EndpointOverruns, overruns => Assert.Equal(1, overruns));
        Assert.Equal(0, result.Underruns);
        Assert.All(result.FinalLagErrorMs, error => Assert.InRange(error, -25, 25));
    }

    [Fact]
    public void OneEndpointStallingForOverOneSecondOverrunsAloneAndOthersAreUnaffected()
    {
        var endpoints = Enumerable.Range(0, 5).Select(i => Mixed(i)).ToArray();
        endpoints[2] = endpoints[2] with { Stall = (45, 46.8) };
        var scenario = new VirtualScenario
        {
            Name = "endpoint-stall-1.8s", Endpoints = endpoints, Seconds = 200, SettleSeconds = 130, Seed = 31,
        };
        var result = Report(scenario);
        Assert.True(result.EndpointOverruns[2] >= 1, "the stalled endpoint must be lapped and resynchronised");
        Assert.All(new[] { 0, 1, 3, 4 }, i =>
        {
            Assert.Equal(0, result.EndpointOverruns[i]);
            Assert.Equal(0, result.EndpointUnderruns[i]);
        });
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.85);
    }

    [Fact]
    public void EndpointFailureMidRunLeavesTheSurvivorsAligned()
    {
        var endpoints = Enumerable.Range(0, 6).Select(i => Mixed(i)).ToArray();
        endpoints[1] = endpoints[1] with { FailAtSeconds = 60 };
        endpoints[4] = endpoints[4] with { FailAtSeconds = 80 };
        var result = Report(new VirtualScenario { Name = "endpoint-failure-x2", Endpoints = endpoints, Seed = 41 });
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);
        Assert.Equal(0, result.Underruns + result.Overruns);
        Assert.Equal(0, result.EndpointOverruns[0] + result.EndpointOverruns[2] + result.EndpointOverruns[3] + result.EndpointOverruns[5]);
    }

    [Fact]
    public void ManualTrimCorrectsAnUndeclaredCalibrationErrorOnTopOfAutomaticAlignment()
    {
        // The Bluetooth-like device has 20 ms more latency than its calibration says.
        VirtualEndpoint Wired(double trim) => new() { DriftPpm = 80, BufferFrames = 480, OsLatencyMs = 5, ManualTrimMs = trim };
        VirtualEndpoint Steady(double trim) => new() { DriftPpm = 10, BufferFrames = 960, OsLatencyMs = 6, ManualTrimMs = trim };
        var bluetooth = new VirtualEndpoint
        {
            DriftPpm = -140, BufferFrames = 2400, JitterMs = 3, OsLatencyMs = 15, OutputLatencyMs = 150,
            HiddenLatencyMs = 20,
        };
        var untrimmed = Report(new VirtualScenario { Name = "calibration-error-untrimmed", Endpoints = [Wired(0), bluetooth, Steady(0)] });
        // Modelled skew is the 20 ms calibration error (the wired path is 20 ms early), steady and bounded.
        Assert.InRange(untrimmed.P50, 19, 21);
        Assert.InRange(untrimmed.Max - untrimmed.P50, 0, 1);

        // Both early devices get the manual 20 ms residual trim on top of their automatic alignment.
        VirtualEndpoint[] trimmedSet = [Wired(20), bluetooth, Steady(20)];
        var trimmed = Report(new VirtualScenario { Name = "calibration-error-manual-trim-20ms", Endpoints = trimmedSet });
        AssertAligned(trimmed, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);
        var before = VirtualSession.Plan(new VirtualScenario { Name = "plan", Endpoints = [Wired(0), bluetooth, Steady(0)] });
        var after = VirtualSession.Plan(new VirtualScenario { Name = "plan", Endpoints = trimmedSet });
        // Manual trim is added to each endpoint's own automatic term; the automatic alignment of neither is lost.
        Assert.InRange(after.ExtraMs[0] - before.ExtraMs[0], 19.95, 20.05);
        Assert.InRange(after.ExtraMs[2] - before.ExtraMs[2], 19.95, 20.05);
        Assert.True(before.ExtraMs[0] > 100 && before.ExtraMs[2] > 100);
        Assert.Equal(0, after.ExtraMs[1]);
    }

    [Fact]
    public void LowLatencyAlignsWiredOutputsButDeliberatelyDoesNotDelayEveryoneForBluetooth()
    {
        VirtualEndpoint[] wired =
        [
            new() { DriftPpm = -90, BufferFrames = 480, OsLatencyMs = 4 },
            new() { DriftPpm = 140, BufferFrames = 720, OsLatencyMs = 6 },
            new() { DriftPpm = 20, BufferFrames = 960, OsLatencyMs = 8 },
        ];
        var wiredResult = Report(new VirtualScenario { Name = "lowlatency-wired", Endpoints = wired, Mode = SyncMode.LowLatency });
        AssertAligned(wiredResult, p99: 0.6, max: 2.5, lockedAtLeast: 0.85);
        Assert.Equal(0, wiredResult.Underruns + wiredResult.Overruns);

        var bluetooth = new VirtualEndpoint
        {
            DriftPpm = -60, BufferFrames = 2400, JitterMs = 3, OsLatencyMs = 15, OutputLatencyMs = 200,
        };
        VirtualEndpoint[] mixed = [wired[0], wired[1], bluetooth];
        var low = Report(new VirtualScenario { Name = "lowlatency-bluetooth200", Endpoints = mixed, Mode = SyncMode.LowLatency });
        var synchronized = Report(new VirtualScenario { Name = "synchronized-bluetooth200", Endpoints = mixed });
        AssertAligned(synchronized, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);

        // LowLatency caps each endpoint's automatic delay at 20 ms. The Bluetooth path (50 + 15 + 200 ms) exceeds the
        // fastest wired path (10 + 4 ms) by far more than the cap, so the unaligned remainder is the difference minus 20 ms.
        double bluetoothPath = (2400 * 1000.0 / VirtualSession.Rate) + 15 + 200;
        double fastestWired = (480 * 1000.0 / VirtualSession.Rate) + 4;
        double expectedSkew = bluetoothPath - fastestWired - SyncBudget.LowLatencyAutomaticAlignmentCapMilliseconds;
        Assert.InRange(low.P50, expectedSkew - 1.5, expectedSkew + 1.5);
        Assert.True(synchronized.P50 < 1);

        // Design consequence worth knowing: both wired outputs saturate the same cap, so while a slow endpoint is
        // present they keep their own 7 ms path difference (14 vs 21 ms) instead of being aligned to each other.
        var wiredOnly = Report(new VirtualScenario
        {
            Name = "lowlatency-bluetooth200-wired-subset", Endpoints = mixed, Mode = SyncMode.LowLatency,
            MeasureEndpoints = [0, 1],
        });
        Assert.InRange(wiredOnly.P50, 6, 8);

        // The benefit: wired outputs are delayed by at most the cap instead of the whole Bluetooth path.
        var planLow = VirtualSession.Plan(new VirtualScenario { Name = "p", Endpoints = mixed, Mode = SyncMode.LowLatency });
        var planSync = VirtualSession.Plan(new VirtualScenario { Name = "p", Endpoints = mixed });
        Assert.All(new[] { 0, 1 }, i =>
        {
            Assert.True(planLow.ExtraMs[i] <= SyncBudget.LowLatencyAutomaticAlignmentCapMilliseconds + 1e-9);
            Assert.True(planSync.ExtraMs[i] > 200);
        });
    }

    [Fact]
    public void VideoSyncReportsTheSlowestModelledPresentationWithTheRightEvidence()
    {
        var endpoints = new VirtualEndpoint[]
        {
            new() { DriftPpm = 70, BufferFrames = 480, OsLatencyMs = 5, OutputLatencyMs = 12 },
            new() { DriftPpm = -90, BufferFrames = 2400, JitterMs = 2, OsLatencyMs = 15, OutputLatencyMs = 180 },
        };
        var scenario = new VirtualScenario { Name = "videosync-calibrated", Endpoints = endpoints, Mode = SyncMode.VideoSync };
        var plan = VirtualSession.Plan(scenario, waitForAudio: true);
        Assert.Equal(LatencyEvidence.Calibrated, plan.AudioVideoEvidence);
        var result = VirtualSession.Run(scenario, plan);
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);
        output.WriteLine($"{result} | av_offset_reported_ms={plan.AudioVideoOffsetMs:F2} ({plan.AudioVideoEvidence}) " +
            $"modelled_capture_to_presentation_ms=[{string.Join(", ", result.LatencyMs.Select(l => l.ToString("F2")))}]");

        // Every endpoint presents the same source frame at the same time, so the modelled capture-to-presentation
        // latency is common to all of them and equals what the engine tells a media player to compensate.
        Assert.InRange(result.LatencyMs[0] - result.LatencyMs[1], -1, 1);
        Assert.InRange(plan.AudioVideoOffsetMs!.Value, result.LatencyMs.Max() - 1.5, result.LatencyMs.Max() + 1.5);

        var uncalibrated = scenario with
        {
            Name = "videosync-estimated",
            Endpoints = endpoints.Select(e => e with { OutputLatencyMs = 0 }).ToArray(),
        };
        var estimated = VirtualSession.Plan(uncalibrated, waitForAudio: true);
        Assert.Equal(LatencyEvidence.Estimated, estimated.AudioVideoEvidence);
        Assert.NotEqual(LatencyEvidence.Measured, estimated.AudioVideoEvidence);
    }

    [Fact]
    public void AcceleratedSixtyFiveMinuteRunAtTwoHundredPpmHasBoundedCorrectionAndNoDriftAccumulation()
    {
        // 65 min of virtual time (the requirement is at least 1 h); three devices at +200, -200 and -150 ppm,
        // the source at +50 ppm. 20 ms callbacks keep the event count reasonable.
        VirtualEndpoint Endpoint(int ppm, int os, double output) => new()
        {
            DriftPpm = ppm, BufferFrames = 1920, PeriodMs = 20, JitterMs = 2, OsLatencyMs = os, OutputLatencyMs = output,
        };
        var scenario = new VirtualScenario
        {
            Name = "long-run-65min",
            Endpoints = [Endpoint(200, 5, 0), Endpoint(-200, 12, 150), Endpoint(-150, 8, 40)],
            SourcePpm = 50,
            Seconds = 3900,
            SettleSeconds = 600,
            Seed = 99,
        };
        var result = Report(scenario);
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.95);
        Assert.Equal(0, result.Underruns + result.Overruns);
        Assert.Equal(0, result.DroppedFrames);
        Assert.InRange(result.MaxCorrectionPpm, 0, 1000);
        Assert.InRange(result.MaxBufferErrorMs, 0, 1.5);
        // No drift accumulation: the mean skew of the last quarter equals the first quarter's to within 0.1 ms.
        Assert.InRange(Math.Abs(result.MeanSkewByQuarter[3] - result.MeanSkewByQuarter[0]), 0, 0.1);
        Assert.All(result.MeanSkewByQuarter, q => Assert.InRange(q, 0, 0.25));
        for (int i = 0; i < 3; i++)
        {
            double expected = 50 - scenario.Endpoints[i].DriftPpm;
            Assert.InRange(result.MeanCorrectionPpm[i], expected - 20, expected + 20);
        }
    }

    [Fact]
    public void DevicesWithEqualBuffersButDifferentCallbackPeriodsDifferByThePeriodDifference()
    {
        // Characterization of a modelled limitation, not a desired behaviour. Both endpoints keep their device
        // buffer full after every write, so the first frame of a block is heard (buffer - request) later. The
        // alignment plan uses the buffer size only, so endpoints whose callbacks request different amounts end up
        // offset by that difference (here 20 ms - 10 ms). Update the expectation if alignment becomes request-aware.
        var equalPeriods = Report(new VirtualScenario
        {
            Name = "equal-buffer-equal-period",
            Endpoints = [new() { DriftPpm = 100, BufferFrames = 1920 }, new() { DriftPpm = -100, BufferFrames = 1920 }],
        });
        AssertAligned(equalPeriods, p99: 0.5, max: 2.0, lockedAtLeast: 0.9);

        var differentPeriods = Report(new VirtualScenario
        {
            Name = "equal-buffer-period-10-vs-20",
            Endpoints =
            [
                new() { DriftPpm = 100, BufferFrames = 1920 },
                new() { DriftPpm = -100, BufferFrames = 1920, PeriodMs = 20 },
            ],
        });
        Assert.InRange(differentPeriods.P50, 9, 11);
        Assert.InRange(differentPeriods.Max - differentPeriods.P50, 0, 1);
    }

    private VirtualResult Report(VirtualScenario scenario)
    {
        var plan = VirtualSession.Plan(scenario);
        var result = VirtualSession.Run(scenario, plan);
        output.WriteLine("SIMULATED (virtual model, not hardware) " + result);
        return result;
    }

    private static void AssertAligned(VirtualResult result, double p99, double max, double lockedAtLeast)
    {
        Assert.InRange(result.P99, 0, p99);
        Assert.InRange(result.Max, 0, max);
        Assert.True(result.LockedFraction >= lockedAtLeast, $"{result.Name}: locked fraction {result.LockedFraction:P1}");
    }

    private static void AssertRecovered(VirtualResult result)
    {
        AssertAligned(result, p99: 0.5, max: 2.0, lockedAtLeast: 0.85);
        Assert.InRange(result.LastExceedSeconds, 0, 100);
    }

    private static VirtualScenario EventScenario(string name, (double, double)[] gaps, (double, double)[]? bursts = null) => new()
    {
        Name = name,
        Endpoints = Enumerable.Range(0, 5).Select(i => Mixed(i)).ToArray(),
        SourceGaps = gaps,
        Bursts = bursts ?? [],
        Seconds = 200,
        SettleSeconds = 130,
        Seed = 51,
    };

    /// <summary>Deterministic device mix: wired, USB, Bluetooth-like and large-buffer endpoints, drift within +/-300 ppm.</summary>
    private static VirtualEndpoint Mixed(int i)
    {
        int drift = ((i * 137) % 601) - 300;
        return (i % 4) switch
        {
            0 => new VirtualEndpoint { DriftPpm = drift, BufferFrames = 960, OsLatencyMs = 4 },
            1 => new VirtualEndpoint { DriftPpm = drift, BufferFrames = 1440, JitterMs = 1, OsLatencyMs = 8 },
            2 => new VirtualEndpoint
            {
                DriftPpm = drift, BufferFrames = 2400, JitterMs = 6, OsLatencyMs = 15,
                OutputLatencyMs = 150 + ((i * 7) % 100),
            },
            _ => new VirtualEndpoint { DriftPpm = drift, BufferFrames = 1920, JitterMs = 2, OsLatencyMs = 10 },
        };
    }
}
