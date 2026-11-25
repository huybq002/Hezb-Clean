namespace HezbClean.App.Controls;

using System.Windows;
using System.Windows.Media;

/// <summary>
/// Sci-fi power gauge drawn directly with DrawingContext: counter-rotating dashed rings, a
/// 270-degree progress arc with bloom, a radar sweep and a tick ring that lights up with the value.
/// Boosting speeds everything up and brightens it. Frames are driven by CompositionTarget.Rendering
/// only while the control is on screen, and rotation freezes when Windows animations are off.
/// </summary>
public sealed class BoostGauge : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(BoostGauge), new PropertyMetadata(0.0));

    public static readonly DependencyProperty IsBoostingProperty = DependencyProperty.Register(
        nameof(IsBoosting), typeof(bool), typeof(BoostGauge), new PropertyMetadata(false));

    public static readonly DependencyProperty TargetGainProperty = DependencyProperty.Register(
        nameof(TargetGain), typeof(double), typeof(BoostGauge), new PropertyMetadata(0.0));

    public static readonly DependencyProperty ShownGainProperty = DependencyProperty.Register(
        nameof(ShownGain), typeof(double), typeof(BoostGauge), new PropertyMetadata(0.0));

    // Theme colours, refreshed every frame so a light/dark switch restyles the gauge live.
    private Color Void, Rail, Cobalt, Azure, Ice, FaceTop, TickOff;

    private const double StartDeg = 135;
    private const double SweepDeg = 270;

    private double _shownProgress;
    private double _intensity;
    private double _ringA, _ringB, _sweep, _pulse;
    private TimeSpan _last;
    private bool _hooked;

    public BoostGauge()
    {
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => Unhook();
        IsVisibleChanged += (_, _) => { if (IsVisible) Hook(); else Unhook(); };
    }

    /// <summary>Optimisation level 0..1: the filled part of the arc.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public bool IsBoosting { get => (bool)GetValue(IsBoostingProperty); set => SetValue(IsBoostingProperty, value); }

    /// <summary>Measured gain in percent the centre number counts up to.</summary>
    public double TargetGain { get => (double)GetValue(TargetGainProperty); set => SetValue(TargetGainProperty, value); }

    /// <summary>Animated value shown in the centre; bind a TextBlock to this.</summary>
    public double ShownGain { get => (double)GetValue(ShownGainProperty); private set => SetValue(ShownGainProperty, value); }

    private void Hook()
    {
        if (_hooked || !IsLoaded || !IsVisible) return;
        _hooked = true;
        _last = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_last == TimeSpan.Zero) { _last = now; return; }
        var dt = Math.Min((now - _last).TotalSeconds, 0.1);
        _last = now;

        var animate = SystemParameters.ClientAreaAnimation;
        var boosting = IsBoosting;
        var ease = 1 - Math.Exp(-dt * 3.2);

        _intensity += ((boosting ? 1 : 0) - _intensity) * ease;
        _shownProgress += (Math.Clamp(Progress, 0, 1) - _shownProgress) * (1 - Math.Exp(-dt * 2.2));

        var gain = ShownGain;
        var target = TargetGain;
        var next = gain + (target - gain) * (1 - Math.Exp(-dt * 2.5));
        ShownGain = Math.Abs(target - next) < 0.05 ? target : next;

        if (animate)
        {
            var speed = 1 + 7 * _intensity;
            _ringA = (_ringA + dt * 9 * speed) % 360;
            _ringB = (_ringB - dt * 14 * speed + 360) % 360;
            _sweep = (_sweep + dt * (30 + 210 * _intensity)) % 360;
            _pulse += dt * (1.4 + 3 * _intensity);
        }

        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var side = Math.Min(
            double.IsInfinity(availableSize.Width) ? 360 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 360 : availableSize.Height);
        return new Size(side, side);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var side = Math.Min(ActualWidth, ActualHeight);
        if (side < 40) return;

        LoadTheme();
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = side / 2 - 2;
        var glow = 0.35 + 0.65 * _intensity;
        var breathe = 0.5 + 0.5 * Math.Sin(_pulse);

        // Soft halo behind everything.
        dc.DrawEllipse(new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb((byte)(70 * glow + 15 * breathe), Cobalt.R, Cobalt.G, Cobalt.B), 0.55),
            new(Color.FromArgb(0, Cobalt.R, Cobalt.G, Cobalt.B), 1.0)
        }), null, c, r, r);

        // Face.
        dc.DrawEllipse(new RadialGradientBrush(new GradientStopCollection
        {
            new(Void, 0.0),
            new(FaceTop, 1.0)
        }), new Pen(new SolidColorBrush(Color.FromArgb(90, Azure.R, Azure.G, Azure.B)), 1), c, r * 0.80, r * 0.80);

        DrawDashedRing(dc, c, r * 0.97, 1.2, new[] { 2.0, 5.0 }, _ringA, Color.FromArgb((byte)(80 + 90 * _intensity), Azure.R, Azure.G, Azure.B));
        DrawSegmentRing(dc, c, r * 0.91, 3, _ringB, Color.FromArgb((byte)(110 + 120 * _intensity), Ice.R, Ice.G, Ice.B));
        DrawOrbiters(dc, c, r * 0.97);
        DrawTicks(dc, c, r);
        DrawRadar(dc, c, r * 0.66);
        DrawArc(dc, c, r * 0.70, r, glow, breathe);

        // Inner hairline.
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(60, Azure.R, Azure.G, Azure.B)), 1), c, r * 0.55, r * 0.55);
    }

    private static Color Theme(string key, Color fallback) =>
        Application.Current?.TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private void LoadTheme()
    {
        Azure = Theme("AccentBrush", Color.FromRgb(0x0F, 0x76, 0x6E));
        Cobalt = Theme("BlueBrush", Color.FromRgb(0x1D, 0x4E, 0xD8));
        Void = Theme("SurfaceBrush", Colors.White);
        FaceTop = Theme("SurfaceAltBrush", Color.FromRgb(0xEE, 0xF2, 0xF7));
        Rail = Theme("BorderBrush", Color.FromRgb(0xE2, 0xE8, 0xF0));
        TickOff = Theme("BorderStrongBrush", Color.FromRgb(0xCB, 0xD5, 0xE1));
        Ice = Mix(Azure, Cobalt, 0.5);
    }

    private static Point At(Point c, double radius, double deg)
    {
        var a = deg * Math.PI / 180;
        return new Point(c.X + radius * Math.Cos(a), c.Y + radius * Math.Sin(a));
    }

    private static StreamGeometry ArcGeometry(Point c, double radius, double startDeg, double sweepDeg)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(At(c, radius, startDeg), false, false);
            ctx.ArcTo(At(c, radius, startDeg + sweepDeg), new Size(radius, radius), 0,
                sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }

        geo.Freeze();
        return geo;
    }

    private void DrawDashedRing(DrawingContext dc, Point c, double radius, double thickness, double[] dashes, double rotate, Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness) { DashStyle = new DashStyle(dashes, rotate / 3) };
        dc.DrawEllipse(null, pen, c, radius, radius);
    }

    private void DrawSegmentRing(DrawingContext dc, Point c, double radius, double thickness, double rotate, Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        foreach (var (offset, sweep) in new[] { (0.0, 62.0), (120.0, 38.0), (240.0, 84.0) })
        {
            dc.DrawGeometry(null, pen, ArcGeometry(c, radius, rotate + offset, sweep));
        }
    }

    private void DrawOrbiters(DrawingContext dc, Point c, double radius)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(140 + 115 * _intensity), Ice.R, Ice.G, Ice.B));
        for (var i = 0; i < 3; i++)
        {
            dc.DrawEllipse(brush, null, At(c, radius, _ringA * 2.2 + i * 120), 2.4, 2.4);
        }
    }

    private void DrawTicks(DrawingContext dc, Point c, double r)
    {
        const int count = 54;
        var lit = _shownProgress * count;
        for (var i = 0; i < count; i++)
        {
            var deg = StartDeg + SweepDeg * i / (count - 1);
            var on = i < lit;
            var len = i % 9 == 0 ? 0.075 : 0.045;
            var color = on
                ? Color.FromArgb((byte)(150 + 90 * _intensity), Azure.R, Azure.G, Azure.B)
                : Color.FromArgb(200, TickOff.R, TickOff.G, TickOff.B);
            dc.DrawLine(new Pen(new SolidColorBrush(color), on ? 1.6 : 1.1),
                At(c, r * 0.80, deg), At(c, r * (0.80 - len), deg));
        }
    }

    private void DrawRadar(DrawingContext dc, Point c, double radius)
    {
        // Trailing wedge: a fan of fading spokes behind the leading edge.
        var strength = 0.18 + 0.82 * _intensity;
        for (var i = 0; i < 26; i++)
        {
            var alpha = (byte)(strength * 70 * Math.Pow(1 - i / 26.0, 2));
            if (alpha == 0) continue;
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(alpha, Azure.R, Azure.G, Azure.B)), 2.2),
                c, At(c, radius, _sweep - i * 1.6));
        }
    }

    private void DrawArc(DrawingContext dc, Point c, double radius, double r, double glow, double breathe)
    {
        var thickness = r * 0.075;
        var track = new Pen(new SolidColorBrush(Color.FromArgb(255, Rail.R, Rail.G, Rail.B)), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        dc.DrawGeometry(null, track, ArcGeometry(c, radius, StartDeg, SweepDeg));

        var sweep = SweepDeg * _shownProgress;
        if (sweep < 0.5) return;

        var geo = ArcGeometry(c, radius, StartDeg, sweep);
        var bloom = glow * (0.8 + 0.4 * breathe);
        foreach (var (mult, alpha) in new[] { (3.4, 0.10), (2.3, 0.16), (1.5, 0.26) })
        {
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * alpha * bloom), Azure.R, Azure.G, Azure.B)), thickness * mult)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            }, geo);
        }

        var gradient = new LinearGradientBrush(Cobalt, Ice, new Point(0, 1), new Point(1, 0));
        dc.DrawGeometry(null, new Pen(gradient, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        }, geo);

        // Bright head of the arc.
        var head = At(c, radius, StartDeg + sweep);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(60 + 90 * glow), Ice.R, Ice.G, Ice.B)), null, head, thickness * 1.6, thickness * 1.6);
        dc.DrawEllipse(new SolidColorBrush(Void), null, head, thickness * 0.42, thickness * 0.42);
    }
}
