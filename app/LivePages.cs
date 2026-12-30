using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static Y70Panel.Ui;

namespace Y70Panel;

/// <summary>Nur erreichbar, solange ein Spiel läuft.</summary>
public sealed class GamePage : Page
{
    readonly Hub _hub;
    readonly TextBlock _title = Theme.Label("", 58), _fps = Center("", 330), _note = Center("", 36, Theme.Dim), _low = Center("", 76), _avg = Center("", 76), _ms = Center("", 76);
    readonly TextBlock _gpuTemp = Center("", 76), _gpuLoad = Center("", 76), _gpuPower = Center("", 76), _cpuTemp = Center("", 76), _cpuLoad = Center("", 76), _cpuPower = Center("", 76), _vram = Theme.Label("", 40), _session = Wrap("", 38), _time = Theme.Label("", 38, Theme.Dim);
    readonly Meter _vramBar = new() { Height = 34, Fill = Ink.Gpu };
    readonly ChartBlock _frames = new("Bildzeit, 15 Sekunden", " ms", "0.0", 0, double.NaN, 260), _history = new("Bilder pro Sekunde", "", "0", 0, double.NaN, 260, keepLow: true);
    readonly CursorGroup _cursor; readonly MarkButton _mark;
    public override FrameworkElement View { get; }

    public GamePage(Hub hub)
    {
        _hub = hub; _cursor = new(_frames, _history); _mark = new(hub);
        _fps.LineHeight = 330; _fps.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        View = Body(Header(_title),
            Section("", Stack(10, Fit(_fps, 900, 340), _note, Columns(20, Fact(_low, "1 % Low"), Fact(_avg, "Ø Sitzung"), Fact(_ms, "ms je Bild")))),
            _mark.View, Section("", _frames), Section("", _history),
            Section("GPU", Stack(26, Columns(20, Fact(_gpuTemp, "Temperatur"), Fact(_gpuLoad, "Auslastung"), Fact(_gpuPower, "Leistung")), _vramBar), _vram),
            Section("CPU", Columns(20, Fact(_cpuTemp, "Temperatur"), Fact(_cpuLoad, "Auslastung"), Fact(_cpuPower, "Leistung"))),
            Section("Diese Sitzung", _session, _time),
            Section("", Btn(Theme.Label("Das ist kein Spiel", 36), hub.NotAGame, Theme.Track, 110)));
    }

    public override void Opened() { _cursor.Move(null); ((ScrollViewer)View).ScrollToTop(); }
    public override void Tick() { _cursor.Tick(); _mark.Tick(); }

    public override void Update()
    {
        if (_hub.Game is not { } g || _hub.Last is not { } s) return;
        _title.Text = g.Name;
        _fps.Text = F(_hub.Fps?.Fps, "0", ""); _ms.Text = F(_hub.Fps?.Ms, "0.0", ""); _low.Text = F(_hub.Fps?.Low, "0", "");
        _note.Text = _hub.Frames.Problem ?? (_hub.Fps == null ? "Warte auf Bilder des Spiels …" : "Bilder pro Sekunde");
        _gpuTemp.Text = F(s.GpuTemp, "0", "°"); _gpuLoad.Text = F(s.GpuLoad, "0", " %"); _gpuPower.Text = F(s.GpuPower, "0", " W");
        _cpuTemp.Text = F(s.CpuTemp, "0", "°"); _cpuLoad.Text = F(s.CpuLoad, "0", " %"); _cpuPower.Text = F(s.CpuPower, "0", " W");
        _vram.Text = $"{F(s.VramUsed, "0.0", "")} von {F(s.VramTotal, "0", " GB")}"; _vramBar.Value = s.VramTotal > 0 ? (s.VramUsed ?? 0) / s.VramTotal.Value : 0;
        var all = _hub.History.Between(g.Start, s.Time);
        _avg.Text = F(History.Stats(all, M.Fps)?.Avg, "0", "");
        _time.Text = Span(DateTime.Now - g.Start);
        _session.Text = $"GPU höchstens {F(History.Stats(all, M.GpuTemp)?.Max, "0", "°")}, Speicher {F(History.Stats(all, M.GpuMemTemp)?.Max, "0", "°")}, CPU {F(History.Stats(all, M.CpuTemp)?.Max, "0", "°")}. Stärkster Pin am Stromstecker {F(History.Stats(all, M.PinMax)?.Max, "0.0", " A")}.";
        if (_cursor.At != null) return;
        var now = DateTime.Now;
        _frames.Set([new("Zeit je Bild", Ink.Gpu, [.. _hub.Frames.Since(now.AddSeconds(-15)).Select(f => (f.T, f.Ms))])], now.AddSeconds(-15), now);
        var from = s.Time.AddMinutes(-5); var h = _hub.History.Between(from, s.Time);
        _history.Set([ChartBlock.Of("FPS", Ink.Gpu, h, M.Fps), ChartBlock.Of("1 % Low", Ink.Cpu, h, M.FpsLow)], from, s.Time);
    }
}

/// <summary>Musiksteuerung, Lautstärke, Mikrofon und Mischpult je Programm.</summary>
public sealed class MediaPage : Page
{
    readonly AudioService _audio = new(); readonly MediaService _media = new();
    readonly Image _cover = new() { Width = 420, Height = 420, Stretch = Stretch.UniformToFill };
    readonly Border _coverBox;
    readonly TextBlock _title = Center("", 52), _artist = Center("", 40, Theme.Dim), _app = Center("", 32, Theme.Tint), _play = Theme.Label("▶", 64), _volumeText = Theme.Label("", 46), _device = Theme.Label("", 32, Theme.Dim), _muteText = Theme.Label("", 40), _micText = Theme.Label("", 40), _micDevice = Theme.Label("", 32, Theme.Dim);
    readonly Meter _volume = new() { Interactive = true, Height = 110 };
    readonly Button _mute, _mic; readonly StackPanel _apps = new();
    readonly List<(Meter Bar, Button Mute, TextBlock Text)> _rows = []; List<AppVolume> _list = [];
    DateTime _touched; bool _reading;
    public override FrameworkElement View { get; }

    public MediaPage()
    {
        _coverBox = new Border { Width = 420, Height = 420, CornerRadius = new CornerRadius(48), Background = Theme.Track, Clip = new RectangleGeometry(new Rect(0, 0, 420, 420), 48, 48), Child = new Grid { Children = { Center("♪", 150, Theme.Dim), _cover } } };
        ((TextBlock)((Grid)_coverBox.Child).Children[0]).VerticalAlignment = VerticalAlignment.Center;
        _play.TextTrimming = TextTrimming.None;
        Button Key(object content, MediaService.Key key) => Btn(content, () => { MediaService.Press(key); Soon(); }, Theme.Track, 170);
        _mute = Btn(_muteText, () => Safe(() => { if (_audio.Read(false) is { } v) _audio.SetMute(false, !v.Muted); }), null, 130);
        _mic = Btn(_micText, () => Safe(() => { if (_audio.Read(true) is { } v) _audio.SetMute(true, !v.Muted); }), null, 170);
        _volume.Changed += v => { _touched = DateTime.Now; _volumeText.Text = $"{v * 100:0} %"; try { _audio.SetVolume((float)v); } catch (Exception e) { Log.Write($"Ton: {e.Message}"); } };
        View = Body(Header(Theme.Label("Medien", 72)),
            Section("", Stack(22, _coverBox, _title, _artist, _app, Columns(20, Key(Theme.Label("⏮", 56), MediaService.Key.Previous), Key(_play, MediaService.Key.PlayPause), Key(Theme.Label("⏭", 56), MediaService.Key.Next)))),
            Section("Lautstärke", Stack(24, _device, _volume, _mute), _volumeText),
            Section("Mikrofon", Stack(24, _micDevice, _mic)),
            Section("Programme", _apps));
    }

    async void Soon() { await Task.Delay(400); await ReadMedia(); }
    void Safe(Action act) { try { act(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException) { Log.Write($"Ton: {e.Message}"); } ReadAudio(); }

    public override void Opened() => Tick();
    public override async void Tick() { ReadAudio(); await ReadMedia(); }

    async Task ReadMedia()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var t = await _media.Read();
            _title.Text = string.IsNullOrWhiteSpace(t?.Title) ? "Nichts wird abgespielt" : t.Title;
            _artist.Text = t?.Artist ?? ""; _app.Text = t?.App ?? ""; _cover.Source = t?.Cover; _play.Text = t?.Playing == true ? "⏸" : "▶";
        }
        finally { _reading = false; }
    }

    void ReadAudio()
    {
        // Während man schiebt, nicht dazwischenfunken
        if ((DateTime.Now - _touched).TotalSeconds < 1.5) return;
        try
        {
            var v = _audio.Read(false); var m = _audio.Read(true);
            _volume.Value = v?.Volume ?? 0; _volumeText.Text = v is { } x ? $"{x.Volume * 100:0} %" : "–";
            _device.Text = v == null ? "Kein Ausgabegerät" : _audio.DeviceName(false);
            _muteText.Text = v?.Muted == true ? "Stumm. Antippen für Ton" : "Stummschalten"; Select(_mute, v?.Muted == true);
            _micDevice.Text = m == null ? "Kein Mikrofon" : _audio.DeviceName(true);
            _micText.Text = m == null ? "–" : m.Value.Muted ? "Mikrofon ist stumm" : "Mikrofon ist an"; _micText.Foreground = m?.Muted == true ? Theme.Critical : Theme.Text; Select(_mic, m?.Muted == false);
            ShowApps(_audio.Apps());
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException) { Log.Write($"Ton: {e.Message}"); }
    }

    void ShowApps(List<AppVolume> apps)
    {
        bool same = apps.Select(a => a.Key).SequenceEqual(_list.Select(a => a.Key));
        _list = apps;
        if (!same || _apps.Children.Count == 0)
        {
            _apps.Children.Clear(); _rows.Clear();
            for (int i = 0; i < apps.Count; i++)
            {
                int n = i;
                var bar = new Meter { Interactive = true, Height = 90 };
                bar.Changed += v => { _touched = DateTime.Now; if (n < _list.Count) _list[n].Set((float)v); };
                var text = Theme.Label("", 32);
                var mute = Btn(text, () => Safe(() => { if (n < _list.Count) _list[n].Mute(!_list[n].Muted); }), null, 80); mute.Width = 170;
                DockPanel.SetDock(mute, Dock.Right);
                var name = Theme.Label(apps[i].Name, 40); name.VerticalAlignment = VerticalAlignment.Center;
                var row = Stack(10, new DockPanel { Children = { mute, name } }, bar); row.Margin = new Thickness(0, 0, 0, 34);
                _apps.Children.Add(row); _rows.Add((bar, mute, text));
            }
            if (apps.Count == 0) _apps.Children.Add(Wrap("Kein Programm gibt gerade Ton aus.", 36, Theme.Dim));
        }
        for (int i = 0; i < _rows.Count; i++) { _rows[i].Bar.Value = apps[i].Volume; _rows[i].Text.Text = apps[i].Muted ? "Stumm" : "An"; Select(_rows[i].Mute, !apps[i].Muted); }
    }
}

/// <summary>Kühlung vor und nach einer Änderung vergleichen.</summary>
public sealed class ComparePage : Page
{
    readonly Hub _hub; readonly StackPanel _result = new(); readonly TextBlock _room = Center("", 60), _progress = Wrap("", 38), _beforeText = Center("", 40), _afterText = Center("", 40);
    readonly Button _before, _after; readonly Border _running; string _key = "";
    public override FrameworkElement View { get; }

    public ComparePage(Hub hub)
    {
        _hub = hub;
        _before = Btn(_beforeText, () => { hub.Compare.Start(true); Tick(); }, Theme.Track, 200);
        _after = Btn(_afterText, () => { hub.Compare.Start(false); Tick(); }, Theme.Track, 200);
        void Step(int by) { hub.Settings.RoomTemp = Math.Clamp(hub.Settings.RoomTemp + by, 5, 45); hub.Settings.Save(); Tick(); }
        _room.VerticalAlignment = VerticalAlignment.Center;
        View = Body(Header(Theme.Label("Vergleich", 72)),
            Section("So geht’s", Wrap("1. Ein Spiel oder einen Benchmark starten und zehn Minuten warmlaufen lassen.\n2. „Vorher“ antippen, das Panel misst fünf Minuten.\n3. PC reinigen, Lüfterkurve ändern oder umbauen.\n4. Dieselbe Szene spielen und „Nachher“ antippen.", 36, Theme.Dim)),
            Section("Raumtemperatur jetzt", Columns(20, Btn(Theme.Label("−", 60), () => Step(-1), Theme.Track, 130), _room, Btn(Theme.Label("+", 60), () => Step(1), Theme.Track, 130))),
            Section("Messen", Columns(20, _before, _after)),
            _running = Section("Messung läuft", Stack(24, _progress, Btn(Theme.Label("Abbrechen", 38), () => { hub.Compare.Cancel(); Tick(); }, Theme.Track, 120))),
            Section("Ergebnis", _result));
        Tick();
    }

    public override void Opened() => Tick();
    public override void Tick()
    {
        var c = _hub.Compare; bool busy = c.Running != null;
        _room.Text = $"{_hub.Settings.RoomTemp} °C";
        _beforeText.Text = c.Data.Before is { } b ? $"Vorher\n{When(b.At)}" : "Vorher\nmessen"; _afterText.Text = c.Data.After is { } a ? $"Nachher\n{When(a.At)}" : "Nachher\nmessen";
        _before.IsEnabled = !busy; _after.IsEnabled = !busy && c.Data.Before != null;
        _before.Opacity = _before.IsEnabled ? 1 : .4; _after.Opacity = _after.IsEnabled ? 1 : .4;
        _running.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (c.Running is { } r) _progress.Text = $"„{(r.Before ? "Vorher" : "Nachher")}“: noch {TimeSpan.FromSeconds(c.SecondsLeft(DateTime.Now)):m\\:ss}. Bitte unter Last weiterspielen.";
        var key = $"{c.Data.Before?.At:O}|{c.Data.After?.At:O}";
        if (key != _key) { _key = key; Result(c.Data); }
    }

    void Result(CompareData d)
    {
        _result.Children.Clear();
        if (d.Before is not { } a) { _result.Children.Add(Wrap("Noch keine Messung.", 38, Theme.Dim)); return; }
        var b = d.After;
        if (b != null)
        {
            foreach (var (name, temp, power, least) in new[] { ("GPU-Kühlung", M.GpuTemp, M.GpuPower, 150f), ("CPU-Kühlung", M.CpuTemp, M.CpuPower, 60f) })
            {
                var (text, better) = CompareService.Verdict(name, CompareService.PerHundredWatt(a, temp, power, least), CompareService.PerHundredWatt(b, temp, power, least));
                _result.Children.Add(Wrap((better == null ? "=  " : better.Value ? "▼  " : "▲  ") + text, 46, better == false ? Theme.Warn : Theme.Text));
            }
            _result.Children.Add(Wrap("Gerechnet in Grad über Raumtemperatur je 100 Watt, damit unterschiedliche Last und Raumwärme nicht täuschen.", 30, Theme.Dim));
            if (CompareService.Caveat(a, b) is { } note) { var t = Wrap("△ " + note, 34, Theme.Warn); t.Margin = new Thickness(0, 16, 0, 0); _result.Children.Add(t); }
            _result.Children.Add(new Border { Height = 30 });
        }
        Grid Row(string name, string x, string y, string z, Brush? ink = null)
        {
            var cells = new[] { Theme.Label(name, 36, ink ?? Theme.Text), Theme.Label(x, 36, ink), Theme.Label(y, 36, ink), Theme.Label(z, 36, ink) };
            var g = new Grid { MinHeight = 70 }; g.ColumnDefinitions.Add(new());
            for (int i = 0; i < 4; i++) { if (i > 0) { g.ColumnDefinitions.Add(new() { Width = new GridLength(178) }); cells[i].TextAlignment = TextAlignment.Right; } Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]); }
            return g;
        }
        _result.Children.Add(Row("", "Vorher", "Nachher", "Differenz", Theme.Dim));
        foreach (var (m, name, unit) in new[] { (M.GpuTemp, "GPU", "°"), (M.GpuMemTemp, "GPU-Speicher", "°"), (M.GpuPower, "GPU-Leistung", " W"), (M.GpuFan, "GPU-Lüfter", ""), (M.CpuTemp, "CPU", "°"), (M.CpuPower, "CPU-Leistung", " W"), (M.CpuFan, "CPU / Pumpe", ""), (M.CaseTemp, "Gehäuseluft", "°"), (M.Fps, "FPS", "") })
            if (a[m] != null || b?[m] != null)
                _result.Children.Add(Row(name, F(a[m], "#,0", unit), F(b?[m], "#,0", unit), b?[m] - a[m] is { } delta ? delta.ToString("+#,0;−#,0;0", De) + unit : "–"));
        _result.Children.Add(Row("Raum", $"{a.Room}°", b == null ? "–" : $"{b.Room}°", b == null ? "–" : (b.Room - a.Room).ToString("+0;−0;0") + "°"));
        if (b != null) { var next = Btn(Theme.Label("Nachher wird neues Vorher", 36), () => { _hub.Compare.Promote(); Tick(); }, Theme.Track, 110); next.Margin = new Thickness(0, 24, 0, 0); _result.Children.Add(next); }
    }
}

/// <summary>Minimalanzeige für die Nacht: Uhr, Temperaturen, Warnungen auf Schwarz.</summary>
public sealed class NightView
{
    readonly TextBlock _time = Center("", 300), _date = Center("", 54, Theme.Dim), _temps = Center("", 60, Theme.Dim), _alarm = Center("", 44, Theme.Warn);
    public FrameworkElement View { get; }
    public NightView()
    {
        _alarm.TextWrapping = TextWrapping.Wrap;
        var s = Stack(20, _time, _date, _temps, _alarm); s.VerticalAlignment = VerticalAlignment.Center; s.Margin = new Thickness(Edge);
        View = new Grid { Background = Brushes.Black, Visibility = Visibility.Collapsed, Children = { new Viewbox { Child = new Grid { Width = PanelWindow.W, Height = PanelWindow.H, Children = { s } } } } };
    }
    public void Update(Hub hub, DateTime now)
    {
        _time.Text = now.ToString("HH:mm"); _date.Text = now.ToString("dddd, d. MMMM", De);
        _temps.Text = $"CPU {F(hub.Last?.CpuTemp, "0", "°")}   GPU {F(hub.Last?.GpuTemp, "0", "°")}";
        _alarm.Text = string.Join("\n", hub.Alarms.Active.Select(i => "▲ " + i.Title));
    }
}
