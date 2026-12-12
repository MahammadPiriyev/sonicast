using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sonicast.Desktop.Views;

/// <summary>
/// The captured stream drawn as a scrolling row of rounded bars. Only <see cref="Sample"/> advances it, so it costs
/// nothing while playback is stopped or the window is hidden.
/// </summary>
internal sealed class SignalMeter : Control
{
    public static readonly StyledProperty<double> LevelProperty = AvaloniaProperty.Register<SignalMeter, double>(nameof(Level));
    public static readonly StyledProperty<IBrush?> SignalBrushProperty = AvaloniaProperty.Register<SignalMeter, IBrush?>(nameof(SignalBrush));
    public static readonly StyledProperty<IBrush?> GridBrushProperty = AvaloniaProperty.Register<SignalMeter, IBrush?>(nameof(GridBrush));
    public static readonly StyledProperty<bool> ActiveProperty = AvaloniaProperty.Register<SignalMeter, bool>(nameof(Active));
    private readonly double[] _history = new double[40];
    private int _cursor;

    static SignalMeter() => AffectsRender<SignalMeter>(SignalBrushProperty, GridBrushProperty, ActiveProperty);

    public double Level { get => GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public IBrush? SignalBrush { get => GetValue(SignalBrushProperty); set => SetValue(SignalBrushProperty, value); }
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public bool Active { get => GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    public void Sample()
    {
        if (Active)
        {
            _history[_cursor] = Level <= 0.001 ? 0 : Math.Clamp(1 + 20 * Math.Log10(Level) / 54, 0, 1);
            _cursor = (_cursor + 1) % _history.Length;
            InvalidateVisual();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActiveProperty && !Active)
        {
            Array.Clear(_history);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var middle = Bounds.Height / 2;
        var spacing = Bounds.Width / _history.Length;
        var width = Math.Max(2, spacing * 0.5);
        for (var index = 0; index < _history.Length; index++)
        {
            var level = _history[(_cursor + index) % _history.Length];
            var bar = Math.Max(width, level * Bounds.Height);
            // Older samples fade so the newest sound reads at the right edge, where the stream leaves.
            var brush = level == 0 ? GridBrush : SignalBrush;
            using (context.PushOpacity(level == 0 ? 1 : 0.35 + 0.65 * index / _history.Length))
            {
                context.DrawRectangle(brush, null,
                    new Rect(index * spacing + (spacing - width) / 2, middle - bar / 2, width, bar), width / 2, width / 2);
            }
        }
    }
}
