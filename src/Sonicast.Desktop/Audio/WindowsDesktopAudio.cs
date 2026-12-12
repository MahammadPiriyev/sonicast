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
    IReadOnlyList<EndpointInfo> DiscoverOutputs() => Discover().Outputs;
    IEndpointEvents? WatchEndpoints() => null;
    IEndpointVolume? OpenVolume(string endpointId) => null;
    void Play(PlaybackRequest request, PlaybackRun run);
}

internal sealed class WindowsDesktopAudio(CalibrationStore profiles) : IDesktopAudio, IPlaybackDevices
{
    private readonly WindowsAudioBackend _backend = new();

    public AudioInventory Discover() => new(DiscoverOutputs(), ListSources(), _backend.ProcessLoopbackSupported);

    public IReadOnlyList<EndpointInfo> DiscoverOutputs() => _backend.Endpoints.GetRenderEndpoints(includeInactive: true);
    public IEndpointEvents WatchEndpoints() => _backend.WatchEndpoints();
    public IEndpointVolume? OpenVolume(string endpointId) => _backend.OpenEndpointVolume(endpointId);

    public void Play(PlaybackRequest request, PlaybackRun run)
    {
        using var lease = EngineSessionLease.TryAcquire()
            ?? throw new InvalidOperationException("Another Sonicast session is running. Stop it and try again.");
        run.Stop.ThrowIfCancellationRequested();
        if (!_backend.ProcessLoopbackSupported)
        {
            throw new InvalidOperationException("System and application capture require Windows build 20348 or later.");
        }

        using var events = WatchEndpoints();
        using var power = TryWatchPower(run, out var powerWarning);
        void OnDefaultChanged(string? id) => run.Post(new SessionEvent(SessionEventKind.Default, id));
        void OnEndpointAdded(string id) => run.Post(new SessionEvent(SessionEventKind.Endpoint, id));
        void OnEndpointChanged(string id, EndpointState state) => run.Post(new SessionEvent(SessionEventKind.Endpoint, id, state));
        events.DefaultRenderEndpointChanged += OnDefaultChanged;
        events.EndpointAdded += OnEndpointAdded;
        events.EndpointStateChanged += OnEndpointChanged;
        try
        {
            new EnginePlayback(this, request, run, powerWarning).Run();
        }
        finally
        {
            events.DefaultRenderEndpointChanged -= OnDefaultChanged;
            events.EndpointAdded -= OnEndpointAdded;
            events.EndpointStateChanged -= OnEndpointChanged;
        }
    }

    private static WindowsPowerEvents? TryWatchPower(PlaybackRun run, out string? warning)
    {
        try
        {
            warning = null;
            return new WindowsPowerEvents(suspended =>
                run.Post(new SessionEvent(suspended ? SessionEventKind.Suspend : SessionEventKind.Resume)));
        }
        catch (Win32Exception exception)
        {
            warning = "Windows sleep notifications could not be registered. " + exception.Message;
            return null;
        }
    }

    IReadOnlyList<EndpointInfo> IPlaybackDevices.ReadOutputs() => DiscoverOutputs();

    public IReadOnlyList<string>? ReadNative() =>
        _backend.TryGetNativeRenderEndpointIds(out var ids) ? ids : null;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Ownership passes to the engine on successful construction.")]
    public SonicastEngine CreateEngine(PlaybackRequest request, PlaybackRun run)
    {
        var source = CreateSource(request.Source);
        try
        {
            return new SonicastEngine(new MeteredSource(source, run), [], new EngineOptions
            {
                SourceKind = Kind(request),
                Synchronize = request.Synchronize,
                SyncMode = request.Mode,
                TargetLatencyMilliseconds = request.BufferMilliseconds,
                StartWithoutOutputs = true,
            });
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "TryAttachOutput accepts sink ownership on success and failure.")]
    public bool Attach(SonicastEngine engine, PlaybackRequest request, EndpointInfo endpoint, OutputRequest output,
        out string? error, out string? notice)
    {
        var kind = Kind(request);
        // The supervisor and engine both check current default IDs. Catalog flags can lag a default notification.
        var route = RoutingValidator.Validate(new RoutingRequest(kind, null, [endpoint.Id], false, [endpoint with { IsNative = false }]));
        if (!route.IsValid)
        {
            error = string.Join(" ", route.Errors);
            notice = null;
            return false;
        }

        var options = CreateOptions(request with { Outputs = [output] }, [endpoint], kind, profiles, DateTimeOffset.UtcNow, out notice);
        var attach = new OutputAttachment(0, options.EndpointDelayMilliseconds.GetValueOrDefault(endpoint.Id),
            options.EndpointOutputLatencyMilliseconds.TryGetValue(endpoint.Id, out var latency) ? latency : null,
            options.MeasuredOutputLatencyEndpointIds.Contains(endpoint.Id));
        return engine.TryAttachOutput(_backend.CreateRenderSink(endpoint, request.Synchronize && request.Mode == SyncMode.LowLatency),
            attach, out error);
    }

    private static SourceKind Kind(PlaybackRequest request) =>
        request.Source.ProcessId == 0 ? SourceKind.ProcessLoopback : SourceKind.ApplicationLoopback;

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

    private IAudioSource CreateSource(ApplicationSource selection)
    {
        if (selection.ProcessId == 0)
        {
            return _backend.CreateProcessLoopback();
        }

        using var process = Process.GetProcessById(checked((int)selection.ProcessId));
        if (process.HasExited || process.StartTime != selection.StartedAt || ProcessTree.IsSelfOrAncestor(selection.ProcessId))
        {
            throw new InvalidOperationException("The selected application is no longer available. Refresh sources and select it again.");
        }

        return _backend.CreateApplicationLoopback(selection.ProcessId);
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
