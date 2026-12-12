using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Sonicast.Core.Endpoints;
using Sonicast.Desktop.Audio;
using Sonicast.Desktop.Settings;

namespace Sonicast.Desktop.ViewModels;

internal sealed partial class OutputRow : ObservableObject
{
    [ObservableProperty] private bool _selected;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private double? _delay;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RouteAction), nameof(RouteActionName), nameof(CanRetry))]
    private bool _requested;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Connected), nameof(RouteDetail), nameof(CanRetry))]
    private OutputLifecycle _lifecycle;
    [ObservableProperty] private string? _routeError;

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
    public bool CanRetry => Requested && Eligible && Lifecycle is OutputLifecycle.Available or OutputLifecycle.Failed;
    public string Transport => Endpoint.Transport switch
    {
        EndpointTransport.Usb => "USB",
        EndpointTransport.DigitalDisplay => "HDMI / DisplayPort",
        EndpointTransport.Internal => "Built-in / analog",
        EndpointTransport.Unknown => "Audio output",
        _ => Endpoint.Transport.ToString(),
    };
    public string RouteAction => Requested ? "Disconnect" : "Connect";
    public string RouteActionName => $"{RouteAction} {Name}";
    public string RetryActionName => $"Retry connection to {Name}";
    public string RouteDetail => $"{Transport}  /  {Status}";

    private string Status => Lifecycle switch
    {
        OutputLifecycle.Protected => "Windows default · Plays directly",
        OutputLifecycle.Active => "Connected",
        OutputLifecycle.Connecting => "Connecting…",
        OutputLifecycle.Recovering => "Reconnecting…",
        OutputLifecycle.Failed => "Connection failed",
        OutputLifecycle.Disconnected when Requested => "Disconnected · Selected",
        OutputLifecycle.Disconnected => "Disconnected",
        _ => "Available",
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
        OnPropertyChanged(nameof(CanRetry));
    }

    public void UpdateRoute(OutputRoute? route, bool requested)
    {
        Requested = requested;
        Lifecycle = route?.Lifecycle ?? (Endpoint.State != EndpointState.Active ? OutputLifecycle.Disconnected :
            Endpoint.IsNative ? OutputLifecycle.Protected : requested ? OutputLifecycle.Connecting : OutputLifecycle.Available);
        RouteError = route?.Error;
    }
}
