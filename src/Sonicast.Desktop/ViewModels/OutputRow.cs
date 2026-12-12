using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Rendering;
using Sonicast.Desktop.Settings;

namespace Sonicast.Desktop.ViewModels;

internal sealed partial class OutputRow : ObservableObject
{
    [ObservableProperty] private bool _selected;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private double? _delay;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteAction), nameof(RouteActionName))]
    private bool _connected;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteDetail))]
    private string? _pendingStatus;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteDetail))]
    private bool _connectionFailed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteDetail))]
    private string? _liveStatus;

    public OutputRow(EndpointInfo endpoint, OutputPreference preference, ICommand routeCommand)
    {
        Endpoint = endpoint;
        RouteCommand = routeCommand;
        _volume = preference.Volume;
        _delay = preference.Delay;
        _selected = Eligible && preference.Selected;
    }

    public EndpointInfo Endpoint { get; }
    public ICommand RouteCommand { get; }
    public string Name => Endpoint.FriendlyName;
    public bool Eligible => Endpoint.State == EndpointState.Active && !Endpoint.IsNative;
    public string Transport => Endpoint.Transport switch
    {
        EndpointTransport.Usb => "USB",
        EndpointTransport.DigitalDisplay => "HDMI / DisplayPort",
        EndpointTransport.Internal => "Built-in / analog",
        EndpointTransport.Unknown => "Audio output",
        _ => Endpoint.Transport.ToString(),
    };
    public string Availability => Endpoint.State != EndpointState.Active ? Endpoint.State.ToString() :
        Endpoint.IsNative ? "Windows default" : "Available";
    public string RouteAction => Connected ? "Disconnect" : "Connect";
    public string RouteActionName => $"{RouteAction} {Name}";
    public string RouteDetail => $"{Transport}  /  {PendingStatus ?? LiveStatus ?? RouteAvailability}";

    private string RouteAvailability => !Eligible ? Availability : ConnectionFailed ? "Connection failed" : "Disconnected";
    public override string ToString() => Name;

    public void UpdateLive(EndpointSnapshot? snapshot, bool sessionActive)
    {
        Connected = sessionActive && snapshot?.State == PipelineState.Running;
        LiveStatus = snapshot?.State switch
        {
            PipelineState.Failed or PipelineState.Faulted => "Connection failed",
            PipelineState.MutedNative when sessionActive => "Muted · Windows default",
            PipelineState.Created or PipelineState.Ready when sessionActive => "Connecting…",
            PipelineState.Running when Connected => "Connected",
            _ => null,
        };
    }
}
