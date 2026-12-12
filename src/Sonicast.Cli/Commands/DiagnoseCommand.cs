using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Sonicast.Core.Endpoints;
using Sonicast.Audio.Windows;

namespace Sonicast.Cli.Commands;

/// <summary>
/// Non-audible diagnostics. Render clients are initialized but never started; the optional capture probe only
/// measures levels of process-loopback audio (EXCLUDE own process tree) and stores nothing.
/// </summary>
internal static class DiagnoseCommand
{
    private static readonly int[] ProbeRates = [44100, 48000, 96000];

    public static int Run(ParsedArgs args, WindowsAudioBackend backend)
    {
        var json = args.Has("json");
        var captureSeconds = args.Number("capture-seconds", 0.5, 120);
        args.RejectUnknownOptions();
        if (args.Positionals.Count > 0)
        {
            throw new UsageException("'diagnose' takes no positional arguments.");
        }

        using var instance = EngineSessionLease.TryAcquire();
        if (instance is null)
        {
            Console.Error.WriteLine("error: another Sonicast engine is running; do not run diagnose during start (rule R7).");
            return ExitCodes.AlreadyRunning;
        }

        var os = Environment.OSVersion.Version;
        var processLoopbackSupported = backend.ProcessLoopbackSupported;
        var resolver = new EndpointResolver(backend.Endpoints);

        var probes = new List<object>();
        var probeResults = new List<IReadOnlyList<FormatProbeResult>>();
        var enginePeriods = new List<EnginePeriodProbeResult>();
        var index = 0;
        foreach (var e in resolver.Active)
        {
            index++;
            var results = backend.ProbeFormats(e.Id, ProbeRates);
            probeResults.Add(results);
            enginePeriods.Add(backend.ProbeEnginePeriods(e.Id));
            probes.Add(new { index, shortId = EndpointSelector.ShortId(e.Id), name = e.FriendlyName, mixFormat = e.MixFormat?.ToString(), results });
        }

        object? capture = null;
        var exit = ExitCodes.Ok;
        if (captureSeconds is { } seconds)
        {
            (capture, exit) = ProbeCapture(seconds, backend);
        }

        var transports = resolver.All.GroupBy(e => e.Transport).ToDictionary(g => g.Key.ToString(), g => g.Count());
        var report = new
        {
            environment = new
            {
                os = RuntimeInformation.OSDescription,
                osVersion = os.ToString(),
                runtime = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                processLoopbackSupported,
                processLoopbackMinimumBuild = WindowsAudioBackend.ProcessLoopbackMinimumBuild,
            },
            endpoints = new
            {
                total = resolver.All.Count,
                active = resolver.Active.Count,
                transports,
                nativeEndpoints = resolver.Active.Where(e => e.IsNative).Select(e => EndpointSelector.ShortId(e.Id)).ToArray(),
            },
            renderFormatProbe = probes,
            enginePeriodProbe = enginePeriods,
            captureProbe = capture,
        };

        if (json)
        {
            Output.WriteJson(report);
            return exit;
        }

        Console.WriteLine("Environment");
        Console.WriteLine($"  OS                     {RuntimeInformation.OSDescription} (version {os})");
        Console.WriteLine($"  runtime                {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine($"  process loopback       {(processLoopbackSupported ? "supported (build >= 20348)" : "NOT supported on this build; use --source endpoint:<e>")}");
        Console.WriteLine("Endpoints");
        Console.WriteLine($"  render endpoints       {resolver.All.Count} total, {resolver.Active.Count} active");
        Console.WriteLine($"  inferred transports    {string.Join(", ", transports.Select(kv => $"{kv.Key} {kv.Value}"))}");
        foreach (var e in resolver.Active.Where(e => e.IsNative))
        {
            Console.WriteLine($"  native (default) out   {e.FriendlyName} [{EndpointSelector.ShortId(e.Id)}] - excluded from process-mode targets unless --allow-native");
        }

        Console.WriteLine("Render format probe (Initialize only, never started - not audible)");
        index = 0;
        foreach (var e in resolver.Active)
        {
            index++;
            Console.WriteLine($"  #{index} {e.FriendlyName} [{EndpointSelector.ShortId(e.Id)}], mix {e.MixFormat?.ToString() ?? "-"}");
            foreach (var r in probeResults[index - 1])
            {
                if (r.Error is not null)
                {
                    Console.WriteLine($"    {r.SampleRate,6} Hz: error {r.Error}");
                    continue;
                }

                var auto = r.AutoConvertInitSucceeded
                    ? $"AUTOCONVERTPCM ok (buffer {r.BufferFrames} frames)"
                    : $"AUTOCONVERTPCM FAILED 0x{r.AutoConvertHResult:X8}";
                var native = r.NativeInitSucceeded ? "without conversion ok" : $"without conversion rejected 0x{r.NativeHResult:X8}";
                Console.WriteLine($"    {r.SampleRate,6} Hz float32 {r.Channels} ch: {auto}; {native}");
            }
        }

        Console.WriteLine("Shared-mode engine periods (Initialize only, never started; Measured by probe, stream latency is OS-reported/estimated)");
        Console.WriteLine("  Note: a reduced period applies to the whole endpoint while a low-latency stream is open and can affect other applications on it.");
        for (var i = 0; i < enginePeriods.Count; i++)
        {
            Console.WriteLine($"  #{i + 1} {PeriodSummary(enginePeriods[i])}");
        }

        if (capture is not null)
        {
            Console.WriteLine("Process-loopback capture probe (EXCLUDE own process tree; levels only, nothing stored)");
            Console.WriteLine("  " + Output.JsonInline(capture));
        }

        return exit;
    }

    private static string PeriodSummary(EnginePeriodProbeResult r)
    {
        if (r.MixSampleRate == 0)
        {
            return $"unavailable ({r.PeriodError})";
        }

        var range = r.PeriodError is null
            ? $"engine period default {Ms(r.DefaultPeriodMilliseconds)} / fundamental {Ms(r.FundamentalPeriodMilliseconds)} / min {Ms(r.MinPeriodMilliseconds)} / max {Ms(r.MaxPeriodMilliseconds)}"
            : $"engine period range unavailable ({r.PeriodError})";
        var regular = r.RegularError is null
            ? $"regular path buffer {r.RegularBufferFrames} frames, stream latency {Ms(r.RegularStreamLatencyMilliseconds)}"
            : $"regular path failed ({r.RegularError})";
        var low = r.LowLatencyError is null
            ? r.LowLatencyPeriodFrames == 0
                ? "low-latency path not tried"
                : $"low-latency path period {r.LowLatencyPeriodFrames} frames, buffer {r.LowLatencyBufferFrames} frames, stream latency {Ms(r.LowLatencyStreamLatencyMilliseconds)}"
            : $"low-latency path unavailable ({r.LowLatencyError}); start would fall back to the regular path";
        return $"{r.MixSampleRate} Hz: {range}; {regular}; {low}";
    }

    private static string Ms(double? v) => v is { } x ? x.ToString("0.00", CultureInfo.InvariantCulture) + " ms" : "n/a";

    private static (object Result, int Exit) ProbeCapture(double seconds, WindowsAudioBackend backend)
    {
        if (!backend.ProcessLoopbackSupported)
        {
            return (new { error = "process loopback not supported on this Windows build" }, ExitCodes.CaptureFailure);
        }

        try
        {
            using var source = backend.CreateProcessLoopback();
            source.Initialize();
            var meter = new LevelMeter(source.Format.Channels);
            var clock = Stopwatch.StartNew();
            source.Start(meter);
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            source.Stop();
            clock.Stop();
            var (samples, nonZero, rms, peak) = meter.Read();
            var frames = source.FramesProduced;
            return (new
            {
                acceptedFormat = source.AcceptedFormat.ToString(),
                canonicalFormat = source.Format.ToString(),
                seconds = Math.Round(clock.Elapsed.TotalSeconds, 2),
                framesCaptured = frames,
                framesPerSecondMeasured = Math.Round(frames / clock.Elapsed.TotalSeconds, 1),
                nonZeroSamples = nonZero,
                rmsDbfs = Format(rms),
                peakDbfs = Format(peak),
                fault = source.Fault?.Message,
                note = "Silence (nonZeroSamples = 0) is expected when nothing else is playing.",
            }, source.Fault is null ? ExitCodes.Ok : ExitCodes.CaptureFailure);
        }
        catch (Exception ex)
        {
            return (new { error = $"{ex.GetType().Name}: {ex.Message} (HRESULT 0x{ex.HResult:X8})" }, ExitCodes.CaptureFailure);
        }
    }

    private static string Format(double db) => double.IsNegativeInfinity(db) ? "-inf" : db.ToString("0.0", CultureInfo.InvariantCulture);
}
