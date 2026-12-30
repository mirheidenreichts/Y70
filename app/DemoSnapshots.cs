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
            CpuName = "AMD Ryzen 9 9950X", CpuTemp = stress ? 94 : (float)(66 + wave * 5), CpuLoad = (float)(48 + wave * 39), CpuPower = 118, CpuClock = maybe(4850), CpuVoltage = 1.22f,
            CoreLoads = [.. Enumerable.Range(0, 32).Select(i => (float)(25 + (i * 13 + tick * 3 + 350) % 70))], PCores = 16,
            GpuName = "NVIDIA GeForce RTX 5090", GpuTemp = stress ? 91 : (float)(71 + wave * 4), GpuLoad = (float)(76 + other * 21), GpuPower = 342, GpuClock = 2740, GpuMemTemp = stress ? 106 : 82, VramUsed = 14, VramTotal = 32,
            PinAmps = stress ? [8.2f, 9.6f, 8.8f, 7.9f, 8.5f, 9.1f] : [6.8f, 7.2f, 6.4f, 7.5f, 6.9f, 7.1f],
            RamUsed = 27.4f, RamTotal = 64, DimmTemps = stress ? [65, 53] : [41, 43], NetName = "Ethernet · 2,5 Gbit/s", NetDown = stress ? 1_220_000_000 : 74_000_000 + wave * 68_000_000, NetUp = 46_000_000 + other * 43_000_000,
            Drives = stress ? [new("C:", "Windows", 820, 1000, 81, null, null), new("D:", "Projekte & Archive", 980, 2000, null, null, null), new("F:", "Gaming & LLMs & VMs", 3600, 4000, 73, null, null)] : [new("C:", "System", 620, 1000, 48, 1_500_000, 800_000), new("D:", "Projekte", 950, 2000, 55, 350_000, 210_000), new("F:", "Spiele", 2700, 4000, 62, 18_000_000, 2_500_000)],
            Fans = [new("CPU Fan", 3015), new("System Fan 1", 840), new("GPU Fan", 1360), new("Pump Fan", 2180)], BoardTemps = [new("VRM MOS", "VRM MOS", SensorType.Temperature, 54, 51, 56)],
            Devices = [new("cpu", "AMD Ryzen 9 9950X", "CPU", readings.Where(x => x.Id.StartsWith("CPU/")).ToArray()), new("gpu", "Grafikkarte", "GPU", readings.Where(x => x.Id.StartsWith("GPU/")).ToArray()), new("ram", "Arbeitsspeicher", "RAM", readings.Where(x => x.Id.StartsWith("RAM/")).ToArray()), new("ssd", "NVMe", "SSD", readings.Where(x => x.Id.StartsWith("SSD/")).ToArray()), new("net", "Ethernet", "Netz", readings.Where(x => x.Id.StartsWith("Netz/")).ToArray()), new("board", "Mainboard", "Board", readings.Where(x => x.Id.StartsWith("Board/")).ToArray())],
            FullAccess = true, UpdateMs = 14.2
        };
    }
}
