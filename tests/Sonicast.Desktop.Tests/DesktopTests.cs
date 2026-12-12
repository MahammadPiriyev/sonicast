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
            Window = new WindowPlacement(900, 680, -1200, 215, true),
            Outputs = new() { [Available.Id] = new OutputPreference(true, 80, 0) },
        };
        store.Save(settings);
        var (read, warning) = store.Load();
        Assert.Null(warning);
        Assert.Equal(settings.Window, read.Window);
        Assert.Equal(settings.Appearance, read.Appearance);
        Assert.Equal(settings.Mode, read.Mode);
        Assert.Equal(42, read.MasterVolume);
        Assert.Equal(settings.Outputs[Available.Id], read.Outputs["FAKE:0"]);
        Assert.Empty(Directory.EnumerateFiles(_directory, "*.tmp"));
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
            Assert.Equal(0.2f, Assert.Single(audio.Run!.Gains), 3);
            model.MasterVolume = 50;
            output.Volume = 60;
            Assert.Equal(0.3f, Assert.Single(audio.Run.Gains), 3);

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
    public async Task ConnectStartsAndReconfiguresPlaybackAndLastDisconnectStops()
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
            await ChangeRouteAsync(model, firstRow);
            Assert.True(model.Running);
            Assert.True(firstRow.Connected);
            Assert.Equal("Disconnect", firstRow.RouteAction);
            Assert.False(secondRow.Connected);

            await ChangeRouteAsync(model, secondRow);
            Assert.True(firstRow.Connected);
            Assert.True(secondRow.Connected);
            Assert.Equal("2 connected", model.ConnectedSummary);

            await ChangeRouteAsync(model, firstRow);
            Assert.False(firstRow.Connected);
            Assert.True(secondRow.Connected);

            await ChangeRouteAsync(model, secondRow);
            Assert.False(model.Running);
            Assert.False(secondRow.Connected);
            Assert.Equal("Connect", secondRow.RouteAction);
            Assert.False(model.TogglePlaybackCommand.CanExecute(null));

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
    public async Task FailedNewRouteRestoresPreviouslyPlayingOutputs()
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
            await ChangeRouteAsync(model, firstRow);
            await ChangeRouteAsync(model, secondRow);
            Assert.True(firstRow.Connected);
            Assert.False(secondRow.Connected);
            Assert.Contains("Connection failed", secondRow.RouteDetail);
            Assert.Contains("Previous outputs were restored", model.Error);
            Assert.False(secondRow.Selected);
            Assert.Collection(audio.Requests,
                requested => Assert.Equal([Available.Id], requested),
                requested => Assert.Equal([Available.Id, second.Id], requested),
                requested => Assert.Equal([Available.Id], requested));
        }
        finally
        {
            await model.ShutdownAsync();
        }
    }

    private static Task ChangeRouteAsync(MainViewModel model, OutputRow output) =>
        model.ChangeRouteCommand.ExecuteAsync(output).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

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

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class TestAudio(IReadOnlyList<EndpointInfo> endpoints, string? refusedOutput = null) : IDesktopAudio
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowCleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string[]> Requests { get; } = new();
        public bool CleanedUp { get; private set; }
        public PlaybackRun? Run { get; private set; }

        public AudioInventory Discover() => new(endpoints, [ApplicationSource.SystemAudio], true);

        public void Play(PlaybackRequest request, PlaybackRun run)
        {
            Requests.Enqueue(request.Outputs.Select(output => output.Id).ToArray());
            if (request.Outputs.Any(output => output.Id == refusedOutput))
            {
                throw new InvalidOperationException("Output could not be opened.");
            }

            Run = run;
            run.Publish(new PlaybackState(new EngineSnapshot
            {
                Source = "test",
                Endpoints = request.Outputs.Select(output => new EndpointSnapshot
                {
                    EndpointId = output.Id,
                    DisplayName = output.Id,
                    State = PipelineState.Running,
                }).ToArray(),
            }, true));
            Started.TrySetResult();
            run.Stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            AllowCleanup.Task.GetAwaiter().GetResult();
            CleanedUp = true;
        }
    }
}
