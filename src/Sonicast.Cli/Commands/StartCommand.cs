using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Sonicast.Core.Audio;
using Sonicast.Core.Capture;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Diagnostics;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;
using Sonicast.Audio.Windows;

namespace Sonicast.Cli.Commands;

internal static class StartCommand
{
    private const double DefaultToneSeconds = 10;

    public static int Run(ParsedArgs args, WindowsAudioBackend backend)
    {
        var sourceText = args.Single("source") ?? throw new UsageException("--source is required (tone, process, app:<pid|name>, or endpoint:<e>).");
        var targetTokens = args.Values("targets");
        var duration = args.Number("duration", 0.1, 7 * 24 * 3600);
        var beep = args.Has("beep");
        var beepIntervalMs = args.Number("beep-interval-ms", 100, 10000);
        var beepMs = args.Number("beep-ms", 5, 500);
        // A beep is easier to time by ear at 1 kHz; an explicit --frequency still wins.
        var frequency = args.Number("frequency", 20, 20000) ?? (beep ? 1000 : 440);
        var amplitude = args.Number("amplitude", 0.001, ToneSource.MaxAmplitude) ?? ToneSource.DefaultAmplitude;
        var latencyMs = args.Number("latency-ms", 20, 1000) ?? 60;
        var statsSeconds = args.Number("stats", 0, 3600) ?? 2;
        var allowNative = args.Has("allow-native");
        var volumeTokens = args.Values("volume");
        var synchronization = SyncCommandOptions.Parse(args);
        args.RejectUnknownOptions();
        if (args.Positionals.Count > 0)
        {
            throw new UsageException($"Unexpected argument '{args.Positionals[0]}'. Targets go after --targets.");
        }

        if (targetTokens.Count == 0)
        {
            throw new UsageException("--targets needs at least one endpoint.");
        }

        var resolver = new EndpointResolver(backend.Endpoints);

        // Source mode.
        SourceKind kind;
        EndpointInfo? sourceEndpoint = null;
        uint appProcessId = 0;
        if (sourceText.Equals("tone", StringComparison.OrdinalIgnoreCase))
        {
            kind = SourceKind.Tone;
        }
        else if (sourceText.Equals("process", StringComparison.OrdinalIgnoreCase))
        {
            kind = SourceKind.ProcessLoopback;
        }
        else if (sourceText.StartsWith(AppSourceSpec.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            kind = SourceKind.ApplicationLoopback;
            if (!AppSourceSpec.TryResolve(sourceText[AppSourceSpec.Prefix.Length..], out appProcessId, out var appError))
            {
                Console.Error.WriteLine("error: source: " + appError);
                return ExitCodes.InvalidRouting;
            }
        }
        else if (sourceText.StartsWith("endpoint:", StringComparison.OrdinalIgnoreCase))
        {
            kind = SourceKind.EndpointLoopback;
            if (!resolver.TryResolve(sourceText["endpoint:".Length..], out sourceEndpoint, out var sourceError))
            {
                Console.Error.WriteLine("error: source: " + sourceError);
                return ExitCodes.InvalidRouting;
            }
        }
        else
        {
            throw new UsageException($"Unknown source '{sourceText}'. Use tone, process, app:<pid|name>, or endpoint:<e>.");
        }

        if (allowNative && kind is not (SourceKind.ProcessLoopback or SourceKind.ApplicationLoopback))
        {
            throw new UsageException("--allow-native only applies to --source process or --source app:<pid|name>.");
        }

        if (kind != SourceKind.Tone && (args.Has("frequency") || args.Has("amplitude") || beep))
        {
            throw new UsageException("--frequency/--amplitude/--beep only apply to --source tone.");
        }

        if (!beep && (beepIntervalMs is not null || beepMs is not null))
        {
            throw new UsageException("--beep-interval-ms/--beep-ms require --beep.");
        }

        TimeSpan? beepInterval = beep ? TimeSpan.FromMilliseconds(beepIntervalMs ?? ToneSource.DefaultBeepInterval.TotalMilliseconds) : null;
        TimeSpan? beepLength = beep ? TimeSpan.FromMilliseconds(beepMs ?? ToneSource.DefaultBeepLength.TotalMilliseconds) : null;
        if (beepInterval is { } bi && beepLength is { } bl && bl >= bi)
        {
            throw new UsageException("--beep-ms must be shorter than --beep-interval-ms.");
        }

        // Targets (exact IDs; duplicates are detected by the validator after resolution).
        var targetIds = new List<string>();
        var resolveErrors = new List<string>();
        foreach (var token in targetTokens)
        {
            if (resolver.TryResolve(token, out var t, out var err))
            {
                targetIds.Add(t.Id);
            }
            else
            {
                resolveErrors.Add($"target '{token}': {err}");
            }
        }

        var gains = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in volumeTokens)
        {
            var eq = v.LastIndexOf('=');
            if (eq <= 0 || !float.TryParse(v[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var g) || !(g is >= 0f and <= 1f))
            {
                throw new UsageException($"--volume '{v}' must look like <endpoint>=<0..1>.");
            }

            if (!resolver.TryResolve(v[..eq], out var ve, out var verr))
            {
                resolveErrors.Add($"volume '{v}': {verr}");
                continue;
            }

            gains[ve.Id] = g;
        }

        var decision = RoutingValidator.Validate(new RoutingRequest(kind, sourceEndpoint?.Id, targetIds, allowNative, resolver.All));
        foreach (var w in decision.Warnings)
        {
            Console.WriteLine("WARNING: " + w);
        }

        if (resolveErrors.Count > 0 || !decision.IsValid)
        {
            foreach (var e in resolveErrors)
            {
                Console.Error.WriteLine("error: " + e);
            }

            foreach (var e in decision.Errors)
            {
                Console.Error.WriteLine("error: " + e);
            }

            Console.Error.WriteLine("Rejected before any audio started (exit code 2).");
            return ExitCodes.InvalidRouting;
        }

        foreach (var id in gains.Keys)
        {
            if (!targetIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                throw new UsageException("--volume refers to an endpoint that is not a target.");
            }
        }

        var calibrationStore = synchronization.Profile is null ? null : CalibrationStore.ForCurrentUser();
        var now = DateTimeOffset.UtcNow;
        var endpointDelays = synchronization.Resolve(resolver, decision.Targets, calibrationStore,
            now, message => Console.WriteLine("WARNING: " + message));
        var outputLatencies = synchronization.ResolveOutputLatencies(decision.Targets, calibrationStore, now);
        var measuredOutputLatencies = synchronization.ResolveMeasuredOutputLatencyIds(decision.Targets, calibrationStore, now);

        if (synchronization.Enabled)
        {
            Console.WriteLine("Synchronization is enabled for Sonicast-managed streams only. Buffer/clock status is not proof of acoustic alignment.");
            Console.WriteLine($"Sync mode: {ModeName(synchronization.Mode)}.");
            if (kind != SourceKind.Tone)
            {
                Console.WriteLine("Mirror Mode: the original Windows playback is outside Sonicast and cannot be delayed.");
            }
        }

        using var instance = EngineSessionLease.TryAcquire();
        if (instance is null)
        {
            Console.Error.WriteLine("error: another Sonicast engine is already running in this session (rule R7).");
            return ExitCodes.AlreadyRunning;
        }

        if (kind == SourceKind.Tone)
        {
            duration ??= DefaultToneSeconds;
        }

        var renderSinks = new List<WasapiRenderSink>();
        using var engine = CreateEngine(backend, kind, allowNative, sourceEndpoint, appProcessId, decision, gains, latencyMs, frequency,
            (float)amplitude, beepInterval, beepLength, synchronization, endpointDelays, outputLatencies, measuredOutputLatencies, renderSinks);
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            if (cancel.IsCancellationRequested)
            {
                e.Cancel = false; // second Ctrl+C: let the process terminate immediately
                return;
            }

            e.Cancel = true; // first Ctrl+C: graceful stop by the control loop
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            return RunEngine(backend, engine, decision, duration, statsSeconds, synchronization.Mode, renderSinks, cancel.Token);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>
    /// Creates the source, sinks and engine. Ownership of the source and sinks passes to the engine; if anything
    /// throws before the engine exists, everything created so far is disposed here.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership transfers to SonicastEngine; the catch block disposes everything on failure.")]
    private static SonicastEngine CreateEngine(
        WindowsAudioBackend backend,
        SourceKind kind,
        bool allowNative,
        EndpointInfo? sourceEndpoint,
        uint appProcessId,
        RoutingDecision decision,
        Dictionary<string, float> gains,
        double latencyMs,
        double frequency,
        float amplitude,
        TimeSpan? beepInterval,
        TimeSpan? beepLength,
        SyncCommandOptions synchronization,
        IReadOnlyDictionary<string, double> endpointDelays,
        IReadOnlyDictionary<string, double> outputLatencies,
        IReadOnlySet<string> measuredOutputLatencies,
        List<WasapiRenderSink> renderSinks)
    {
        // The low-latency render path is opt in, per endpoint, and only with --sync --mode low-latency.
        var lowLatency = synchronization.Enabled && synchronization.Mode == SyncMode.LowLatency;
        var sinks = new List<IRenderSink>(decision.Targets.Count);
        IAudioSource? source = null;
        try
        {
            foreach (var t in decision.Targets)
            {
                var sink = backend.CreateRenderSink(t, lowLatency);
                renderSinks.Add(sink);
                sinks.Add(sink);
            }

            if (kind == SourceKind.Tone)
            {
                // Paced like a capture device (fixed 10 ms blocks) by a high-resolution timer, not by timer-tick bursts.
                source = new ToneSource(frequency, amplitude, 48000, 2, beepInterval, beepLength,
                    () => new HighResolutionProducerTimer());
            }
            else if (kind == SourceKind.ProcessLoopback)
            {
                source = backend.CreateProcessLoopback();
            }
            else if (kind == SourceKind.ApplicationLoopback)
            {
                source = backend.CreateApplicationLoopback(appProcessId);
            }
            else
            {
                source = backend.CreateEndpointLoopback(sourceEndpoint!);
            }

            return new SonicastEngine(source, sinks, new EngineOptions
            {
                SourceKind = kind,
                CapturedEndpointId = sourceEndpoint?.Id,
                AllowNative = allowNative,
                TargetLatencyMilliseconds = latencyMs,
                Gains = gains,
                Synchronize = synchronization.Enabled,
                SyncMode = synchronization.Mode,
                EndpointDelayMilliseconds = endpointDelays,
                EndpointOutputLatencyMilliseconds = outputLatencies,
                MeasuredOutputLatencyEndpointIds = measuredOutputLatencies,
            });
        }
        catch
        {
            source?.Dispose();
            foreach (var sink in sinks)
            {
                sink.Dispose();
            }

            throw;
        }
    }

    private static int RunEngine(
        WindowsAudioBackend backend,
        SonicastEngine engine,
        RoutingDecision decision,
        double? duration,
        double statsSeconds,
        SyncMode mode,
        IReadOnlyList<WasapiRenderSink> renderSinks,
        CancellationToken cancel)
    {
        Console.WriteLine($"Sonicast start: source = {engine.GetSnapshot().Source}; {decision.Targets.Count} target(s).");
        if (decision.SourceEndpoint is { } se)
        {
            Console.WriteLine($"  captured endpoint (never a target, R1): {se.FriendlyName} [{EndpointSelector.ShortId(se.Id)}]");
        }

        foreach (var t in decision.Targets)
        {
            Console.WriteLine($"  target: {t.FriendlyName} [{EndpointSelector.ShortId(t.Id)}]{(t.IsNative ? " (native: Windows default output)" : string.Empty)}");
        }

        var events = new ConcurrentQueue<(bool DefaultChanged, string? StateId, EndpointState State)>();
        // Notifications arrive on a COM thread; only enqueue there (no Core Audio calls in the callback).
        using var notifications = backend.WatchEndpoints();
        notifications.DefaultRenderEndpointChanged += _ => events.Enqueue((true, null, EndpointState.Unknown));
        notifications.EndpointStateChanged += (id, state) => events.Enqueue((false, id, state));

        var result = engine.Start();
        var snapshot = engine.GetSnapshot();
        PrintStartup(snapshot);
        PrintLowLatency(renderSinks);
        if (result != EngineStartResult.Started)
        {
            var hungAtStart = engine.Stop();
            ReportHung(hungAtStart);
            ReportShutdownErrors(snapshot);
            Console.Error.WriteLine(result == EngineStartResult.CaptureFailed
                ? $"error: source failed: {snapshot.SourceFault}"
                : "error: no target endpoint could be opened and started.");
            return result == EngineStartResult.CaptureFailed ? ExitCodes.CaptureFailure : ExitCodes.NoUsableEndpoint;
        }

        // R5: close the gap between the validation snapshot and notification registration (review M2).
        ApplyNativeRule(backend, engine, announce: false);
        if (snapshot.CaptureFormat is { Channels: > 2 } cf)
        {
            Console.WriteLine($"WARNING: the source has {cf.Channels} channels; the current mapper uses only front left/right " +
                              "(centre, LFE and surround channels are dropped on stereo targets).");
        }

        Console.WriteLine(duration is { } d
            ? $"Playing for {d:0.#} s. Press Ctrl+C to stop earlier."
            : "Playing. Press Ctrl+C to stop.");

        var clock = Stopwatch.StartNew();
        var nextStats = statsSeconds > 0 ? statsSeconds : double.MaxValue;
        var exitCode = ExitCodes.Ok;
        while (!cancel.IsCancellationRequested)
        {
            cancel.WaitHandle.WaitOne(100);
            while (events.TryDequeue(out var ev))
            {
                if (ev.DefaultChanged)
                {
                    ApplyNativeRule(backend, engine, announce: true);
                }
                else if (ev.StateId is not null && decision.Targets.Any(t => string.Equals(t.Id, ev.StateId, StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"[event] target [{EndpointSelector.ShortId(ev.StateId)}] is now {ev.State}; its pipeline will fault and the others continue.");
                }
            }

            var elapsed = clock.Elapsed.TotalSeconds;
            if (elapsed >= nextStats)
            {
                nextStats += statsSeconds;
                PrintStats(engine.GetSnapshot(), mode);
            }

            if (engine.IsDead)
            {
                var s = engine.GetSnapshot();
                Console.Error.WriteLine(s.SourceFault is not null
                    ? $"error: source stopped: {s.SourceFault}"
                    : "error: every target pipeline has stopped.");
                exitCode = s.SourceFault is not null ? ExitCodes.CaptureFailure : ExitCodes.NoUsableEndpoint;
                break;
            }

            if (duration is { } limit && elapsed >= limit)
            {
                break;
            }
        }

        Console.WriteLine(cancel.IsCancellationRequested ? "Stopping (Ctrl+C)..." : "Stopping...");
        var hung = engine.Stop();
        var final = engine.GetSnapshot();
        PrintStats(final, mode, final: true);
        ReportHung(hung);
        ReportShutdownErrors(final);
        if (exitCode == ExitCodes.Ok && final.SourceFault is { } lateFault)
        {
            Console.Error.WriteLine($"error: source stopped: {lateFault}");
            exitCode = ExitCodes.CaptureFailure;
        }

        Console.WriteLine("Stopped.");
        return exitCode;
    }

    /// <summary>
    /// Re-reads the Console and Multimedia default render endpoints on the control thread (never in the COM
    /// callback) and mutes/unmutes targets accordingly (R5, D-010).
    /// </summary>
    private static void ApplyNativeRule(WindowsAudioBackend backend, SonicastEngine engine, bool announce)
    {
        // Only the two role defaults are queried. On a failed query the previous mute state is kept: treating a
        // transient failure as "no native endpoint" would unmute and duplicate playback (review L-B).
        if (!backend.TryGetNativeRenderEndpointIds(out var native))
        {
            Console.WriteLine("[R5] warning: could not read the Windows default outputs; keeping the current mute state.");
            return;
        }

        var changed = engine.OnNativeEndpointsChanged(native.ToArray());
        foreach (var p in engine.Pipelines)
        {
            if (changed.Contains(p.EndpointId))
            {
                Console.WriteLine(p.IsMutedNative
                    ? $"[R5] target [{EndpointSelector.ShortId(p.EndpointId)}] is now a Windows default output: MUTED to avoid duplicated playback (D-010)."
                    : $"[R5] target [{EndpointSelector.ShortId(p.EndpointId)}] is no longer a Windows default output: unmuted.");
            }
        }

        if (announce && changed.Count == 0)
        {
            Console.WriteLine("[event] Windows default output changed; no target affected.");
        }
    }

    private static void ReportHung(IReadOnlyList<string> hung)
    {
        foreach (var id in hung)
        {
            Console.Error.WriteLine($"warning: render thread for [{EndpointSelector.ShortId(id)}] did not stop in time; its device client was left open until exit.");
        }
    }

    private static void ReportShutdownErrors(EngineSnapshot snapshot)
    {
        foreach (var error in snapshot.ShutdownErrors)
        {
            Console.Error.WriteLine($"warning: {error}");
        }
    }

    private static void PrintStartup(EngineSnapshot s)
    {
        Console.WriteLine($"Capture format: {s.CaptureFormat?.ToString() ?? "-"}; ring {s.RingCapacityFrames} frames.");
        Console.WriteLine($"Endpoints: selected {s.SelectedEndpoints}, initialized {s.InitializedEndpoints}, failed {s.FailedEndpoints}.");
        foreach (var e in s.Endpoints)
        {
            Console.WriteLine(e.State == PipelineState.Failed
                ? $"  FAILED  {e.DisplayName}: {e.Error}"
                : $"  ok      {e.DisplayName}: render {e.RenderFormat}, buffer {e.BufferFrames} frames, ring target {e.TargetLatencyFrames} frames, stream latency {Ms(e.EstimatedStreamLatencyMs)} (estimated, OS-reported)");
        }
    }

    private static void PrintStats(EngineSnapshot s, SyncMode mode, bool final = false)
    {
        var header = final ? "Final diagnostics" : "Diagnostics";
        Console.WriteLine($"{header} @ {s.Elapsed.TotalSeconds:0.0} s (measured software time): source frames {s.FramesCaptured}, ring written {s.RingFramesWritten}, " +
                          $"source drift vs QPC {Ppm(s.EstimatedSourceDriftPpm)} (estimated); endpoints ok {s.Endpoints.Count(e => e.State is PipelineState.Ready or PipelineState.Running or PipelineState.MutedNative or PipelineState.Stopped)}/{s.SelectedEndpoints}");
        var cpu = s.ProcessCpuTime is { } cpuTime ? $"{cpuTime.TotalSeconds:0.000} s" : "n/a";
        Console.WriteLine($"  Process CPU time {cpu}; working set {s.ProcessWorkingSetBytes?.ToString() ?? "n/a"} bytes; managed {s.ManagedHeapBytes} bytes.");
        foreach (var e in s.Endpoints)
        {
            if (e.State == PipelineState.Failed)
            {
                continue;
            }

            Console.WriteLine($"  {Output.Truncate(e.DisplayName, 28),-28} {e.State,-11} delivered {e.FramesDelivered,9} read {e.FramesRead,9} silence {e.SilenceFrames,8} " +
                              $"underruns {e.Underruns,3} overruns {e.Overruns,3} dropped {e.DroppedFrames,6} ring {e.RingBufferedFrames,6} pad {e.DevicePaddingFrames,5} " +
                              $"timeouts {e.WaitTimeouts,3} mmcss {(e.RealtimeSchedulingEnabled ? "y" : "n")} drift {Ppm(e.EstimatedDriftPpm, e.Synchronization is not null)} " +
                              $"processing {Ms(e.LastProcessingDuration?.TotalMilliseconds)} (sampled software time)");
            if (e.Synchronization is { } sync)
            {
                Console.WriteLine($"    sync {sync.State} (software); correction {sync.CorrectionPpm:+0.0;-0.0;0.0} ppm, clock {Ppm(sync.EstimatedDriftPpm, adaptive: true)}, " +
                                  $"clock age {Ms(sync.ObservationAgeMilliseconds)}, fill error {sync.BufferErrorFrames:+0.0;-0.0;0.0} frames, added delay {Ms(e.SyncAddedDelayMilliseconds)}, " +
                                  $"device queue {Ms(e.EstimatedQueueMilliseconds)} (estimated); acoustic latency unknown");
            }

            if (e.Latency.Count > 0)
            {
                Console.WriteLine("    latency stages: " + FormatLatency(e.Latency) +
                                  $"; presentation {Ms(e.PresentationLatencyMilliseconds)} (known stages only, lower bound unless calibrated)");
            }

            if (e.Error is not null)
            {
                Console.WriteLine($"    error: {e.Error}");
            }
        }

        if (mode == SyncMode.VideoSync)
        {
            PrintAudioVideoOffset(s);
        }
    }

    internal static string FormatLatency(IReadOnlyList<LatencyComponent> stages) =>
        string.Join(", ", stages.Select(c => c.Milliseconds is { } v
            ? $"{c.Stage} {v:0.0} ms ({EvidenceLabel(c.Evidence)})"
            : $"{c.Stage} unknown ({EvidenceLabel(c.Evidence)})"));

    internal static string EvidenceLabel(LatencyEvidence evidence) => evidence.ToString().ToLowerInvariant();

    /// <summary>
    /// The offset is for the media player to apply; Sonicast cannot delay an application's video. No player-specific
    /// option names are given here because they differ between players and versions.
    /// </summary>
    private static void PrintAudioVideoOffset(EngineSnapshot s)
    {
        if (s.AudioVideoOffsetMilliseconds is { } offset)
        {
            var evidence = s.AudioVideoOffsetEvidence is { } e ? EvidenceLabel(e) : "unknown";
            Console.WriteLine($"  Audio/video offset: {offset:+0.0;-0.0;0.0} ms ({evidence}); positive = audio is late by this much.");
        }
        else
        {
            Console.WriteLine("  Audio/video offset: n/a (not yet available).");
        }

        Console.WriteLine("  Hint: enter this offset in your media player's audio/video sync (audio delay) setting; it is an offset for the player to apply, not applied by Sonicast.");
    }

    private static void PrintLowLatency(IReadOnlyList<WasapiRenderSink> sinks)
    {
        foreach (var sink in sinks)
        {
            if (!sink.LowLatencyRequested)
            {
                continue;
            }

            Console.WriteLine(sink.LowLatencyActive
                ? $"  low-latency: {sink.DisplayName} uses the {Ms(sink.DevicePeriodMilliseconds)} engine period (OS-reported, estimated)."
                : $"  low-latency: {sink.DisplayName} fell back to the regular path ({sink.LowLatencyFallbackReason ?? "not initialized"}).");
        }
    }

    internal static string ModeName(SyncMode mode) => mode switch
    {
        SyncMode.LowLatency => "low-latency",
        SyncMode.VideoSync => "video",
        _ => "synchronized",
    };

    private static string Ms(double? v) => v is { } x ? $"{x:0.0} ms" : "n/a";

    private static string Ppm(double? v, bool adaptive = false) => v is { } x
        ? $"{x:+0.0;-0.0} ppm" : adaptive ? "n/a (warming up or stale)" : "n/a (needs >= 10 s)";
}
