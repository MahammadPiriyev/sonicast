using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sonicast.Audio.Windows;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;
using Sonicast.Desktop.Audio;
using Sonicast.Desktop.Settings;

namespace Sonicast.Desktop.ViewModels;

internal sealed record ModeChoice(SyncMode Mode, string Label, string Description)
{
    public override string ToString() => Label;
}

internal sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IDesktopAudio _audio;
    private readonly CalibrationStore _profiles;
    private readonly Dictionary<string, OutputPreference> _outputPreferences;
    private readonly CancellationTokenSource _exit = new();
    private Action? _requestStop;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2213",
        Justification = "PlayAsync owns and disposes the run after its worker exits.")]
    private PlaybackRun? _run;
    private Task? _playbackTask;
    private readonly Dictionary<string, OutputRequest> _desired = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<EndpointInfo>? _inventory;
    private PlaybackState? _lastPlaybackState;
    private EngineSnapshot? _snapshot;
    private bool _captureSupported;

    [ObservableProperty] private bool _settingsOpen;
    [ObservableProperty] private bool _advancedOpen;
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private bool _starting;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private bool _stopping;
    [ObservableProperty] private bool _waiting;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private bool _profileBusy;
    [ObservableProperty] private bool _closing;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _settingsWarning;
    [ObservableProperty] private string? _sessionNotice;
    [ObservableProperty] private IReadOnlyList<ApplicationSource> _sources = [ApplicationSource.SystemAudio];
    [ObservableProperty] private ApplicationSource? _source = ApplicationSource.SystemAudio;
    [ObservableProperty] private IReadOnlyList<OutputRow> _devices = [];
    [ObservableProperty] private IReadOnlyList<OutputRow> _outputs = [];
    [ObservableProperty] private IReadOnlyList<OutputRow> _visibleDevices = [];
    [ObservableProperty] private IReadOnlyList<DiagnosticRow> _diagnostics = [];
    [ObservableProperty] private IReadOnlyList<string> _profileNames = [];
    [ObservableProperty] private string? _activeProfile;
    [ObservableProperty] private string? _profileName;
    [ObservableProperty] private OutputRow? _calibrationOutput;
    [ObservableProperty] private double? _profileDelay = 0;
    [ObservableProperty] private double? _outputLatency;
    [ObservableProperty] private bool _physicallyMeasured;
    [ObservableProperty] private string? _profileStatus;
    [ObservableProperty] private bool _synchronize;
    [ObservableProperty] private ModeChoice _mode;
    [ObservableProperty] private Appearance _appearance;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private double _masterVolume;
    [ObservableProperty] private double _bufferMilliseconds;
    [ObservableProperty] private double _peak;
    [ObservableProperty] private string _processing = "Start a session to view process usage.";
    [ObservableProperty] private string _videoOffset = "Start a Video session to view the player offset.";

    public MainViewModel(IDesktopAudio audio, CalibrationStore profiles, DesktopSettings settings, string? settingsWarning)
    {
        _audio = audio;
        _profiles = profiles;
        _outputPreferences = settings.Outputs;
        _appearance = settings.Appearance;
        _synchronize = settings.Synchronize;
        _mode = Modes.Single(mode => mode.Mode == settings.Mode);
        _bufferMilliseconds = settings.BufferMilliseconds;
        _masterVolume = settings.MasterVolume;
        _closeToTray = settings.CloseToTray;
        _autoReconnect = settings.AutoReconnect;
        _activeProfile = settings.ActiveProfile;
        _settingsWarning = settingsWarning;
    }

    public event Action? PreferencesChanged;

    public IReadOnlyList<ModeChoice> Modes { get; } =
    [
        new(SyncMode.LowLatency, "Low Latency", "Favor a shorter shared-mode buffer and cap alignment delay."),
        new(SyncMode.Synchronized, "Synchronized", "Align managed outputs using software timing and saved calibration."),
        new(SyncMode.VideoSync, "Video", "Align managed outputs and report an offset for your media player."),
    ];
    public Appearance[] Appearances { get; } = Enum.GetValues<Appearance>();
    public string Version { get; } =
        $"Version {typeof(MainViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}";
    public bool CanConfigure => !Loading && !Starting && !Running && !Stopping && !ProfileBusy && !Closing;
    public bool CanRefresh => !Loading && !Starting && !Stopping && !Closing;
    public bool CanCalibrate => CanConfigure && Synchronize;
    public bool HasDevices => Devices.Count > 0;
    public bool HasNoDevices => !Loading && !HasDevices;
    public bool HasNoOutputs => !Loading && Outputs.Count == 0;
    public bool HasNoVisibleDevices => !Loading && VisibleDevices.Count == 0;
    public bool ShowDeviceHint => !Loading && VisibleDevices.Count > 0 && Outputs.Count == 0;
    public bool HasNoDiagnostics => Diagnostics.Count == 0;
    public bool CanTune => CanConfigure && Synchronize;
    public bool ShowVideoOffset => Mode.Mode == SyncMode.VideoSync && Synchronize;
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasSettingsWarning => !string.IsNullOrWhiteSpace(SettingsWarning);
    public bool HasNotice => !string.IsNullOrWhiteSpace(SessionNotice);
    public bool HasProfileStatus => !string.IsNullOrWhiteSpace(ProfileStatus);
    public string Status => Closing ? "Quitting" : Stopping ? "Stopping" :
        Starting ? "Starting" : Waiting ? "Waiting for devices" : Running ? "Casting" : "Ready";
    public bool Playing => Running && !Waiting;
    public bool Active => Running || Starting;
    public bool Transitioning => Starting || Stopping || Waiting;
    public string StartStopLabel => Stopping || Running ? "Stop" : Starting ? "Cancel" : "Start";
    public int CastingCount => Devices.Count(output => output.Connected);
    public string Headline => Closing ? "Quitting" : Stopping ? "Stopping…" : Starting ? "Starting…" :
        Waiting ? "Waiting for your devices" : Running ? CastingCount switch
        {
            0 => "Connecting…",
            1 => "Casting to 1 device",
            var count => $"Casting to {count} devices",
        } : "Ready to cast";
    public string StatusDetail
    {
        get
        {
            if (Running || Starting)
            {
                return Waiting ? "Sound continues when a selected device comes back." :
                    $"{Source?.Label ?? "Audio"} plays on every device you switch on.";
            }

            var remembered = Devices.Where(output => output.Selected && !output.IsProtected).ToArray();
            if (remembered.Length > 0 && remembered.All(output => !output.Present))
            {
                return remembered.Length == 1 ? $"Start waits for {remembered[0].Name} to connect." :
                    "Start waits for your devices to connect.";
            }

            return remembered.Select(output => output.Name).ToArray() switch
            {
                [] => "Switch on a device to start listening.",
                [var only] => $"Start plays on {only}.",
                [var first, var second] => $"Start plays on {first} and {second}.",
                var names => $"Start plays on {names[0]} and {names.Length - 1} more.",
            };
        }
    }
    public string ConnectedSummary => $"{Devices.Count(output => output.Connected)} connected";
    public string LevelText => Peak > 0.0001 ? $"{20 * Math.Log10(Peak):0} dBFS" : "−∞ dBFS";
    public string SynchronizationStatus => !Running ? "No active session" :
        _snapshot?.Endpoints.Any(endpoint => endpoint.State == PipelineState.MutedNative) == true
            ? "Windows default protected" :
        !Synchronize ? "Synchronization off" :
        _snapshot?.Endpoints.Any(endpoint => endpoint.State is PipelineState.Faulted or PipelineState.Failed) == true
            ? "Check Diagnostics" :
        _snapshot?.Endpoints.Count > 0 &&
        _snapshot.Endpoints.All(endpoint => endpoint.Synchronization?.State == EndpointSyncState.SoftwareLocked)
            ? "SoftwareLocked" : "Acquiring software lock";

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        Loading = true;
        Error = null;
        try
        {
            var selectedSource = Source;
            var inventory = await Task.Run(_audio.Discover, _exit.Token);
            if (Closing)
            {
                return;
            }

            _captureSupported = inventory.CaptureSupported;
            Sources = inventory.Sources;
            Source = Sources.FirstOrDefault(source => source == selectedSource) ?? ApplicationSource.SystemAudio;
            if (_run is { } run)
            {
                run.Post(new SessionEvent(SessionEventKind.Endpoint));
            }
            else
            {
                ApplyInventory(inventory.Outputs);
            }
            if (!_captureSupported)
            {
                Error = "Sonicast needs Windows 10 build 20348 or later to capture audio.";
            }

            try
            {
                await RefreshProfilesAsync();
            }
            catch (CalibrationException exception)
            {
                ProfileStatus = exception.Message;
            }
        }
        catch (OperationCanceledException) when (Closing)
        {
        }
        catch (Exception exception)
        {
            Error = $"Sonicast couldn't read your audio devices. {exception.Message}";
        }
        finally
        {
            Loading = false;
        }
    }

    public bool CanTogglePlayback() => !Closing && ((Running || Starting) && !Stopping ||
        CanConfigure && _captureSupported && Source is not null && _outputPreferences.Values.Any(output => output.Selected));

    [RelayCommand(CanExecute = nameof(CanTogglePlayback), AllowConcurrentExecutions = true)]
    private Task TogglePlaybackAsync()
    {
        if (!CanTogglePlayback())
        {
            return Task.CompletedTask;
        }

        if (Running || Starting)
        {
            StopPlayback();
            return Task.CompletedTask;
        }

        return BeginPlayback(Source!, _outputPreferences.Where(pair => pair.Value.Selected)
            .Select(pair => new OutputRequest(pair.Key, (float)(pair.Value.Volume / 100), pair.Value.Delay)).ToArray());
    }

    [RelayCommand(CanExecute = nameof(CanStopPlayback))]
    private void StopPlayback()
    {
        if (_requestStop is { } requestStop)
        {
            Stopping = true;
            requestStop();
        }
    }

    private bool CanStopPlayback() => !Stopping && (Starting || Running);

    private bool CanChangeRoute(OutputRow? output) => !Loading && !Starting && !Stopping &&
        !ProfileBusy && !Closing && _captureSupported && (_run is not null || Source is not null) &&
        output is not null && Devices.Contains(output) && (output.Requested || output.Eligible);

    [RelayCommand(CanExecute = nameof(CanChangeRoute))]
    private void ChangeRoute(OutputRow? output)
    {
        if (!CanChangeRoute(output) || output is null)
        {
            return;
        }

        var id = output.Endpoint.Id;
        if (_desired.Remove(id))
        {
            output.Selected = false;
            output.UpdateRoute(null, requested: false);
            if (_desired.Count == 0)
            {
                StopPlayback();
            }
            else
            {
                PublishControls();
            }
        }
        else
        {
            var target = new OutputRequest(id, (float)(output.Volume / 100), output.Delay);
            output.Selected = true;
            if (_run is null)
            {
                _ = BeginPlayback(Source!, [target]);
            }
            else
            {
                _desired.Add(id, target);
                output.UpdateRoute(null, requested: true);
                PublishControls();
            }
        }
    }

    private bool CanRetryRoute(OutputRow? output) => CanChangeRoute(output) && output?.CanRetry == true && _run is not null;

    [RelayCommand(CanExecute = nameof(CanRetryRoute))]
    private void RetryRoute(OutputRow? output)
    {
        if (CanRetryRoute(output) && output is not null)
        {
            _run?.Post(new SessionEvent(SessionEventKind.Retry, output.Endpoint.Id));
        }
    }

    private Task BeginPlayback(ApplicationSource source, OutputRequest[] outputs)
    {
        foreach (var output in outputs)
        {
            _desired.Add(output.Id, output);
        }

        _playbackTask = PlayAsync(source, outputs);
        return _playbackTask;
    }

    private async Task PlayAsync(ApplicationSource source, OutputRequest[] outputs)
    {
        Error = null;
        SessionNotice = null;
        _lastPlaybackState = null;
        var request = new PlaybackRequest(source, outputs, (float)(MasterVolume / 100), Synchronize,
            Mode.Mode, BufferMilliseconds, ActiveProfile, AutoReconnect);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_exit.Token);
        using var run = new PlaybackRun(stop.Token, _exit.Token, CreateControls());
        _requestStop = stop.Cancel;
        _run = run;
        Starting = true;
        UpdateLiveRows(null);
        RefreshSnapshot(null);
        try
        {
            await Task.Factory.StartNew(() => _audio.Play(request, run), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Poll();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Error = exception.Message;
        }
        finally
        {
            _run = null;
            _requestStop = null;
            _desired.Clear();
            Starting = false;
            Running = false;
            Stopping = false;
            Waiting = false;
            Peak = 0;
            UpdateLiveRows(null);
            RefreshOutputLists();
            // Idle device notifications are ignored during a session, and the last session inventory can predate
            // changes made while it stopped. Read the catalog once so the list is current again.
            if (!Closing && RefreshOutputsCommand.CanExecute(null))
            {
                RefreshOutputsCommand.Execute(null);
            }
        }
    }

    public void Poll()
    {
        if (_run is not { } run)
        {
            return;
        }

        var state = run.State;
        if (!ReferenceEquals(state, _lastPlaybackState))
        {
            _lastPlaybackState = state;
            if (state.Running)
            {
                Running = true;
                Starting = false;
            }
            else if (state.Snapshot is not null)
            {
                Stopping = true;
                Starting = false;
                Running = false;
            }

            Waiting = state.Waiting;
            if (state.Inventory is { } inventory && !ReferenceEquals(inventory, _inventory))
            {
                ApplyInventory(inventory);
            }

            Error = state.Error;
            SessionNotice = state.Notice;
            UpdateLiveRows(state.Routes);
            if (!ReferenceEquals(state.Snapshot, _snapshot))
            {
                RefreshSnapshot(state.Snapshot);
            }
        }

        var peak = run.TakePeak();
        Peak = Playing && !Stopping ? Math.Max(peak, Peak * 0.75) : 0;
    }

    private bool CanRefreshOutputs() => CanRefresh && _run is null;

    [RelayCommand(CanExecute = nameof(CanRefreshOutputs))]
    private async Task RefreshOutputsAsync()
    {
        if (!CanRefreshOutputs())
        {
            return;
        }

        try
        {
            var outputs = await Task.Run(_audio.DiscoverOutputs, _exit.Token);
            if (!Closing && _run is null)
            {
                ApplyInventory(outputs);
            }
        }
        catch (OperationCanceledException) when (Closing)
        {
        }
        catch (Exception exception)
        {
            Error = $"Sonicast couldn't read your audio devices. {exception.Message}";
        }
    }

    private void ApplyInventory(IReadOnlyList<EndpointInfo> inventory)
    {
        _inventory = inventory;
        var old = Devices.ToDictionary(row => row.Endpoint.Id, StringComparer.OrdinalIgnoreCase);
        var rows = new List<OutputRow>();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var endpoint in inventory)
        {
            if (present.Add(endpoint.Id))
            {
                AddRow(endpoint);
            }
        }

        foreach (var (id, preference) in _outputPreferences)
        {
            if ((preference.Selected || _desired.ContainsKey(id)) && present.Add(id))
            {
                var endpoint = old.GetValueOrDefault(id)?.Endpoint ?? new EndpointInfo
                {
                    Id = id,
                    FriendlyName = preference.Name ?? "Previously selected output",
                    State = EndpointState.NotPresent,
                };
                AddRow(endpoint with { State = EndpointState.NotPresent, IsNative = false });
            }
        }

        foreach (var removed in old.Values)
        {
            removed.PropertyChanged -= OutputChanged;
            removed.Dispose();
        }

        foreach (var row in rows)
        {
            if (!row.Present)
            {
                row.ReleaseVolume();
            }
            else
            {
                // Inventories follow device notifications. A device that was removed and returned between two
                // snapshots looks unchanged here, but its old volume interface no longer reports changes, so renew it.
                row.AttachVolume(TryOpenVolume(row.Endpoint.Id));
            }
        }

        Devices = rows;
        UpdateLiveRows(_lastPlaybackState?.Routes);
        RefreshOutputLists();

        void AddRow(EndpointInfo endpoint)
        {
            if (old.Remove(endpoint.Id, out var existing))
            {
                existing.UpdateEndpoint(endpoint);
                rows.Add(existing);
            }
            else
            {
                var row = new OutputRow(endpoint, _outputPreferences.GetValueOrDefault(endpoint.Id) ?? new OutputPreference(),
                    ChangeRouteCommand, RetryRouteCommand);
                row.PropertyChanged += OutputChanged;
                rows.Add(row);
            }
        }
    }

    private IEndpointVolume? TryOpenVolume(string id)
    {
        try
        {
            return _audio.OpenVolume(id);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Windows does not expose a volume control for this endpoint; the row shows the Sonicast level instead.
            return null;
        }
    }

    /// <summary>Samples per-device playback peaks for the live meters. UI thread only.</summary>
    public void SampleLevels()
    {
        foreach (var row in VisibleDevices)
        {
            if (row.Live || row.Level > 0)
            {
                row.SampleLevel();
            }
        }
    }

    public void RefreshSourcesIfIdle()
    {
        if (_run is null && RefreshCommand.CanExecute(null))
        {
            RefreshCommand.Execute(null);
        }
    }

    private void RefreshOutputLists()
    {
        var calibrationId = CalibrationOutput?.Endpoint.Id;
        // Keep the same list when its rows are unchanged. A new list makes every bound row view rebuild.
        var outputs = Devices.Where(row => row.Eligible || row.Requested || row.Selected).ToArray();
        if (!outputs.SequenceEqual(Outputs))
        {
            Outputs = outputs;
        }

        var visible = Devices.Where(row => row.Present || row.Requested || row.Selected).ToArray();
        if (!visible.SequenceEqual(VisibleDevices))
        {
            VisibleDevices = visible;
        }
        CalibrationOutput = Outputs.FirstOrDefault(row => row.Eligible && row.Endpoint.Id == calibrationId)
            ?? Outputs.FirstOrDefault(row => row.Eligible && row.Selected) ?? Outputs.FirstOrDefault(row => row.Eligible);
    }
    public DesktopSettings GetSettings(WindowPlacement placement) => new()
    {
        Appearance = Appearance,
        Synchronize = Synchronize,
        Mode = Mode.Mode,
        BufferMilliseconds = BufferMilliseconds,
        MasterVolume = MasterVolume,
        CloseToTray = CloseToTray,
        AutoReconnect = AutoReconnect,
        ActiveProfile = ActiveProfile,
        Window = placement,
        Outputs = new(_outputPreferences, StringComparer.OrdinalIgnoreCase),
    };

    public async Task ShutdownAsync()
    {
        Closing = true;
        _exit.Cancel();
        await Task.WhenAll(_playbackTask ?? Task.CompletedTask,
            RefreshOutputsCommand.ExecutionTask ?? Task.CompletedTask,
            RefreshCommand.ExecutionTask ?? Task.CompletedTask,
            SaveProfileCommand.ExecutionTask ?? Task.CompletedTask,
            RemoveProfileEntryCommand.ExecutionTask ?? Task.CompletedTask,
            LoadProfileEntryCommand.ExecutionTask ?? Task.CompletedTask);
    }

    public void Dispose()
    {
        _exit.Dispose();
        foreach (var row in Devices)
        {
            row.PropertyChanged -= OutputChanged;
            row.Dispose();
        }
    }

    [RelayCommand]
    private void ToggleSettings() => SettingsOpen = !SettingsOpen;

    [RelayCommand]
    private void CloseSettings() => SettingsOpen = false;


    [RelayCommand(CanExecute = nameof(CanClearProfile))]
    private void ClearProfile() => ActiveProfile = null;

    private bool CanClearProfile() => CanCalibrate && ActiveProfile is not null;

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task SaveProfileAsync()
    {
        if (ProfileDelay is not (>= 0 and <= 1000))
        {
            ProfileStatus = "Enter an added delay between 0 and 1000 ms.";
            return;
        }

        var delay = ProfileDelay.Value;
        var latency = OutputLatency;
        var evidence = PhysicallyMeasured ? CalibrationStore.EvidenceMeasured : CalibrationStore.EvidenceEstimated;
        await EditProfileAsync((name, output) =>
        {
            _profiles.Set(name, output.Endpoint, delay, null, DateTimeOffset.UtcNow, latency,
                latency is null ? null : evidence);
            return $"Saved calibration for {output.Name}.";
        }, apply: true);
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private Task RemoveProfileEntryAsync() => EditProfileAsync((name, output) =>
    {
        _profiles.Reset(name, output.Endpoint.Id);
        return $"Removed saved calibration for {output.Name}.";
    });

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task LoadProfileEntryAsync()
    {
        var name = ProfileName!.Trim();
        var output = CalibrationOutput!;
        ProfileBusy = true;
        try
        {
            var profile = await Task.Run(() => _profiles.Read(name));
            if (profile.Entries.TryGetValue(CalibrationStore.Key(output.Endpoint.Id), out var entry))
            {
                ProfileDelay = entry.DelayMilliseconds;
                OutputLatency = entry.OutputLatencyMilliseconds;
                PhysicallyMeasured = entry.OutputLatencyEvidence == CalibrationStore.EvidenceMeasured;
                ProfileStatus = CalibrationStore.InvalidReason(entry, output.Endpoint, DateTimeOffset.UtcNow) is { } reason
                    ? $"Recalibrate this output ({reason})." : $"Loaded calibration for {output.Name}.";
            }
            else
            {
                ProfileStatus = "This profile has no saved entry for the selected output.";
            }
        }
        catch (CalibrationException exception)
        {
            ProfileStatus = exception.Message;
        }
        finally
        {
            ProfileBusy = false;
        }
    }

    private bool CanEditProfile() => CanCalibrate && CalibrationOutput?.Eligible == true && !string.IsNullOrWhiteSpace(ProfileName);

    private async Task EditProfileAsync(Func<string, OutputRow, string> edit, bool apply = false)
    {
        var name = ProfileName!.Trim();
        var output = CalibrationOutput!;
        ProfileBusy = true;
        try
        {
            ProfileStatus = await Task.Run(() => edit(name, output));
            await RefreshProfilesAsync();
            if (apply)
            {
                ActiveProfile = name.ToLowerInvariant();
            }
        }
        catch (CalibrationException exception)
        {
            ProfileStatus = exception.Message;
        }
        finally
        {
            ProfileBusy = false;
        }
    }

    private async Task RefreshProfilesAsync()
    {
        var active = ActiveProfile;
        ProfileNames = await Task.Run(_profiles.ListNames);
        ActiveProfile = ProfileNames.FirstOrDefault(name => string.Equals(name, active, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshSnapshot(EngineSnapshot? snapshot)
    {
        var previous = _snapshot;
        _snapshot = snapshot;
        Diagnostics = snapshot?.Endpoints.Select(endpoint => new DiagnosticRow(endpoint)).ToArray() ?? [];
        OnPropertyChanged(nameof(HasNoDiagnostics));
        OnPropertyChanged(nameof(SynchronizationStatus));
        Processing = snapshot is null ? "Start a session to view process usage." :
            $"Estimated process CPU: {CpuUsage(previous, snapshot)}   Working set: {Memory(snapshot.ProcessWorkingSetBytes)}   " +
            $"Managed heap: {Memory(snapshot.ManagedHeapBytes)}";
        VideoOffset = snapshot?.AudioVideoOffsetMilliseconds is { } offset
            ? $"Player offset: +{offset:0.0} ms audio late · {snapshot.AudioVideoOffsetEvidence}"
            : "Player offset unavailable. Start a Video session to calculate it.";
    }

    private static string Memory(long? bytes) => bytes is { } value ? $"{value / 1048576d:0.0} MiB" : "unavailable";

    private static string CpuUsage(EngineSnapshot? previous, EngineSnapshot current)
    {
        if (previous?.ProcessCpuTime is not { } before || current.ProcessCpuTime is not { } after ||
            current.Elapsed <= previous.Elapsed || after < before)
        {
            return "unavailable";
        }

        var cpu = (after - before).TotalSeconds / (current.Elapsed - previous.Elapsed).TotalSeconds;
        return $"{cpu / Environment.ProcessorCount:P1}";
    }

    private void UpdateLiveRows(IReadOnlyList<OutputRoute>? routes)
    {
        var byId = routes?.ToDictionary(route => route.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var output in Devices)
        {
            var requested = _desired.ContainsKey(output.Endpoint.Id) && !Stopping;
            output.UpdateRoute(requested ? byId?.GetValueOrDefault(output.Endpoint.Id) : null, requested);
        }

        OnPropertyChanged(nameof(ConnectedSummary));
        OnPropertyChanged(nameof(CastingCount));
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(StatusDetail));
        ChangeRouteCommand.NotifyCanExecuteChanged();
        RetryRouteCommand.NotifyCanExecuteChanged();
    }

    private PlaybackControls CreateControls() =>
        new(_desired.Values.ToArray(), (float)(MasterVolume / 100), AutoReconnect);

    private void PublishControls() => _run?.SetControls(CreateControls());

    private void OutputChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not OutputRow output || args.PropertyName is not (nameof(OutputRow.Selected) or nameof(OutputRow.Volume) or nameof(OutputRow.Delay)))
        {
            return;
        }

        var id = output.Endpoint.Id;
        _outputPreferences[id] = new OutputPreference(output.Selected, output.Volume, output.Delay, output.Name);
        if (args.PropertyName == nameof(OutputRow.Selected))
        {
            TogglePlaybackCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(StatusDetail));
        }
        else if (_desired.ContainsKey(id))
        {
            _desired[id] = new OutputRequest(id, (float)(output.Volume / 100), output.Delay);
            PublishControls();
        }

        PreferencesChanged?.Invoke();
    }
    private void UpdateAvailability()
    {
        OnPropertyChanged(nameof(CanConfigure));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanTune));
        OnPropertyChanged(nameof(CanCalibrate));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(HasNoOutputs));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(Transitioning));
        OnPropertyChanged(nameof(HasNoVisibleDevices));
        OnPropertyChanged(nameof(ShowDeviceHint));
        OnPropertyChanged(nameof(StartStopLabel));
        OnPropertyChanged(nameof(SynchronizationStatus));
        TogglePlaybackCommand.NotifyCanExecuteChanged();
        ChangeRouteCommand.NotifyCanExecuteChanged();
        StopPlaybackCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        RefreshOutputsCommand.NotifyCanExecuteChanged();
        RetryRouteCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Playing));
        NotifyProfileCommands();
    }

    private void NotifyProfileCommands()
    {
        ClearProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        LoadProfileEntryCommand.NotifyCanExecuteChanged();
        RemoveProfileEntryCommand.NotifyCanExecuteChanged();
    }

    partial void OnVisibleDevicesChanged(IReadOnlyList<OutputRow> value) => UpdateAvailability();

    partial void OnLoadingChanged(bool value) => UpdateAvailability();
    partial void OnStartingChanged(bool value) => UpdateAvailability();
    partial void OnRunningChanged(bool value) => UpdateAvailability();
    partial void OnStoppingChanged(bool value) => UpdateAvailability();
    partial void OnWaitingChanged(bool value) => UpdateAvailability();
    partial void OnAutoReconnectChanged(bool value)
    {
        PublishControls();
        PreferencesChanged?.Invoke();
    }
    partial void OnClosingChanged(bool value) => UpdateAvailability();
    partial void OnSourceChanged(ApplicationSource? value) => UpdateAvailability();
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnSettingsWarningChanged(string? value) => OnPropertyChanged(nameof(HasSettingsWarning));
    partial void OnSessionNoticeChanged(string? value) => OnPropertyChanged(nameof(HasNotice));
    partial void OnProfileStatusChanged(string? value) => OnPropertyChanged(nameof(HasProfileStatus));
    partial void OnProfileNameChanged(string? value) => NotifyProfileCommands();
    partial void OnCalibrationOutputChanged(OutputRow? value) => NotifyProfileCommands();
    partial void OnProfileBusyChanged(bool value) => UpdateAvailability();

    partial void OnDevicesChanged(IReadOnlyList<OutputRow> value) => UpdateAvailability();
    partial void OnOutputsChanged(IReadOnlyList<OutputRow> value) => UpdateAvailability();
    partial void OnPeakChanged(double value) => OnPropertyChanged(nameof(LevelText));
    partial void OnAppearanceChanged(Appearance value)
    {
        OnPropertyChanged(nameof(IsSystemAppearance));
        OnPropertyChanged(nameof(IsLightAppearance));
        OnPropertyChanged(nameof(IsDarkAppearance));
        PreferencesChanged?.Invoke();
    }

    // Segmented controls bind each option two-way, so mouse, arrow keys and assistive technology all select the same way.
    public bool IsSystemAppearance { get => Appearance == Appearance.System; set => ChooseAppearance(value, Appearance.System); }
    public bool IsLightAppearance { get => Appearance == Appearance.Light; set => ChooseAppearance(value, Appearance.Light); }
    public bool IsDarkAppearance { get => Appearance == Appearance.Dark; set => ChooseAppearance(value, Appearance.Dark); }
    public bool IsLowLatencyMode { get => Mode.Mode == SyncMode.LowLatency; set => ChooseMode(value, SyncMode.LowLatency); }
    public bool IsSynchronizedMode { get => Mode.Mode == SyncMode.Synchronized; set => ChooseMode(value, SyncMode.Synchronized); }
    public bool IsVideoMode { get => Mode.Mode == SyncMode.VideoSync; set => ChooseMode(value, SyncMode.VideoSync); }

    private void ChooseAppearance(bool chosen, Appearance appearance)
    {
        if (chosen)
        {
            Appearance = appearance;
        }
    }

    private void ChooseMode(bool chosen, SyncMode mode)
    {
        if (chosen && CanTune)
        {
            Mode = Modes.Single(choice => choice.Mode == mode);
        }
    }
    partial void OnCloseToTrayChanged(bool value) => PreferencesChanged?.Invoke();
    partial void OnBufferMillisecondsChanged(double value) => PreferencesChanged?.Invoke();
    partial void OnActiveProfileChanged(string? value)
    {
        if (value is not null)
        {
            ProfileName = value;
        }

        ClearProfileCommand.NotifyCanExecuteChanged();
        PreferencesChanged?.Invoke();
    }

    partial void OnSynchronizeChanged(bool value)
    {
        UpdateAvailability();
        OnPropertyChanged(nameof(ShowVideoOffset));
        PreferencesChanged?.Invoke();
    }

    partial void OnModeChanged(ModeChoice value)
    {
        OnPropertyChanged(nameof(ShowVideoOffset));
        OnPropertyChanged(nameof(IsLowLatencyMode));
        OnPropertyChanged(nameof(IsSynchronizedMode));
        OnPropertyChanged(nameof(IsVideoMode));
        PreferencesChanged?.Invoke();
    }

    partial void OnMasterVolumeChanged(double value)
    {
        PublishControls();
        PreferencesChanged?.Invoke();
    }
}
