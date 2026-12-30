using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace Y70Panel;

public sealed record Reading(string Id, string Name, SensorType Type, float? Value, float? Min, float? Max);
public sealed record Device(string Id, string Name, string Group, IReadOnlyList<Reading> Readings);
public sealed record Drive(string Letter, string Label, double UsedGb, double TotalGb, float? Temp, double? ReadBps, double? WriteBps)
{
    public string? Disk { get; init; }          // Name des Datenträgerzählers; Partitionen derselben SSD haben denselben
    public string Model { get; init; } = "";
    public bool Nvme { get; init; }
    public float? LifePercent { get; init; }    // verbleibende Lebensdauer laut SMART
    public float? SparePercent { get; init; }
    public double? WrittenGb { get; init; }
}
public sealed record Fan(string Name, float? Rpm, bool Gpu = false);
public sealed record Pin(string Name, float? Amps);

public sealed record Snapshot
{
    public DateTime Time = DateTime.Now;
    public string CpuName = "", GpuName = "", NetName = "";
    public float? CpuLoad, CpuTemp, CpuPower, CpuClock, CpuVoltage;
    public float[] CoreLoads = [];
    public int PCores;
    public float? GpuLoad, GpuTemp, GpuPower, GpuClock, GpuMemTemp, VramUsed, VramTotal;
    public float? GpuVoltage, ConnectorAmps;
    public Pin[] PinAmps = [];
    public float? RamUsed, RamTotal;
    public float[] DimmTemps = [];
    public double? NetUp, NetDown;
    public Drive[] Drives = [];
    public Fan[] Fans = [];
    public Reading[] BoardTemps = [];
    public float? CaseTemp, VrmTemp, PchTemp, Rail12, Rail5, Battery;
    public ProcUse[] Top = [];
    public Device[] Devices = [];
    public bool FullAccess;
    public double UpdateMs;
}

/// <summary>Liest alle Sensoren auf einem eigenen Thread und meldet fertige, unveränderliche Snapshots.</summary>
public sealed partial class SensorService : IDisposable
{
    readonly Computer _computer = new()
    {
        IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true,
        IsMotherboardEnabled = true, IsStorageEnabled = true, IsNetworkEnabled = true,
        // Lüfter-Controller und Netzteile bleiben aus: iCUE und Nexus sprechen diese Geräte bereits an.
    };
    readonly ManualResetEventSlim _stop = new();
    readonly Thread _thread;
    readonly Dictionary<string, (PerformanceCounter Read, PerformanceCounter Write)> _disks = [];
    readonly ProcessSampler _processes = new();
    readonly Dictionary<string, (double? Read, double? Write)> _rates = [];
    Dictionary<int, Smart> _smart = [];
    HashSet<string> _uplinks = [];
    DateTime _nextNet = DateTime.MinValue;
    DateTime _nextSmart = DateTime.MinValue, _nextDisks = DateTime.MinValue;

    public int IntervalSeconds { get; set; } = 1;
    public event Action<Snapshot>? Updated;
    public event Action<string>? Failed;

    public SensorService() => _thread = new Thread(Run) { IsBackground = true, Name = "Sensoren", Priority = ThreadPriority.BelowNormal };
    public void Start() => _thread.Start();

    void Run()
    {
        // Schlägt der Start fehl (etwa direkt nach der Anmeldung), später erneut versuchen
        while (true)
        {
            try { _computer.Open(); break; }
            catch (Exception e)
            {
                Log.Write(e); Failed?.Invoke(e.Message);
                try { _computer.Close(); } catch { }
                if (_stop.Wait(15000)) return;
            }
        }

        while (!_stop.IsSet)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                foreach (var h in _computer.Hardware) Update(h);
                var s = Build();
                s.UpdateMs = watch.Elapsed.TotalMilliseconds;
                Updated?.Invoke(s);
            }
            catch (Exception e) { Log.Write(e); }      // bleibt es dabei, meldet der Hub veraltete Werte
            var wait = IntervalSeconds * 1000 - (int)watch.ElapsedMilliseconds;
            _stop.Wait(Math.Max(100, wait));
        }
        try { _computer.Close(); } catch (Exception e) { Log.Write(e); }
    }

    static void Update(IHardware h)
    {
        if (IsFilterAdapter(h)) return;
        try { h.Update(); } catch (Exception e) { Log.Write($"{h.Name}: {e.Message}"); }
        foreach (var sub in h.SubHardware) Update(sub);
    }

    // Windows meldet jeden Netzwerkfilter als eigene Karte ("WLAN-QoS Packet Scheduler-0000")
    static bool IsFilterAdapter(IHardware h) => h.HardwareType == HardwareType.Network && FilterName().IsMatch(h.Name);

    Snapshot Build()
    {
        var s = new Snapshot { FullAccess = Environment.IsPrivilegedProcess, Top = _processes.Sample() };
        var hw = _computer.Hardware.Where(h => !IsFilterAdapter(h)).ToList();

        if (hw.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu) is { } cpu)
        {
            s.CpuName = cpu.Name;
            s.CpuLoad = Get(cpu, SensorType.Load, "CPU Total");
            s.CpuTemp = Get(cpu, SensorType.Temperature, "CPU Package") ?? Get(cpu, SensorType.Temperature, "Core Max")
                ?? cpu.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature && x.Value > 0)?.Value;
            s.CpuPower = Positive(Get(cpu, SensorType.Power, "CPU Package") ?? Get(cpu, SensorType.Power, "Package"));
            s.CpuVoltage = Positive(Get(cpu, SensorType.Voltage, "CPU Core"));
            s.CpuClock = Positive(cpu.Sensors.Where(x => x.SensorType == SensorType.Clock && x.Name.Contains("Core")).Max(x => x.Value));
            s.CoreLoads = [.. cpu.Sensors.Where(x => x.SensorType == SensorType.Load)
                .Select(x => (Match: CoreName().Match(x.Name), x.Value)).Where(x => x.Match.Success)
                .GroupBy(x => int.Parse(x.Match.Groups[1].Value)).OrderBy(g => g.Key).Select(g => g.Max(x => x.Value) ?? 0)];
            s.PCores = cpu.Sensors.Count(x => x.SensorType == SensorType.Clock && x.Name.StartsWith("P-Core"));
        }

        var gpu = hw.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
               ?? hw.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd)
               ?? hw.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel);
        if (gpu != null)
        {
            s.GpuName = gpu.Name;
            s.GpuLoad = Get(gpu, SensorType.Load, "GPU Core");
            s.GpuTemp = Get(gpu, SensorType.Temperature, "GPU Core");
            s.GpuMemTemp = Get(gpu, SensorType.Temperature, "GPU Memory Junction");
            s.GpuClock = Get(gpu, SensorType.Clock, "GPU Core");
            s.GpuPower = Get(gpu, SensorType.Power, "GPU Package");
            s.VramUsed = Get(gpu, SensorType.SmallData, "GPU Memory Used") / 1024;
            s.VramTotal = Get(gpu, SensorType.SmallData, "GPU Memory Total") / 1024;
            s.GpuVoltage = Get(gpu, SensorType.Voltage, "GPU Core Voltage");
            s.ConnectorAmps = Get(gpu, SensorType.Current, "12VHPWR Connector");
            s.PinAmps = [.. gpu.Sensors.Where(x => x.SensorType == SensorType.Current && x.Name.Contains("Pin")).OrderBy(x => x.Name).Select(x => new Pin(x.Name, x.Value))];
        }

        if (hw.FirstOrDefault(h => h.HardwareType == HardwareType.Memory && h.Identifier.ToString() == "/ram") is { } ram)
        {
            s.RamUsed = Get(ram, SensorType.Data, "Memory Used");
            s.RamTotal = s.RamUsed + Get(ram, SensorType.Data, "Memory Available");
        }
        s.DimmTemps = [.. hw.Where(h => h.HardwareType == HardwareType.Memory).SelectMany(h => h.Sensors)
            .Where(x => x.SensorType == SensorType.Temperature && x.Name.StartsWith("DIMM") && x.Value > 0).Select(x => x.Value!.Value)];

        // Die Karte mit Internetzugang; VPN- und VMware-Adapter zählen nicht. Ohne Verbindung die mit dem meisten Verkehr.
        if (DateTime.UtcNow >= _nextNet) { _nextNet = DateTime.UtcNow.AddSeconds(20); _uplinks = Uplinks(); }
        var net = hw.Where(h => h.HardwareType == HardwareType.Network)
            .OrderByDescending(h => _uplinks.Any(u => h.Identifier.ToString().Contains(u, StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(h => (Get(h, SensorType.Data, "Data Downloaded") ?? 0) + (Get(h, SensorType.Data, "Data Uploaded") ?? 0))
            .FirstOrDefault();
        if (net != null)
        {
            s.NetName = net.Name;
            s.NetUp = Get(net, SensorType.Throughput, "Upload Speed");
            s.NetDown = Get(net, SensorType.Throughput, "Download Speed");
        }

        var board = hw.Where(h => h.HardwareType == HardwareType.Motherboard).SelectMany(h => h.SubHardware).SelectMany(h => h.Sensors).ToList();
        // Auch stehende Lüfter melden: ob das normal ist, entscheiden Alarme und Anzeige
        s.Fans = [.. board.Where(x => x.SensorType == SensorType.Fan).Select(x => new Fan(x.Name, x.Value)),
                  .. (gpu?.Sensors ?? []).Where(x => x.SensorType == SensorType.Fan).Select(x => new Fan(x.Name, x.Value, true))];
        float? Board(SensorType t, string name) => Positive(board.FirstOrDefault(x => x.SensorType == t && x.Name == name)?.Value);
        s.CaseTemp = Board(SensorType.Temperature, "System"); s.VrmTemp = Board(SensorType.Temperature, "VRM MOS"); s.PchTemp = Board(SensorType.Temperature, "PCH");
        s.Rail12 = Board(SensorType.Voltage, "+12V"); s.Rail5 = Board(SensorType.Voltage, "+5V"); s.Battery = Board(SensorType.Voltage, "CMOS Battery");
        s.BoardTemps = [.. board.Where(x => x.SensorType == SensorType.Temperature && x.Value is > 0 and < 150).Select(ToReading)];

        s.Drives = ReadDrives(hw);
        s.Devices = [.. hw.SelectMany(h => Flatten(h, Group(h.HardwareType)))];
        return s;
    }

    static IEnumerable<Device> Flatten(IHardware h, string group)
    {
        if (h.Sensors.Length > 0)
            yield return new Device(h.Identifier.ToString(), NameTail().Replace(h.Name, "$1 "), group,
                [.. h.Sensors.OrderBy(x => x.SensorType).ThenBy(x => x.Index).Select(ToReading)]);
        foreach (var sub in h.SubHardware)
            foreach (var d in Flatten(sub, group)) yield return d;
    }

    static string Group(HardwareType t) => t switch
    {
        HardwareType.Cpu => "CPU",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
        HardwareType.Memory => "RAM",
        HardwareType.Storage => "SSD",
        HardwareType.Network => "Netz",
        _ => "Board",
    };

    static Reading ToReading(ISensor x) => new(x.Identifier.ToString(), x.Name, x.SensorType, x.Value, x.Min, x.Max);
    static float? Get(IHardware h, SensorType t, string name) => h.Sensors.FirstOrDefault(x => x.SensorType == t && x.Name == name)?.Value;
    static float? Positive(float? v) => v > 0 ? v : null;

    Drive[] ReadDrives(List<IHardware> hw)
    {
        if (DateTime.UtcNow >= _nextDisks)
        {
            _nextDisks = DateTime.UtcNow.AddSeconds(60);
            RefreshDiskCounters();
        }
        if (Environment.IsPrivilegedProcess && DateTime.UtcNow >= _nextSmart)
        {
            _nextSmart = DateTime.UtcNow.AddSeconds(60);
            _smart = ReadSmart();
        }
        // Jeden Zähler genau einmal je Runde abfragen: er misst seit der letzten Abfrage, eine zweite Partition bekäme sonst Unsinn
        _rates.Clear();
        foreach (var (name, counter) in _disks)
            try { _rates[name] = (counter.Read.NextValue(), counter.Write.NextValue()); }
            catch (InvalidOperationException) { _nextDisks = DateTime.MinValue; }   // Laufwerk entfernt

        var result = new List<Drive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                var letter = d.Name[..2];
                // Zählername: "<Datenträgernummer> <Buchstaben>", z. B. "2 C:"
                var key = _disks.Keys.FirstOrDefault(k => k.Split(' ').Skip(1).Contains(letter));
                IHardware? lhm = null; Smart? smart = null;
                if (key != null)
                {
                    var index = int.Parse(key.Split(' ')[0]);
                    lhm = hw.FirstOrDefault(h => h.HardwareType == HardwareType.Storage && h.Identifier.ToString().EndsWith($"/{index}"));
                    smart = _smart.GetValueOrDefault(index);
                }
                var rate = key != null ? _rates.GetValueOrDefault(key) : default;
                float? Lhm(SensorType t, string name) => lhm == null ? null : Get(lhm, t, name);
                var temp = Positive(Lhm(SensorType.Temperature, "Composite Temperature") ?? lhm?.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature)?.Value) ?? smart?.Temp;
                const double gb = 1024.0 * 1024 * 1024;
                result.Add(new Drive(letter, d.VolumeLabel, (d.TotalSize - d.TotalFreeSpace) / gb, d.TotalSize / gb, temp, rate.Read, rate.Write)
                {
                    Disk = key, Model = lhm?.Name ?? smart?.Model ?? "", Nvme = smart?.Nvme ?? lhm?.Identifier.ToString().Contains("nvme") == true,
                    // 0 % heißt direkt nach dem Start nur "noch nicht gelesen"
                    LifePercent = Positive(Lhm(SensorType.Level, "Life")) ?? (smart?.Wear is { } w ? 100 - w : null),
                    SparePercent = Positive(Lhm(SensorType.Level, "Available Spare")), WrittenGb = Lhm(SensorType.Data, "Data Written"),
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return [.. result];
    }

    void RefreshDiskCounters()
    {
        try
        {
            var names = new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames().Where(n => n != "_Total").ToHashSet();
            foreach (var gone in _disks.Keys.Except(names).ToList())
            {
                _disks[gone].Read.Dispose(); _disks[gone].Write.Dispose(); _disks.Remove(gone);
            }
            foreach (var n in names.Except(_disks.Keys).ToList())
                _disks[n] = (new("PhysicalDisk", "Disk Read Bytes/sec", n, true), new("PhysicalDisk", "Disk Write Bytes/sec", n, true));
        }
        catch (Exception e) { Log.Write($"Datenträgerzähler: {e.Message}"); }
    }

    sealed record Smart(string Model, bool Nvme, float? Temp, float? Wear);

    static Dictionary<int, Smart> ReadSmart()
    {
        var all = new Dictionary<int, Smart>();
        try
        {
            using var search = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk");
            foreach (ManagementObject disk in search.Get())
                using (disk)
                    foreach (ManagementObject c in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                        using (c)
                            if (int.TryParse(disk["DeviceId"]?.ToString(), out var i))
                                all[i] = new(string.Join(' ', (disk["FriendlyName"]?.ToString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)), Convert.ToInt32(disk["BusType"] ?? 0) == 17,
                                    Positive(Convert.ToSingle(c["Temperature"] ?? 0)), c["Wear"] is { } w ? Convert.ToSingle(w) : null);
        }
        catch (Exception e) { Log.Write($"SMART: {e.Message}"); }
        return all;
    }

    static HashSet<string> Uplinks()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                    && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)))
                .Select(n => n.Id.Trim('{', '}'))];
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException) { Log.Write($"Netzwerk: {e.Message}"); return []; }
    }

    public void Dispose()
    {
        _stop.Set();
        if (_thread.IsAlive) _thread.Join(3000);
    }

    [GeneratedRegex(@"^CPU Core #(\d+)")] private static partial Regex CoreName();
    [GeneratedRegex(@"-\d{4}$")] private static partial Regex FilterName();
    [GeneratedRegex(@"([\w\-]+)[^\w\s(]+\s*\}?\s*(?=\(#)")] private static partial Regex NameTail();
}
