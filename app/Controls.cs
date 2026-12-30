using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;

namespace Y70Panel;

public static class Theme
{
    static SolidColorBrush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    public static readonly SolidColorBrush Track = B("#30cad6fa"), Text = B("#fffaf6"), Dim = B("#d2d6e5"),
        Warn = B("#ffdb84"), Critical = B("#ff968c");
    public static readonly Brush Glass = new LinearGradientBrush(Color.FromArgb(224,26,30,51), Color.FromArgb(202,8,14,32), 65);
    public static readonly SolidColorBrush Accent = new(), AccentFill = new(), Edge = new(), Tint = new();
    public static readonly LinearGradientBrush Body = new() { StartPoint = new Point(0, .8), EndPoint = new Point(.95, 0) };
    public static readonly LinearGradientBrush Area = new() { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
    public const string DefaultAccent = "#0000FF";
    public static readonly FontFamily Font = new(new Uri("pack://application:,,,/"), "./#Outfit");
    public static readonly (string Name, string Hex)[] Accents =
        [("Blau", DefaultAccent), ("Pfirsich", "#ffb17e"), ("Himmel", "#83caff"), ("Flieder", "#bea4ff"), ("Rose", "#ff92b7"), ("Honig", "#ffd273")];

    public static void SetAccent(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        Color Lift(double amount) => Color.FromRgb(
            (byte)(c.R + (255 - c.R) * amount),
            (byte)(c.G + (255 - c.G) * amount),
            (byte)(c.B + (255 - c.B) * amount));
        Accent.Color = c;
        Edge.Color = Lift(.56);
        Tint.Color = Lift(.81);
        AccentFill.Color = Color.FromArgb((byte)(hex == DefaultAccent ? 163 : 64), c.R, c.G, c.B);
        Body.GradientStops = new() { new(c, 0), new(Lift(.14), .48), new(Lift(.55), 1) };
        Area.GradientStops = new() { new(Lift(.35), 0), new(Color.FromArgb(188, c.R, c.G, c.B), .45), new(Color.FromArgb(0, c.R, c.G, c.B), 1) };
    }

    public static TextBlock Label(string text, double size, Brush? brush = null) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Text, FontFamily = Font, FontWeight = size >= 44 ? FontWeights.Bold : FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis,
    };
}

public sealed class Dial : FrameworkElement
{

    public bool Ring { get; init; }
    double _fraction;
    public double Fraction { set { _fraction = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0; InvalidateVisual(); } }

    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(ActualWidth, ActualHeight), r = side * .439;
        double start = Ring ? -90 : 140, sweep = Ring ? 359.99 : 260;
        Point At(double a) => new(ActualWidth / 2 + r * Math.Cos(a * Math.PI / 180), ActualHeight / 2 + r * Math.Sin(a * Math.PI / 180));
        void Arc(double length, Brush brush)
        {
            var path = new StreamGeometry();
            using (var c = path.Open())
            {
                c.BeginFigure(At(start), false, false);
                c.ArcTo(At(start + length), new Size(r, r), 0, length > 180, SweepDirection.Clockwise, true, true);
            }
            path.Freeze();
            dc.DrawGeometry(null, new Pen(brush, side * .114) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
        }
        Arc(sweep, Theme.Track);
        if (_fraction > 0)
        {
            Arc(sweep * _fraction, Theme.Body);
            dc.DrawEllipse(Theme.Tint, null, At(start + sweep * _fraction), side * .023, side * .023);
        }
    }
}

public sealed class Spark : FrameworkElement
{
    readonly Queue<double> _history = new();

    public bool Percent { get; init; }
    public void Push(double? value)
    {
        _history.Enqueue(value is double v && double.IsFinite(v) ? v : double.NaN);
        if (_history.Count > 120) _history.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var data = _history.ToArray();
        double max = Percent ? 100 : Math.Max(100000, data.Where(double.IsFinite).DefaultIfEmpty().Max() * 1.08);
        double h = ActualHeight, w = ActualWidth - 20;

        var pen = new Pen(Theme.Edge, 8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int i = 0; i < data.Length;)
        {
            if (!double.IsFinite(data[i])) { i++; continue; }
            var path = new StreamGeometry();
            Point last = default;
            using (var c = path.Open())
            {
                bool first = true;
                while (i < data.Length && double.IsFinite(data[i]))
                {
                    var p = new Point(10 + w * (120 - data.Length + i) / 119, 10 + (h - 30) * (1 - Math.Clamp(data[i] / max, 0, 1)));
                    if (first) { c.BeginFigure(new Point(p.X, h), true, false); c.LineTo(p, false, false); first = false; }
                    else c.LineTo(p, true, true);
                    last = p;
                    i++;
                }
                c.LineTo(new Point(last.X, h), false, false);
            }
            path.Freeze();
            dc.DrawGeometry(Theme.Area, pen, path);
            if (i == data.Length) dc.DrawEllipse(Theme.Tint, null, last, 10, 10);
        }
    }
}

/// <summary>Waagerechter Füllbalken; mit Interactive als Schieberegler nutzbar.</summary>
public sealed class Meter : FrameworkElement
{
    double _value;
    public bool Interactive { get; init; }
    public Brush? Fill { get; set; }
    public event Action<double>? Changed;
    public double Value { get => _value; set { _value = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1); InvalidateVisual(); } }

    protected override void OnRender(DrawingContext dc)
    {
        double h = Interactive ? 36 : ActualHeight, r = Interactive ? 18 : h / 2;
        if (Interactive) {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            dc.PushTransform(new TranslateTransform(0, (ActualHeight - h) / 2));
        }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, h), r, r));
        dc.DrawRectangle(Theme.Track, null, new Rect(0, 0, ActualWidth, h));
        if (_value > 0) dc.DrawRoundedRectangle(Fill ?? Theme.Body, null, new Rect(-r, 0, r + ActualWidth * _value, h), r, r);
        dc.Pop();
        if (Interactive) {
            dc.DrawEllipse(Theme.Text, null, new Point(Math.Clamp(ActualWidth * _value, 33, ActualWidth - 33), h / 2), 33, 33);
            dc.Pop();
        }
    }

    public void DragTo(Point p) { Value = p.X / ActualWidth; Changed?.Invoke(Value); }
    void Drag(MouseEventArgs e) => DragTo(e.GetPosition(this));
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { if (Interactive) { CaptureMouse(); Drag(e); e.Handled = true; } }
    protected override void OnMouseMove(MouseEventArgs e) { if (Interactive && IsMouseCaptured) Drag(e); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }
}
