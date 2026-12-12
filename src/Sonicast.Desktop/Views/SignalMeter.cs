using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sonicast.Desktop.Views;

internal sealed class SignalMeter : Control
{
    public static readonly StyledProperty<double> LevelProperty = AvaloniaProperty.Register<SignalMeter, double>(nameof(Level));
    public static readonly StyledProperty<IBrush?> SignalBrushProperty = AvaloniaProperty.Register<SignalMeter, IBrush?>(nameof(SignalBrush));
    public static readonly StyledProperty<IBrush?> GridBrushProperty = AvaloniaProperty.Register<SignalMeter, IBrush?>(nameof(GridBrush));
    public static readonly StyledProperty<bool> ActiveProperty = AvaloniaProperty.Register<SignalMeter, bool>(nameof(Active));
    private readonly double[] _history = new double[96];
    private int _cursor;

    static SignalMeter() => AffectsRender<SignalMeter>(LevelProperty, SignalBrushProperty, GridBrushProperty, ActiveProperty);

    public double Level { get => GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public IBrush? SignalBrush { get => GetValue(SignalBrushProperty); set => SetValue(SignalBrushProperty, value); }
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public bool Active { get => GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    public void Sample()
    {
        if (Active)
        {
            _history[_cursor] = Level <= 0.001 ? 0 : Math.Clamp(1 + 20 * Math.Log10(Level) / 60, 0, 1);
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
        var grid = new Pen(GridBrush, 1);
        for (var lane = 1; lane < 6; lane++)
        {
            var y = lane * Bounds.Height / 6;
            context.DrawLine(grid, new Point(0, y), new Point(Bounds.Width, y));
        }

        var spacing = Bounds.Width / _history.Length;
        for (var index = 0; index < _history.Length; index++)
        {
            var level = _history[(_cursor + index) % _history.Length];
            var bar = Math.Max(1, level * (Bounds.Height - 8));
            context.DrawRectangle(level == 0 ? GridBrush : SignalBrush, null,
                new Rect(index * spacing + spacing / 4, middle - bar / 2, Math.Max(1, spacing / 2), bar), 1, 1);
        }
    }
}
