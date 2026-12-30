using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static Y70Panel.Ui;

namespace Y70Panel;

/// <summary>Eine Seite des Panels. Update kommt mit jeder Messung und beim Öffnen, aber nur solange die Seite sichtbar ist.</summary>
public abstract class Page
{
    public abstract FrameworkElement View { get; }
    public virtual void Update() { }
    /// <summary>Jede Sekunde, unabhängig vom Messintervall.</summary>
    public virtual void Tick() { }
    public virtual void Opened() { }

    protected static ScrollViewer Body(params UIElement[] parts)
    {
        var page = new StackPanel { Margin = new Thickness(Edge, 36, Edge, 0) };
        foreach (var p in parts) page.Children.Add(p);
        return Scroll(page);
    }

    /// <summary>Diagramme mit gemeinsamem Ablesepunkt, der nach einer Weile von selbst verschwindet.</summary>
    protected sealed class CursorGroup
    {
        readonly ChartBlock[] _charts; DateTime _set;
        public DateTime? At { get; private set; }
        public CursorGroup(params ChartBlock[] charts)
        {
            _charts = charts;
            foreach (var c in charts) c.Chart.CursorMoved += t => { _set = DateTime.Now; Move(t); };
        }
        public void Move(DateTime? t) { At = t; foreach (var c in _charts) c.MoveCursor(t); }
        public void Tick(int seconds = 20) { if (At != null && (DateTime.Now - _set).TotalSeconds > seconds) Move(null); }
    }

    /// <summary>Der "Was war gerade los?"-Knopf samt Restzeit, auf mehreren Seiten gleich.</summary>
    protected sealed class MarkButton
    {
        readonly Hub _hub; readonly TextBlock _title = Center("Was war gerade los?", 52), _sub = Center("", 34, Theme.Dim);
        public Button View { get; }
        public MarkButton(Hub hub)
        {
            _hub = hub;
            View = Btn(Stack(6, _title, _sub), () => { hub.Moments.Mark(hub.Game?.Name); Tick(); }, Theme.AccentFill, 210);
            View.BorderBrush = Theme.Edge; View.BorderThickness = new Thickness(3); View.Margin = new Thickness(0, 0, 0, 28);
            Tick();
        }
        public void Tick()
        {
            bool busy = _hub.Moments.Pending != null;
            _title.Text = busy ? "Wird festgehalten …" : "Was war gerade los?";
            _sub.Text = busy ? $"noch {_hub.Moments.SecondsLeft(DateTime.Now)} s, danach unter Ereignisse" : "hält die letzten 60 Sekunden fest";
        }
    }
}

/// <summary>Kurven der letzten Stunden.</summary>
public sealed class HistoryPage : Page
{
    readonly Hub _hub;
    readonly ChartBlock _temp = new("Temperatur", "°", "0", 20, 100, 380), _load = new("Auslastung", " %", "0", 0, 100, 380),
        _power = new("Leistung", " W", "0", 0, double.NaN, 380), _memory = new("Speicher", " GB", "0.0", 0, double.NaN, 300), _disk = new("Datenträger gesamt", " MB/s", "#,0", 0, double.NaN, 300);
    readonly CursorGroup _cursor;
    int _minutes = 5, _skip;
    public override FrameworkElement View { get; }

    public HistoryPage(Hub hub)
    {
        _hub = hub;
        _cursor = new(_temp, _load, _power, _memory, _disk);
        var range = Choice([("5 min", 5), ("30 min", 30), ("2 h", 120), ("6 h", 360)], () => _minutes, v => { _minutes = v; _cursor.Move(null); Draw(); }, 120);
        var hint = Center("Antippen oder ziehen, um einen Zeitpunkt abzulesen", 32, Theme.Dim);
        View = Body(Header(Theme.Label("Verlauf", 72)), Section("", Stack(24, range.View, hint)),
            Section("", _temp), Section("", _load), Section("", _power), Section("", _memory), Section("", _disk));
    }

    public override void Opened() => _cursor.Move(null);
    public override void Tick() => _cursor.Tick();

    // Bei langen Zeiträumen ändert eine Sekunde nichts Sichtbares
    public override void Update() { if (_cursor.At == null && _skip++ % (_minutes >= 120 ? 10 : _minutes >= 30 ? 3 : 1) == 0) Draw(); }

    void Draw()
    {
        var to = _hub.History.Last?.T ?? DateTime.Now; var from = to.AddMinutes(-_minutes);
        var s = _hub.History.Between(from, to);
        _temp.Set([ChartBlock.Of("CPU", Ink.Cpu, s, M.CpuTemp), ChartBlock.Of("GPU", Ink.Gpu, s, M.GpuTemp), ChartBlock.Of("GPU-Speicher", Ink.Memory, s, M.GpuMemTemp)], from, to);
        _load.Set([ChartBlock.Of("CPU", Ink.Cpu, s, M.CpuLoad), ChartBlock.Of("GPU", Ink.Gpu, s, M.GpuLoad)], from, to);
        _power.Set([ChartBlock.Of("CPU", Ink.Cpu, s, M.CpuPower), ChartBlock.Of("GPU", Ink.Gpu, s, M.GpuPower)], from, to);
        float ram = _hub.Last?.RamTotal ?? 0;
        _memory.Set([ChartBlock.Of("RAM", Ink.Cpu, s, M.Ram, ram > 0 ? 100 / ram : 1), ChartBlock.Of("Grafikspeicher", Ink.Gpu, s, M.Vram)], from, to);
        _disk.Set([ChartBlock.Of("Lesen", Ink.Cpu, s, M.DiskRead, 1e6f), ChartBlock.Of("Schreiben", Ink.Gpu, s, M.DiskWrite, 1e6f)], from, to);
    }
}

/// <summary>Laufende Alarme, Protokoll und festgehaltene Momente.</summary>
public sealed class EventsPage : Page
{
    readonly Hub _hub; readonly Action<string> _go; readonly Action<Moment> _open;
    readonly StackPanel _active = new(), _log = new(), _moments = new();
    readonly List<(Incident Incident, TextBlock Text)> _live = [];
    readonly MarkButton _mark;
    int _shown = 12;
    public override FrameworkElement View { get; }

    public EventsPage(Hub hub, Action<string> go, Action<Moment> open)
    {
        (_hub, _go, _open) = (hub, go, open);
        _mark = new(hub);
        var clear = Btn(Theme.Label("Leeren", 34), hub.Alarms.ClearLog, Theme.Track, 90); clear.Width = 190;
        View = Body(Header(Theme.Label("Ereignisse", 72)), _mark.View, Section("Jetzt", _active), Section("Festgehalten", _moments), Section("Protokoll", _log, clear));
        hub.Alarms.Changed += Rebuild;
        hub.Moments.Done += _ => Rebuild();
        Rebuild();
    }

    public override void Opened() { _shown = 12; Rebuild(); }
    public override void Tick() => _mark.Tick();
    public override void Update() { foreach (var (i, text) in _live) text.Text = Live(i); }

    static string Live(Incident i) => $"seit {Span(DateTime.Now - i.Start)}" + (i.Now is { } n ? $"  ·  jetzt {F(n, i.Format, i.Unit)}  ·  Spitze {i.PeakText}" : "");

    static Brush InkOf(Level l) => l switch { Level.Critical => Theme.Critical, Level.Warn => Theme.Warn, _ => Theme.Tint };
    static string Sign(Incident i) => i.Kind == "spiel" ? "▶" : i.Level == Level.Critical ? "▲" : "△";

    void Rebuild()
    {
        _active.Children.Clear(); _live.Clear();
        foreach (var i in _hub.Alarms.Active)
        {
            var live = Theme.Label(Live(i), 34, Theme.Dim);
            _live.Add((i, live));
            var actions = new List<UIElement>();
            if (!i.Muted) actions.Add(Btn(Theme.Label("Banner ausblenden", 34), () => _hub.Alarms.Mute(i), Theme.Track, 100));
            if (i.Fan != null) actions.Add(Btn(Theme.Label("Nicht mehr überwachen", 34), () => _hub.Alarms.IgnoreFan(i), Theme.Track, 100));
            var box = Stack(8, Wrap($"{Sign(i)} {(i.Level == Level.Critical ? "Kritisch: " : "Warnung: ")}{i.Title}", 42, InkOf(i.Level)), live, Wrap(i.Detail, 34));
            if (actions.Count > 0) { var row = Columns(16, [.. actions]); row.Margin = new Thickness(0, 14, 0, 0); box.Children.Add(row); }
            box.Margin = new Thickness(0, 0, 0, 34);
            _active.Children.Add(box);
        }
        if (_active.Children.Count == 0) _active.Children.Add(Wrap($"Alles in Ordnung. {_hub.Alarms.Rules.Count(r => r.Value != null)} Werte werden überwacht.", 38, Theme.Dim));
        _active.Children.Add(new Border { Height = 24 });
        _active.Children.Add(Btn(Theme.Label("Grenzwerte ansehen  ›", 36), () => _go("grenzwerte"), Theme.Track, 110));

        _moments.Children.Clear();
        foreach (var m in Enumerable.Reverse(_hub.Moments.All).Take(8))
        {
            var text = Stack(4, Theme.Label($"{When(m.At)}  {m.Game}", 40), Theme.Label(m.Findings.FirstOrDefault() ?? "", 32, Theme.Dim));
            var row = Btn(text, () => _open(m), Theme.Track, 150);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch; row.Padding = new Thickness(36, 0, 36, 0); row.Margin = new Thickness(0, 0, 0, 16);
            _moments.Children.Add(row);
        }
        if (_moments.Children.Count == 0) _moments.Children.Add(Wrap("Nach einem Ruckler oben tippen: Das Panel hält fest, was Hardware und Programme gerade getan haben.", 36, Theme.Dim));

        _log.Children.Clear();
        var past = Enumerable.Reverse(_hub.Alarms.Log).Where(i => i.End != null).ToList();
        foreach (var i in past.Take(_shown))
        {
            string length = i.Kind == "system" ? i.PeakText : Span(i.End!.Value - i.Start) + (i.Peak != null ? $", Spitze {i.PeakText}" : "");
            var row = Stack(2, Wrap($"{Sign(i)} {i.Title}", 38, InkOf(i.Kind == "spiel" ? Level.Ok : i.Level)), Wrap($"{When(i.Start)}{(length == "" ? "" : "  ·  " + length)}", 32, Theme.Dim));
            if (i.Kind != "alarm") row.Children.Add(Wrap(i.Detail, 32));
            row.Margin = new Thickness(0, 0, 0, 28);
            _log.Children.Add(row);
        }
        if (past.Count == 0) _log.Children.Add(Wrap("Noch nichts passiert.", 36, Theme.Dim));
        if (past.Count > _shown) _log.Children.Add(Btn(Theme.Label($"{past.Count - _shown} ältere anzeigen", 36), () => { _shown += 30; Rebuild(); }, Theme.Track, 110));
    }
}

/// <summary>Alle überwachten Werte mit ihren Grenzen.</summary>
public sealed class LimitsPage : Page
{
    readonly Hub _hub; readonly StackPanel _list = new(); string _key = ""; readonly List<TextBlock> _values = [];
    public override FrameworkElement View { get; }
    public LimitsPage(Hub hub, Action back)
    {
        _hub = hub;
        View = Body(Header(Theme.Label("Grenzwerte", 62), back), Section("Abgestimmt auf deinen PC", Wrap("i9-14900K, RTX 5090, MSI Z790, Kingston DDR5-6000, Samsung 980 Pro und WD-SATA-SSDs. Ein Alarm kommt erst, wenn der Wert einige Sekunden anhält. Lüfter an iCUE sieht das Panel nicht.", 34, Theme.Dim)), Section("", _list));
    }
    public override void Update()
    {
        var rules = _hub.Alarms.Rules;
        var key = string.Join("|", rules.Select(r => r.Key));
        if (key != _key)
        {
            _key = key; _list.Children.Clear(); _values.Clear();
            foreach (var r in rules)
            {
                var now = Theme.Label("", 40); now.TextAlignment = TextAlignment.Right; now.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(now, Dock.Right);
                string op = r.Below ? "unter" : "ab";
                var limits = new List<string>();
                if (r.Warn > 0 && float.IsFinite(r.Warn)) limits.Add($"Warnung {op} {F(r.Warn, r.Format, r.Unit)}");
                if (float.IsFinite(r.Critical) && r.Critical >= 0) limits.Add($"kritisch {op} {F(r.Critical, r.Format, r.Unit)}");
                _list.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 26), Children = { now, Stack(0, Theme.Label(r.Name, 38), Theme.Label($"{string.Join(", ", limits)}  ·  {r.Hold} s", 30, Theme.Dim)) } });
                _values.Add(now);
            }
        }
        for (int i = 0; i < rules.Count; i++)
        {
            var r = rules[i];
            var level = r.Value is { } v ? r.Rate(v) : Level.Ok;
            // Regeln mit Bedingung liefern außerhalb davon einen Platzhalter
            bool idle = r.Value is 9999 || r.Value is 0 && r.Key is "kühlung" or "vramvoll" || r.Key is "balance" or "pinlos" && r.Value is 0 or 100;
            _values[i].Text = r.Value == null ? "–" : idle ? "ruht" : F(r.Value, r.Format, r.Unit);
            _values[i].Foreground = level == Level.Critical ? Theme.Critical : level == Level.Warn ? Theme.Warn : Theme.Text;
        }
    }
}

/// <summary>Auswertung eines festgehaltenen Moments.</summary>
public sealed class MomentPage : Page
{
    readonly Hub _hub; readonly Action _back; readonly TextBlock _title = Theme.Label("", 52);
    readonly StackPanel _findings = new(), _top = new();
    readonly ChartBlock _frames = new("Bildzeit", " ms", "0.0", 0, double.NaN, 300), _load = new("Auslastung", " %", "0", 0, 100, 300), _temp = new("Temperatur", "°", "0", 20, 100, 260), _disk = new("Datenträger", " MB/s", "#,0", 0, double.NaN, 260);
    readonly CursorGroup _cursor; readonly Border _frameCard; Moment? _moment;
    public override FrameworkElement View { get; }

    public MomentPage(Hub hub, Action back)
    {
        (_hub, _back) = (hub, back);
        _cursor = new(_frames, _load, _temp, _disk);
        var delete = Btn(Theme.Label("Diesen Moment löschen", 36), () => { if (_moment != null) _hub.Moments.Delete(_moment); _back(); }, Theme.Track, 120);
        View = Body(Header(_title, back), Section("Aufgefallen", _findings), _frameCard = Section("", _frames), Section("", _load), Section("", _disk), Section("", _temp), Section("Aktivste Programme", _top), Section("", delete));
    }

    public void Show(Moment m)
    {
        _moment = m; _cursor.Move(null);
        _title.Text = When(m.At);
        ((ScrollViewer)View).ScrollToTop();
        _findings.Children.Clear();
        if (m.Game != null) _findings.Children.Add(Theme.Label(m.Game, 36, Theme.Tint));
        foreach (var f in m.Findings) { var t = Wrap("•  " + f, 38); t.Margin = new Thickness(0, 14, 0, 0); _findings.Children.Add(t); }
        DateTime from = m.At.AddSeconds(-MomentService.Before), to = m.At.AddSeconds(MomentService.After);
        foreach (var c in new[] { _frames, _load, _temp, _disk }) c.Chart.Mark = m.At;
        _frameCard.Visibility = m.Frames.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _frames.Set([new("Zeit je Bild", Ink.Gpu, [.. m.Frames.Select(f => (f.T, f.Ms))])], from, to);
        _load.Set([ChartBlock.Of("CPU", Ink.Cpu, m.Samples, M.CpuLoad), ChartBlock.Of("GPU", Ink.Gpu, m.Samples, M.GpuLoad), ChartBlock.Of("Stärkster Kern", Ink.Memory, m.Samples, M.CpuCoreMax)], from, to);
        _temp.Set([ChartBlock.Of("CPU", Ink.Cpu, m.Samples, M.CpuTemp), ChartBlock.Of("GPU", Ink.Gpu, m.Samples, M.GpuTemp)], from, to);
        _disk.Set([ChartBlock.Of("Lesen", Ink.Cpu, m.Samples, M.DiskRead, 1e6f), ChartBlock.Of("Schreiben", Ink.Gpu, m.Samples, M.DiskWrite, 1e6f)], from, to);
        _top.Children.Clear();
        foreach (var p in m.Samples.SelectMany(s => s.Top).GroupBy(p => p.Name).Select(g => (Name: g.Key, Cores: g.Max(x => x.Cores), Io: g.Max(x => x.IoBps))).OrderByDescending(x => x.Cores).Take(8))
        {
            var value = Theme.Label($"{p.Cores.ToString("0.0", De)} Threads  ·  {Rate(p.Io)}", 34, Theme.Dim); DockPanel.SetDock(value, Dock.Right);
            _top.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 14), Children = { value, Theme.Label(p.Name, 36) } });
        }
    }
    public override void Tick() => _cursor.Tick(60);
}
