using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Main.ViewModels;

namespace Main.Views;

/// <summary>实际采样时间作为横轴，正负值分别表示蓝方与红方领先。</summary>
public sealed class GoldChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points),
        typeof(IReadOnlyList<GoldPoint>), typeof(GoldChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(nameof(Selection),
        typeof(ReviewEvent), typeof(GoldChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<GoldPoint>? Points
    {
        get => (IReadOnlyList<GoldPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }
    public ReviewEvent? Selection
    {
        get => (ReviewEvent?)GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }
    public static readonly DependencyProperty EventsProperty = DependencyProperty.Register(nameof(Events),
        typeof(IReadOnlyList<ReviewEvent>), typeof(GoldChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<ReviewEvent>? Events
    {
        get => (IReadOnlyList<ReviewEvent>?)GetValue(EventsProperty);
        set => SetValue(EventsProperty, value);
    }

    private const double LeftMargin = 58;
    private const double RightMargin = 24;
    private double? _hover;

    internal int? TimeAt(double x)
    {
        var width = ActualWidth - LeftMargin - RightMargin;
        if (Points is not { Count: >= 2 } points || points[^1].Time <= 0 || width <= 0 || x < LeftMargin || x > LeftMargin + width)
        {
            return null;
        }
        return (int)Math.Round(points[^1].Time * ((x - LeftMargin) / width));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hover = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var muted = (Brush)FindResource("MutedBrush");
        var blue = (Brush)FindResource("AnalysisWinBrush");
        var red = (Brush)FindResource("DangerBrush");
        var grid = new Pen((Brush)FindResource("BorderBrush"), 1);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, Brush brush)
        {
            var line = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 12, brush, dpi);
            dc.DrawText(line, new Point(x, y));
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        const double left = LeftMargin;
        var width = ActualWidth - left - RightMargin;
        var middle = ActualHeight / 2;
        var radius = middle - 30;
        if (width <= 0 || radius <= 0)
        {
            return;
        }
        if (Points is not { Count: >= 2 } points || points[^1].Time <= 0)
        {
            Label("可用经济采样不足，无法绘制曲线", Math.Max(0, ActualWidth / 2 - 98), middle - 9, muted);
            return;
        }
        var scale = Math.Max(1000, Math.Ceiling(points.Max(p => Math.Abs(p.Gap)) / 1000d) * 1000);
        double Horizontal(int time)
        {
            return left + width * time / points[^1].Time;
        }
        Point Plot(GoldPoint point)
        {
            return new Point(Horizontal(point.Time), middle - point.Gap / scale * radius);
        }

        foreach (var step in new[] { -1, 0, 1 })
        {
            var y = middle - step * radius;
            dc.DrawLine(grid, new Point(left, y), new Point(left + width, y));
            Label((step * scale).ToString("+#,0;-#,0;0"), 0, y - 8, step == 0 ? muted : step > 0 ? blue : red);
        }
        for (var i = 0; i <= 4; i++)
        {
            var time = (int)(points[^1].Time * (i / 4d));
            Label(TimelineAnalysis.Clock(time), Horizontal(time) - 16, ActualHeight - 20, muted);
        }
        var previous = points[0];
        foreach (var point in points)
        {
            var a = Plot(previous);
            var b = Plot(point);
            var color = point.Gap >= 0 ? blue : red;
            // 跨越零线时分色；超过正常一分钟采样间隔的缺口不连接。
            if (point.Time - previous.Time <= TimelineAnalysis.Minute)
            {
                if (Math.Sign(previous.Gap) * Math.Sign(point.Gap) < 0)
                {
                    var cross = new Point(a.X + (b.X - a.X) * previous.Gap / (previous.Gap - point.Gap), middle);
                    dc.DrawLine(new Pen(previous.Gap > 0 ? blue : red, 2), a, cross);
                    a = cross;
                }
                dc.DrawLine(new Pen(point.Gap == 0 && previous.Gap < 0 ? red : color, 2), a, b);
            }
            dc.DrawEllipse(color, null, b, 2, 2);
            previous = point;
        }
        var accent = (Brush)FindResource("WarningBrush");
        foreach (var item in Events ?? [])
        {
            if (item.Time <= points[^1].Time && item.Category is "阵亡" or "团战" or "转折")
            {
                dc.DrawEllipse(item.Category == "阵亡" ? red : accent, null,
                    new Point(Horizontal(item.Time), middle + radius + 5), 3, 3);
            }
        }
        // 事件线按实际时刻绘制，经济数值始终标注所用采样时间，缺失区间不插值。
        if (Selection is { } selection && selection.Time <= points[^1].Time)
        {
            var marker = Horizontal(selection.Time);
            dc.DrawLine(new Pen(accent, 1) { DashStyle = DashStyles.Dash }, new Point(marker, middle - radius),
                new Point(marker, middle + radius + 6));
        }
        var x = _hover ?? Horizontal(Selection?.Time ?? points[^1].Time);
        var active = points.MinBy(p => Math.Abs(Horizontal(p.Time) - x))!;
        var cursor = Plot(active);
        var lineBrush = (Brush)FindResource("PrimaryBrush");
        dc.DrawLine(new Pen(lineBrush, 1), new Point(cursor.X, middle - radius), new Point(cursor.X, middle + radius));
        dc.DrawEllipse(lineBrush, null, cursor, 4, 4);
        Label(active.Label, left, 0, (Brush)FindResource("TextBrush"));
    }
}
