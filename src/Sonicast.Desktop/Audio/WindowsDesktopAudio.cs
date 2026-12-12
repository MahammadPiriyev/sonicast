using System.ComponentModel;
using System.Diagnostics;
using Sonicast.Audio.Windows;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;

namespace Sonicast.Desktop.Audio;

internal sealed record AudioInventory(IReadOnlyList<EndpointInfo> Outputs, IReadOnlyList<ApplicationSource> Sources,
    bool CaptureSupported);

internal interface IDesktopAudio
{
    AudioInventory Discover();
    void Play(PlaybackRequest request, PlaybackRun run);
}

internal sealed class WindowsDesktopAudio(CalibrationStore profiles) : IDesktopAudio
{
    private readonly WindowsAudioBackend _backend = new();

    public AudioInventory Discover() => new(
        _backend.Endpoints.GetRenderEndpoints(includeInactive: true),
        ListSources(), _backend.ProcessLoopbackSupported);

    public void Play(PlaybackRequest request, PlaybackRun run)
    {
        using var lease = EngineSessionLease.TryAcquire()
            ?? throw new InvalidOperationException("Another Sonicast session is running. Stop it and try again.");
        run.Stop.ThrowIfCancellationRequested();
        if (!_backend.ProcessLoopbackSupported)
        {
            throw new InvalidOperationException("System and application capture require Windows build 20348 or later.");
        }

        var outputs = _backend.Endpoints.GetRenderEndpoints(includeInactive: true);
        var routeChanged = 0;
        using var events = _backend.WatchEndpoints();
        void OnDefaultChanged(string? _) => Interlocked.Exchange(ref routeChanged, 1);
        events.DefaultRenderEndpointChanged += OnDefaultChanged;
        try
        {
            if (!_backend.TryGetNativeRenderEndpointIds(out var native))
            {
                throw new InvalidOperationException("Windows default outputs could not be verified. Refresh your devices and try again.");
            }

            var nativeIds = native.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ids = request.Outputs.Select(output => output.Id).ToArray();
            if (ids.Any(nativeIds.Contains))
            {
                throw new InvalidOperationException("A selected device is now a Windows default output. Refresh devices and select an available mirror output.");
            }

            var kind = request.Source.ProcessId == 0 ? SourceKind.ProcessLoopback : SourceKind.ApplicationLoopback;
            var decision = RoutingValidator.Validate(new RoutingRequest(kind, null, ids, false,
                outputs.Select(output => ((EndpointInfo)output) with { IsNative = nativeIds.Contains(output.Id) }).ToArray()));
            if (!decision.IsValid)
            {
                throw new InvalidOperationException(string.Join(" ", decision.Errors));
            }

            var options = CreateOptions(request, decision.Targets, kind, profiles, DateTimeOffset.UtcNow, out var notice);
            using var engine = CreateEngine(request.Source, decision.Targets, options, run);
            long retryAt = 0;
            EnginePlayback.Run(engine, run, ids, () =>
            {
                if (!_backend.TryGetNativeRenderEndpointIds(out var currentNative))
                {
                    retryAt = Environment.TickCount64 + 250;
                    Interlocked.Exchange(ref routeChanged, 1);
                    return "Windows default outputs could not be rechecked. Existing output protection stays active.";
                }

                retryAt = 0;
                engine.OnNativeEndpointsChanged(currentNative.ToArray());
                return null;
            }, () => Environment.TickCount64 >= retryAt && Interlocked.Exchange(ref routeChanged, 0) != 0, notice);
        }
        finally
        {
            events.DefaultRenderEndpointChanged -= OnDefaultChanged;
        }
    }

    internal static EngineOptions CreateOptions(PlaybackRequest request, IReadOnlyList<EndpointInfo> targets,
        SourceKind kind, CalibrationStore profiles, DateTimeOffset now, out string? notice)
    {
        var gains = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var delays = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var latencies = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var measured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var profile = request.Synchronize && request.Profile is { } name ? profiles.Read(name) : null;
        var matches = 0;
        for (var index = 0; index < targets.Count; index++)
        {
            var endpoint = targets[index];
            var setting = request.Outputs[index];
            gains[endpoint.Id] = setting.Volume * request.MasterVolume;
            if (request.Synchronize && setting.DelayMilliseconds is { } delay)
            {
                delays[endpoint.Id] = delay;
            }

            if (profile is null || !profile.Entries.TryGetValue(CalibrationStore.Key(endpoint.Id), out var entry))
            {
                continue;
            }

            if (CalibrationStore.InvalidReason(entry, endpoint, now) is { } reason)
            {
                warnings.Add($"Recalibrate {endpoint.FriendlyName} ({reason}).");
                continue;
            }

            matches++;
            delays.TryAdd(endpoint.Id, entry.DelayMilliseconds);
            if (entry.OutputLatencyMilliseconds is { } latency)
            {
                latencies[endpoint.Id] = latency;
                if (entry.OutputLatencyEvidence == CalibrationStore.EvidenceMeasured)
                {
                    measured.Add(endpoint.Id);
                }
            }
        }

        if (profile is not null && matches == 0 && warnings.Count == 0)
        {
            warnings.Add("The active profile has no entries for the selected outputs.");
        }

        notice = warnings.Count == 0 ? null : string.Join(" ", warnings);
        return new EngineOptions
        {
            SourceKind = kind,
            Gains = gains,
            Synchronize = request.Synchronize,
            SyncMode = request.Mode,
            TargetLatencyMilliseconds = request.BufferMilliseconds,
            EndpointDelayMilliseconds = delays,
            EndpointOutputLatencyMilliseconds = latencies,
            MeasuredOutputLatencyEndpointIds = measured,
        };
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The engine owns the source and sinks after construction; failure rolls back unstarted adapters.")]
    private SonicastEngine CreateEngine(ApplicationSource selection, IReadOnlyList<EndpointInfo> targets,
        EngineOptions options, PlaybackRun run)
    {
        var sinks = new List<IRenderSink>(targets.Count);
        IAudioSource? source = null;
        try
        {
            if (selection.ProcessId != 0)
            {
                using var process = Process.GetProcessById(checked((int)selection.ProcessId));
                if (process.HasExited || process.StartTime != selection.StartedAt || ProcessTree.IsSelfOrAncestor(selection.ProcessId))
                {
                    throw new InvalidOperationException("The selected application is no longer available. Refresh sources and select it again.");
                }

                source = _backend.CreateApplicationLoopback(selection.ProcessId);
            }
            else
            {
                source = _backend.CreateProcessLoopback();
            }

            foreach (var endpoint in targets)
            {
                sinks.Add(_backend.CreateRenderSink(endpoint, options.Synchronize && options.SyncMode == SyncMode.LowLatency));
            }

            return new SonicastEngine(new MeteredSource(source, run), sinks, options);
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

    private static IReadOnlyList<ApplicationSource> ListSources()
    {
        using var current = Process.GetCurrentProcess();
        var applications = new List<ApplicationSource>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != current.Id && process.SessionId == current.SessionId &&
                        process.MainWindowHandle != 0 && !ProcessTree.IsSelfOrAncestor((uint)process.Id))
                    {
                        applications.Add(new ApplicationSource((uint)process.Id, process.StartTime,
                            $"{process.ProcessName} ({process.Id})"));
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // The application exited or its metadata is inaccessible.
                }
            }
        }

        return applications.OrderBy(app => app.Label, StringComparer.OrdinalIgnoreCase).Prepend(ApplicationSource.SystemAudio).ToArray();
    }
}
