using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Main.ViewModels;

namespace Main.Views;

/// <summary>横轴按对局先后等距排列，鼠标定位到实际对局，缺失的胜点不连线。</summary>
public sealed class PersonalTrendChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points),
        typeof(IReadOnlyList<TrendPoint>), typeof(PersonalTrendChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<TrendPoint>? Points
    {
        get => (IReadOnlyList<TrendPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public bool IsRate { get; set; }
    private double? _hover;
    private const double Left = 46;
    private const double Right = 20;

    private int IndexAt(double x, int count)
    {
        var width = ActualWidth - Left - Right;
        var ratio = width > 0 ? Math.Clamp((x - Left) / width, 0, 1) : 0;
        return (int)Math.Round(ratio * (count - 1));
    }

    internal TrendPoint? PointAt(Point cursor)
    {
        if (Points is not { Count: > 0 } points || cursor.Y < 28 || cursor.Y > ActualHeight - 20 ||
            cursor.X < Left - 5 || cursor.X > ActualWidth - Right + 5)
        {
            return null;
        }
        var index = IndexAt(cursor.X, points.Count);
        if (points.Count == 1 && Math.Abs(cursor.X - (ActualWidth + Left - Right) / 2) > 12)
        {
            return null;
        }
        return points[index].Value.HasValue ? points[index] : null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cursor = e.GetPosition(this);
        Cursor = PointAt(cursor) is null ? Cursors.Arrow : Cursors.Hand;
        _hover = cursor.X;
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
        const double top = 34;
        var height = ActualHeight - top - 28;
        var width = ActualWidth - Left - Right;
        if (width <= 0 || height <= 0)
        {
            return;
        }
        var muted = (Brush)FindResource("MutedBrush");
        var accent = (Brush)FindResource(IsRate ? "PrimaryBrush" : "AnalysisWinBrush");
        var foreground = (Brush)FindResource("TextBrush");
        var grid = new Pen((Brush)FindResource("BorderBrush"), 1);
        var line = new Pen(accent, 2);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var font = new Typeface("Microsoft YaHei UI");
        void Label(string text, double x, double y, Brush brush, double maxWidth)
        {
            var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                font, 12, brush, dpi) { MaxTextWidth = maxWidth, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(label, new Point(x, y));
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Points is not { Count: > 0 } points || !points.Any(p => p.Value.HasValue))
        {
            var hint = IsRate ? "暂无带时间和胜负的对局" : "此范围内暂无该队列的胜点记录";
            Label(hint, Math.Max(0, ActualWidth / 2 - hint.Length * 6), ActualHeight / 2 - 8, muted, ActualWidth);
            return;
        }
        var scale = IsRate ? 100 : Math.Max(10, Math.Ceiling(points.Max(p => Math.Abs(p.Value ?? 0)) / 10) * 10);
        var low = IsRate ? 0 : -scale;
        double X(int index)
        {
            return Left + width * (points.Count == 1 ? 0.5 : index / (points.Count - 1d));
        }
        double Y(double value)
        {
            return top + height * (scale - value) / (scale - low);
        }

        foreach (var tick in new[] { scale, (scale + low) / 2, low })
        {
            var y = Y(tick);
            dc.DrawLine(grid, new Point(Left, y), new Point(Left + width, y));
            Label(IsRate ? $"{tick:0}%" : $"{tick:+#;-#;0}", 0, y - 8, muted, Left - 2);
        }
        var ticks = Math.Min(5, points.Count);
        for (var n = 0; n < ticks; n++)
        {
            var i = ticks == 1 ? 0 : (int)Math.Round(n * (points.Count - 1d) / (ticks - 1));
            Label($"{i + 1}局", X(i) - 18, ActualHeight - 20, muted, 44);
        }

        Point? previous = null;
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i].Value is not double value)
            {
                previous = null;
                continue;
            }
            var current = new Point(X(i), Y(value));
            if (previous is { } start)
            {
                dc.DrawLine(line, start, current);
            }
            if (points.Count <= 50 || previous is null || i == points.Count - 1 || points[i + 1].Value is null)
            {
                dc.DrawEllipse(accent, null, current, 2.6, 2.6);
            }
            previous = current;
        }
        var active = IndexAt(_hover ?? (Left + width), points.Count);
        var point = points[active];
        var x = X(active);
        dc.DrawLine(new Pen(muted, 1), new Point(x, top), new Point(x, top + height));
        if (point.Value is double selected)
        {
            dc.DrawEllipse(accent, new Pen(foreground, 1), new Point(x, Y(selected)), 4, 4);
        }
        Label($"{point.Match.StartedAtText}    {point.Label}    ·    {point.Match.ChampionName} {point.Match.Result}",
            0, 0, foreground, ActualWidth);
    }
}
