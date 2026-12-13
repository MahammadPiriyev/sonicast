using System.Collections.Concurrent;
using Sonicast.Audio.Windows;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;
using Sonicast.Desktop.Audio;
using Sonicast.Desktop.Settings;
using Sonicast.Desktop.ViewModels;

namespace Sonicast.Desktop.Tests;

public sealed class DesktopTests : IDisposable
{
    private static readonly EndpointInfo Available = new()
    {
        Id = "fake:0",
        FriendlyName = "Available output",
        State = EndpointState.Active,
        MixFormat = AudioFormat.Float32(48000, 2),
    };

    private readonly string _directory = Directory.CreateTempSubdirectory("sonicast-desktop-").FullName;

    [Fact]
    public void PreferencesRoundTripIncludingOlderOrUnavailableOutputIds()
    {
        var store = new SettingsStore(Path.Combine(_directory, "desktop.json"));
        Assert.Null(store.Load().Warning);
        var settings = new DesktopSettings
        {
            Appearance = Appearance.Dark,
            MasterVolume = 42,
            Mode = SyncMode.VideoSync,
            AutoReconnect = false,
            Window = new WindowPlacement(900, 680, -1200, 215, true),
            Outputs = new() { [Available.Id] = new OutputPreference(true, 80, 0) },
        };
        store.Save(settings);
        var (read, warning) = store.Load();
        Assert.Null(warning);
        Assert.Equal(settings.Window, read.Window);
        Assert.Equal(settings.Appearance, read.Appearance);
        Assert.Equal(settings.Mode, read.Mode);
        Assert.False(read.AutoReconnect);
        Assert.Equal(42, read.MasterVolume);
        Assert.Equal(settings.Outputs[Available.Id], read.Outputs["FAKE:0"]);
        Assert.Empty(Directory.EnumerateFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void AboutShowsTheFullProductVersionWithoutABuildHash()
    {
        using var model = new MainViewModel(new TestAudio([]), new(_directory), new DesktopSettings(), null);
        Assert.Matches(@"^Version \d+\.\d+\.\d+(-[a-z]+\.\d+)?$", model.Version);
    }

    [Fact]
    public void CorruptOrUnsupportedSettingsLoadDefaults()
    {
        var path = Path.Combine(_directory, "desktop.json");
        var store = new SettingsStore(path);
        File.WriteAllText(path, "{");
        Assert.NotNull(store.Load().Warning);
        store.Save(new DesktopSettings { Version = 99, MasterVolume = 91 });
        var (settings, warning) = store.Load();
        Assert.NotNull(warning);
        Assert.Equal(20, settings.MasterVolume);
    }

    [Fact]
    public async Task ViewModelFiltersNativeAndInactiveOutputsAndRemembersSelection()
    {
        var native = Available with { Id = "native", IsNative = true };
        var unplugged = Available with { Id = "unplugged", State = EndpointState.Unplugged };
        var settings = new DesktopSettings { Outputs = new() { [Available.Id] = new(true, 64, 120) } };
        using var model = new MainViewModel(new TestAudio([native, Available, unplugged]), new(_directory), settings, null);
        await model.RefreshAsync();

        var output = Assert.Single(model.Outputs);
        Assert.Equal(3, model.Devices.Count);
        Assert.True(output.Selected);
        Assert.Equal(120, output.Delay);
        Assert.Equal(64, output.Volume);
        Assert.True(model.TogglePlaybackCommand.CanExecute(null));
        Assert.All(model.Devices.Where(row => row != output), row => Assert.False(row.RouteCommand.CanExecute(row)));
        output.Selected = false;
        Assert.False(model.TogglePlaybackCommand.CanExecute(null));
        Assert.False(model.GetSettings(new WindowPlacement()).Outputs[Available.Id].Selected);
    }

    [Fact]
    public async Task StartStopAndQuitAwaitCleanupAndApplyLiveGains()
    {
        var audio = new TestAudio([Available]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var output = Assert.Single(model.Outputs);
        output.Selected = true;
        var playback = model.TogglePlaybackCommand.ExecuteAsync(null);
        try
        {
            await audio.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            model.Poll();
            Assert.True(model.Running);
            Assert.False(model.CanConfigure);
            Assert.Equal(0.2f, audio.Run!.Controls.MasterVolume * Assert.Single(audio.Run.Controls.Outputs).Volume, 3);
            model.MasterVolume = 50;
            output.Volume = 60;
            Assert.Equal(0.3f, audio.Run.Controls.MasterVolume * Assert.Single(audio.Run.Controls.Outputs).Volume, 3);

            await model.TogglePlaybackCommand.ExecuteAsync(null);
            var shutdown = model.ShutdownAsync();
            Assert.False(shutdown.IsCompleted);
            audio.AllowCleanup.TrySetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(playback.IsCompletedSuccessfully);
            Assert.True(audio.CleanedUp);
            Assert.False(model.Running);
        }
        finally
        {
            audio.AllowCleanup.TrySetResult();
            await model.ShutdownAsync();
        }
    }

    [Fact]
    public async Task ConnectUpdatesTheSameSessionAndLastDisconnectStops()
    {
        var second = Available with { Id = "fake:1", FriendlyName = "Second output" };
        var audio = new TestAudio([Available, second]);
        audio.AllowCleanup.SetResult();
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var firstRow = model.Outputs[0];
        var secondRow = model.Outputs[1];

        try
        {
            model.ChangeRouteCommand.Execute(firstRow);
            await ObserveAsync(model, () => firstRow.Connected);
            Assert.True(model.Running);
            Assert.True(firstRow.Connected);
            Assert.Equal("Disconnect", firstRow.RouteAction);
            Assert.False(secondRow.Connected);

            model.ChangeRouteCommand.Execute(secondRow);
            await ObserveAsync(model, () => secondRow.Connected);
            Assert.True(firstRow.Connected);
            Assert.True(secondRow.Connected);
            Assert.Equal("2 connected", model.ConnectedSummary);

            model.ChangeRouteCommand.Execute(firstRow);
            await ObserveAsync(model, () => audio.Requests.Count == 3 && !firstRow.Connected);
            Assert.False(firstRow.Connected);
            Assert.True(secondRow.Connected);

            model.ChangeRouteCommand.Execute(secondRow);
            await ObserveAsync(model, () => !model.Running && !model.Stopping);
            Assert.False(model.Running);
            Assert.False(secondRow.Connected);
            Assert.Equal("Connect", secondRow.RouteAction);
            Assert.False(model.TogglePlaybackCommand.CanExecute(null));
            Assert.Equal(1, audio.Sessions);

            Assert.Collection(audio.Requests,
                requested => Assert.Equal([Available.Id], requested),
                requested => Assert.Equal([Available.Id, second.Id], requested),
                requested => Assert.Equal([second.Id], requested));
        }
        finally
        {
            await model.ShutdownAsync();
        }
    }

    [Fact]
    public async Task FailedNewRouteLeavesTheExistingOutputActiveAndCanBeRemoved()
    {
        var second = Available with { Id = "fake:1", FriendlyName = "Second output" };
        var audio = new TestAudio([Available, second], refusedOutput: second.Id);
        audio.AllowCleanup.SetResult();
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var firstRow = model.Outputs[0];
        var secondRow = model.Outputs[1];

        try
        {
            model.ChangeRouteCommand.Execute(firstRow);
            await ObserveAsync(model, () => firstRow.Connected);
            model.ChangeRouteCommand.Execute(secondRow);
            await ObserveAsync(model, () => secondRow.Lifecycle == OutputLifecycle.Failed);
            Assert.True(firstRow.Connected);
            Assert.False(secondRow.Connected);
            Assert.Contains("Connection failed", secondRow.RouteDetail);
            Assert.True(secondRow.Selected);
            Assert.Equal(1, audio.Sessions);
            model.ChangeRouteCommand.Execute(secondRow);
            await ObserveAsync(model, () => audio.Requests.Count == 3 && !secondRow.Requested);
            Assert.False(secondRow.Selected);
            Assert.True(firstRow.Connected);
        }
        finally
        {
            await model.ShutdownAsync();
        }
    }

    private static async Task ObserveAsync(MainViewModel model, Func<bool> condition)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            model.Poll();
            if (condition())
            {
                return;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        while (deadline.Elapsed < TimeSpan.FromSeconds(7));

        Assert.Fail("The requested device state was not published.");
    }

    [Fact]
    public void ApplicationProfilePreservesMeasuredEvidenceAndHonorsExplicitZero()
    {
        var store = new CalibrationStore(_directory);
        var now = DateTimeOffset.UtcNow;
        store.Set("desk", Available, 125, null, now, 175, CalibrationStore.EvidenceMeasured);
        var other = Available with { Id = "fake:1" };
        store.Set("desk", other, 30, null, now.AddDays(-31), 100, CalibrationStore.EvidenceEstimated);
        var request = new PlaybackRequest(ApplicationSource.SystemAudio,
            [new(Available.Id, 0.4f, 0), new(other.Id, 1f, null)], 0.5f, true, SyncMode.VideoSync, 60, "desk");

        var options = WindowsDesktopAudio.CreateOptions(request, [Available, other],
            SourceKind.ProcessLoopback, store, now, out var notice);

        Assert.Equal(0, options.EndpointDelayMilliseconds[Available.Id]);
        Assert.Equal(175, options.EndpointOutputLatencyMilliseconds[Available.Id]);
        Assert.Equal(0.2f, options.Gains[Available.Id], 3);
        Assert.Contains(Available.Id, options.MeasuredOutputLatencyEndpointIds);
        Assert.False(options.EndpointOutputLatencyMilliseconds.ContainsKey(other.Id));
        Assert.Contains("older than 30 days", notice);
        Assert.Equal("desk", Assert.Single(store.ListNames()));
    }

    [Fact]
    public async Task DevicesAddedDuringASessionAppearAfterItStops()
    {
        var audio = new TestAudio([Available]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        Assert.Single(model.Outputs).Selected = true;
        var playback = model.TogglePlaybackCommand.ExecuteAsync(null);
        await audio.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        model.Poll();

        // The session publishes no new inventory, as when a device arrives while the old session is draining.
        var added = Available with { Id = "fake:added", FriendlyName = "Added output" };
        audio.Endpoints = [Available, added];
        audio.AllowCleanup.TrySetResult();
        await model.TogglePlaybackCommand.ExecuteAsync(null);
        await playback.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (model.RefreshOutputsCommand.ExecutionTask is { } refresh)
        {
            await refresh.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.False(model.Running);
        Assert.Contains(model.Devices, row => row.Endpoint.Id == added.Id);
    }

    [Fact]
    public async Task StartAndStopKeepTheDeviceListsWhenTheirRowsAreUnchanged()
    {
        var audio = new TestAudio([Available]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        Assert.Single(model.Outputs).Selected = true;
        var visible = model.VisibleDevices;
        var outputs = model.Outputs;

        var playback = model.TogglePlaybackCommand.ExecuteAsync(null);
        await audio.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        model.Poll();
        Assert.True(model.Running);
        audio.AllowCleanup.TrySetResult();
        await model.TogglePlaybackCommand.ExecuteAsync(null);
        await playback.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (model.RefreshOutputsCommand.ExecutionTask is { } refresh)
        {
            await refresh.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        // Replacing a list rebuilds every row view bound to it; repeated rebuilds retained memory in the app.
        Assert.Same(visible, model.VisibleDevices);
        Assert.Same(outputs, model.Outputs);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class TestAudio(IReadOnlyList<EndpointInfo> endpoints, string? refusedOutput = null) : IDesktopAudio
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowCleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string[]> Requests { get; } = new();
        public int Sessions { get; private set; }
        public bool CleanedUp { get; private set; }
        public PlaybackRun? Run { get; private set; }
        public IReadOnlyList<EndpointInfo> Endpoints { get; set; } = endpoints;

        public AudioInventory Discover() => new(Endpoints, [ApplicationSource.SystemAudio], true);

        public void Play(PlaybackRequest request, PlaybackRun run)
        {
            Sessions++;
            Run = run;
            do
            {
                var outputs = run.Controls.Outputs;
                Requests.Enqueue(outputs.Select(output => output.Id).ToArray());
                var routes = outputs.Select(output => new OutputRoute(output.Id,
                    output.Id == refusedOutput ? OutputLifecycle.Failed : OutputLifecycle.Active, null)).ToArray();
                run.Publish(new PlaybackState(new EngineSnapshot
                {
                    Source = "test",
                    Endpoints = routes.Where(route => route.Lifecycle == OutputLifecycle.Active).Select(route => new EndpointSnapshot
                    {
                        EndpointId = route.Id,
                        DisplayName = route.Id,
                        State = PipelineState.Running,
                    }).ToArray(),
                }, Running: true, Routes: routes));
                Started.TrySetResult();
            }
            while (WaitHandle.WaitAny([run.Stop.WaitHandle, run.Wake], TimeSpan.FromSeconds(10)) == 1);

            AllowCleanup.Task.GetAwaiter().GetResult();
            CleanedUp = true;
        }
    }
}
