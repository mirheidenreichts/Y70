using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace Y70Panel;

public sealed record Reading(string Id, string Name, SensorType Type, float? Value, float? Min, float? Max);
public sealed record Device(string Id, string Name, string Group, IReadOnlyList<Reading> Readings);
public sealed record Drive(string Letter, string Label, double UsedGb, double TotalGb, float? Temp, double? ReadBps, double? WriteBps);
public sealed record Fan(string Name, float Rpm);

public sealed record Snapshot
{
    public string CpuName = "", GpuName = "", NetName = "";
    public float? CpuLoad, CpuTemp, CpuPower, CpuClock, CpuVoltage;
    public float[] CoreLoads = [];
    public int PCores;
    public float? GpuLoad, GpuTemp, GpuPower, GpuClock, GpuMemTemp, VramUsed, VramTotal;
    public float[] PinAmps = [];
    public float? RamUsed, RamTotal;
    public float[] DimmTemps = [];
    public double? NetUp, NetDown;
    public Drive[] Drives = [];
    public Fan[] Fans = [];
    public Reading[] BoardTemps = [];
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
    Dictionary<int, float> _smartTemps = [];
    DateTime _nextSmart = DateTime.MinValue, _nextDisks = DateTime.MinValue;
    string? _netId;

    public int IntervalSeconds { get; set; } = 1;
    public event Action<Snapshot>? Updated;
    public event Action<string>? Failed;

    public SensorService() => _thread = new Thread(Run) { IsBackground = true, Name = "Sensoren", Priority = ThreadPriority.BelowNormal };
    public void Start() => _thread.Start();

    void Run()
    {
        try { _computer.Open(); }
        catch (Exception e) { Log.Write(e); Failed?.Invoke(e.Message); return; }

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
            catch (Exception e) { Log.Write(e); }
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
        var s = new Snapshot { FullAccess = Environment.IsPrivilegedProcess };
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
            s.PinAmps = [.. gpu.Sensors.Where(x => x.SensorType == SensorType.Current && x.Name.Contains("Pin")).OrderBy(x => x.Name).Select(x => x.Value ?? 0)];
        }

        if (hw.FirstOrDefault(h => h.HardwareType == HardwareType.Memory && h.Identifier.ToString() == "/ram") is { } ram)
        {
            s.RamUsed = Get(ram, SensorType.Data, "Memory Used");
            s.RamTotal = s.RamUsed + Get(ram, SensorType.Data, "Memory Available");
        }
        s.DimmTemps = [.. hw.Where(h => h.HardwareType == HardwareType.Memory).SelectMany(h => h.Sensors)
            .Where(x => x.SensorType == SensorType.Temperature && x.Name.StartsWith("DIMM") && x.Value > 0).Select(x => x.Value!.Value)];

        // Aktive Karte = die mit dem meisten Verkehr; Wechsel nur, wenn eine andere sie überholt
        var net = hw.Where(h => h.HardwareType == HardwareType.Network)
            .OrderByDescending(h => (Get(h, SensorType.Data, "Data Downloaded") ?? 0) + (Get(h, SensorType.Data, "Data Uploaded") ?? 0))
            .ThenByDescending(h => h.Identifier.ToString() == _netId).FirstOrDefault();
        if (net != null)
        {
            _netId = net.Identifier.ToString();
            s.NetName = net.Name;
            s.NetUp = Get(net, SensorType.Throughput, "Upload Speed");
            s.NetDown = Get(net, SensorType.Throughput, "Download Speed");
        }

        var board = hw.Where(h => h.HardwareType == HardwareType.Motherboard).SelectMany(h => h.SubHardware).SelectMany(h => h.Sensors).ToList();
        s.Fans = [.. board.Where(x => x.SensorType == SensorType.Fan && x.Value > 0).Select(x => new Fan(x.Name, x.Value!.Value)),
                  .. (gpu?.Sensors ?? []).Where(x => x.SensorType == SensorType.Fan).Select(x => new Fan(x.Name, x.Value ?? 0))];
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
            _smartTemps = ReadSmartTemps();
        }

        var result = new List<Drive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                var letter = d.Name[..2];
                // Zählername: "<Datenträgernummer> <Buchstaben>", z. B. "2 C:"
                var key = _disks.Keys.FirstOrDefault(k => k.Split(' ').Skip(1).Contains(letter));
                float? temp = null; double? read = null, write = null;
                if (key != null)
                {
                    var index = int.Parse(key.Split(' ')[0]);
                    var lhm = hw.FirstOrDefault(h => h.HardwareType == HardwareType.Storage && h.Identifier.ToString().EndsWith($"/{index}"));
                    temp = (lhm == null ? null : Positive(Get(lhm, SensorType.Temperature, "Composite Temperature")
                            ?? lhm.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature)?.Value))
                        ?? (_smartTemps.TryGetValue(index, out var t) ? t : null);
                    try { read = _disks[key].Read.NextValue(); write = _disks[key].Write.NextValue(); }
                    catch (InvalidOperationException) { _nextDisks = DateTime.MinValue; }   // Laufwerk entfernt
                }
                const double gb = 1024.0 * 1024 * 1024;
                result.Add(new Drive(letter, d.VolumeLabel, (d.TotalSize - d.TotalFreeSpace) / gb, d.TotalSize / gb, temp, read, write));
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

    static Dictionary<int, float> ReadSmartTemps()
    {
        var temps = new Dictionary<int, float>();
        try
        {
            using var search = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk");
            foreach (ManagementObject disk in search.Get())
                using (disk)
                    foreach (ManagementObject c in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                        using (c)
                            if (int.TryParse(disk["DeviceId"]?.ToString(), out var i) && Convert.ToSingle(c["Temperature"] ?? 0) is > 0 and var t)
                                temps[i] = t;
        }
        catch (Exception e) { Log.Write($"SMART: {e.Message}"); }
        return temps;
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
