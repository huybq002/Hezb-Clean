namespace HezbClean.App.Controls;

using System.Windows;
using System.Windows.Media;

/// <summary>Small line chart with a soft fill. Colours follow the app theme; no animation, no handles.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BrushKeyProperty = DependencyProperty.Register(
        nameof(BrushKey), typeof(string), typeof(Sparkline),
        new FrameworkPropertyMetadata("AccentBrush", FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }

    /// <summary>Top of the vertical scale. Values above it are clipped to the top edge.</summary>
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    /// <summary>Theme brush resource used for the line (for example AccentBrush or BlueBrush).</summary>
    public string BrushKey { get => (string)GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var border = Application.Current?.TryFindResource("BorderBrush") as Brush ?? Brushes.LightGray;
        dc.DrawRectangle(null, new Pen(border, 1), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));

        var values = Values;
        if (values is null || values.Count < 2 || w < 4 || h < 4) return;

        var color = (Application.Current?.TryFindResource(BrushKey) as SolidColorBrush)?.Color ?? Colors.SteelBlue;
        var max = Math.Max(Maximum, 1);
        var pad = 3.0;
        Point At(int i) => new(pad + (w - 2 * pad) * i / (values.Count - 1),
            h - pad - (h - 2 * pad) * Math.Clamp(values[i] / max, 0, 1));

        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(At(0), false, false);
            for (var i = 1; i < values.Count; i++) ctx.LineTo(At(i), true, true);
        }

        using (var ctx = fill.Open())
        {
            ctx.BeginFigure(new Point(pad, h - pad), true, true);
            for (var i = 0; i < values.Count; i++) ctx.LineTo(At(i), true, false);
            ctx.LineTo(new Point(w - pad, h - pad), true, false);
        }

        line.Freeze();
        fill.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)), null, fill);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.6) { LineJoin = PenLineJoin.Round }, line);
    }
}
