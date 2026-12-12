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
    [ObservableProperty] private bool _canSelect;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteDetail))]
    private string? _liveStatus;

    public OutputRow(EndpointInfo endpoint, OutputPreference preference)
    {
        Endpoint = endpoint;
        _volume = preference.Volume;
        _delay = preference.Delay;
        _selected = Eligible && preference.Selected;
        _canSelect = Eligible;
    }

    public EndpointInfo Endpoint { get; }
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
    public string Detail => $"{Transport}  /  {Availability}";
    public string RouteDetail => LiveStatus is { } status ? $"{Transport}  /  {status}" : Detail;
    public override string ToString() => Name;

    public void UpdateLive(EndpointSnapshot? snapshot) => LiveStatus = snapshot?.State switch
    {
        PipelineState.MutedNative => "Muted · Windows default",
        PipelineState.Running => "Playing",
        { } state => state.ToString(),
        _ => null,
    };
}
