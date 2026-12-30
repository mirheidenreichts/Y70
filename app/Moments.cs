using System.Globalization;
using System.IO;

namespace Y70Panel;

/// <summary>"Was war gerade los?": 60 Sekunden vor und 30 nach dem Antippen, samt Auswertung.</summary>
public sealed class Moment
{
    public DateTime At { get; set; }
    public string? Game { get; set; }
    public List<string> Findings { get; set; } = [];
    public List<Sample> Samples { get; set; } = [];
    public List<Frame> Frames { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public string File => $"momente\\{At:yyyyMMdd-HHmmss}.json";
}

public sealed class MomentService
{
    public const int Before = 60, After = 30, MaxKept = 30;
    readonly History _history;
    readonly FrameMeter _frames;
    readonly AlarmService _alarms;
    public List<Moment> All { get; } = [];
    public Moment? Pending { get; private set; }
    public event Action<Moment>? Done;

    public MomentService(History history, FrameMeter frames, AlarmService alarms)
    {
        (_history, _frames, _alarms) = (history, frames, alarms);
        var dir = Store.PathOf("momente");
        if (Store.Isolated || !Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "*.json").Order().TakeLast(MaxKept))
            if (Store.Load<Moment>("momente\\" + Path.GetFileName(f)) is { } m) All.Add(m);
    }

    public void Mark(string? game)
    {
        if (Pending != null) return;
        Pending = new() { At = DateTime.Now, Game = game };
    }

    public int SecondsLeft(DateTime now) => Pending == null ? 0 : Math.Max(0, After - (int)(now - Pending.At).TotalSeconds);

    public void Tick(DateTime now)
    {
        if (Pending is not { } m || (now - m.At).TotalSeconds < After + 1) return;
        Pending = null;
        DateTime from = m.At.AddSeconds(-Before), to = m.At.AddSeconds(After);
        m.Samples = _history.Between(from, to);
        m.Frames = [.. _frames.Since(from).Where(f => f.T <= to)];
        m.Findings = Analysis.Explain(m, _history.Between(from.AddMinutes(-5), from.AddSeconds(-1)), _alarms.Log);
        All.Add(m);
        while (All.Count > MaxKept) { Store.Delete(All[0].File); All.RemoveAt(0); }
        Store.Save(m.File, m);
        Done?.Invoke(m);
    }

    public void Delete(Moment m) { All.Remove(m); Store.Delete(m.File); }
}

/// <summary>Sucht in einem Moment, was vom Üblichen abweicht. Nennt nur Beobachtungen, keine behaupteten Ursachen.</summary>
public static class Analysis
{
    static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    static string Clock(DateTime t) => t.ToString("HH:mm:ss", De);

    public static float Median(IEnumerable<float> values)
    {
        var v = values.Where(float.IsFinite).Order().ToArray();
        return v.Length == 0 ? float.NaN : v[v.Length / 2];
    }

    public static List<string> Explain(Moment m, IReadOnlyList<Sample> baseline, IEnumerable<Incident> log)
    {
        var found = new List<string>();
        // Die Reaktion dauert ein paar Sekunden: gesucht wird vor dem Antippen, der Nachlauf dient nur der Anzeige
        var window = m.Samples.Where(s => s.T <= m.At.AddSeconds(2)).ToList();
        if (window.Count < 3) return ["Zu wenig Messwerte für eine Auswertung."];
        IReadOnlyList<Sample> usual = baseline.Count >= 30 ? baseline : window;
        float Usual(M k) => Median(usual.Select(s => s[k]));
        Sample? High(M k) => window.Where(s => !float.IsNaN(s[k])).MaxBy(s => s[k]);
        Sample? Low(M k) => window.Where(s => !float.IsNaN(s[k])).MinBy(s => s[k]);

        var frames = m.Frames.Where(f => f.T <= m.At.AddSeconds(2)).ToList();
        if (frames.Count > 30)
        {
            float typical = Median(frames.Select(f => f.Ms)), limit = Math.Max(typical * 2.5f, typical + 20);
            var slow = frames.Where(f => f.Ms > limit).ToList();
            if (slow.Count > 0)
            {
                var worst = slow.MaxBy(f => f.Ms);
                found.Add($"Ruckler: ein Bild stand {worst.Ms.ToString("0", De)} ms um {Clock(worst.T)}, üblich sind {typical.ToString("0.0", De)} ms."
                    + (slow.Count > 1 ? $" Insgesamt {slow.Count} lange Bilder." : ""));
                // Nur die Sekunden um den Ruckler ansehen, sonst mischen sich fremde Ereignisse hinein
                var near = window.Where(s => Math.Abs((s.T - worst.T).TotalSeconds) <= 4).ToList();
                if (near.Count >= 2) window = near;
            }
            else found.Add($"Keine Ruckler: das längste Bild stand {frames.Max(f => f.Ms).ToString("0", De)} ms.");
        }

        void Drop(M k, string name, float by, float scale, string unit, string format)
        {
            if (Low(k) is { } s && Usual(k) - s[k] >= by) found.Add($"{name} fiel auf {(s[k] / scale).ToString(format, De)}{unit} um {Clock(s.T)}, üblich {(Usual(k) / scale).ToString(format, De)}{unit}.");
        }
        void Rise(M k, string name, float by, float scale, string unit, string format)
        {
            if (High(k) is { } s && s[k] - Usual(k) >= by) found.Add($"{name} stieg auf {(s[k] / scale).ToString(format, De)}{unit} um {Clock(s.T)}, üblich {(Usual(k) / scale).ToString(format, De)}{unit}.");
        }
        void Burst(M k, string name, float least)
        {
            if (High(k) is { } s && s[k] >= least && !(s[k] < 4 * Usual(k))) found.Add($"{name}: {Ui.Rate(s[k])} um {Clock(s.T)}, üblich {Ui.Rate(Usual(k))}.");
        }

        // Programme, die mehr taten als sonst; das Spiel selbst ist kein Verdächtiger
        var game = m.Game;
        foreach (var name in window.SelectMany(s => s.Top).Select(p => p.Name).Distinct())
        {
            ProcUse Use(Sample s) => s.Top.FirstOrDefault(p => p.Name == name);
            var peak = window.MaxBy(s => Use(s).Cores)!; var io = window.MaxBy(s => Use(s).IoBps)!;
            float cores = Median(usual.Select(s => Use(s).Cores)), bps = Median(usual.Select(s => (float)Use(s).IoBps));
            if (Use(peak).Cores >= 1.5 && Use(peak).Cores - cores >= 1.2)
                found.Add($"{name} belegte {Use(peak).Cores.ToString("0.0", De)} Threads um {Clock(peak.T)}, üblich {cores.ToString("0.0", De)}.");
            else if (Use(io).IoBps >= 80e6 && Use(io).IoBps >= 4 * bps)
                found.Add($"{name} las und schrieb {Ui.Rate(Use(io).IoBps)} um {Clock(io.T)}.");
        }

        if (Usual(M.GpuLoad) >= 60) Drop(M.GpuLoad, "GPU-Last", 30, 1, " %", "0");
        if (Usual(M.GpuLoad) >= 60) Drop(M.GpuClock, "GPU-Takt", 400, 1, " MHz", "0");
        Rise(M.CpuLoad, "CPU-Last", 25, 1, " %", "0");
        if (High(M.CpuCoreMax) is { } core && core[M.CpuCoreMax] >= 97 && Usual(M.CpuCoreMax) < 85) found.Add($"Ein CPU-Kern war um {Clock(core.T)} voll ausgelastet.");
        if (High(M.CpuTemp) is { } hot && hot[M.CpuTemp] >= 97) found.Add($"Die CPU war {hot[M.CpuTemp].ToString("0", De)}° heiß und hat wahrscheinlich gedrosselt.");
        Rise(M.CpuTemp, "CPU-Temperatur", 15, 1, "°", "0");
        Rise(M.GpuTemp, "GPU-Temperatur", 10, 1, "°", "0");
        Rise(M.Vram, "Grafikspeicher", 3, 1, " GB", "0.0");
        Rise(M.Ram, "RAM-Belegung", 10, 1, " %", "0");
        Burst(M.DiskRead, "Viel von SSD gelesen", 100e6f);
        Burst(M.DiskWrite, "Viel auf SSD geschrieben", 100e6f);
        Burst(M.NetDown, "Download", 8e6f);

        foreach (var i in log.Where(i => i.Kind != "spiel" && i.Start <= m.At.AddSeconds(2) && (i.End ?? DateTime.MaxValue) >= m.At.AddSeconds(-MomentService.Before)))
            found.Add($"Alarm in dieser Zeit: {i.Title} {i.PeakText}".TrimEnd() + ".");
        if (found.Count == 0 || found.Count == 1 && found[0].StartsWith("Keine Ruckler")) found.Add("Sonst lag alles im üblichen Bereich.");
        return found;
    }
}
