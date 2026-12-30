using System.IO;

using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;

using static Y70Panel.Ui;

namespace Y70Panel;

/// <summary>Vollbild auf dem Y70-Display. Entworfen auf 1100×3840 Pixel, per Viewbox skaliert.</summary>
public sealed class PanelWindow : Window
{
    public const double W = 1100, H = 3840;
    const double Margin_ = Edge;
    static readonly string[] SectionNames = ["CPU", "GPU", "RAM", "SSD", "Netz", "Board"];

    readonly Settings _settings;
    readonly SensorService _sensors;
    readonly Grid _pages = new();
    readonly Dictionary<string, FrameworkElement> _sections = [];
    readonly Hub _hub;
    readonly Dictionary<string, (FrameworkElement View, Page? Page)> _all = [];
    readonly Dictionary<string, (Button Button, TextBlock Text)> _nav = [];
    readonly DrivesPage _drivesPage;
    readonly MomentPage _momentPage;
    readonly NightView _night = new();
    string _current = "", _beforeGame = "";
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    public FrameworkElement Root { get; }

    PanelMonitor? _monitor;
    IntPtr _hwnd;
    TouchInput? _touch;
    int _clockTicks;
    Snapshot? _last;
    public event Action? QuitRequested, ElevateRequested;

    // Sensorliste
    readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, -16, 30) };
    readonly StackPanel _list = new();
    ScrollViewer _listScroll = null!;
    string _group = "CPU", _listKey = "";
    readonly List<(TextBlock Now, TextBlock Min, TextBlock Max)> _rows = [];

    // Einstellungen
    readonly Meter _brightness = new() { Interactive = true, Height = 110 };
    readonly TextBlock _brightnessText = Theme.Label("", 44), _status = Theme.Label("", 38, Theme.Dim);
    readonly DispatcherTimer _brightnessSave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly System.Windows.Shapes.Rectangle _dimmer = new() { Fill = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
    public const int MinBrightness = 20;   // dunkler wäre der Regler nicht mehr zu finden

    public PanelWindow(Settings settings, SensorService sensors, Hub hub)
    {
        _settings = settings;
        _sensors = sensors;
        _hub = hub;
        Title = "Y70 Panel";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);

        void Add(string key, Page page) => _all[key] = (page.View, page);
        void Home() => ShowPage("übersicht");
        void Events() => ShowPage("ereignisse");
        _all["übersicht"] = (BuildOverview(), null);
        Add("spiel", new GamePage(hub));
        Add("verlauf", new HistoryPage(hub));
        Add("ereignisse", new EventsPage(hub, ShowPage, m => { _momentPage!.Show(m); ShowPage("moment"); }));
        Add("vergleich", new ComparePage(hub));
        Add("medien", new MediaPage());
        _all["sensoren"] = (BuildSensors(), null);
        _all["einstellungen"] = (BuildSettings(), null);
        Add("cpu", new CpuPage(hub, Home, () => Sensors("CPU")));
        Add("gpu", new GpuPage(hub, Home, () => Sensors("GPU")));
        Add("ssd", _drivesPage = new DrivesPage(hub, Home, () => Sensors("SSD")));
        Add("moment", _momentPage = new MomentPage(hub, Events));
        Add("grenzwerte", new LimitsPage(hub, Events));
        foreach (var p in _all.Values) _pages.Children.Add(p.View);

        var root = new Grid { Width = W, Height = H, Background = Brushes.Transparent };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var nav = BuildNav();
        _alerts.Margin = new Thickness(Margin_, 0, Margin_, 0);
        Grid.SetRow(_pages, 1); Grid.SetRow(nav, 2);
        root.Children.Add(_alerts); root.Children.Add(_pages); root.Children.Add(nav);
        Root = root;
        RefreshBackground();
        Content = new Grid { Children = { new Viewbox { Child = root }, _night.View, _dimmer } };
        ShowPage("übersicht");
        hub.Alarms.Changed += Alerts;
        hub.GameChanged += GameChanged;
        PreviewMouseDown += (_, e) => { if (Wake()) e.Handled = true; };
        Alerts(); GameChanged();

        _clock.Tick += (_, _) => Tick();
        _clock.Start();
        Tick();
        _brightnessSave.Tick += (_, _) => { _brightnessSave.Stop(); _settings.Save(); };
        SetBrightness(_settings.Brightness);
    }

    // ---------- Fenster ----------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakePassive(_hwnd);
        GlassWindow.Enable(_hwnd);
        _touch = new TouchInput(_hwnd, Root) { Wake = Wake };
        PlaceOnPanel();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(PlaceOnPanel, DispatcherPriority.Background);
    }

    /// <summary>Sucht das Display neu; ohne Display bleibt das Fenster verborgen, statt auf dem Hauptmonitor zu landen.</summary>
    public void PlaceOnPanel()
    {
        if (_hwnd == IntPtr.Zero) return;
        var found = Native.FindPanel();
        _monitor = found;
        if (found is not { } m) { Visibility = Visibility.Hidden; return; }
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        Native.Place(_hwnd, m, _settings.Topmost);
    }

    void Tick()
    {
        var now = DateTime.Now;
        _time.Text = now.ToString("HH:mm");
        _date.Text = now.ToString("dddd, d. MMMM", De);
        if (_hwnd == IntPtr.Zero) return;
        _hub.Tick();
        ApplyNight();
        ShowGameBar();
        if (_all[_current].Page is { } page) page.Tick();
        if (++_clockTicks % 10 == 0 && Native.FindPanel() != _monitor) PlaceOnPanel();
        else if (_settings.Topmost && _monitor != null) Native.Raise(_hwnd);
    }

    // ---------- Übersicht ----------

    sealed class Processor
    {
        public readonly Dial Dial = new() { Height = 354 };
        public readonly Spark Chart = new() { Percent = true, Height = 155 };
        public readonly TextBlock Temp = Center("", 93), Load = Center("", 103), Power = Center("", 50), Extra = Center("", 50);
        public FrameworkElement Body(string name, string extra)
        {
            var gauge = new Grid { Height = 354, Children = { Dial, Fit(Temp, 260, 145) } };
            var label = Center("Temperatur", 36, Theme.Dim);
            label.VerticalAlignment = VerticalAlignment.Bottom;
            gauge.Children.Add(label);
            var graph = Stack(0, Chart, Load, Center("Auslastung", 36, Theme.Dim));
            graph.VerticalAlignment = VerticalAlignment.Bottom;
            return Stack(26, Center(name, 62, Theme.Text), Columns(42, gauge, graph),
                Columns(42, Stack(0, Power, Center("Leistung", 34, Theme.Dim)), Stack(0, Extra, Center(extra, 34, Theme.Dim))));
        }
        public void Update(float? temp, float? load, float? watts, string extra)
        {
            Dial.Fraction = (temp ?? 0) / 100;
            Temp.Text = F(temp, "0", "°");
            Load.Text = F(load, "0", " %");
            Chart.Push(load);
            Power.Text = F(watts, "0", " W");
            Extra.Text = extra;
        }
    }

    readonly Processor _cpu = new(), _gpu = new();
    readonly TextBlock _time = Center("", 234), _date = Center("", 52, Theme.Dim);
    readonly TextBlock _ram = Center("", 65), _used = Center("", 51);
    readonly Dial _ring = new() { Ring = true, Height = 232 };
    readonly TextBlock _up = Center("", 66), _down = Center("", 66);
    readonly Spark _incoming = new() { Height = 122 }, _outgoing = new() { Height = 122 };
    readonly StackPanel _drives = new(), _fans = new(), _alerts = new();
    readonly Border _hint = new() { Visibility = Visibility.Collapsed };
    readonly Grid _overview = new() { Margin = new Thickness(Margin_, 36, Margin_, 0) };
    readonly List<(FrameworkElement Element, double Weight)> _tiles = [];

    FrameworkElement BuildOverview()
    {
        void Tile(string key, double weight, FrameworkElement content)
        {
            content.Width = 898;
            var box = new Viewbox { Child = content, Margin = new Thickness(46, 20, 46, 20) };
            FrameworkElement child = box;
            if (key != "")
            {
                var b = Btn(box, () => { if (key is "CPU" or "GPU" or "SSD") ShowPage(key.ToLowerInvariant()); else Sensors(key); });
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.VerticalContentAlignment = VerticalAlignment.Stretch;
                child = b;
            }
            var tile = Card(child);
            _tiles.Add((tile, weight));
            _sections[key] = tile;
        }
        _time.LineHeight = 250;
        _time.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        Tile("", 350, Stack(2, _time, _date));
        _hint.Child = Card(Tall(Btn(Center("Für alle Sensoren mit Adminrechten starten  ›", 39, Theme.Warn), () => ElevateRequested?.Invoke()), 112));
        Tile("CPU", 680, _cpu.Body("CPU", "Takt"));
        Tile("GPU", 680, _gpu.Body("GPU", "VRAM belegt"));
        var memory = Stack(6, Center("Arbeitsspeicher", 53), _used);
        memory.VerticalAlignment = VerticalAlignment.Center;
        var ring = new Grid { Width = 300, Children = { _ring, Fit(_ram, 166, 100) } };
        DockPanel.SetDock(ring, Dock.Left);
        Tile("RAM", 310, new DockPanel { Children = { ring, memory } });
        Tile("SSD", 660, Stack(22, Center("Laufwerke", 54), _drives));
        Tile("Netz", 407, Stack(12, Center("Netzwerk", 54), Columns(48,
            Stack(4, _incoming, Fit(_down, 415, 86), Center("↓ Empfang", 36, Theme.Tint)),
            Stack(4, _outgoing, Fit(_up, 415, 86), Center("↑ Versand", 36, Theme.Tint)))));
        Tile("Board", 302, Stack(20, Center("Lüfter  ·  U/min", 54), _fans));
        ApplySections();
        return _overview;
    }

    void ApplySections()
    {
        _overview.Children.Clear();
        _overview.RowDefinitions.Clear();
        var visible = _tiles.Where(t => !_settings.HiddenSections.Any(k => _sections.GetValueOrDefault(k) == t.Element)).ToArray();
        void Add(FrameworkElement element, double weight)
        {
            var row = new RowDefinition { Height = weight == 0 ? GridLength.Auto : new GridLength(weight, GridUnitType.Star) };
            if (weight > 0) row.MaxHeight = weight * 1.65;
            element.Margin = new Thickness(0, 0, 0, 28);
            Grid.SetRow(element, _overview.RowDefinitions.Count);
            _overview.RowDefinitions.Add(row);
            _overview.Children.Add(element);
        }
        // Bei wenigen Karten nimmt der freie Raum ober- und unterhalb gleich viel Platz ein.
        _overview.RowDefinitions.Add(new RowDefinition());
        foreach (var t in visible)
        {
            Add(t.Element, t.Weight);
            if (t.Element == _sections[""] && _hint.Visibility == Visibility.Visible) Add(_hint, 0);
        }
        _overview.RowDefinitions.Add(new RowDefinition());
    }

    string _alertKey = "";
    void Alerts()
    {
        var shown = _hub.Alarms.Active.Where(i => !i.Muted).ToList();
        if (_nav.TryGetValue("ereignisse", out var tab)) tab.Text.Text = _hub.Alarms.Unseen > 0 && _current != "ereignisse" ? $"Ereignisse ({_hub.Alarms.Unseen})" : "Ereignisse";
        string key = string.Join("|", shown.Select(i => i.Level + i.Key));
        if (key != _alertKey)
        {
            _alertKey = key;
            _alerts.Children.Clear();
            foreach (var group in shown.GroupBy(i => i.Level))
            {
                bool critical = group.Key == Level.Critical;
                var label = Center((critical ? "▲ Kritisch   " : "△ Warnung   ") + string.Join("  ·  ", group.Take(4).Select(i => i.Title.Replace(' ', '\u00a0'))) + (group.Count() > 4 ? $"  und {group.Count() - 4} weitere" : ""), 38, critical ? Theme.Critical : Theme.Warn);
                label.TextWrapping = TextWrapping.Wrap;
                var b = Btn(label, () => ShowPage("ereignisse"));
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Padding = new Thickness(30, 26, 30, 26);
                var banner = Card(b); banner.Margin = new Thickness(0, 28, 0, 0);
                if (critical) { banner.BorderBrush = Theme.Critical; banner.BorderThickness = new Thickness(5); }
                _alerts.Children.Add(banner);
            }
        }
        ApplyNight();
    }

    void ShowHint(bool fullAccess)
    {
        var wanted = fullAccess ? Visibility.Collapsed : Visibility.Visible;
        if (_hint.Visibility == wanted) return;
        _hint.Visibility = wanted;
        ApplySections();
    }

    readonly List<(TextBlock Name, TextBlock Free, TextBlock Temp, TextBlock Rate, Meter Bar)> _diskCells = [];
    string _fanKey = "-";
    readonly List<TextBlock> _speeds = [];
    public void Show(Snapshot s)
    {
        _last = s;
        _hub.Ingest(s);
        _drivesPage.Collect(s);
        ShowHint(s.FullAccess);
        _cpu.Update(s.CpuTemp, s.CpuLoad, s.CpuPower, F(s.CpuClock / 1000, "0.0", " GHz"));
        _gpu.Update(s.GpuTemp, s.GpuLoad, s.GpuPower, F(s.VramUsed, "0.0", " GB"));
        var ratio = s.RamTotal > 0 ? s.RamUsed / s.RamTotal : null;
        _ring.Fraction = ratio ?? 0;
        _ram.Text = F(ratio * 100, "0", " %");
        _used.Text = F(s.RamUsed, "0.0", "") + " von " + F(s.RamTotal, "0", " GB");
        _down.Text = Rate(s.NetDown);
        _up.Text = Rate(s.NetUp);
        _incoming.Push(s.NetDown);
        _outgoing.Push(s.NetUp);
        if (_diskCells.Count != s.Drives.Length)
        {
            _drives.Children.Clear();
            _diskCells.Clear();
            foreach (var d in s.Drives)
            {
                var cell = (Name: Theme.Label("", 39), Free: Theme.Label("", 38, Theme.Dim), Temp: Center("", 40), Rate: Theme.Label("", 34, Theme.Dim), Bar: new Meter { Height = 22 });
                cell.Temp.Width = 124;
                cell.Free.Width = 264;
                cell.Free.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(cell.Temp, Dock.Right);
                DockPanel.SetDock(cell.Free, Dock.Right);
                var line = new DockPanel { Children = { cell.Temp, cell.Free, cell.Name } };
                var row = Stack(11, line, cell.Bar, cell.Rate);
                row.Margin = new Thickness(0, 6, 0, 18);
                _drives.Children.Add(row);
                _diskCells.Add(cell);
            }
        }
        for (int i = 0; i < s.Drives.Length; i++)
        {
            var d = s.Drives[i];
            var r = _diskCells[i];
            r.Name.Text = $"{d.Letter}  {d.Label}";
            r.Free.Text = Size(d.TotalGb - d.UsedGb) + " frei";
            r.Temp.Text = F(d.Temp, "0", "°");
            r.Rate.Text = $"Lesen {Rate(d.ReadBps)}   Schreiben {Rate(d.WriteBps)}";
            r.Bar.Value = d.TotalGb > 0 ? d.UsedGb / d.TotalGb : 0;
        }
        // Stehende Anschlüsse ohne Lüfter ausblenden, stehende Lüfter zeigen
        var fans = s.Fans.Where(f => f.Gpu || f.Rpm > 0 || _settings.KnownFans.Contains(f.Name)).ToArray();
        string fanKey = string.Join("|", fans.Select(f => f.Name));
        if (_fanKey != fanKey)
        {
            _fanKey = fanKey;
            _fans.Children.Clear();
            _speeds.Clear();
            if (fans.Length == 0) _fans.Children.Add(Center("Keine Drehzahlen verfügbar", 38, Theme.Dim));
            foreach (var group in fans.Chunk(4))
            {
                _fans.Children.Add(Columns(12, [.. group.Select(f =>
                {
                    var value = Center("", 57);
                    _speeds.Add(value);
                    var name = AlarmService.FanName(f.Name);
                    return Stack(0, value, Center(name, 36, Theme.Dim));
                })]));
            }
        }
        for (int i = 0; i < fans.Length; i++) _speeds[i].Text = F(fans[i].Rpm, "#,0", "");
        ShowGameBar();
        Refresh();
    }

    // ---------- Seite 2: alle Sensoren ----------

    FrameworkElement BuildSensors()
    {
        foreach (var name in SectionNames)
        {
            var key = name;
            var b = Btn(Theme.Label(name, 40), () => { _group = key; _listScroll.ScrollToTop(); if (_last != null) ShowList(_last); });
            b.Width = (W - 2 * Margin_ - 128) / 3; b.Height = 110; b.Margin = new Thickness(0, 0, 16, 16); b.Tag = key;
            _chips.Children.Add(b);
        }
        var g = new Grid { Margin = new Thickness(48) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        var heading = Center("Sensoren", 72);
        heading.Margin = new Thickness(0, 0, 0, 36);
        g.Children.Add(new StackPanel { Children = { heading, _chips } });
        var header = Row("Sensor", out var now, out var min, out var max, Theme.Dim);
        (now.Text, min.Text, max.Text) = ("Jetzt", "Min.", "Max.");
        Grid.SetRow(header, 1); g.Children.Add(header);
        _listScroll = Scroll(_list);
        Grid.SetRow(_listScroll, 2); g.Children.Add(_listScroll);
        var panel = Card(g);
        panel.Margin = new Thickness(Margin_, 36, Margin_, 28);
        return panel;
    }

    static Grid Row(string name, out TextBlock now, out TextBlock min, out TextBlock max, Brush? brush = null)
    {
        var g = new Grid { MinHeight = 89 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var w in new[] { 191, 191, 191 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        TextBlock Cell(int col, Brush b)
        {
            var t = Theme.Label("", 30, b);
            t.VerticalAlignment = VerticalAlignment.Center;
            if (col > 0)
            {
                t.TextAlignment = TextAlignment.Right;
                t.TextWrapping = TextWrapping.Wrap;
                t.Margin = new Thickness(8, 0, 0, 0);
            }
            if (col == 0) { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 7, 10, 7); }
            Grid.SetColumn(t, col); g.Children.Add(t);
            return t;
        }
        Cell(0, brush ?? Theme.Text).Text = name;
        now = Cell(1, brush ?? Theme.Text); min = Cell(2, Theme.Dim); max = Cell(3, Theme.Dim);
        return g;
    }

    void ShowList(Snapshot s)
    {
        foreach (Button b in _chips.Children)
        {
            bool on = (string)b.Tag == _group;
            b.Background = on ? Theme.AccentFill : Theme.Track;
            b.BorderBrush = Theme.Edge; b.BorderThickness = new Thickness(on ? 3 : 0);
        }
        var devices = s.Devices.Where(d => d.Group == _group).ToList();
        var readings = devices.SelectMany(d => d.Readings.GroupBy(r => r.Type).SelectMany(group => group)).ToArray();
        var key = _group + string.Join("|", devices.Select(d => d.Id + d.Name)) + string.Join("|", readings.Select(r => r.Id + r.Name + r.Type));
        if (key != _listKey)
        {
            _listKey = key;
            _list.Children.Clear(); _rows.Clear();
            if (devices.Count == 0) _list.Children.Add(new TextBlock { Text = s.FullAccess ? "Keine Sensoren gefunden." : "Diese Werte brauchen Adminrechte.", FontFamily = Theme.Font, FontSize = 36, Foreground = Theme.Dim, Margin = new Thickness(0, 30, 0, 0) });
            foreach (var d in devices)
            {
                var title = Theme.Label(d.Name, 46); title.TextWrapping = TextWrapping.Wrap; title.Margin = new Thickness(0, 36, 0, 6);
                _list.Children.Add(title);
                foreach (var type in d.Readings.GroupBy(r => r.Type))
                {
                    var t = Theme.Label(TypeName(type.Key), 38, Theme.Tint); t.Margin = new Thickness(0, 42, 0, 4);
                    _list.Children.Add(t);
                    foreach (var r in type)
                    {
                        
                        _list.Children.Add(Row(r.Name, out var now, out var min, out var max));
                        _rows.Add((now, min, max));   // LHM vergibt IDs teils doppelt
                    }
                }
            }
            _list.Children.Add(new Border { Height = 60 });
        }
        for (int i = 0; i < readings.Length; i++)
        {
            var r = readings[i];
            var c = _rows[i];
            (c.Now.Text, c.Min.Text, c.Max.Text) = (Value(r.Type, r.Value), Value(r.Type, r.Min), Value(r.Type, r.Max));
        }
    }

    // ---------- Seite 3: Einstellungen ----------

    FrameworkElement BuildSettings()
    {
        static FrameworkElement Group(string title, FrameworkElement body, TextBlock? right = null)
        {
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 43) };
            if (right != null) { DockPanel.SetDock(right, Dock.Right); head.Children.Add(right); }
            head.Children.Add(Theme.Label(title, 46));
            var group = Card(new StackPanel { Children = { head, body } }, 48);
            group.Padding = new Thickness(48, 69, 48, 69);
            group.Margin = new Thickness(0, 0, 0, 34);
            return group;
        }

        _brightness.Changed += v => { SetBrightness((int)Math.Round(v * 100)); _brightnessSave.Stop(); _brightnessSave.Start(); };

        var page = new StackPanel { Margin = new Thickness(Margin_, 36, Margin_, 0) };
        page.Children.Add(Header(Theme.Label("Einstellungen", 72)));
        page.Children.Add(Group("Helligkeit", _brightness, _brightnessText));
        page.Children.Add(Group("Nachtmodus", BuildNight(), _nightText));
        page.Children.Add(Group("Bei Spielstart", Stack(20,
            Choice([("Zur Spielseite", true), ("Nichts tun", false)], () => _settings.SwitchToGame, v => { _settings.SwitchToGame = v; _settings.Save(); }),
            BuildGameHelp())));
        page.Children.Add(Group("Akzentfarbe", Swatches()));
        page.Children.Add(Group("Messung alle", Choice([("1 s", 1), ("2 s", 2), ("5 s", 5)], () => _settings.IntervalSeconds, v => { _sensors.IntervalSeconds = _settings.IntervalSeconds = v; _settings.Save(); })));
        page.Children.Add(Group("Bereiche in der Übersicht", Toggles()));
        page.Children.Add(Group("Vor anderen Fenstern halten", Choice([("Ja", true), ("Nein", false)], () => _settings.Topmost, v => { _settings.Topmost = v; _settings.Save(); PlaceOnPanel(); })));
        page.Children.Add(Group("Hintergrund", BackgroundChoices()));
        _status.TextWrapping = TextWrapping.Wrap;
        page.Children.Add(Group("Sensorzugriff", _status));
        var quit = Btn(Theme.Label("Y70 Panel beenden", 40), () => QuitRequested?.Invoke(), Theme.Track);
        quit.Height = 150;
        page.Children.Add(Card(quit, 32));
        return Scroll(page);
    }

    Button _desktop = null!, _picture = null!;
    FrameworkElement BackgroundChoices()
    {
        var desktop = _desktop = Btn(Theme.Label("Desktop", 36), () => { _settings.BackgroundImage = ""; _settings.Save(); RefreshBackground(); }, Theme.Track); desktop.Height = 148;
        var pick = _picture = Btn(Theme.Label("Eigenes Bild", 36), () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Bilder|*.png;*.jpg;*.jpeg;*.webp", CheckFileExists = true, Multiselect = false };
            var screen = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            var owner = new Window { ShowInTaskbar = false, WindowStyle = WindowStyle.None, ShowActivated = false,
                Width = 1, Height = 1, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
            var handle = new WindowInteropHelper(owner).EnsureHandle();
            var transform = HwndSource.FromHwnd(handle)!.CompositionTarget.TransformFromDevice;
            var center = transform.Transform(new Point(screen.Width / 2, screen.Height / 2));
            owner.Left = center.X;
            owner.Top = center.Y;
            owner.Show();
            bool? chosen;
            try { chosen = dialog.ShowDialog(owner); }
            finally { owner.Close(); }
            if (chosen == true) { _settings.BackgroundImage = dialog.FileName; _settings.Save(); RefreshBackground(); }
        }, Theme.Track); pick.Height = 148;
        return Columns(18, desktop, pick);
    }

    ImageSource? LoadBackground(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            stream.Position = 0;
            var b = new BitmapImage();
            b.BeginInit();
            b.StreamSource = stream;
            b.CacheOption = BitmapCacheOption.OnLoad;
            if (width > W && height > H)
            {
                if ((double)width / height > W / H) b.DecodePixelHeight = (int)H;
                else b.DecodePixelWidth = (int)W;
            }
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }
    void RefreshBackground()
    {
        if (Root is not Grid g) return;
        var old = g.Children.OfType<Image>().FirstOrDefault(); if (old != null) g.Children.Remove(old);
        var image = LoadBackground(_settings.BackgroundImage);
        Select(_desktop, image == null);
        Select(_picture, image != null);
        if (image == null) return;
        var layer = new Image { Source = image, Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        Grid.SetRowSpan(layer, 3);
        g.Children.Insert(0, layer);
    }
    static FrameworkElement Choice<T>((string Name, T Value)[] options, Func<T> get, Action<T> set) => Ui.Choice(options, get, set).View;

    FrameworkElement Swatches()
    {
        var buttons = new List<Button>();
        void Mark() { for (int i = 0; i < buttons.Count; i++) Select(buttons[i], Theme.Accents[i].Hex == _settings.Accent); }
        foreach (var (name, hex) in Theme.Accents)
            buttons.Add(Btn(new StackPanel { Children = { new Border { BorderThickness = new Thickness(3), BorderBrush = Theme.Dim, Width = 56, Height = 56, CornerRadius = new CornerRadius(28), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), Margin = new Thickness(0, 0, 0, 12) }, Theme.Label(name, 30) } },
                () => { _settings.Accent = hex; Theme.SetAccent(hex); _settings.Save(); Mark(); }, null, 204));
        Mark();
        return Columns(16, [.. buttons]);
    }

    // ---------- Nachtmodus ----------

    public const int MinNight = 5;                    // ein Tipp hellt auf, also darf es fast schwarz sein
    static readonly TimeSpan AwakeFor = TimeSpan.FromSeconds(60);
    readonly TextBlock _nightText = Theme.Label("", 40);
    readonly Meter _nightLevel = new() { Interactive = true, Height = 110 };
    DateTime _awakeUntil, _previewUntil;

    FrameworkElement BuildNight()
    {
        var from = Center("", 48); var to = Center("", 48);
        static string Clock(int m) => $"{m / 60:00}:{m % 60:00}";
        void Show() { from.Text = Clock(_settings.NightFrom); to.Text = Clock(_settings.NightTo); _nightText.Text = _settings.Night ? $"{_settings.NightBrightness} % Helligkeit" : "Aus"; }
        FrameworkElement Time(string name, TextBlock text, Func<int> get, Action<int> set)
        {
            void Step(int by) { set((get() + by + 1440) % 1440); _settings.Save(); Show(); Wake(); ApplyNight(); }
            text.VerticalAlignment = VerticalAlignment.Center;
            return Stack(12, Center(name, 34, Theme.Dim), Columns(8, Btn(Theme.Label("−", 54), () => Step(-30), Theme.Track, 120), text, Btn(Theme.Label("+", 54), () => Step(30), Theme.Track, 120)));
        }
        _nightLevel.Value = _settings.NightBrightness / 100.0;
        _nightLevel.Changed += v =>
        {
            _settings.NightBrightness = Math.Max(MinNight, (int)Math.Round(v * 100));
            _previewUntil = DateTime.Now.AddSeconds(3);          // sofort zeigen, wie dunkel das ist
            _brightnessSave.Stop(); _brightnessSave.Start(); Show(); ApplyNight();
        };
        Show();
        return Stack(26,
            Choice([("An", true), ("Aus", false)], () => _settings.Night, v => { _settings.Night = v; _settings.Save(); Show(); _awakeUntil = DateTime.Now + AwakeFor; ApplyNight(); }),
            Columns(40, Time("Von", from, () => _settings.NightFrom, v => _settings.NightFrom = v), Time("Bis", to, () => _settings.NightTo, v => _settings.NightTo = v)),
            _nightLevel,
            Choice([("Alles zeigen", false), ("Nur Uhr", true)], () => _settings.NightClockOnly, v => { _settings.NightClockOnly = v; _settings.Save(); }),
            Wrap("Antippen weckt das Display für eine Minute. Kritische Alarme hellen es immer auf. Beim Spielen bleibt die Anzeige vollständig.", 32, Theme.Dim));
    }

    bool Asleep(DateTime now) => _settings.IsNight(now) && now >= _awakeUntil && !_hub.Alarms.Active.Any(i => i.Level == Level.Critical && !i.Muted);

    /// <summary>Jede Berührung hält das Display wach. True, wenn sie es erst geweckt hat und sonst nichts auslösen soll.</summary>
    bool Wake()
    {
        var now = DateTime.Now;
        bool asleep = Asleep(now);
        _awakeUntil = now + AwakeFor;
        if (asleep) ApplyNight();
        return asleep;
    }

    void ApplyNight()
    {
        var now = DateTime.Now;
        bool asleep = Asleep(now);
        int percent = asleep || now < _previewUntil ? Math.Min(_settings.NightBrightness, _settings.Brightness) : _settings.Brightness;
        _dimmer.Opacity = 1 - percent / 100.0;
        bool clock = asleep && _settings.NightClockOnly && _hub.Game == null;
        _night.View.Visibility = clock ? Visibility.Visible : Visibility.Collapsed;
        if (clock) _night.Update(_hub, now);
    }

    // ---------- Spiele ----------

    FrameworkElement BuildGameHelp()
    {
        var status = Wrap("Wird ein Spiel nicht erkannt: Spiel in den Vordergrund holen und hier antippen.", 32, Theme.Dim);
        return Stack(18, status, Btn(Theme.Label("Aktives Fenster ist ein Spiel", 38), () =>
        {
            if (GameWatcher.Foreground() is not { } path) { status.Text = "Kein Programm im Vordergrund erkannt."; return; }
            _settings.IgnoredGames.Remove(path); _settings.ExtraGames.Add(path); _settings.Save();
            status.Text = $"Gemerkt: {GameWatcher.NameOf(path)}";
        }, Theme.Track, 130));
    }

    readonly Border _gameBar = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock _gameName = Theme.Label("", 40), _gameFps = Theme.Label("", 52), _markText = Center("", 32);

    void GameChanged()
    {
        bool on = _hub.Game != null;
        _gameBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ShowGameBar();
        if (on && _settings.SwitchToGame && _current != "spiel") { _beforeGame = _current; ShowPage("spiel"); }
        else if (!on && _current == "spiel") ShowPage(_beforeGame == "" ? "übersicht" : _beforeGame);
    }

    void ShowGameBar()
    {
        if (_hub.Game is not { } g) return;
        _gameName.Text = g.Name;
        _gameFps.Text = _hub.Fps is { } f ? $"{f.Fps:0} FPS" : "Spiel";
        _markText.Text = _hub.Moments.Pending != null ? $"noch {_hub.Moments.SecondsLeft(DateTime.Now)} s" : "Was war los?";
    }

    FrameworkElement Toggles()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, -16, -16) };
        foreach (var name in SectionNames)
        {
            var key = name;
            var text = Theme.Label("", 40);
            Button b = null!;
            void Mark() { bool on = !_settings.HiddenSections.Contains(key); text.Text = (on ? "✓ " : "") + (key == "Board" ? "Lüfter" : key); Select(b, on); }
            b = Btn(text, () => { if (!_settings.HiddenSections.Remove(key)) _settings.HiddenSections.Add(key); _settings.Save(); ApplySections(); Mark(); });
            b.Width = (W - 2 * Margin_ - 128) / 3; b.Height = 148; b.Margin = new Thickness(0, 0, 16, 16);
            Mark();
            wrap.Children.Add(b);
        }
        return wrap;
    }

    void ShowStatus(Snapshot s) => _status.Text = (s.FullAccess ? "Alle Sensoren sind freigegeben." : "Eingeschränkt: Ohne Adminrechte fehlen CPU-Temperatur, Lüfter und SSD-Werte.")
        + $"\n{s.Devices.Sum(d => d.Readings.Count)} Messwerte in {s.UpdateMs.ToString("0", De)} ms";

    /// <summary>Zeigt eine Seite samt Nachtansicht für die Bilder des Diagnosemodus.</summary>
    internal void ShowForPicture(string key)
    {
        _gameBar.Visibility = _hub.Game != null ? Visibility.Visible : Visibility.Collapsed;
        ShowPage(key == "nacht" ? "übersicht" : key);
        _all[_current].Page?.Tick();
        _night.View.Visibility = key == "nacht" ? Visibility.Visible : Visibility.Collapsed;
        if (key == "nacht") _night.Update(_hub, DateTime.Now);
        ShowGameBar();
    }
    internal FrameworkElement NightRoot => _night.View;

    // Gedimmt wird mit einer schwarzen Ebene über dem ganzen Display, Desktop eingeschlossen. Der Y70 Touch
    // ignoriert den DDC-Helligkeitsbefehl, und der Umweg über seine Farbverstärkung dauert Sekunden.
    void SetBrightness(int percent)
    {
        _settings.Brightness = Math.Clamp(percent, MinBrightness, 100);
        ApplyNight();
        _brightness.Value = _settings.Brightness / 100.0;
        _brightnessText.Text = $"{_settings.Brightness} %";
    }

    // ---------- Navigation ----------

    static readonly (string Key, string Name)[][] Tabs =
    [
        [("übersicht", "Übersicht"), ("verlauf", "Verlauf"), ("ereignisse", "Ereignisse"), ("medien", "Medien")],
        [("vergleich", "Vergleich"), ("sensoren", "Sensoren"), ("einstellungen", "Einstellungen")],
    ];

    static string TabOf(string page) => page switch { "cpu" or "gpu" or "ssd" => "übersicht", "moment" or "grenzwerte" => "ereignisse", _ => page };

    FrameworkElement BuildNav()
    {
        var rows = new StackPanel { Margin = new Thickness(18) };
        // Eigene Zeile nur während eines Spiels, damit die übrigen Knöpfe an ihrem Platz bleiben
        _gameFps.VerticalAlignment = _gameName.VerticalAlignment = VerticalAlignment.Center;
        _gameFps.Margin = new Thickness(24, 0, 0, 0);
        DockPanel.SetDock(_gameFps, Dock.Right);
        var game = Btn(new DockPanel { Children = { _gameFps, _gameName } }, () => ShowPage("spiel"), Theme.Track, 124);
        game.HorizontalContentAlignment = HorizontalAlignment.Stretch; game.Padding = new Thickness(36, 0, 36, 0);
        _nav["spiel"] = (game, _gameName);
        var mark = Btn(_markText, () => { _hub.Moments.Mark(_hub.Game?.Name); ShowGameBar(); }, Theme.Track, 124); mark.Width = 240; mark.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(mark, Dock.Right);
        _gameBar.Child = new DockPanel { Children = { mark, game } }; _gameBar.Margin = new Thickness(0, 0, 0, 12);
        rows.Children.Add(_gameBar);
        foreach (var tabs in Tabs)
        {
            var row = Columns(12, [.. tabs.Select(t =>
            {
                var text = Theme.Label(t.Name, 34); var b = Btn(text, () => ShowPage(t.Key), Theme.Track, 112);
                _nav[t.Key] = (b, text);
                return b;
            })]);
            if (tabs != Tabs[0]) row.Margin = new Thickness(0, 12, 0, 0);
            rows.Children.Add(row);
        }
        var card = Card(rows);
        card.Margin = new Thickness(Margin_, 0, Margin_, 36);
        return card;
    }

    public static readonly string[] PageKeys = ["übersicht", "spiel", "verlauf", "ereignisse", "medien", "vergleich", "sensoren", "einstellungen", "cpu", "gpu", "ssd", "moment", "grenzwerte"];
    internal void ShowMoment(Moment m) { _momentPage.Show(m); ShowPage("moment"); }

    void Sensors(string group) { _group = group; _listScroll.ScrollToTop(); ShowPage("sensoren"); }

    public void ShowPage(string key)
    {
        _current = key;
        foreach (var (k, p) in _all) p.View.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (k, n) in _nav) Select(n.Button, k == TabOf(key));
        if (TabOf(key) == "ereignisse") _hub.Alarms.Seen();
        Alerts();
        _all[key].Page?.Opened();
        Refresh();
    }

    void Refresh()
    {
        if (_last == null) return;
        if (_current == "sensoren") ShowList(_last);
        else if (_current == "einstellungen") ShowStatus(_last);
        else _all[_current].Page?.Update();
    }

    // ---------- Formatierung ----------

    static string TypeName(SensorType t) => t switch
    {
        SensorType.Voltage => "Spannung", SensorType.Current => "Strom", SensorType.Power => "Leistung", SensorType.Clock => "Takt",
        SensorType.Temperature => "Temperatur", SensorType.Load => "Auslastung", SensorType.Fan => "Lüfter", SensorType.Control => "Lüftersteuerung",
        SensorType.Level => "Zustand", SensorType.Data or SensorType.SmallData => "Datenmenge", SensorType.Throughput => "Durchsatz", SensorType.Factor => "Zähler",
        _ => t.ToString(),
    };

    static string Value(SensorType t, float? v) => t switch
    {
        SensorType.Voltage => F(v, "0.000", " V"), SensorType.Current => F(v, "0.00", " A"), SensorType.Power => F(v, "0.0", " W"),
        SensorType.Clock => F(v, "0", " MHz"), SensorType.Temperature => F(v, "0.0", " °C"), SensorType.Load or SensorType.Control or SensorType.Level => F(v, "0.0", " %"),
        SensorType.Fan => F(v, "0", " rpm"), SensorType.Data => F(v, "#,0.0", " GB"), SensorType.SmallData => F(v, "#,0", " MB"),
        SensorType.Throughput => v is { } x && !float.IsNaN(x) ? Rate(x) : "–", SensorType.Factor => F(v, "#,0", ""),
        _ => F(v, "0.###", ""),
    };
}
