using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;
using Sonicast.Desktop.Audio;
using Sonicast.Desktop.Settings;
using Sonicast.Desktop.ViewModels;

namespace Sonicast.Desktop.Tests;

public sealed class DeviceVolumeTests : IDisposable
{
    private static readonly EndpointInfo Output = new()
    {
        Id = "fake:volume",
        FriendlyName = "Volume output",
        State = EndpointState.Active,
        MixFormat = AudioFormat.Float32(48000, 2),
    };

    private readonly string _directory = Directory.CreateTempSubdirectory("sonicast-volume-").FullName;

    public DeviceVolumeTests() =>
        // Notifications are applied inline when no UI context is present, which keeps these checks deterministic.
        SynchronizationContext.SetSynchronizationContext(null);

    [Fact]
    public async Task WindowsChangesUpdateTheRowWithoutEchoingBack()
    {
        var audio = new VolumeAudio([Output]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var row = Assert.Single(model.Devices);
        var volume = audio.Opened[Output.Id].Single();

        Assert.True(row.HasDeviceVolume);
        Assert.Equal(40, row.DeviceVolume);
        volume.RaiseExternal(0.73f, muted: true);

        Assert.Equal(73, row.DeviceVolume);
        Assert.True(row.DeviceMuted);
        Assert.Empty(volume.Writes);
        Assert.Equal(100, row.Volume);
    }

    [Fact]
    public async Task RowChangesSetTheWindowsVolumeAndMuteOnce()
    {
        var audio = new VolumeAudio([Output]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var row = Assert.Single(model.Devices);
        var volume = audio.Opened[Output.Id].Single();

        row.ToggleMuteCommand.Execute(null);
        Assert.Equal(["mute:True"], volume.Writes);
        row.DeviceVolume = 55;

        Assert.Equal(["mute:True", "volume:0.55", "mute:False"], volume.Writes);
        Assert.False(row.DeviceMuted);
        Assert.Equal(100, row.Volume);
    }

    [Fact]
    public async Task VolumeControlFollowsTheDeviceLifecycle()
    {
        var audio = new VolumeAudio([Output]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var first = audio.Opened[Output.Id].Single();

        audio.Endpoints = [Output with { State = EndpointState.Unplugged }];
        await model.RefreshAsync();
        var row = Assert.Single(model.Devices);
        Assert.True(first.Disposed);
        Assert.False(row.HasDeviceVolume);
        Assert.Equal(1, first.Subscribers);

        audio.Endpoints = [Output];
        await model.RefreshAsync();
        Assert.Equal(2, audio.Opened[Output.Id].Count);
        Assert.True(row.HasDeviceVolume);

        model.Dispose();
        Assert.All(audio.Opened[Output.Id], control => Assert.True(control.Disposed));
    }

    [Fact]
    public async Task ADeviceThatReturnsBetweenSnapshotsKeepsFollowingWindows()
    {
        var audio = new VolumeAudio([Output]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var row = Assert.Single(model.Devices);
        var stale = audio.Opened[Output.Id].Single();

        // The device was removed and returned before the next inventory, so both snapshots show it active.
        await model.RefreshAsync();
        var renewed = audio.Opened[Output.Id][^1];

        Assert.NotSame(stale, renewed);
        Assert.True(stale.Disposed);
        Assert.True(row.HasDeviceVolume);
        renewed.RaiseExternal(0.2f, muted: false);
        Assert.Equal(20, row.DeviceVolume);
        row.DeviceVolume = 35;
        Assert.Equal(["volume:0.35"], renewed.Writes);
        Assert.Empty(stale.Writes);
    }

    [Fact]
    public async Task RenewingAVolumeControlDoesNotHideTheSlider()
    {
        var audio = new VolumeAudio([Output]);
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var row = Assert.Single(model.Devices);
        var changes = new List<bool>();
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(OutputRow.HasDeviceVolume))
            {
                changes.Add(row.HasDeviceVolume);
            }
        };

        await model.RefreshAsync();

        Assert.DoesNotContain(false, changes);
        Assert.True(row.HasDeviceVolume);
    }

    [Fact]
    public async Task DevicesWithoutAWindowsVolumeFallBackToTheSonicastLevel()
    {
        var audio = new VolumeAudio([Output]) { Supported = false };
        using var model = new MainViewModel(audio, new(_directory), new DesktopSettings(), null);
        await model.RefreshAsync();
        var row = Assert.Single(model.Devices);

        Assert.False(row.HasDeviceVolume);
        Assert.True(row.UsesSonicastLevel);
        row.ToggleMuteCommand.Execute(null);
        Assert.False(row.DeviceMuted);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class VolumeAudio(IReadOnlyList<EndpointInfo> endpoints) : IDesktopAudio
    {
        public IReadOnlyList<EndpointInfo> Endpoints { get; set; } = endpoints;
        public bool Supported { get; init; } = true;
        public Dictionary<string, List<FakeVolume>> Opened { get; } = [];

        public AudioInventory Discover() => new(Endpoints, [ApplicationSource.SystemAudio], true);

        public IEndpointVolume? OpenVolume(string endpointId)
        {
            if (!Supported)
            {
                return null;
            }

            var volume = new FakeVolume();
            if (!Opened.TryGetValue(endpointId, out var list))
            {
                Opened[endpointId] = list = [];
            }

            list.Add(volume);
            return volume;
        }

        public void Play(PlaybackRequest request, PlaybackRun run) => throw new NotSupportedException();
    }

    private sealed class FakeVolume : IEndpointVolume
    {
        private Action<float, bool>? _changed;

        public float Volume { get; private set; } = 0.4f;
        public bool Muted { get; private set; }
        public List<string> Writes { get; } = [];
        public bool Disposed { get; private set; }
        public int Subscribers { get; private set; }

        public event Action<float, bool>? Changed
        {
            add
            {
                _changed += value;
                Subscribers++;
            }
            remove => _changed -= value;
        }

        public void SetVolume(float volume)
        {
            Volume = volume;
            Writes.Add(FormattableString.Invariant($"volume:{volume:0.##}"));
        }

        public void SetMuted(bool muted)
        {
            Muted = muted;
            Writes.Add($"mute:{muted}");
        }

        public float ReadPeak() => 0;

        public void RaiseExternal(float volume, bool muted)
        {
            Volume = volume;
            Muted = muted;
            _changed?.Invoke(volume, muted);
        }

        public void Dispose()
        {
            Assert.Null(_changed);
            Disposed = true;
        }
    }
}
