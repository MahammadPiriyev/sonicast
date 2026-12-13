using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sonicast.Audio.Windows;
using Sonicast.Core.Endpoints;
using Sonicast.Desktop.Audio;
using Sonicast.Desktop.Settings;

namespace Sonicast.Desktop.ViewModels;

/// <summary>
/// One Windows playback device. <see cref="Volume"/> is the Sonicast gain for this output; <see cref="DeviceVolume"/>
/// mirrors the Windows endpoint volume and is only meaningful when <see cref="HasDeviceVolume"/> is true.
/// </summary>
internal sealed partial class OutputRow : ObservableObject, IDisposable
{
    // Owned: released when the endpoint leaves the active state, the row is dropped, or the model is disposed.
    private IEndpointVolume? _endpointVolume;
    // Subscribed to _endpointVolume and bound to it, so a late callback from a replaced control is recognised.
    private Action<float, bool>? _deviceHandler;
    private SynchronizationContext? _context;
    private bool _applyingDeviceState;

    [ObservableProperty] private bool _selected;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private double? _delay;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteAction), nameof(RouteActionName), nameof(CanRetry), nameof(StatusText), nameof(CanSwitch))]
    private bool _requested;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Connected), nameof(RouteDetail), nameof(CanRetry), nameof(StatusText),
        nameof(Busy), nameof(Attention), nameof(IsProtected), nameof(Eligible), nameof(Live), nameof(CanSwitch))]
    private OutputLifecycle _lifecycle;
    [ObservableProperty] private string? _routeError;
    [ObservableProperty] private double _deviceVolume;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteActionName))]
    private bool _deviceMuted;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSonicastLevel))]
    private bool _hasDeviceVolume;
    [ObservableProperty] private double _level;

    public OutputRow(EndpointInfo endpoint, OutputPreference preference, ICommand routeCommand, ICommand retryCommand)
    {
        Endpoint = endpoint;
        RouteCommand = routeCommand;
        RetryCommand = retryCommand;
        _volume = preference.Volume;
        _delay = preference.Delay;
        _selected = preference.Selected;
    }

    public EndpointInfo Endpoint { get; private set; }
    public ICommand RouteCommand { get; }
    public ICommand RetryCommand { get; }
    public string Name => Endpoint.FriendlyName;
    public bool Eligible => Endpoint.State == EndpointState.Active && !Endpoint.IsNative && Lifecycle != OutputLifecycle.Protected;
    public bool Connected => Lifecycle == OutputLifecycle.Active;
    public bool IsProtected => Lifecycle == OutputLifecycle.Protected;
    public bool Busy => Lifecycle is OutputLifecycle.Connecting or OutputLifecycle.Recovering;
    public bool Attention => Lifecycle == OutputLifecycle.Failed;
    public bool Present => Endpoint.State == EndpointState.Active;

    /// <summary>The switch is offered for devices Sonicast can cast to, and to release a device that went away.</summary>
    public bool CanSwitch => !IsProtected && (Present || Requested);

    /// <summary>True while this device is producing sound: casting from Sonicast or playing natively as the default.</summary>
    public bool Live => Lifecycle is OutputLifecycle.Active or OutputLifecycle.Protected;

    /// <summary>Without a Windows volume control the row slider adjusts the Sonicast level instead.</summary>
    public bool UsesSonicastLevel => !HasDeviceVolume;
    public bool CanRetry => Requested && Eligible && Lifecycle is OutputLifecycle.Available or OutputLifecycle.Failed;

    public string Transport => Endpoint.Transport switch
    {
        EndpointTransport.Usb => "USB",
        EndpointTransport.DigitalDisplay => "HDMI / DisplayPort",
        EndpointTransport.Internal => "Built-in / analog",
        EndpointTransport.Unknown => "Audio output",
        _ => Endpoint.Transport.ToString(),
    };

    /// <summary>Resource key suffix for the device icon.</summary>
    public string IconKey
    {
        get
        {
            var form = (Endpoint as WindowsEndpointInfo)?.FormFactor;
            return form switch
            {
                "Headphones" or "Headset" => Endpoint.Transport == EndpointTransport.Bluetooth ? "Earbuds" : "Headphones",
                _ when Endpoint.Transport == EndpointTransport.Bluetooth => "Bluetooth",
                _ when Endpoint.Transport == EndpointTransport.DigitalDisplay || form == "DigitalAudioDisplayDevice" => "Display",
                _ when Endpoint.Transport == EndpointTransport.Usb => "Usb",
                _ => "Speaker",
            };
        }
    }

    public string RouteAction => Requested ? "Disconnect" : "Connect";
    public string RouteActionName => $"{RouteAction} {Name}";
    public string RetryActionName => $"Retry connection to {Name}";
    public string RouteDetail => $"{Transport}  /  {Status}";
    public string StatusText => Status;

    private string Status => Lifecycle switch
    {
        OutputLifecycle.Protected => "Windows default, plays directly",
        OutputLifecycle.Active => "Casting",
        OutputLifecycle.Connecting => "Connecting…",
        OutputLifecycle.Recovering => "Reconnecting…",
        OutputLifecycle.Failed => "Connection failed",
        OutputLifecycle.Disconnected when Requested => "Disconnected, waiting for it to return",
        OutputLifecycle.Disconnected => "Not connected",
        _ => Transport,
    };

    public override string ToString() => Name;

    public void UpdateEndpoint(EndpointInfo endpoint)
    {
        if (Endpoint == endpoint)
        {
            return;
        }

        Endpoint = endpoint;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(RouteActionName));
        OnPropertyChanged(nameof(RetryActionName));
        OnPropertyChanged(nameof(RouteDetail));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(Eligible));
        OnPropertyChanged(nameof(Present));
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(IconKey));
    }

    public void UpdateRoute(OutputRoute? route, bool requested)
    {
        Requested = requested;
        Lifecycle = route?.Lifecycle ?? (Endpoint.State != EndpointState.Active ? OutputLifecycle.Disconnected :
            Endpoint.IsNative ? OutputLifecycle.Protected : requested ? OutputLifecycle.Connecting : OutputLifecycle.Available);
        RouteError = route?.Error;
        if (!Live)
        {
            Level = 0;
        }
    }

    /// <summary>Takes ownership of the endpoint's Windows volume control, replacing any previous one.</summary>
    public void AttachVolume(IEndpointVolume? volume)
    {
        if (volume is null)
        {
            ReleaseVolume();
            return;
        }

        // Swap in place so the slider does not disappear and reappear while a control is renewed.
        if (_endpointVolume is { } previous)
        {
            _endpointVolume = null;
            previous.Changed -= _deviceHandler;
            previous.Dispose();
        }

        _endpointVolume = volume;
        _deviceHandler = (level, muted) => OnDeviceChanged(volume, level, muted);
        _context = SynchronizationContext.Current;
        try
        {
            ApplyDeviceState(volume.Volume, volume.Muted);
            volume.Changed += _deviceHandler;
            HasDeviceVolume = true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            ReleaseVolume();
        }
    }

    public void ReleaseVolume()
    {
        if (_endpointVolume is { } volume)
        {
            _endpointVolume = null;
            volume.Changed -= _deviceHandler;
            _deviceHandler = null;
            volume.Dispose();
        }

        HasDeviceVolume = false;
        Level = 0;
    }

    /// <summary>Reads the device's playback peak with a short visual decay. Call from the UI thread.</summary>
    public void SampleLevel()
    {
        var peak = Live && _endpointVolume is { } volume ? volume.ReadPeak() : 0;
        var next = Math.Max(peak, Level * 0.72);
        Level = next < 0.002 ? 0 : next;
    }

    public void Dispose() => ReleaseVolume();

    [RelayCommand]
    private void ToggleMute()
    {
        if (HasDeviceVolume)
        {
            DeviceMuted = !DeviceMuted;
        }
    }

    public string MuteActionName => DeviceMuted ? $"Unmute {Name}" : $"Mute {Name}";

    private void OnDeviceChanged(IEndpointVolume source, float volume, bool muted)
    {
        // Raised on a Core Audio thread. Apply on the thread that owns the row.
        if (_context is { } context)
        {
            // Ignore a late notification from a control that was replaced before this post ran.
            context.Post(_ =>
            {
                if (ReferenceEquals(_endpointVolume, source))
                {
                    ApplyDeviceState(volume, muted);
                }
            }, null);
        }
        else if (ReferenceEquals(_endpointVolume, source))
        {
            ApplyDeviceState(volume, muted);
        }
    }

    private void ApplyDeviceState(float volume, bool muted)
    {
        _applyingDeviceState = true;
        try
        {
            DeviceVolume = Math.Round(volume * 100, 1);
            DeviceMuted = muted;
        }
        finally
        {
            _applyingDeviceState = false;
        }
    }

    partial void OnDeviceVolumeChanged(double value)
    {
        if (!_applyingDeviceState)
        {
            _endpointVolume?.SetVolume((float)(value / 100));
            if (DeviceMuted && value > 0)
            {
                DeviceMuted = false;
            }
        }
    }

    partial void OnDeviceMutedChanged(bool value)
    {
        if (!_applyingDeviceState)
        {
            _endpointVolume?.SetMuted(value);
        }
    }
}
