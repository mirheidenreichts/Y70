using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Y70Panel;

public static class App
{
    [STAThread]
    public static int Main(string[] args)
    {
        // --diag <Ordner>: misst kurz, speichert Bilder aller Seiten und beendet sich, ohne das Display zu belegen
        int d = Array.IndexOf(args, "--diag");
        string? diag = d >= 0 && d + 1 < args.Length ? args[d + 1] : null;

        using var mutex = new Mutex(false, "Local\\Y70Panel");
        if (diag == null)
        {
            // Nach "Mit Adminrechten starten" läuft die alte Instanz noch einen Moment
            bool own;
            try { own = mutex.WaitOne(args.Contains("--replace") ? 8000 : 0); } catch (AbandonedMutexException) { own = true; }
            if (!own) return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write(e.ExceptionObject);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write(e.Exception); e.Handled = true; };

        int di = Array.IndexOf(args, "--demo");
        string? demoMode = null;
        if (diag != null)
        {
            Store.ReadOnly = true;
            if (di >= 0) { Store.Isolated = true; demoMode = di + 1 < args.Length && !args[di + 1].StartsWith("--") ? args[di + 1] : "normal"; }
        }
        var settings = Settings.Load();
        if (demoMode == "bright") settings.BackgroundImage = Path.Combine(diag!, "bright.png");
        if (demoMode == "hidden") settings.HiddenSections = ["RAM", "Netz", "Board"];
        Theme.SetAccent(settings.Accent);
        using var sensors = new SensorService { IntervalSeconds = settings.IntervalSeconds };
        using var hub = new Hub(settings, app.Dispatcher);
        var window = new PanelWindow(settings, sensors, hub);
        sensors.Updated += s => app.Dispatcher.BeginInvoke(() => window.Show(s));
        sensors.Failed += m => app.Dispatcher.BeginInvoke(() => hub.SensorsFailed(m));

        if (diag != null)
        {
            if (demoMode != null) Demo.Run(app, window, hub, diag, demoMode);
            else RunDiag(app, window, sensors, hub, diag);
            return app.Run();
        }

        void Quit() => app.Shutdown();
        window.QuitRequested += Quit;
        window.ElevateRequested += () =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--replace") { UseShellExecute = true, Verb = "runas" });
                Quit();
            }
            catch (Win32Exception) { /* Abfrage abgelehnt: weiterlaufen */ }
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => app.Dispatcher.BeginInvoke(window.PlaceOnPanel);

        using var tray = new Forms.NotifyIcon
        {
            Text = "Y70 Panel", Visible = true, Icon = System.Drawing.SystemIcons.Application,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
        };
        tray.ContextMenuStrip.Items.Add("Übersicht", null, (_, _) => window.ShowPage("übersicht"));
        tray.ContextMenuStrip.Items.Add("Einstellungen", null, (_, _) => window.ShowPage("einstellungen"));
        tray.ContextMenuStrip.Items.Add("Beenden", null, (_, _) => Quit());

        window.Closed += (_, _) => Quit();
        window.Show();
        hub.Start();
        sensors.Start();
        int code = app.Run();
        tray.Visible = false;
        return code;
    }


    /// <summary>Speichert jede Seite als Bild, ohne das Display zu benutzen.</summary>
    internal static void RenderPages(Application app, PanelWindow window, string dir)
    {
        foreach (var key in PanelWindow.PageKeys.Append("nacht"))
        {
            window.ShowForPicture(key);
            var root = key == "nacht" ? window.NightRoot : window.Root;
            var size = new Size(PanelWindow.W, PanelWindow.H);
            root.Measure(size); root.Arrange(new Rect(size));
            app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)PanelWindow.W, (int)PanelWindow.H, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
            using var f = File.Create(Path.Combine(dir, key + ".png"));
            png.Save(f);
        }
    }

    static void RunDiag(Application app, PanelWindow window, SensorService sensors, Hub hub, string dir)
    {
        Directory.CreateDirectory(dir);
        var me = Process.GetCurrentProcess();
        int n = 0;
        // --fps <Prozess-ID> prüft zusätzlich die Bildmessung an einem beliebigen Programm
        int fi = Array.IndexOf(Environment.GetCommandLineArgs(), "--fps");
        if (fi >= 0) hub.Frames.Start(int.Parse(Environment.GetCommandLineArgs()[fi + 1]));
        var times = new List<double>();
        TimeSpan cpu0 = default; var watch = new Stopwatch();
        sensors.Updated += s => app.Dispatcher.BeginInvoke(async () =>
        {
            n++;
            if (n == 3) { cpu0 = me.TotalProcessorTime; watch.Start(); }
            if (n > 3) times.Add(s.UpdateMs);
            if (n != 18) return;
            me.Refresh();
            File.WriteAllLines(Path.Combine(dir, "diag.txt"),
            [
                $"admin={s.FullAccess} werte={s.Devices.Sum(x => x.Readings.Count)} messung_ms_avg={times.Average():0} max={times.Max():0}",
                $"cpu_prozent_eines_kerns={(me.TotalProcessorTime - cpu0) / watch.Elapsed * 100:0.0} ram_mb={me.WorkingSet64 / 1048576}",
                $"cpu temp={s.CpuTemp} last={s.CpuLoad} watt={s.CpuPower} takt={s.CpuClock} volt={s.CpuVoltage} kerne={s.CoreLoads.Length} p={s.PCores}",
                $"gpu temp={s.GpuTemp} last={s.GpuLoad} watt={s.GpuPower} mem={s.GpuMemTemp} vram={s.VramUsed}/{s.VramTotal} pins={string.Join(" ", s.PinAmps.Select(p => p.Amps))}",
                "programme=" + string.Join(", ", s.Top),
                .. s.Drives.Select(x => x.ToString()), .. s.Fans.Select(x => x.ToString()), $"netz={s.NetName}",
            ]);
            File.WriteAllLines(Path.Combine(dir, "sensoren.txt"), s.Devices.SelectMany(x => x.Readings.Select(r => $"{x.Group}|{x.Name}|{x.Id}|{r.Type}|{r.Name}|{r.Id}|{r.Value}|{r.Min}|{r.Max}")));
            File.WriteAllLines(Path.Combine(dir, "alarme.txt"), hub.Alarms.Rules.Select(r => $"{(r.Value is { } v ? r.Rate(v).ToString() : "kein Wert")}|{r.Name}|{r.Value}|{r.Warn}|{r.Critical}"));
            if (fi >= 0) File.WriteAllText(Path.Combine(dir, "fps.txt"), $"{hub.Frames.Stats(DateTime.Now)} bilder={hub.Frames.Since(DateTime.MinValue).Count} problem={hub.Frames.Problem}");
            File.WriteAllText(Path.Combine(dir, "medien.txt"), $"{await new MediaService().Read()}");
            RenderPages(app, window, dir);
            app.Shutdown();
        });
        sensors.Failed += m => { File.WriteAllText(Path.Combine(dir, "diag.txt"), "FEHLER " + m); app.Dispatcher.BeginInvoke(() => app.Shutdown(1)); };
        sensors.Start();
    }
}
