using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Y70Panel;

/// <summary>Reagiert auf Ziehen mit dem Finger; TouchInput meldet die Position.</summary>
public interface ITouchDrag { bool Interactive { get; } void DragTo(Point p); }

public sealed record Line(string Name, SolidColorBrush Brush, IReadOnlyList<(DateTime T, float V)> Points);

/// <summary>Feste Farbe je Bauteil, auf dem dunklen Kartenhintergrund auf Farbfehlsichtigkeit geprüft.</summary>
public static class Ink
{
    static SolidColorBrush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    public static readonly SolidColorBrush Cpu = B("#3987e5"), Gpu = B("#d95926"), Memory = B("#199e70");
    public static readonly SolidColorBrush Grid = B("#26cad6fa");
}

/// <summary>Zeitverlauf mit einer gemeinsamen Achse. Antippen oder waagerecht ziehen setzt einen Ablesepunkt.</summary>
public sealed class TimeChart : FrameworkElement, ITouchDrag
{
    IReadOnlyList<Line> _lines = [];
    DateTime _from, _to;
    double _min, _max = 100;
    public DateTime? Reading { get; private set; }
    public DateTime? Mark { get; set; }              // senkrechte Marke, etwa der Zeitpunkt des Antippens
    public bool KeepLow { get; init; }               // beim Verdichten die Täler statt der Spitzen behalten (FPS)
    public bool Interactive { get; init; } = true;
    public event Action<DateTime?>? CursorMoved;
    const double Foot = 44;

    public void Set(IReadOnlyList<Line> lines, DateTime from, DateTime to, double min, double max)
    {
        (_lines, _from, _to, _min, _max) = (lines, from, to, min, max);
        InvalidateVisual();
    }
    public void SetCursor(DateTime? t) { if (Reading == t) return; Reading = t; InvalidateVisual(); }

    public static double NiceMax(double v)
    {
        if (!(v > 0)) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 1.5, 2, 3, 4, 5, 6, 8, 10 }) if (v <= m * p) return m * p;
        return 10 * p;
    }

    public static float? At(Line line, DateTime t, TimeSpan reach)
    {
        (DateTime T, float V)? best = null;
        foreach (var p in line.Points)
            if (!float.IsNaN(p.V) && (p.T - t).Duration() <= reach && (best == null || (p.T - t).Duration() < (best.Value.T - t).Duration())) best = p;
        return best?.V;
    }

    double X(DateTime t) => (t - _from) / (_to - _from) * ActualWidth;
    double Y(double v) => 6 + (ActualHeight - Foot - 12) * (1 - Math.Clamp((v - _min) / (_max - _min), 0, 1));

    static FormattedText Text(string s) => new(s, Ui.De, FlowDirection.LeftToRight, new Typeface(Theme.Font, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), 26, Theme.Dim, 1);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - Foot;
        if (w < 10 || h < 10 || _to <= _from) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));      // ganze Fläche antippbar
        var grid = new Pen(Ink.Grid, 2);
        for (int i = 0; i <= 2; i++)
        {
            double v = _min + (_max - _min) * i / 2, y = Y(v);
            dc.DrawLine(grid, new(0, y), new(w, y));
            if (i > 0) dc.DrawText(Text(v.ToString(v == Math.Floor(v) ? "#,0" : "#,0.0#", Ui.De)), new(2, y + 2));
        }
        string format = _to - _from <= TimeSpan.FromMinutes(6) ? "HH:mm:ss" : "HH:mm";
        for (int i = 0; i <= 2; i++)
        {
            var t = Text((_from + (_to - _from) * i / 2).ToString(format, Ui.De));
            dc.DrawText(t, new(i == 0 ? 0 : i == 1 ? (w - t.Width) / 2 : w - t.Width, h + 8));
        }
        if (Mark is { } mark && mark > _from && mark < _to) dc.DrawLine(new Pen(Theme.Warn, 3) { DashStyle = DashStyles.Dash }, new(X(mark), 0), new(X(mark), h));

        foreach (var line in _lines) Draw(dc, line);

        if (Reading is { } c && c >= _from && c <= _to)
        {
            dc.DrawLine(new Pen(Theme.Text, 2), new(X(c), 0), new(X(c), h));
            foreach (var line in _lines)
                if (At(line, c, Reach) is { } v) { dc.DrawEllipse(Theme.Text, null, new(X(c), Y(v)), 11, 11); dc.DrawEllipse(line.Brush, null, new(X(c), Y(v)), 8, 8); }
        }
    }

    public TimeSpan Reach => TimeSpan.FromSeconds(Math.Max(6, (_to - _from).TotalSeconds / 200));

    void Draw(DrawingContext dc, Line line)
    {
        if (line.Points.Count == 0) return;
        // Auf höchstens einen Punkt je zwei Pixel verdichten und dabei die Extreme behalten
        int n = Math.Max(2, (int)(ActualWidth / 2));
        var value = new float[n]; var when = new DateTime[n];
        Array.Fill(value, float.NaN);
        double span = (_to - _from).TotalSeconds;
        foreach (var (t, v) in line.Points)
        {
            if (float.IsNaN(v) || t < _from || t > _to) continue;
            int i = Math.Min(n - 1, (int)((t - _from).TotalSeconds / span * n));
            if (float.IsNaN(value[i]) || (KeepLow ? v < value[i] : v > value[i])) (value[i], when[i]) = (v, t);
        }
        // Lücken größer als das übliche Messintervall bleiben Lücken
        var gap = TimeSpan.FromSeconds(Math.Max(12, span / n * 3));
        var path = new StreamGeometry();
        using (var c = path.Open())
        {
            DateTime? last = null;
            for (int i = 0; i < n; i++)
            {
                if (float.IsNaN(value[i])) continue;
                var p = new Point(X(when[i]), Y(value[i]));
                if (last == null || when[i] - last > gap) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
                last = when[i];
            }
        }
        path.Freeze();
        dc.DrawGeometry(null, new Pen(line.Brush, 5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
    }

    public void DragTo(Point p)
    {
        if (ActualWidth <= 0) return;
        var t = _from + (_to - _from) * Math.Clamp(p.X / ActualWidth, 0, 1);
        SetCursor(t); CursorMoved?.Invoke(t);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { if (Interactive) { CaptureMouse(); DragTo(e.GetPosition(this)); e.Handled = true; } }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) DragTo(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }
}

/// <summary>Diagramm mit Überschrift und Legende. Die Legende nennt Kleinst-, Mittel- und Höchstwert oder den Wert am Ablesepunkt.</summary>
public sealed class ChartBlock : StackPanel
{
    public TimeChart Chart { get; }
    readonly TextBlock _title;
    readonly string _name, _unit, _format;
    readonly double _min, _max;
    readonly StackPanel _legend = new() { Margin = new Thickness(0, 4, 0, 14) };
    readonly List<(TextBlock Name, TextBlock Value)> _rows = [];
    IReadOnlyList<Line> _lines = [];

    /// <param name="max">Feste Obergrenze oder NaN für automatisch.</param>
    public ChartBlock(string name, string unit, string format, double min, double max, double height = 300, bool keepLow = false)
    {
        (_name, _unit, _format, _min, _max) = (name, unit, format, min, max);
        _title = Theme.Label(name, 44);
        Chart = new TimeChart { Height = height, KeepLow = keepLow };
        Children.Add(_title); Children.Add(_legend); Children.Add(Chart);
    }

    public void Set(IReadOnlyList<Line> lines, DateTime from, DateTime to)
    {
        _lines = lines;
        double top = double.IsNaN(_max) ? TimeChart.NiceMax(lines.SelectMany(l => l.Points).Where(p => !float.IsNaN(p.V) && p.T >= from).Select(p => (double)p.V).DefaultIfEmpty().Max()) : _max;
        Chart.Set(lines, from, to, _min, top);
        while (_rows.Count < lines.Count)
        {
            var row = (Name: Theme.Label("", 34), Value: Theme.Label("", 34));
            var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(row.Value, Dock.Right);
            _legend.Children.Add(new DockPanel { Tag = dot, Children = { dot, row.Value, row.Name } });
            _rows.Add(row);
        }
        for (int i = 0; i < _rows.Count; i++)
        {
            var line = (DockPanel)_legend.Children[i];
            line.Visibility = i < lines.Count ? Visibility.Visible : Visibility.Collapsed;
            if (i >= lines.Count) continue;
            ((Border)line.Tag).Background = lines[i].Brush;
            _rows[i].Name.Text = lines[i].Name;
        }
        Legend();
    }

    public void MoveCursor(DateTime? t) { Chart.SetCursor(t); Legend(); }

    void Legend()
    {
        _title.Text = Chart.Reading is { } c ? $"{_name} um {c.ToString("HH:mm:ss", Ui.De)}" : _name;
        for (int i = 0; i < _lines.Count; i++)
        {
            if (Chart.Reading is { } t) { _rows[i].Value.Text = Ui.F(TimeChart.At(_lines[i], t, Chart.Reach), _format, _unit); continue; }
            var v = _lines[i].Points.Select(p => p.V).Where(float.IsFinite).ToArray();
            _rows[i].Value.Text = v.Length == 0 ? "–" : $"{Ui.F(v.Min(), _format, "")} bis {Ui.F(v.Max(), _format, _unit)}, Ø {Ui.F(v.Average(), _format, _unit)}";
        }
    }

    public static Line Of(string name, SolidColorBrush brush, IReadOnlyList<Sample> samples, M m, float scale = 1) =>
        new(name, brush, [.. samples.Select(s => (s.T, s[m] / scale))]);
}

/// <summary>Säulen für die Last je Kern, P- und E-Kerne getrennt gefärbt.</summary>
public sealed class CoreBars : FrameworkElement
{
    float[] _loads = []; int _p;
    public void Set(float[] loads, int performance) { _loads = loads; _p = performance; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        if (_loads.Length == 0) return;
        double gap = 8, w = (ActualWidth - gap * (_loads.Length - 1)) / _loads.Length, h = ActualHeight;
        for (int i = 0; i < _loads.Length; i++)
        {
            double x = i * (w + gap), f = Math.Clamp(_loads[i] / 100, 0, 1) * h;
            dc.DrawRoundedRectangle(Theme.Track, null, new Rect(x, 0, w, h), 8, 8);
            if (f >= 1) dc.DrawRoundedRectangle(i < _p ? Ink.Cpu : Ink.Memory, null, new Rect(x, h - f, w, f), Math.Min(8, f / 2), Math.Min(8, f / 2));
        }
    }
}
