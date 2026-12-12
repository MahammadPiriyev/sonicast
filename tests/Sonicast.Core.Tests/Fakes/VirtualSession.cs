using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;
using Sonicast.Core.Tests.Synchronization;

namespace Sonicast.Core.Tests.Fakes;

/// <summary>One simulated output device. All times are virtual; none of this is a physical measurement.</summary>
internal sealed record VirtualEndpoint
{
    public int DriftPpm { get; init; }

    /// <summary>Device buffer in frames at 48 kHz; must cover the largest callback request.</summary>
    public int BufferFrames { get; init; } = 960;

    public double PeriodMs { get; init; } = 10;

    /// <summary>Uniform +/- jitter on each callback interval.</summary>
    public double JitterMs { get; init; }

    /// <summary>OS stream latency; reported to the engine as the estimate.</summary>
    public double OsLatencyMs { get; init; }

    /// <summary>Calibrated output latency told to the engine (transport, codec, DAC).</summary>
    public double OutputLatencyMs { get; init; }

    /// <summary>Real extra latency the engine was not told about (a calibration error).</summary>
    public double HiddenLatencyMs { get; init; }

    public double ManualTrimMs { get; init; }

    /// <summary>The device disappears at this virtual time.</summary>
    public double? FailAtSeconds { get; init; }

    /// <summary>The device stops requesting data in this window; it plays silence meanwhile.</summary>
    public (double From, double To)? Stall { get; init; }

    public double TrueDownstreamMs => OsLatencyMs + OutputLatencyMs + HiddenLatencyMs;
}

internal sealed record VirtualScenario
{
    public required string Name { get; init; }

    public required VirtualEndpoint[] Endpoints { get; init; }

    public SyncMode Mode { get; init; } = SyncMode.Synchronized;

    public int SourcePpm { get; init; } = 92;

    public double PacketJitterMs { get; init; } = 0.5;

    public double Seconds { get; init; } = 150;

    /// <summary>Metrics are collected from this time on (convergence is excluded and reported separately).</summary>
    public double SettleSeconds { get; init; } = 70;

    /// <summary>Intervals in which the capture delivers no packets (loopback silence or a source pause).</summary>
    public (double From, double To)[] SourceGaps { get; init; } = [];

    /// <summary>
    /// Source discontinuities: at the given time the capture delivers this much extra audio at once, so the source
    /// timeline jumps forward while the readers are still playing.
    /// </summary>
    public (double At, double Milliseconds)[] Bursts { get; init; } = [];

    /// <summary>When set, skew is measured over these endpoints only (the others are still simulated).</summary>
    public int[]? MeasureEndpoints { get; init; }

    public int Seed { get; init; } = 1;
}

internal sealed record EnginePlan(int[] TargetFrames, double[] ExtraMs, double[] PresentationMs, int RingCapacityFrames,
    double? AudioVideoOffsetMs, LatencyEvidence? AudioVideoEvidence);

internal sealed record VirtualResult(
    string Name,
    int Endpoints,
    double P50,
    double P95,
    double P99,
    double Max,
    double LockedFraction,
    long Underruns,
    long Overruns,
    long DroppedFrames,
    double PeakLagFraction,
    double LastExceedSeconds,
    double[] MeanSkewByQuarter,
    double[] LatencyMs,
    double MaxCorrectionPpm,
    double[] MeanCorrectionPpm,
    long[] EndpointOverruns,
    long[] EndpointUnderruns,
    double MaxBufferErrorMs,
    double[] FinalLagErrorMs)
{
    public override string ToString() =>
        $"{Name} n={Endpoints} skew_ms p50={P50:F3} p95={P95:F3} p99={P99:F3} max={Max:F3} locked={LockedFraction:P1} " +
        $"underruns={Underruns} overruns={Overruns} dropped_frames={DroppedFrames} peak_lag={PeakLagFraction:P0}_of_threshold " +
        $"last_skew>1ms_at={LastExceedSeconds:F1}s max_correction_ppm={MaxCorrectionPpm:F0} overruns_by_endpoint=[{string.Join(",", EndpointOverruns)}] final_lag_error_ms=[{string.Join(",", FinalLagErrorMs.Select(x => x.ToString("F0")))}]";
}

/// <summary>
/// Virtual-clock model of a synchronized session: the production ring, adaptive reader and controller driven by
/// independent device clocks, plus the production engine only to obtain its alignment plan. Time is virtual,
/// so hours run in seconds. Presentation time is modelled, not measured on hardware.
/// </summary>
internal static class VirtualSession
{
    public const int Rate = 48_000;
    private const double LimiterMs = 1.0;
    private const int PacketFrames = 480;

    /// <summary>Starts the real engine over fake sinks only to read the alignment it chooses.</summary>
    public static EnginePlan Plan(VirtualScenario scenario, bool waitForAudio = false)
    {
        var delays = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var outputs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var rig = new EngineRig(0);
        for (var i = 0; i < scenario.Endpoints.Length; i++)
        {
            var e = scenario.Endpoints[i];
            rig.Sinks.Add(new FakeRenderSink(EngineRig.Id(i), bufferFrames: e.BufferFrames,
                periodMilliseconds: (int)e.PeriodMs) { StreamLatency = e.OsLatencyMs > 0 ? e.OsLatencyMs : null });
            if (e.ManualTrimMs > 0)
            {
                delays[EngineRig.Id(i)] = e.ManualTrimMs;
            }

            if (e.OutputLatencyMs > 0)
            {
                outputs[EngineRig.Id(i)] = e.OutputLatencyMs;
            }
        }

        rig.Options = new EngineOptions
        {
            Synchronize = true,
            SyncMode = scenario.Mode,
            EndpointDelayMilliseconds = delays,
            EndpointOutputLatencyMilliseconds = outputs,
            // The model knows each output latency exactly, so it stands in for a physical measurement.
            MeasuredOutputLatencyEndpointIds = outputs.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
        Assert.Equal(EngineStartResult.Started, rig.Start());
        if (waitForAudio)
        {
            rig.WaitAllAudible();
        }

        var snapshot = rig.Engine!.GetSnapshot();
        Assert.All(snapshot.Endpoints, endpoint => Assert.NotEqual(PipelineState.Failed, endpoint.State));
        return new EnginePlan(
            snapshot.Endpoints.Select(e => e.TargetLatencyFrames).ToArray(),
            snapshot.Endpoints.Select(e => e.SyncAddedDelayMilliseconds).ToArray(),
            snapshot.Endpoints.Select(e => e.PresentationLatencyMilliseconds ?? double.NaN).ToArray(),
            snapshot.RingCapacityFrames,
            snapshot.AudioVideoOffsetMilliseconds,
            snapshot.AudioVideoOffsetEvidence);
    }

    public static VirtualResult Run(VirtualScenario scenario, EnginePlan plan)
    {
        int n = scenario.Endpoints.Length;
        var random = new Random(scenario.Seed);
        var ring = new BroadcastRing(1, plan.RingCapacityFrames);
        double captureRate = Rate * (1 + (scenario.SourcePpm / 1e6));
        var readers = new RingReader[n];
        var syncs = new EndpointSynchronizer[n];
        var devRate = new double[n];
        var next = new double[n];
        var last = new double[n];
        var debt = new double[n];
        var ratio = new double[n];
        var nextControl = new double[n];
        var nextObserve = new double[n];
        var processed = new long[n];
        var cursor = new double[n];
        var presentedAt = new double[n];
        var valid = new bool[n];
        var alive = new bool[n];
        var lastUnder = new long[n];
        var lastOver = new long[n];
        var correctionSum = new double[n];
        var correctionCount = new long[n];
        var blocks = new float[n][];
        var latencySum = new double[n];
        var latencyCount = new long[n];
        double maxCorrection = 0, maxBufferError = 0;
        long peakLag = 0;
        for (int i = 0; i < n; i++)
        {
            var e = scenario.Endpoints[i];
            readers[i] = ring.CreateReader(plan.TargetFrames[i]);
            syncs[i] = new EndpointSynchronizer(Rate, plan.TargetFrames[i]);
            devRate[i] = Rate * (1 + (e.DriftPpm / 1e6));
            next[i] = 0.003 + (i * 0.0013 % (e.PeriodMs / 1000));
            last[i] = 0;
            ratio[i] = 1;
            alive[i] = true;
            blocks[i] = new float[e.BufferFrames];
            if (e.BufferFrames < e.PeriodMs * Rate / 1000)
            {
                throw new ArgumentException($"{scenario.Name}: endpoint {i} buffer is smaller than its nominal request.");
            }
        }

        var packet = new float[PacketFrames];
        long packets = 0;
        double captureAt = 0.010;
        CaptureTiming? published = null;
        double sampleAt = 0.1;
        var burstDone = new bool[scenario.Bursts.Length];
        var skew = new List<double>();
        var quarter = new double[4];
        var quarterCount = new long[4];
        int locked = 0, lockSamples = 0;
        double lastExceed = 0;
        var presented = new double[n];
        double steadySpan = scenario.Seconds - scenario.SettleSeconds;

        while (true)
        {
            int e = -1;
            double when = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                if (alive[i] && next[i] < when)
                {
                    when = next[i];
                    e = i;
                }
            }

            double bound = Math.Min(captureAt, sampleAt);
            if (bound <= when)
            {
                if (captureAt <= sampleAt)
                {
                    bool gap = false;
                    for (int g = 0; g < scenario.SourceGaps.Length; g++)
                    {
                        var (from, to) = scenario.SourceGaps[g];
                        gap |= captureAt >= from && captureAt < to;
                    }

                    if (!gap)
                    {
                        for (int g = 0; g < scenario.Bursts.Length; g++)
                        {
                            if (!burstDone[g] && captureAt >= scenario.Bursts[g].At)
                            {
                                burstDone[g] = true;
                                long extra = (long)(scenario.Bursts[g].Milliseconds * captureRate / 1000 / PacketFrames);
                                for (long m = 0; m < extra; m++)
                                {
                                    ring.Write(packet);
                                }
                            }
                        }

                        ring.Write(packet);
                        published = new CaptureTiming(ring.FramesWritten, EndpointSynchronizerTests.Ticks(captureAt));
                    }

                    packets++;
                    captureAt = (((packets + 1) * PacketFrames) / captureRate) +
                        ((random.NextDouble() - 0.5) * 2 * scenario.PacketJitterMs / 1000);
                    continue;
                }

                // Measurement: the source position each live, playing endpoint is presenting right now.
                double t = sampleAt;
                if (t > scenario.Seconds)
                {
                    break;
                }

                int count = 0;
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                for (int i = 0; i < n; i++)
                {
                    if (!alive[i] || !valid[i] || (scenario.MeasureEndpoints is { } only && !only.Contains(i)))
                    {
                        continue;
                    }

                    double p = cursor[i] + ((t - presentedAt[i]) * devRate[i] * ratio[i]);
                    presented[i] = p;
                    lo = Math.Min(lo, p);
                    hi = Math.Max(hi, p);
                    count++;
                }

                for (int i = 0; i < n; i++)
                {
                    peakLag = Math.Max(peakLag, readers[i].AvailableFrames);
                }

                if (t >= scenario.SettleSeconds && count >= 2)
                {
                    double spread = (hi - lo) * 1000 / Rate;
                    skew.Add(spread);
                    int q = Math.Min(3, (int)((t - scenario.SettleSeconds) / steadySpan * 4));
                    quarter[q] += spread;
                    quarterCount[q]++;
                    if (spread > 1)
                    {
                        lastExceed = t;
                    }

                    long now = EndpointSynchronizerTests.Ticks(t);
                    for (int i = 0; i < n; i++)
                    {
                        if (alive[i])
                        {
                            lockSamples++;
                            var snap = syncs[i].GetSnapshot(now);
                            locked += snap.State == EndpointSyncState.SoftwareLocked ? 1 : 0;
                            maxBufferError = Math.Max(maxBufferError, Math.Abs(snap.BufferErrorFrames) * 1000 / Rate);
                        }
                    }
                }

                sampleAt += 0.1;
                continue;
            }

            // Device callback for endpoint e at virtual time `when`.
            var ep = scenario.Endpoints[e];
            if (ep.FailAtSeconds is { } failAt && when >= failAt)
            {
                alive[e] = false;
                continue;
            }

            if (ep.Stall is { } stall && when >= stall.From && when < stall.To)
            {
                next[e] = stall.To;
                valid[e] = false;
                continue;
            }

            debt[e] += (when - last[e]) * devRate[e];
            last[e] = when;
            // A device that was not serviced plays silence; it can only ask for one buffer of audio.
            debt[e] = Math.Min(debt[e], ep.BufferFrames + 1.0);
            int request = Math.Clamp((int)debt[e], 1, ep.BufferFrames);
            debt[e] -= request;

            long ticks = EndpointSynchronizerTests.Ticks(when);
            var reader = readers[e];
            var sync = syncs[e];
            sync.NoteRequestFrames(request);
            if (when >= nextControl[e])
            {
                double fill = CaptureTimeline.EstimateBufferedFrames(published, reader.NextReadPositionFrames,
                    reader.AvailableFrames, ring.CapacityFrames, reader.IsPlaying, Rate, ticks);
                ratio[e] = sync.Update(fill, processed[e] / (double)Rate, reader.IsPlaying, ticks);
                processed[e] = 0;
                nextControl[e] = when + 0.1;
                if (when >= scenario.SettleSeconds)
                {
                    double ppm = (ratio[e] - 1) * 1e6;
                    maxCorrection = Math.Max(maxCorrection, Math.Abs(ppm));
                    correctionSum[e] += ppm;
                    correctionCount[e]++;
                }
            }

            double startCursor = reader.NextReadPositionFrames;
            bool playing = reader.IsPlaying;
            int real = reader.ReadAdaptive(blocks[e].AsSpan(0, request), ratio[e]);
            processed[e] += request;
            valid[e] = playing && real == request;
            if (valid[e])
            {
                cursor[e] = startCursor;
                // The device queue before this write holds buffer - request frames; the limiter adds its fixed delay.
                presentedAt[e] = when + ((ep.BufferFrames - request) / devRate[e]) + (ep.TrueDownstreamMs / 1000) +
                    (LimiterMs / 1000);
                if (when >= scenario.SettleSeconds)
                {
                    // Capture-to-presentation latency of the first frame of the block (nominal capture clock).
                    latencySum[e] += (presentedAt[e] - (startCursor / captureRate)) * 1000;
                    latencyCount[e]++;
                }
            }

            if (reader.UnderrunCount != lastUnder[e] || reader.OverrunCount != lastOver[e])
            {
                sync.ResetQueue();
                nextControl[e] = when;
                ratio[e] = 1;
                lastUnder[e] = reader.UnderrunCount;
                lastOver[e] = reader.OverrunCount;
            }

            if (when >= nextObserve[e])
            {
                long devicePosition = (long)(when * devRate[e]);
                sync.Observe(new RenderTiming(devicePosition, ticks), ticks);
                nextObserve[e] = when + 0.25;
            }

            next[e] = when + ((ep.PeriodMs + ((random.NextDouble() - 0.5) * 2 * ep.JitterMs)) / 1000);
        }

        skew.Sort();
        double Pct(double f) => skew.Count == 0 ? double.NaN : skew[Math.Max(0, (int)Math.Ceiling(skew.Count * f) - 1)];
        var mean = new double[4];
        for (int q = 0; q < 4; q++)
        {
            mean[q] = quarterCount[q] == 0 ? double.NaN : quarter[q] / quarterCount[q];
        }

        return new VirtualResult(
            scenario.Name,
            n,
            Pct(0.50),
            Pct(0.95),
            Pct(0.99),
            skew.Count == 0 ? double.NaN : skew[^1],
            lockSamples == 0 ? double.NaN : locked / (double)lockSamples,
            readers.Sum(r => r.UnderrunCount),
            readers.Sum(r => r.OverrunCount),
            readers.Sum(r => r.DroppedFrames),
            peakLag / (double)ring.OverrunThresholdFrames,
            lastExceed,
            mean,
            latencySum.Select((s, i) => latencyCount[i] == 0 ? double.NaN : s / latencyCount[i]).ToArray(),
            maxCorrection,
            correctionSum.Select((s, i) => correctionCount[i] == 0 ? double.NaN : s / correctionCount[i]).ToArray(),
            readers.Select(r => r.OverrunCount).ToArray(),
            readers.Select(r => r.UnderrunCount).ToArray(),
            maxBufferError,
            Enumerable.Range(0, n).Select(i => (readers[i].AvailableFrames - plan.TargetFrames[i]) * 1000.0 / Rate).ToArray());
    }
}
