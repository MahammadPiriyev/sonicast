using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sonicast.Desktop.Views;

/// <summary>A thin live level line for one device, drawn from the device's own Windows peak meter.</summary>
internal sealed class LevelBar : Control
{
    public static readonly StyledProperty<double> LevelProperty = AvaloniaProperty.Register<LevelBar, double>(nameof(Level));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<LevelBar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<LevelBar, IBrush?>(nameof(Track));

    static LevelBar() => AffectsRender<LevelBar>(LevelProperty, FillProperty, TrackProperty);

    public double Level { get => GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public override void Render(DrawingContext context)
    {
        var radius = Bounds.Height / 2;
        context.DrawRectangle(Track, null, new Rect(Bounds.Size), radius, radius);
        // A perceptual (dB) scale keeps quiet passages visible: -54 dBFS maps to empty.
        var level = Level <= 0.002 ? 0 : Math.Clamp(1 + 20 * Math.Log10(Level) / 54, 0, 1);
        if (level > 0)
        {
            context.DrawRectangle(Fill, null, new Rect(0, 0, Math.Max(Bounds.Height, level * Bounds.Width), Bounds.Height), radius, radius);
        }
    }
}
