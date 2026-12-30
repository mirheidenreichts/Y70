using LibreHardwareMonitor.Hardware;
namespace Y70Panel;

internal static class DemoSnapshots
{
    public static Snapshot Create(int tick, bool stress = false)
    {
        double wave = .59 * Math.Sin(tick * .151) + .28 * Math.Sin(tick * .38) + .13 * Math.Cos(tick * .94);
        double other = .52 * Math.Cos(tick * .104) + .36 * Math.Sin(tick * .285) + .12 * Math.Sin(tick * .81);
        float? maybe(float value) => stress ? null : value;
        var readings = new List<Reading>();
        void Add(string group, string device, params (string name, SensorType type, float? value)[] values)
        {
            readings.AddRange(values.Select((v, i) => new Reading($"{group}/{device}/{i}", v.name, v.type, v.value, v.value is null ? null : Math.Max(0, v.value.Value * .82f), v.value is null ? null : v.value.Value * 1.05f)));
        }
        Add("CPU", "CPU Package", ("CPU gesamt", SensorType.Temperature, stress ? 94 : (float)(66 + wave * 5)), ("CPU gesamt", SensorType.Load, (float)(48 + wave * 39)), ("CPU gesamt", SensorType.Power, 118), ("Maximum", SensorType.Clock, maybe(4850)), ("Kernspannung", SensorType.Voltage, 1.22f));
        for (int i = 1; i <= 16; i++)
        {
            float load = (float)(48 + 28 * Math.Sin(tick * .15 + i));
            Add("CPU", $"Kern {i}", ($"Kern {i}", SensorType.Load, load), ($"Kern {i}", SensorType.Clock, maybe(4100 + load * 10)));
        }
        Add("GPU", "GPU", ("GPU", SensorType.Temperature, stress ? 91 : (float)(71 + wave * 4)), ("GPU Core", SensorType.Load, (float)(76 + other * 21)), ("GPU Package", SensorType.Power, 342), ("GPU Memory Junction", SensorType.Temperature, stress ? 106 : 82), ("GPU Memory Used", SensorType.SmallData, 14336));
        Add("RAM", "Memory", ("Memory Used", SensorType.Data, 27.4f), ("Memory Available", SensorType.Data, 36.6f));
        Add("SSD", "NVMe", ("Composite Temperature", SensorType.Temperature, 58));
        Add("Netz", "Ethernet", ("Download Speed", SensorType.Throughput, 1_420_000_000), ("Upload Speed", SensorType.Throughput, 86_000_000));
        Add("Board", "Mainboard", ("VRM MOS", SensorType.Temperature, 54));
        return new Snapshot
        {
            CpuName = "Intel Core i9-14900K", CpuTemp = stress ? 94 : (float)(66 + wave * 5), CpuLoad = (float)(48 + wave * 39), CpuPower = 118, CpuClock = maybe(4850), CpuVoltage = 1.22f,
            CoreLoads = [.. Enumerable.Range(0, 24).Select(i => (float)(25 + (i * 13 + tick * 3 + 350) % 70))], PCores = 8,
            GpuName = "NVIDIA GeForce RTX 5090", GpuTemp = stress ? 91 : (float)(71 + wave * 4), GpuLoad = (float)(76 + other * 21), GpuPower = 342, GpuClock = 2740, GpuMemTemp = stress ? 106 : 82, VramUsed = 14, VramTotal = 32,
            PinAmps = [.. (stress ? new[] { 8.2f, 9.6f, 8.8f, 7.9f, 8.5f, 9.1f } : [6.8f, 7.2f, 6.4f, 7.5f, 6.9f, 7.1f]).Select((a, i) => new Pin($"12VHPWR Pin {i + 1}", a))],
            ConnectorAmps = stress ? 52.1f : 41.9f, GpuVoltage = 1.01f, CaseTemp = 41, VrmTemp = 54, PchTemp = 58, Rail12 = 12.07f, Rail5 = 5.02f, Battery = 3.12f,
            Top = [new("Cyberpunk2077", (float)(6 + wave * 2), 12e6), new("chrome", 1.2f, 1e6), new("Discord", .3f, 2e5), new("MsMpEng", tick % 60 == 40 ? 3.4f : .1f, tick % 60 == 40 ? 420e6 : 0)],
            RamUsed = 27.4f, RamTotal = 64, DimmTemps = stress ? [65, 53] : [41, 43], NetName = "Ethernet · 2,5 Gbit/s", NetDown = stress ? 1_220_000_000 : 74_000_000 + wave * 68_000_000, NetUp = 46_000_000 + other * 43_000_000,
            Drives = stress ? [new("C:", "Windows", 820, 1000, 81, null, null), new("D:", "Projekte & Archive", 980, 2000, null, null, null), new("F:", "Gaming & LLMs & VMs", 3600, 4000, 73, null, null)] : [new("C:", "System", 620, 1000, 48, 1_500_000, 800_000), new("D:", "Projekte", 950, 2000, 55, 350_000, 210_000), new("F:", "Spiele", 2700, 4000, 62, 18_000_000, 2_500_000)],
            Fans = [new("CPU Fan", 3015), new("System Fan 1", 840), new("GPU Fan 1", 1360, true), new("GPU Fan 2", 1420, true), new("System Fan #1", 0)], BoardTemps = [new("VRM MOS", "VRM MOS", SensorType.Temperature, 54, 51, 56)],
            Devices = [new("cpu", "Intel Core i9-14900K", "CPU", readings.Where(x => x.Id.StartsWith("CPU/")).ToArray()), new("gpu", "Grafikkarte", "GPU", readings.Where(x => x.Id.StartsWith("GPU/")).ToArray()), new("ram", "Arbeitsspeicher", "RAM", readings.Where(x => x.Id.StartsWith("RAM/")).ToArray()), new("ssd", "NVMe", "SSD", readings.Where(x => x.Id.StartsWith("SSD/")).ToArray()), new("net", "Ethernet", "Netz", readings.Where(x => x.Id.StartsWith("Netz/")).ToArray()), new("board", "Mainboard", "Board", readings.Where(x => x.Id.StartsWith("Board/")).ToArray())],
            FullAccess = true, UpdateMs = 14.2
        };
    }
}

/// <summary>Testlauf mit erfundenen Werten: --diag Ordner --demo [normal|stress|hidden|bright|leer]</summary>
internal static class Demo
{
    public static void Run(System.Windows.Application app, PanelWindow window, Hub hub, string dir, string mode)
    {
        System.IO.Directory.CreateDirectory(dir);
        bool stress = mode == "stress", empty = mode is "leer" or "hidden";
        var now = DateTime.Now;
        const int seconds = 900;
        if (!empty) hub.Games.Pretend(new(0, "", stress ? "The Elder Scrolls Oblivion Remastered Deluxe" : "Cyberpunk 2077", now.AddSeconds(-seconds)));
        var random = new Random(7);
        for (var t = now.AddSeconds(-170); t < now && !empty;)
        {
            // Ein deutlicher Ruckler 25 Sekunden vor dem Antippen
            bool hitch = Math.Abs((t - now.AddSeconds(-65)).TotalMilliseconds) < 5;
            float ms = hitch ? 184 : (float)(8.4 + random.NextDouble() * 1.8);
            t = t.AddMilliseconds(ms); hub.Frames.Add(new(t, ms), "a");
        }
        for (int i = -seconds; i <= 0; i++)
        {
            var s = DemoSnapshots.Create(i, stress && i > -120);
            s.Time = now.AddSeconds(i);
            if (i == -65) { s.GpuLoad = 31; s.Drives = [s.Drives[0] with { ReadBps = 1.9e9 }, .. s.Drives[1..]]; }
            window.Show(s);
        }
        if (!empty)
        {
            var m = new Moment { At = now.AddSeconds(-40), Game = hub.Game?.Name, Samples = hub.History.Between(now.AddSeconds(-100), now.AddSeconds(-10)), Frames = [.. hub.Frames.Since(now.AddSeconds(-100)).Where(f => f.T <= now.AddSeconds(-10))] };
            m.Findings = Analysis.Explain(m, hub.History.Between(now.AddSeconds(-400), now.AddSeconds(-101)), hub.Alarms.Log);
            hub.Moments.All.Add(m); window.ShowMoment(m);
            hub.Alarms.Post(hub.Session(hub.Game!)!);
            hub.Alarms.Post(new() { Kind = "system", Key = "x", Title = "Grafiktreiber-Fehler", Detail = "Der Treiber hat einen Fehler gemeldet oder wurde neu gestartet. (Windows-Ereignis 4101)", Level = Level.Warn, Start = now.AddHours(-20), End = now.AddHours(-20) });
            Benchmark B(int day, int room, float gpu, float cpu, float watt) => new() { At = now.AddDays(day), Room = room, Avg = new() { [M.GpuTemp] = gpu, [M.GpuPower] = watt, [M.GpuMemTemp] = gpu + 14, [M.CpuTemp] = cpu, [M.CpuPower] = 130, [M.CaseTemp] = 43 + day, [M.GpuFan] = 1700 + day * 100, [M.CpuFan] = 3007, [M.Fps] = 117 } };
            hub.Compare.Data.Before = B(-2, 21, 74, 78, 540); hub.Compare.Data.After = B(0, 22, 70, 76, stress ? 430 : 552);
        }
        app.Dispatcher.BeginInvoke(() => { App.RenderPages(app, window, dir); app.Shutdown(); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
}
