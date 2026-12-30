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

        var settings = Settings.Load();
        int di = Array.IndexOf(args, "--demo");
        string? demoMode = null;
        if (diag != null && di >= 0)
        {
            demoMode = di + 1 < args.Length && !args[di + 1].StartsWith("--") ? args[di + 1] : "normal";
            settings = new();
            if (demoMode == "bright") settings.BackgroundImage = Path.Combine(diag, "bright.png");
            if (demoMode == "hidden") settings.HiddenSections = ["RAM", "Netz", "Board"];
        }
        Theme.SetAccent(settings.Accent);
        using var sensors = new SensorService { IntervalSeconds = settings.IntervalSeconds };
        var window = new PanelWindow(settings, sensors);
        sensors.Updated += s => app.Dispatcher.BeginInvoke(() => window.Show(s));

        if (diag != null)
        {
            if (demoMode != null) RunDemoDiag(app, window, diag, demoMode);
            else RunDiag(app, window, sensors, diag);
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
        tray.ContextMenuStrip.Items.Add("Übersicht", null, (_, _) => window.ShowPage(0));
        tray.ContextMenuStrip.Items.Add("Einstellungen", null, (_, _) => window.ShowPage(2));
        tray.ContextMenuStrip.Items.Add("Beenden", null, (_, _) => Quit());

        window.Closed += (_, _) => Quit();
        window.Show();
        sensors.Start();
        int code = app.Run();
        tray.Visible = false;
        return code;
    }


    static void RunDemoDiag(Application app, PanelWindow window, string dir, string mode)
    {
        Directory.CreateDirectory(dir);
        var me = Process.GetCurrentProcess(); var started = Stopwatch.StartNew(); TimeSpan cpu0 = me.TotalProcessorTime;
        window.DemoBrightness();
        for (int i = -99; i < 0; i++) window.Show(DemoSnapshots.Create(i, mode == "stress"));
        int tick = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            window.Show(DemoSnapshots.Create(tick++, mode == "stress"));
            if (tick < 21) return;
            timer.Stop(); me.Refresh();
            File.WriteAllText(Path.Combine(dir, "diag.txt"), $"demo={mode} cpu_prozent_eines_kerns={(me.TotalProcessorTime - cpu0) / started.Elapsed * 100:0.0} ram_mb={me.WorkingSet64 / 1048576}");
            for (int p = 0; p < 3; p++) RenderPage(app, window, dir, p);
            app.Shutdown();
        };
        timer.Start();
    }

    static void RenderPage(Application app, PanelWindow window, string dir, int page)
    {
        window.ShowPage(page); var root = window.Root;
        root.Measure(new Size(PanelWindow.W, PanelWindow.H)); root.Arrange(new Rect(0, 0, PanelWindow.W, PanelWindow.H));
        app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)PanelWindow.W, (int)PanelWindow.H, 96, 96, PixelFormats.Pbgra32); bmp.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var f = File.Create(Path.Combine(dir, $"seite{page + 1}.png")); png.Save(f);
    }
    static void RunDiag(Application app, PanelWindow window, SensorService sensors, string dir)
    {
        Directory.CreateDirectory(dir);
        var me = Process.GetCurrentProcess();
        int n = 0;
        var times = new List<double>();
        TimeSpan cpu0 = default; var watch = new Stopwatch();
        sensors.Updated += s => app.Dispatcher.BeginInvoke(() =>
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
                $"gpu temp={s.GpuTemp} last={s.GpuLoad} watt={s.GpuPower} mem={s.GpuMemTemp} vram={s.VramUsed}/{s.VramTotal} pins={string.Join(" ", s.PinAmps)}",
                .. s.Drives.Select(x => x.ToString()), .. s.Fans.Select(x => x.ToString()), $"netz={s.NetName}",
            ]);
            for (int p = 0; p < 3; p++)
            {
                window.ShowPage(p);
                var root = window.Root;
                root.Measure(new Size(PanelWindow.W, PanelWindow.H));
                root.Arrange(new Rect(0, 0, PanelWindow.W, PanelWindow.H));
                app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                var bmp = new RenderTargetBitmap((int)PanelWindow.W, (int)PanelWindow.H, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
                using var f = File.Create(Path.Combine(dir, $"seite{p + 1}.png"));
                png.Save(f);
            }
            app.Shutdown();
        });
        sensors.Failed += m => { File.WriteAllText(Path.Combine(dir, "diag.txt"), "FEHLER " + m); app.Dispatcher.BeginInvoke(() => app.Shutdown(1)); };
        sensors.Start();
    }
}
