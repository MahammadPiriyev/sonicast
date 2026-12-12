using Avalonia;
using Avalonia.Controls;
using Sonicast.Desktop.Settings;

namespace Sonicast.Desktop.Views;

internal sealed partial class MainWindow : Window
{
    private WindowPlacement _placement = new();
    private bool _opened;

    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            _opened = true;
            TrackPlacement();
            Navigation.Focus();
        };
        PositionChanged += (_, _) => TrackPlacement();
        SizeChanged += (_, _) => TrackPlacement();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                TrackPlacement();
            }
        };
    }

    public event Action? PlacementChanged;
    public void SampleMeter() => Meter.Sample();

    public void RestorePlacement(WindowPlacement placement)
    {
        _placement = placement;
        var screen = Screens.Primary;
        if (placement is { X: { } x, Y: { } y })
        {
            var position = new PixelPoint(x, y);
            var savedScreen = Screens.All.FirstOrDefault(candidate => candidate.WorkingArea.Contains(position) &&
                candidate.WorkingArea.Right - x >= 160 && candidate.WorkingArea.Bottom - y >= 80);
            if (savedScreen is not null)
            {
                screen = savedScreen;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
            }
        }

        Width = screen is null ? placement.Width :
            Math.Clamp(placement.Width, MinWidth, Math.Max(MinWidth, screen.WorkingArea.Width / screen.Scaling));
        Height = screen is null ? placement.Height :
            Math.Clamp(placement.Height, MinHeight, Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling));
        WindowState = placement.Maximized ? WindowState.Maximized : WindowState.Normal;
    }

    public WindowPlacement GetPlacement() => _placement;

    private void TrackPlacement()
    {
        if (!_opened || WindowState == WindowState.Minimized)
        {
            return;
        }

        var placement = WindowState == WindowState.Maximized ? _placement with { Maximized = true }
            : new WindowPlacement(ClientSize.Width, ClientSize.Height, Position.X, Position.Y);
        if (placement != _placement && placement.Width >= MinWidth && placement.Height >= MinHeight)
        {
            _placement = placement;
            PlacementChanged?.Invoke();
        }
    }
}
