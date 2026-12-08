using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WindowsBoostPro.App.Controls;

/// <summary>Medidor circular animado (arco com gradiente) para CPU, RAM, saúde etc.</summary>
public sealed class CircularGauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(CircularGauge),
        new PropertyMetadata(0d, (d, e) => ((CircularGauge)d).AnimateTo((double)e.NewValue)));
    private static readonly DependencyProperty DisplayValueProperty = DependencyProperty.Register("DisplayValue", typeof(double), typeof(CircularGauge),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(CircularGauge),
        new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(CircularGauge),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(CircularGauge),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SweepProperty = DependencyProperty.Register(nameof(Sweep), typeof(double), typeof(CircularGauge),
        new FrameworkPropertyMetadata(270d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double Sweep { get => (double)GetValue(SweepProperty); set => SetValue(SweepProperty, value); }

    private void AnimateTo(double v) =>
        BeginAnimation(DisplayValueProperty, new DoubleAnimation(Math.Clamp(v, 0, 100), TimeSpan.FromMilliseconds(650))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= Thickness * 2) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = (size - Thickness) / 2;
        var start = 90 + (360 - Sweep) / 2; // abertura voltada para baixo

        var trackPen = new Pen(Track, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, trackPen, Arc(center, radius, start, Sweep));

        var v = (double)GetValue(DisplayValueProperty);
        if (v > 0.2)
        {
            var pen = new Pen(Stroke, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, Arc(center, radius, start, Sweep * v / 100));
        }
    }

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        sweepDeg = Math.Min(sweepDeg, 359.99);
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>Gráfico de linha em tempo real com área preenchida em gradiente.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(nameof(Max), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AutoScaleProperty = DependencyProperty.Register(nameof(AutoScale), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(nameof(LineBrush), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PointsCountProperty = DependencyProperty.Register(nameof(PointsCount), typeof(int), typeof(Sparkline),
        new FrameworkPropertyMetadata(60, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double Max { get => (double)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }
    public bool AutoScale { get => (bool)GetValue(AutoScaleProperty); set => SetValue(AutoScaleProperty, value); }
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public int PointsCount { get => (int)GetValue(PointsCountProperty); set => SetValue(PointsCountProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var vals = Values;
        if (vals is null || vals.Count < 2 || w <= 0 || h <= 0) return;
        var n = Math.Max(PointsCount, vals.Count);
        var max = AutoScale ? Math.Max(vals.Max() * 1.15, 1) : Max;
        var step = w / (n - 1);
        var offset = n - vals.Count;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        Point Pt(int i) => new((i + offset) * step, h - Math.Clamp(vals[i] / max, 0, 1) * (h - 2) - 1);
        using (var l = line.Open())
        using (var a = area.Open())
        {
            l.BeginFigure(Pt(0), false, false);
            a.BeginFigure(new Point(offset * step, h), true, true);
            a.LineTo(Pt(0), false, false);
            for (int i = 1; i < vals.Count; i++)
            {
                var p0 = Pt(i - 1); var p1 = Pt(i);
                var mid = (p0.X + p1.X) / 2;
                l.BezierTo(new Point(mid, p0.Y), new Point(mid, p1.Y), p1, true, true);
                a.BezierTo(new Point(mid, p0.Y), new Point(mid, p1.Y), p1, false, false);
            }
            a.LineTo(new Point(w, h), false, false);
        }
        line.Freeze(); area.Freeze();

        var color = (LineBrush as SolidColorBrush)?.Color ?? (LineBrush as GradientBrush)?.GradientStops.FirstOrDefault()?.Color ?? Colors.DeepSkyBlue;
        var fill = new LinearGradientBrush(Color.FromArgb(90, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90);
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, new Pen(LineBrush, 2) { LineJoin = PenLineJoin.Round }, line);
    }
}

/// <summary>ContentControl com transição suave (fade + deslocamento) ao trocar de página.</summary>
public sealed class AnimatedContentControl : ContentControl
{
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        var tt = new TranslateTransform(0, 14);
        RenderTransform = tt;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
    }
}

public static class TextBoxBehaviors
{
    public static readonly DependencyProperty AutoScrollProperty = DependencyProperty.RegisterAttached("AutoScroll", typeof(bool), typeof(TextBoxBehaviors),
        new PropertyMetadata(false, (d, e) =>
        {
            if (d is TextBox tb && (bool)e.NewValue) tb.TextChanged += (_, _) => tb.ScrollToEnd();
        }));
    public static bool GetAutoScroll(DependencyObject d) => (bool)d.GetValue(AutoScrollProperty);
    public static void SetAutoScroll(DependencyObject d, bool v) => d.SetValue(AutoScrollProperty, v);
}
