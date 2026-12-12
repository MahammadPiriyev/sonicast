using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sonicast.Audio.Windows;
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
    private PlaybackRun? _run;
    private Task? _playbackTask;
    private ApplicationSource? _sessionSource;
    private OutputRow[] _runningOutputs = [];
    private EngineSnapshot? _snapshot;
    private bool _captureSupported;

    [ObservableProperty] private int _page;
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private bool _starting;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private bool _stopping;
    [ObservableProperty] private bool _changingRoutes;
    [ObservableProperty] private bool _profileBusy;
    [ObservableProperty] private bool _closing;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _settingsWarning;
    [ObservableProperty] private string? _sessionNotice;
    [ObservableProperty] private IReadOnlyList<ApplicationSource> _sources = [ApplicationSource.SystemAudio];
    [ObservableProperty] private ApplicationSource? _source = ApplicationSource.SystemAudio;
    [ObservableProperty] private IReadOnlyList<OutputRow> _devices = [];
    [ObservableProperty] private IReadOnlyList<OutputRow> _outputs = [];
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
    public string Version => $"Version {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";
    public bool ShowOverview => Page == 0;
    public bool ShowSynchronization => Page == 1;
    public bool ShowDevices => Page == 2;
    public bool ShowDiagnostics => Page == 3;
    public bool ShowSettings => Page == 4;
    public bool CanConfigure => !Loading && !Starting && !Running && !Stopping && !ChangingRoutes && !ProfileBusy && !Closing;
    public bool CanRefresh => !Loading && !Starting && !Stopping && !ChangingRoutes && !Closing;
    public bool CanCalibrate => CanConfigure && Synchronize;
    public bool HasDevices => Devices.Count > 0;
    public bool HasNoDevices => !Loading && !HasDevices;
    public bool HasNoOutputs => !Loading && Outputs.Count == 0;
    public bool HasNoDiagnostics => Diagnostics.Count == 0;
    public bool CanTune => CanConfigure && Synchronize;
    public bool ShowVideoOffset => Mode.Mode == SyncMode.VideoSync && Synchronize;
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasSettingsWarning => !string.IsNullOrWhiteSpace(SettingsWarning);
    public bool HasNotice => !string.IsNullOrWhiteSpace(SessionNotice);
    public bool HasProfileStatus => !string.IsNullOrWhiteSpace(ProfileStatus);
    public string Status => Closing ? "Quitting" : ChangingRoutes ? "Updating outputs" : Stopping ? "Stopping" :
        Starting ? "Starting" : Running ? "Playing" : "Ready";
    public string StartStopLabel => Stopping || Running ? "Stop" : Starting ? "Cancel" : "Start";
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
            Source = Sources.Contains(selectedSource) ? selectedSource : ApplicationSource.SystemAudio;
            var calibrationId = CalibrationOutput?.Endpoint.Id;
            foreach (var row in Devices)
            {
                row.PropertyChanged -= OutputChanged;
            }

            Devices = inventory.Outputs.Select(endpoint => new OutputRow(endpoint,
                _outputPreferences.GetValueOrDefault(endpoint.Id) ?? new OutputPreference(), ChangeRouteCommand)).ToArray();
            // Keep a disconnected selection visible for the duration of its current session.
            Outputs = Running
                ? Devices.Where(row => row.Eligible || _runningOutputs.Any(output => output.Endpoint.Id == row.Endpoint.Id)).ToArray()
                : Devices.Where(row => row.Eligible).ToArray();
            foreach (var row in Devices)
            {
                row.PropertyChanged += OutputChanged;
            }

            CalibrationOutput = Outputs.FirstOrDefault(row => row.Endpoint.Id == calibrationId)
                ?? Outputs.FirstOrDefault(row => row.Selected) ?? Outputs.FirstOrDefault();
            UpdateLiveRows();
            UpdateAvailability();
            if (!_captureSupported)
            {
                Error = "System and application capture require Windows build 20348 or later.";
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
            Error = $"Audio devices could not be refreshed. {exception.Message}";
        }
        finally
        {
            Loading = false;
        }
    }

    public bool CanTogglePlayback() => !Closing && !ChangingRoutes && ((Running || Starting) && !Stopping ||
        CanConfigure && _captureSupported && Source is not null && Outputs.Any(output => output.Selected));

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

        _playbackTask = PlayAsync(Source!, Outputs.Where(output => output.Selected).ToArray());
        return _playbackTask;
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

    private bool CanStopPlayback() => !ChangingRoutes && !Stopping && (Starting || Running);

    private bool CanChangeRoute(OutputRow? output) => !Loading && !Starting && !Stopping && !ChangingRoutes &&
        !ProfileBusy && !Closing && _captureSupported && (Running ? _sessionSource : Source) is not null &&
        output is not null && Devices.Contains(output) && (output.Connected || output.Eligible);

    [RelayCommand(CanExecute = nameof(CanChangeRoute))]
    private async Task ChangeRouteAsync(OutputRow? output)
    {
        if (!CanChangeRoute(output) || output is null)
        {
            return;
        }

        var source = Running ? _sessionSource! : Source!;
        var disconnecting = output.Connected;
        var previous = Devices.Where(row => row.Connected && row.Eligible).ToArray();
        var desired = disconnecting ? previous.Where(row => row != output).ToArray() : [.. previous, output];
        ChangingRoutes = true;
        output.PendingStatus = disconnecting ? "Disconnecting…" : "Connecting…";
        Error = null;
        output.ConnectionFailed = false;
        try
        {
            if (Running)
            {
                StopPlayback();
                await (_playbackTask ?? Task.CompletedTask);
            }

            if (Closing)
            {
                return;
            }

            if (desired.Length == 0)
            {
                RememberRoutes(output);
                return;
            }

            if (!await StartRouteSessionAsync(source, desired))
            {
                if (Closing)
                {
                    return;
                }

                var failure = Error ?? "The audio session could not start.";
                var restored = previous.Length > 0 && await StartRouteSessionAsync(source, previous);
                Error = $"Could not {(disconnecting ? "disconnect" : "connect")} {output.Name}. {failure}" +
                    (restored ? " Previous outputs were restored." : string.Empty);
                if (!disconnecting)
                {
                    output.ConnectionFailed = true;
                }

                return;
            }

            if (!disconnecting && !output.Connected)
            {
                output.ConnectionFailed = true;
                var reason = _snapshot?.Endpoints.FirstOrDefault(endpoint => endpoint.EndpointId == output.Endpoint.Id)?.Error;
                Error = string.IsNullOrWhiteSpace(reason) ? $"Could not connect {output.Name}." :
                    $"Could not connect {output.Name}. {reason}";
            }

            RememberRoutes(output);
        }
        finally
        {
            output.PendingStatus = null;
            ChangingRoutes = false;
        }
    }

    private async Task<bool> StartRouteSessionAsync(ApplicationSource source, OutputRow[] outputs)
    {
        var startup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _playbackTask = PlayAsync(source, outputs, startup);
        var started = await startup.Task;
        Poll();
        return started && Running && !Closing;
    }

    private void RememberRoutes(OutputRow changedOutput)
    {
        foreach (var row in Devices.Where(row => row.Eligible))
        {
            row.Selected = row.Connected;
        }

        if (!changedOutput.Eligible && !changedOutput.Connected &&
            _outputPreferences.TryGetValue(changedOutput.Endpoint.Id, out var preference) && preference.Selected)
        {
            _outputPreferences[changedOutput.Endpoint.Id] = preference with { Selected = false };
            PreferencesChanged?.Invoke();
        }
    }

    private async Task PlayAsync(ApplicationSource source, OutputRow[] outputs, TaskCompletionSource<bool>? startup = null)
    {
        Error = null;
        SessionNotice = null;
        _runningOutputs = outputs;
        _sessionSource = source;
        var request = new PlaybackRequest(source, outputs.Select(output =>
            new OutputRequest(output.Endpoint.Id, (float)(output.Volume / 100), output.Delay)).ToArray(),
            (float)(MasterVolume / 100), Synchronize, Mode.Mode, BufferMilliseconds, ActiveProfile);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_exit.Token);
        _requestStop = stop.Cancel;
        var run = new PlaybackRun(stop.Token, _exit.Token, EffectiveGains(), startup);
        _run = run;
        Starting = true;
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
            _sessionSource = null;
            _runningOutputs = [];
            Starting = false;
            Running = false;
            Stopping = false;
            Peak = 0;
            Outputs = Devices.Where(output => output.Eligible).ToArray();
            startup?.TrySetResult(false);
        }
    }

    public void Poll()
    {
        if (_run is not { } run)
        {
            return;
        }

        var state = run.State;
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

        if (state.Error is not null)
        {
            Error = state.Error;
        }

        SessionNotice = state.Notice;
        var peak = run.TakePeak();
        Peak = Running && !Stopping ? Math.Max(peak, Peak * 0.75) : 0;
        if (!ReferenceEquals(state.Snapshot, _snapshot))
        {
            RefreshSnapshot(state.Snapshot);
        }
    }

    public DesktopSettings GetSettings(WindowPlacement placement) => new()
    {
        Appearance = Appearance,
        Synchronize = Synchronize,
        Mode = Mode.Mode,
        BufferMilliseconds = BufferMilliseconds,
        MasterVolume = MasterVolume,
        CloseToTray = CloseToTray,
        ActiveProfile = ActiveProfile,
        Window = placement,
        Outputs = new(_outputPreferences, StringComparer.OrdinalIgnoreCase),
    };

    public async Task ShutdownAsync()
    {
        Closing = true;
        _exit.Cancel();
        await Task.WhenAll(_playbackTask ?? Task.CompletedTask,
            ChangeRouteCommand.ExecutionTask ?? Task.CompletedTask,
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
        }
    }

    [RelayCommand]
    private void OpenCalibration() => Page = 1;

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
        UpdateLiveRows();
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

    private void UpdateLiveRows()
    {
        foreach (var output in Devices)
        {
            output.UpdateLive(_snapshot?.Endpoints.FirstOrDefault(endpoint =>
                string.Equals(endpoint.EndpointId, output.Endpoint.Id, StringComparison.OrdinalIgnoreCase)), Running && !Stopping);
        }

        OnPropertyChanged(nameof(ConnectedSummary));
        ChangeRouteCommand.NotifyCanExecuteChanged();
    }

    private float[] EffectiveGains() => _runningOutputs.Select(output =>
        (float)((_outputPreferences.GetValueOrDefault(output.Endpoint.Id)?.Volume ?? output.Volume) * MasterVolume / 10000)).ToArray();

    private void OutputChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not OutputRow output || args.PropertyName is not (nameof(OutputRow.Selected) or nameof(OutputRow.Volume) or nameof(OutputRow.Delay)))
        {
            return;
        }

        var previous = _outputPreferences.GetValueOrDefault(output.Endpoint.Id) ?? new OutputPreference();
        _outputPreferences[output.Endpoint.Id] = new(output.Eligible ? output.Selected : previous.Selected, output.Volume, output.Delay);
        if (args.PropertyName == nameof(OutputRow.Selected))
        {
            TogglePlaybackCommand.NotifyCanExecuteChanged();
        }

        if (args.PropertyName == nameof(OutputRow.Volume))
        {
            _run?.SetGains(EffectiveGains());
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
        OnPropertyChanged(nameof(StartStopLabel));
        OnPropertyChanged(nameof(SynchronizationStatus));
        TogglePlaybackCommand.NotifyCanExecuteChanged();
        ChangeRouteCommand.NotifyCanExecuteChanged();
        StopPlaybackCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        NotifyProfileCommands();
    }

    private void NotifyProfileCommands()
    {
        ClearProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        LoadProfileEntryCommand.NotifyCanExecuteChanged();
        RemoveProfileEntryCommand.NotifyCanExecuteChanged();
    }

    partial void OnPageChanged(int value)
    {
        OnPropertyChanged(nameof(ShowOverview));
        OnPropertyChanged(nameof(ShowSynchronization));
        OnPropertyChanged(nameof(ShowDevices));
        OnPropertyChanged(nameof(ShowDiagnostics));
        OnPropertyChanged(nameof(ShowSettings));
    }

    partial void OnLoadingChanged(bool value) => UpdateAvailability();
    partial void OnStartingChanged(bool value) => UpdateAvailability();
    partial void OnRunningChanged(bool value)
    {
        UpdateLiveRows();
        UpdateAvailability();
    }

    partial void OnStoppingChanged(bool value)
    {
        UpdateLiveRows();
        UpdateAvailability();
    }

    partial void OnChangingRoutesChanged(bool value) => UpdateAvailability();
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
    partial void OnAppearanceChanged(Appearance value) => PreferencesChanged?.Invoke();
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
        PreferencesChanged?.Invoke();
    }

    partial void OnMasterVolumeChanged(double value)
    {
        _run?.SetGains(EffectiveGains());
        PreferencesChanged?.Invoke();
    }
}
