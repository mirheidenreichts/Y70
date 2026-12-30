namespace Y70Panel;

/// <summary>Fünf Minuten unter Last, gemittelt.</summary>
public sealed class Benchmark
{
    public DateTime At { get; set; }
    public string? Game { get; set; }
    public int Room { get; set; }
    public Dictionary<M, float> Avg { get; set; } = [];
    public float? this[M m] => Avg.TryGetValue(m, out var v) ? v : null;
}

public sealed class CompareData
{
    public Benchmark? Before { get; set; }
    public Benchmark? After { get; set; }
}

/// <summary>Vorher/Nachher-Vergleich der Kühlung, etwa um eine Reinigung oder neue Lüfterkurve zu beurteilen.</summary>
public sealed class CompareService(History history, Settings settings)
{
    public const int Seconds = 300;
    const string FileName = "vergleich.json";
    public static readonly M[] Metrics = [M.CpuTemp, M.CpuPower, M.GpuTemp, M.GpuMemTemp, M.GpuPower, M.CaseTemp, M.CpuFan, M.GpuFan, M.Fps];
    public CompareData Data { get; } = Store.Load<CompareData>(FileName) ?? new();
    public (bool Before, DateTime Start)? Running { get; private set; }

    public void Start(bool before) => Running = (before, DateTime.Now);
    public void Cancel() => Running = null;
    public int SecondsLeft(DateTime now) => Running is { } r ? Math.Max(0, Seconds - (int)(now - r.Start).TotalSeconds) : 0;

    public void Tick(DateTime now, string? game)
    {
        if (Running is not { } r || (now - r.Start).TotalSeconds < Seconds) return;
        Running = null;
        var b = Average(history.Between(r.Start, now), now, game, settings.RoomTemp);
        if (r.Before) { Data.Before = b; Data.After = null; } else Data.After = b;
        Store.Save(FileName, Data);
    }

    public static Benchmark Average(List<Sample> samples, DateTime at, string? game, int room)
    {
        var b = new Benchmark { At = at, Game = game, Room = room };
        foreach (var m in Metrics) if (History.Stats(samples, m) is { } s) b.Avg[m] = s.Avg;
        return b;
    }

    public void Promote()
    {
        if (Data.After == null) return;
        (Data.Before, Data.After) = (Data.After, null);
        Store.Save(FileName, Data);
    }

    /// <summary>
    /// Grad über Raumtemperatur je 100 Watt. Das bleibt vergleichbar, auch wenn Last oder Raumtemperatur abweichen.
    /// Bei wenig Leistung sagt es nichts aus, dann null.
    /// </summary>
    public static float? PerHundredWatt(Benchmark b, M temp, M power, float least) =>
        b[temp] is { } t && b[power] is { } p && p >= least && t > b.Room ? (t - b.Room) / p * 100 : null;

    public static (string Text, bool? Better) Verdict(string name, float? before, float? after)
    {
        if (before is not { } a || after is not { } b) return ($"{name}: zu wenig Last für eine Aussage", null);
        float change = (a - b) / a * 100;
        return Math.Abs(change) < 3 ? ($"{name}: praktisch unverändert", null)
            : ($"{name}: {Math.Abs(change):0} % {(change > 0 ? "besser" : "schlechter")}", change > 0);
    }

    /// <summary>Warnt, wenn beide Messungen zu verschieden belastet waren.</summary>
    public static string? Caveat(Benchmark a, Benchmark b)
    {
        foreach (var (m, name, least) in new[] { (M.GpuPower, "GPU", 150f), (M.CpuPower, "CPU", 60f) })
            if (a[m] is { } x && b[m] is { } y && Math.Max(x, y) >= least && Math.Abs(x - y) / Math.Max(x, y) > .15f)
                return $"Eingeschränkt vergleichbar: Die {name} nahm {x:0} W und {y:0} W auf. Am besten beide Male dieselbe Szene spielen.";
        return null;
    }
}
