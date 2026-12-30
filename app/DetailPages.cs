using System.Windows;
using System.Windows.Controls;
using static Y70Panel.Ui;

namespace Y70Panel;

public sealed class CpuPage : Page
{
    readonly Hub _hub;
    readonly TextBlock _name = Theme.Label("CPU", 62), _temp = Center("", 130), _load = Center("", 130), _power = Center("", 60), _clock = Center("", 60), _volt = Center("", 60), _legend = Wrap("", 34, Theme.Dim);
    readonly CoreBars _cores = new() { Height = 420 };
    readonly StackPanel _top = new();
    readonly ChartBlock _chart = new("Temperatur", "°", "0", 20, 100, 320), _watt = new("Leistung", " W", "0", 0, double.NaN, 320);
    readonly CursorGroup _cursor;
    public override FrameworkElement View { get; }

    public CpuPage(Hub hub, Action back, Action sensors)
    {
        _hub = hub; _cursor = new(_chart, _watt);
        View = Body(Header(_name, back),
            Section("", Stack(40, Columns(30, Fact(_temp, "Temperatur", 440), Fact(_load, "Auslastung", 440)), Columns(20, Fact(_power, "Leistung"), Fact(_clock, "Höchster Takt"), Fact(_volt, "Spannung")))),
            Section("Last je Kern", Stack(20, _cores, _legend)), Section("Aktivste Programme", _top), Section("", _chart), Section("", _watt),
            Section("", Btn(Theme.Label("Alle CPU-Sensoren  ›", 38), sensors, Theme.Track, 120)));
    }
    public override void Tick() => _cursor.Tick();
    public override void Opened() => _cursor.Move(null);
    public override void Update()
    {
        if (_hub.Last is not { } s) return;
        if (s.CpuName != "") _name.Text = s.CpuName.Replace("Intel Core ", "");
        _temp.Text = F(s.CpuTemp, "0", "°"); _load.Text = F(s.CpuLoad, "0", " %");
        _power.Text = F(s.CpuPower, "0", " W"); _clock.Text = F(s.CpuClock / 1000, "0.0", " GHz"); _volt.Text = F(s.CpuVoltage, "0.00", " V");
        _cores.Set(s.CoreLoads, s.PCores > 0 ? s.PCores : s.CoreLoads.Length);
        _legend.Text = s.PCores > 0 && s.PCores < s.CoreLoads.Length ? $"Links {s.PCores} schnelle P-Kerne (blau), rechts {s.CoreLoads.Length - s.PCores} sparsame E-Kerne (grün)" : $"{s.CoreLoads.Length} Kerne";
        _top.Children.Clear();
        foreach (var p in s.Top.OrderByDescending(p => p.Cores).Take(5))
        {
            var value = Theme.Label($"{p.Cores.ToString("0.0", De)} Threads", 36, Theme.Dim); DockPanel.SetDock(value, Dock.Right);
            _top.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { value, Theme.Label(p.Name, 38) } });
        }
        if (_cursor.At != null) return;
        var to = s.Time; var from = to.AddMinutes(-5); var h = _hub.History.Between(from, to);
        _chart.Set([ChartBlock.Of("CPU", Ink.Cpu, h, M.CpuTemp)], from, to);
        _watt.Set([ChartBlock.Of("CPU", Ink.Cpu, h, M.CpuPower)], from, to);
    }
}

public sealed class GpuPage : Page
{
    readonly Hub _hub;
    readonly TextBlock _name = Theme.Label("GPU", 62), _temp = Center("", 130), _mem = Center("", 130), _load = Center("", 60), _power = Center("", 60), _clock = Center("", 60), _volt = Center("", 60), _fans = Center("", 60), _vram = Theme.Label("", 42), _sum = Theme.Label("", 38, Theme.Dim), _balance = Wrap("", 34, Theme.Dim);
    readonly Meter _vramBar = new() { Height = 44, Fill = Ink.Gpu };
    readonly StackPanel _pins = new(); readonly List<(TextBlock Value, Meter Bar)> _pinRows = [];
    readonly Border _pinCard;
    readonly ChartBlock _chart = new("Temperatur", "°", "0", 20, 110, 320), _watt = new("Leistung", " W", "0", 0, double.NaN, 320);
    readonly CursorGroup _cursor;
    public override FrameworkElement View { get; }

    public GpuPage(Hub hub, Action back, Action sensors)
    {
        _hub = hub; _cursor = new(_chart, _watt);
        View = Body(Header(_name, back),
            Section("", Stack(40, Columns(30, Fact(_temp, "Chip", 440), Fact(_mem, "Speicher", 440)), Columns(20, Fact(_load, "Auslastung"), Fact(_power, "Leistung"), Fact(_clock, "Takt")), Columns(20, Fact(_volt, "Spannung"), Fact(_fans, "Lüfter U/min", 440)))),
            Section("Grafikspeicher", _vramBar, _vram),
            _pinCard = Section("Stromstecker", Stack(18, _pins, _balance), _sum), Section("", _chart), Section("", _watt),
            Section("", Btn(Theme.Label("Alle GPU-Sensoren  ›", 38), sensors, Theme.Track, 120)));
    }
    public override void Tick() => _cursor.Tick();
    public override void Opened() => _cursor.Move(null);
    public override void Update()
    {
        if (_hub.Last is not { } s) return;
        if (s.GpuName != "") _name.Text = s.GpuName.Replace("NVIDIA GeForce ", "");
        _temp.Text = F(s.GpuTemp, "0", "°"); _mem.Text = F(s.GpuMemTemp, "0", "°"); _load.Text = F(s.GpuLoad, "0", " %");
        _power.Text = F(s.GpuPower, "0", " W"); _clock.Text = F(s.GpuClock, "#,0", " MHz"); _volt.Text = F(s.GpuVoltage, "0.00", " V");
        _fans.Text = string.Join(" / ", s.Fans.Where(f => f.Gpu).Select(f => F(f.Rpm, "#,0", "")));
        _vram.Text = $"{F(s.VramUsed, "0.0", "")} von {F(s.VramTotal, "0", " GB")}"; _vramBar.Value = s.VramTotal > 0 ? s.VramUsed!.Value / s.VramTotal.Value : 0;

        _pinCard.Visibility = s.PinAmps.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_pinRows.Count != s.PinAmps.Length)
        {
            _pins.Children.Clear(); _pinRows.Clear();
            for (int i = 0; i < s.PinAmps.Length; i++)
            {
                var name = Theme.Label($"Pin {i + 1}", 36, Theme.Dim); name.Width = 130;
                var value = Theme.Label("", 38); value.Width = 150; value.TextAlignment = TextAlignment.Right; DockPanel.SetDock(value, Dock.Right);
                var bar = new Meter { Height = 32, VerticalAlignment = VerticalAlignment.Center };
                _pins.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 14), Children = { name, value, bar } });
                _pinRows.Add((value, bar));
            }
        }
        for (int i = 0; i < s.PinAmps.Length; i++)
        {
            var a = s.PinAmps[i].Amps;
            _pinRows[i].Value.Text = F(a, "0.0", " A");
            _pinRows[i].Bar.Fill = a >= AlarmService.PinLimit ? Theme.Critical : a >= 9 ? Theme.Warn : Ink.Gpu;
            _pinRows[i].Bar.Value = (a ?? 0) / AlarmService.PinLimit;
        }
        var amps = s.PinAmps.Select(p => p.Amps).OfType<float>().ToArray();
        _sum.Text = F(s.ConnectorAmps ?? (amps.Length > 0 ? amps.Sum() : null), "0.0", " A gesamt");
        _balance.Text = amps.Length == 0 ? "" : $"Voller Balken = 9,2 A, die Grenze je Pin. Stärkster Pin {(amps.Average() > 0 ? (amps.Max() / amps.Average() - 1) * 100 : 0).ToString("0", De)} % über dem Durchschnitt.";
        if (_cursor.At != null) return;
        var to = s.Time; var from = to.AddMinutes(-5); var h = _hub.History.Between(from, to);
        _chart.Set([ChartBlock.Of("Chip", Ink.Gpu, h, M.GpuTemp), ChartBlock.Of("Speicher", Ink.Memory, h, M.GpuMemTemp)], from, to);
        _watt.Set([ChartBlock.Of("GPU", Ink.Gpu, h, M.GpuPower)], from, to);
    }
}

public sealed class DrivesPage : Page
{
    sealed class Card { public required Drive Drive; public required TextBlock Title, Temp, Free, Read, Write, Health; public required Meter Bar; public required Spark ReadChart, WriteChart; }
    readonly Hub _hub; readonly StackPanel _list = new(); readonly List<Card> _cards = [];
    public override FrameworkElement View { get; }

    public DrivesPage(Hub hub, Action back, Action sensors)
    {
        _hub = hub;
        View = Body(Header(Theme.Label("Laufwerke", 62), back), _list, Section("", Btn(Theme.Label("Alle SSD-Sensoren  ›", 38), sensors, Theme.Track, 120)));
    }

    /// <summary>Läuft auch im Hintergrund mit, damit die Kurven beim Öffnen nicht leer sind.</summary>
    public void Collect(Snapshot s)
    {
        if (!_cards.Select(c => c.Drive.Letter).SequenceEqual(s.Drives.Select(d => d.Letter)))
        {
            _cards.Clear(); _list.Children.Clear();
            foreach (var d in s.Drives)
            {
                var c = new Card { Drive = d, Title = Theme.Label("", 46), Temp = Theme.Label("", 46), Free = Theme.Label("", 36, Theme.Dim), Read = Center("", 60), Write = Center("", 60), Health = Wrap("", 34, Theme.Dim), Bar = new() { Height = 26 }, ReadChart = new() { Height = 150 }, WriteChart = new() { Height = 150 } };
                DockPanel.SetDock(c.Temp, Dock.Right);
                _list.Children.Add(Section("", Stack(20, new DockPanel { Children = { c.Temp, c.Title } }, c.Bar, c.Free,
                    Columns(48, Stack(4, c.ReadChart, Fit(c.Read, 415, 80), Center("Lesen", 34, Theme.Dim)), Stack(4, c.WriteChart, Fit(c.Write, 415, 80), Center("Schreiben", 34, Theme.Dim))), c.Health)));
                _cards.Add(c);
            }
        }
        for (int i = 0; i < _cards.Count; i++) { _cards[i].Drive = s.Drives[i]; _cards[i].ReadChart.Push(s.Drives[i].ReadBps); _cards[i].WriteChart.Push(s.Drives[i].WriteBps); }
    }

    public override void Update()
    {
        foreach (var c in _cards)
        {
            var d = c.Drive;
            c.Title.Text = $"{d.Letter}  {d.Label}"; c.Temp.Text = F(d.Temp, "0", "°");
            c.Bar.Value = d.TotalGb > 0 ? d.UsedGb / d.TotalGb : 0;
            c.Free.Text = $"{Size(d.TotalGb - d.UsedGb)} frei von {Size(d.TotalGb)}";
            c.Read.Text = Rate(d.ReadBps); c.Write.Text = Rate(d.WriteBps);
            c.Health.Text = string.Join("  ·  ", new[] { d.Model, d.LifePercent is { } l ? $"Lebensdauer {l:0} %" : "", d.WrittenGb is > 0 and var w ? $"{(w / 1000).ToString("0.0", De)} TB geschrieben" : "" }.Where(x => x != ""));
        }
    }
}
