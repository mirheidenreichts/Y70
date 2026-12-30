namespace Y70Panel;

/// <summary>Verlaufswerte. Gespeicherte Momente benutzen die Reihenfolge: Neues nur am Ende anfügen.</summary>
public enum M
{
    CpuTemp, CpuLoad, CpuCoreMax, CpuPower, CpuClock, GpuTemp, GpuMemTemp, GpuLoad, GpuPower, GpuClock, Vram, Ram,
    DiskRead, DiskWrite, NetDown, NetUp, CpuFan, GpuFan, PinMax, CaseTemp, Fps, FpsLow,
}

public readonly record struct ProcUse(string Name, float Cores, double IoBps);

/// <summary>Eine Messung aller Verlaufswerte. Fehlende Werte sind NaN, nie 0.</summary>
public sealed record Sample(DateTime T, float[] V, ProcUse[] Top)
{
    public float this[M m] => (int)m < V.Length ? V[(int)m] : float.NaN;

    public static Sample From(Snapshot s, float? fps, float? low)
    {
        static float N(double? v) => v is { } x && double.IsFinite(x) ? (float)x : float.NaN;
        // Partitionen teilen sich ihren Datenträger: pro Datenträger nur einmal zählen
        var disks = s.Drives.DistinctBy(d => d.Disk ?? d.Letter).ToArray();
        double? Sum(Func<Drive, double?> f) => disks.Any(d => f(d) != null) ? disks.Sum(d => f(d) ?? 0) : null;
        var v = new float[Enum.GetValues<M>().Length];
        void Set(M m, double? value) => v[(int)m] = N(value);
        Set(M.CpuTemp, s.CpuTemp); Set(M.CpuLoad, s.CpuLoad); Set(M.CpuCoreMax, s.CoreLoads.Length > 0 ? s.CoreLoads.Max() : null);
        Set(M.CpuPower, s.CpuPower); Set(M.CpuClock, s.CpuClock);
        Set(M.GpuTemp, s.GpuTemp); Set(M.GpuMemTemp, s.GpuMemTemp); Set(M.GpuLoad, s.GpuLoad); Set(M.GpuPower, s.GpuPower); Set(M.GpuClock, s.GpuClock);
        Set(M.Vram, s.VramUsed); Set(M.Ram, s.RamTotal > 0 ? s.RamUsed / s.RamTotal * 100 : null);
        Set(M.DiskRead, Sum(d => d.ReadBps)); Set(M.DiskWrite, Sum(d => d.WriteBps)); Set(M.NetDown, s.NetDown); Set(M.NetUp, s.NetUp);
        Set(M.CpuFan, s.Fans.FirstOrDefault(f => f.Name == "CPU Fan")?.Rpm); Set(M.GpuFan, s.Fans.Where(f => f.Gpu).Max(f => f.Rpm));
        Set(M.PinMax, s.PinAmps.Max(p => p.Amps)); Set(M.CaseTemp, s.CaseTemp); Set(M.Fps, fps); Set(M.FpsLow, low);
        return new(s.Time, v, s.Top);
    }
}

/// <summary>Verlauf der letzten Stunden im Speicher. Nur vom UI-Thread benutzt.</summary>
public sealed class History
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(6);
    readonly List<Sample> _samples = [];

    public IReadOnlyList<Sample> All => _samples;
    public Sample? Last => _samples.Count > 0 ? _samples[^1] : null;

    public void Add(Sample s)
    {
        // Uhr zurückgestellt (Zeitumstellung, Abgleich): die Zeitachse muss aufsteigend bleiben
        if (_samples.Count > 0 && s.T <= _samples[^1].T) _samples.RemoveAll(x => x.T >= s.T);
        _samples.Add(s);
        if (_samples.Count % 60 == 0 && s.T - _samples[0].T > Keep)
            _samples.RemoveRange(0, IndexOf(s.T - Keep));
    }

    int IndexOf(DateTime t)
    {
        int lo = 0, hi = _samples.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_samples[mid].T < t) lo = mid + 1; else hi = mid; }
        return lo;
    }

    public List<Sample> Between(DateTime from, DateTime to)
    {
        int a = IndexOf(from), b = a;
        while (b < _samples.Count && _samples[b].T <= to) b++;
        return _samples.GetRange(a, b - a);
    }

    public static (float Min, float Avg, float Max)? Stats(IEnumerable<Sample> samples, M m)
    {
        float min = float.MaxValue, max = float.MinValue; double sum = 0; int n = 0;
        foreach (var s in samples)
        {
            float v = s[m];
            if (float.IsNaN(v)) continue;
            min = Math.Min(min, v); max = Math.Max(max, v); sum += v; n++;
        }
        return n == 0 ? null : (min, (float)(sum / n), max);
    }
}
