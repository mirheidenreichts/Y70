using System.Globalization;

using System.IO;

using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;

namespace Y70Panel;

/// <summary>Vollbild auf dem Y70-Display. Entworfen auf 1100×3840 Pixel, per Viewbox skaliert.</summary>
public sealed class PanelWindow : Window
{
    public const double W = 1100, H = 3840;
    const double Margin_ = 36;
    static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    static readonly string[] SectionNames = ["CPU", "GPU", "RAM", "SSD", "Netz", "Board"];

    // Schaltfläche ohne Windows-Standardoptik
    static readonly ControlTemplate Flat = (ControlTemplate)XamlReader.Parse(
        """
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="B" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="46" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
          </Border>
          <ControlTemplate.Triggers><Trigger Property="IsPressed" Value="True"><Setter TargetName="B" Property="Opacity" Value="0.6"/></Trigger></ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    readonly Settings _settings;
    readonly SensorService _sensors;
    readonly Grid _pages = new();
    readonly Dictionary<string, FrameworkElement> _sections = [];
    readonly Button[] _nav = new Button[3];
    readonly FrameworkElement[] _page = new FrameworkElement[3];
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

    public PanelWindow(Settings settings, SensorService sensors)
    {
        _settings = settings;
        _sensors = sensors;
        Title = "Y70 Panel";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);

        _page[0] = BuildOverview();
        _page[1] = BuildSensors();
        _page[2] = BuildSettings();
        foreach (var p in _page) _pages.Children.Add(p);

        var root = new Grid { Width = W, Height = H, Background = Brushes.Transparent };

        
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(_pages);
        var nav = BuildNav();
        Grid.SetRow(nav, 1);
        root.Children.Add(nav);
        Root = root;
        RefreshBackground();
        Content = new Grid { Children = { new Viewbox { Child = root }, _dimmer } };
        ShowPage(0);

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
        _touch = new TouchInput(_hwnd, Root);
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
        if (++_clockTicks % 10 == 0 && Native.FindPanel() != _monitor) PlaceOnPanel();
        else if (_settings.Topmost && _monitor != null) Native.Raise(_hwnd);
    }

    // ---------- Bausteine ----------

    static Button Btn(object content, Action click, Brush? back = null)
    {
        var b = new Button { Template = Flat, VerticalContentAlignment = VerticalAlignment.Center, Content = content, Background = back ?? Brushes.Transparent, Focusable = false, BorderThickness = new Thickness(0) };
        b.Click += (_, _) => click();
        return b;
    }

    static Grid Columns(double gap, params UIElement[] items)
    {
        var g = new Grid();
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(items[i], i * 2);
            g.Children.Add(items[i]);
        }
        return g;
    }

    static StackPanel Stack(double gap, params FrameworkElement[] items)
    {
        var s = new StackPanel();
        for (int i = 0; i < items.Length; i++) { if (i > 0) items[i].Margin = new Thickness(0, gap, 0, 0); s.Children.Add(items[i]); }
        return s;
    }

    static T Tall<T>(T e, double height) where T : FrameworkElement { e.Height = height; return e; }

    static TextBlock Center(string text, double size, Brush? ink = null)
    {
        var t = Theme.Label(text, size, ink);
        t.TextAlignment = TextAlignment.Center;
        return t;
    }

    static Border Card(UIElement body, double pad = 0) => new()
    {
        Background = Theme.Glass, CornerRadius = new CornerRadius(68), Padding = new Thickness(pad), Child = body
    };

    static Viewbox Fit(FrameworkElement child, double width, double height) => new()
    {
        Width = width, Height = height, Child = child, StretchDirection = StretchDirection.DownOnly
    };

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
                var b = Btn(box, () => { _group = key; _listScroll.ScrollToTop(); ShowPage(1); });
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
        Tile("", 414, Stack(2, _time, _date));
        _hint.Child = Card(Tall(Btn(Center("Für alle Sensoren mit Adminrechten starten  ›", 39, Theme.Warn), () => ElevateRequested?.Invoke()), 112));
        Tile("CPU", 680, _cpu.Body("CPU", "Takt"));
        Tile("GPU", 680, _gpu.Body("GPU", "VRAM belegt"));
        var memory = Stack(6, Center("Arbeitsspeicher", 53), _used);
        memory.VerticalAlignment = VerticalAlignment.Center;
        var ring = new Grid { Width = 300, Children = { _ring, Fit(_ram, 166, 100) } };
        DockPanel.SetDock(ring, Dock.Left);
        Tile("RAM", 310, new DockPanel { Children = { ring, memory } });
        Tile("SSD", 535, Stack(22, Center("Laufwerke", 54), _drives));
        Tile("Netz", 407, Stack(12, Center("Netzwerk", 54), Columns(48,
            Stack(4, _incoming, Fit(_down, 415, 86), Center("↓ Empfang", 36, Theme.Tint)),
            Stack(4, _outgoing, Fit(_up, 415, 86), Center("↑ Versand", 36, Theme.Tint)))));
        Tile("Board", 302, Stack(20, Center("Lüfter  ·  U/min", 54), _fans));
        ApplySections();
        return _overview;
    }

    static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly, PanningDeceleration = 0.002, Focusable = false,
    };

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
            if (t.Element == _sections[""])
            {
                if (_alerts.Children.Count > 0) Add(_alerts, 0);
                if (_hint.Visibility == Visibility.Visible) Add(_hint, 0);
            }
        }
        _overview.RowDefinitions.Add(new RowDefinition());
    }

    string _alertKey = "";
    void Alerts(Snapshot s)
    {
        List<string> hot = [], critical = [];
        void Check(string name, float? value, int warn, int limit)
        {
            if (value >= warn) (value >= limit ? critical : hot).Add(name + " " + F(value, "0", "°"));
        }
        Check("CPU", s.CpuTemp, 88, 97);
        Check("GPU", s.GpuTemp, 80, 88);
        Check("VRAM", s.GpuMemTemp, 95, 105);
        Check("DIMM", s.DimmTemps.DefaultIfEmpty().Max(), 60, 80);
        foreach (var drive in s.Drives) Check(drive.Letter, drive.Temp, 70, 80);
        var pin = s.PinAmps.DefaultIfEmpty().Max();
        if (pin > 9) (pin > 9.5 ? critical : hot).Add("12VHPWR " + F(pin, "0.00", " A"));
        string key = s.FullAccess + string.Join("|", critical) + "/" + string.Join("|", hot);
        if (key == _alertKey) return;
        _alertKey = key;
        _hint.Visibility = s.FullAccess ? Visibility.Collapsed : Visibility.Visible;
        _alerts.Children.Clear();
        void Banner(List<string> items, string title, Brush ink)
        {
            if (items.Count == 0) return;
            var label = Center("▲ " + title + "   " + string.Join("  ·  ", items.Select(x => x.Replace(' ', '\u00a0'))), 35, ink);
            label.TextWrapping = TextWrapping.Wrap;
            var banner = Card(label, 24);
            if (_alerts.Children.Count > 0) banner.Margin = new Thickness(0, 12, 0, 0);
            _alerts.Children.Add(banner);
        }
        Banner(critical, "Kritisch", Theme.Critical);
        Banner(hot, "Warnung", Theme.Warn);
        ApplySections();
    }

    readonly List<(TextBlock Name, TextBlock Free, TextBlock Temp, Meter Bar)> _diskCells = [];
    string _fanKey = "-";
    readonly List<TextBlock> _speeds = [];
    public void Show(Snapshot s)
    {
        _last = s;
        Alerts(s);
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
                var cell = (Name: Theme.Label("", 39), Free: Theme.Label("", 38, Theme.Dim), Temp: Center("", 40), Bar: new Meter { Height = 22 });
                cell.Temp.Width = 124;
                cell.Free.Width = 264;
                cell.Free.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(cell.Temp, Dock.Right);
                DockPanel.SetDock(cell.Free, Dock.Right);
                var line = new DockPanel { Children = { cell.Temp, cell.Free, cell.Name } };
                var row = Stack(13, line, cell.Bar);
                row.Margin = new Thickness(0, 10, 0, 23);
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
            r.Bar.Value = d.TotalGb > 0 ? d.UsedGb / d.TotalGb : 0;
        }
        string fanKey = string.Join("|", s.Fans.Select(f => f.Name));
        if (_fanKey != fanKey)
        {
            _fanKey = fanKey;
            _fans.Children.Clear();
            _speeds.Clear();
            if (s.Fans.Length == 0) _fans.Children.Add(Center("Keine Drehzahlen verfügbar", 38, Theme.Dim));
            foreach (var group in s.Fans.Chunk(4))
            {
                _fans.Children.Add(Columns(12, [.. group.Select(f =>
                {
                    var value = Center("", 57);
                    _speeds.Add(value);
                    var name = f.Name.Replace("System Fan", "Gehäuse").Replace("CPU Fan", "CPU").Replace("GPU Fan", "GPU").Replace("Pump Fan", "Pumpe");
                    return Stack(0, value, Center(name, 36, Theme.Dim));
                })]));
            }
        }
        for (int i = 0; i < s.Fans.Length; i++) _speeds[i].Text = F(s.Fans[i].Rpm, "#,0", "");
        if (_page[1].Visibility == Visibility.Visible) ShowList(s);
        if (_page[2].Visibility == Visibility.Visible) ShowStatus(s);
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

    static Border CardTitle(string text)
    {
        var title = Card(Center(text, 72), 54);
        title.Margin = new Thickness(0, 0, 0, 30);
        return title;
    }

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
        page.Children.Add(CardTitle("Einstellungen"));
        page.Children.Add(Group("Helligkeit", _brightness, _brightnessText));
        page.Children.Add(Group("Akzentfarbe", Choice(Theme.Accents.Select(a => (a.Name, a.Hex)).ToArray(), () => _settings.Accent, v => { _settings.Accent = v; Theme.SetAccent(v); }, swatch: true)));
        page.Children.Add(Group("Messung alle", Choice([("1 s", 1), ("2 s", 2), ("5 s", 5)], () => _settings.IntervalSeconds, v => _sensors.IntervalSeconds = _settings.IntervalSeconds = v)));
        page.Children.Add(Group("Bereiche in der Übersicht", Toggles()));
        page.Children.Add(Group("Vor anderen Fenstern halten", Choice([("Ja", true), ("Nein", false)], () => _settings.Topmost, v => { _settings.Topmost = v; PlaceOnPanel(); })));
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
        Grid.SetRowSpan(layer, 2);
        g.Children.Insert(0, layer);
    }
    FrameworkElement Choice<T>((string Name, T Value)[] options, Func<T> get, Action<T> set, bool swatch = false)
    {
        var buttons = new List<Button>();
        void Mark()
        {
            for (int i = 0; i < buttons.Count; i++) Select(buttons[i], EqualityComparer<T>.Default.Equals(options[i].Value, get()));
        }
        foreach (var o in options)
        {
            object content = Theme.Label(o.Name, swatch ? 30 : 40);
            if (swatch) content = new StackPanel { Children = { new Border { BorderThickness = new Thickness(3), BorderBrush = Theme.Dim, Width = 56, Height = 56, CornerRadius = new CornerRadius(28), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString((string)(object)o.Value!)), Margin = new Thickness(0, 0, 0, 12) }, (UIElement)content } };
            var b = Btn(content, () => { set(o.Value); _settings.Save(); Mark(); });
            b.Height = swatch ? 204 : 150;
            buttons.Add(b);
        }
        Mark();
        return Columns(16, [.. buttons]);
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

    static void Select(Button b, bool on)
    {
        b.Background = on ? Theme.AccentFill : Theme.Track;
        b.BorderBrush = Theme.Edge;
        b.BorderThickness = new Thickness(on ? 3 : 0);
    }

    void ShowStatus(Snapshot s) => _status.Text = (s.FullAccess ? "Alle Sensoren sind freigegeben." : "Eingeschränkt: Ohne Adminrechte fehlen CPU-Temperatur, Lüfter und SSD-Werte.")
        + $"\n{s.Devices.Sum(d => d.Readings.Count)} Messwerte in {s.UpdateMs.ToString("0", De)} ms";

    internal void DemoBrightness()
    {
        _brightness.Value = .72;
        _brightnessText.Text = "72 %";
    }

    // Gedimmt wird mit einer schwarzen Ebene über dem ganzen Display, Desktop eingeschlossen. Der Y70 Touch
    // ignoriert den DDC-Helligkeitsbefehl, und der Umweg über seine Farbverstärkung dauert Sekunden.
    void SetBrightness(int percent)
    {
        _settings.Brightness = Math.Clamp(percent, MinBrightness, 100);
        _dimmer.Opacity = 1 - _settings.Brightness / 100.0;
        _brightness.Value = _settings.Brightness / 100.0;
        _brightnessText.Text = $"{_settings.Brightness} %";
    }

    // ---------- Navigation ----------

    FrameworkElement BuildNav()
    {
        string[] names = ["Übersicht", "Sensoren", "Einstellungen"];
        for (int i = 0; i < 3; i++) { int n = i; _nav[i] = Btn(Theme.Label(names[i], 36), () => ShowPage(n)); _nav[i].Height = 120; }
        var row = Card(Columns(12, _nav), 18);
        row.Margin = new Thickness(Margin_, 0, Margin_, 36);
        return row;
    }

    public void ShowPage(int n)
    {
        for (int i = 0; i < 3; i++) { _page[i].Visibility = i == n ? Visibility.Visible : Visibility.Collapsed; Select(_nav[i], i == n); }
        if (_last == null) return;
        if (n == 1) ShowList(_last);
        if (n == 2) ShowStatus(_last);
    }

    // ---------- Formatierung ----------

    static string F(float? v, string format, string unit) => v is { } x && !float.IsNaN(x) ? x.ToString(format, De) + unit : "–";
    static string Size(double gb) => gb >= 1000 ? (gb / 1024).ToString("0.0", De) + " TB" : gb.ToString("0", De) + " GB";
    static string Rate(double? bytes) => bytes switch
    {
        null => "–",
        >= 1e9 => (bytes.Value / 1e9).ToString("0.0", De) + " GB/s",
        >= 1e6 => (bytes.Value / 1e6).ToString("0.0", De) + " MB/s",
        _ => (bytes.Value / 1e3).ToString("0", De) + " KB/s",
    };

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
