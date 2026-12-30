using System.Diagnostics.Eventing.Reader;

namespace Y70Panel;

public enum Level { Ok, Warn, Critical }

/// <summary>Eintrag im Ereignisprotokoll: Alarm mit Dauer und Spitzenwert, Systemmeldung oder Spielsitzung.</summary>
public sealed class Incident
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Kind { get; set; } = "alarm";     // alarm, system, spiel
    public Level Level { get; set; }
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public float? Peak { get; set; }
    public string Unit { get; set; } = "";
    public string Format { get; set; } = "0";
    [System.Text.Json.Serialization.JsonIgnore] public bool Muted { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Fan { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public float? Now { get; set; }

    public string PeakText => Peak is { } p ? Ui.F(p, Format, Unit) : "";
}

/// <summary>Eine überwachte Größe. Warn/Critical gelten, wenn der Wert sie Hold Sekunden lang erreicht; Below dreht die Richtung um.</summary>
public sealed record Rule(string Key, string Name, string Unit, float? Value, float Warn, float Critical, int Hold = 10, float Slack = 3, bool Below = false, string Format = "0", string Hint = "", string? Fan = null)
{
    public Level Rate(float v, float slack = 0) => Below
        ? v <= Critical + slack ? Level.Critical : v <= Warn + slack ? Level.Warn : Level.Ok
        : v >= Critical - slack ? Level.Critical : v >= Warn - slack ? Level.Warn : Level.Ok;
}

/// <summary>
/// Prüft jede Messung gegen Grenzwerte für diesen PC: i9-14900K, RTX 5090, MSI Z790 Gaming Plus WiFi,
/// Kingston DDR5-6000, Samsung 980 Pro und zwei WD-SATA-SSDs.
/// </summary>
public sealed class AlarmService
{
    public const float None = float.PositiveInfinity;
    public const float PinLimit = 9.2f;
    const int ClearSeconds = 10, MaxLog = 300;
    const string LogFile = "ereignisse.json";

    sealed class State { public DateTime? Warn, Critical, Calm; public Incident? Open; }

    readonly Settings _settings;
    readonly Dictionary<string, State> _states = [];
    readonly Dictionary<string, DateTime> _spinning = [];
    public List<Incident> Log { get; }
    public IReadOnlyList<Rule> Rules { get; private set; } = [];
    public IEnumerable<Incident> Active => _states.Values.Select(s => s.Open).OfType<Incident>().OrderByDescending(i => i.Level).ThenBy(i => i.Start);
    public int Unseen { get; private set; }
    public event Action? Changed;

    public AlarmService(Settings settings)
    {
        _settings = settings;
        Log = Store.Load<List<Incident>>(LogFile) ?? [];
        foreach (var i in Log) i.End ??= i.Start;       // beim letzten Mal nicht mehr sauber beendet
    }

    /// <summary>Alle Grenzwerte an einer Stelle, mit Begründung.</summary>
    static IEnumerable<Rule> Build(Snapshot s, Settings settings, bool game)
    {
        // CPU: der 14900K drosselt bei 100°. Unter Volllast sind 90° normal, deshalb erst ab 95°.
        yield return new("cpu", "CPU-Temperatur", "°", s.CpuTemp, 95, 100, 15, Hint: "Der i9-14900K drosselt bei 100°.");
        // iCUE-Lüfter und Kühlmittel sind hier unsichtbar. Heiß bei wenig Leistung verrät eine ausgefallene Kühlung trotzdem.
        yield return new("kühlung", "CPU heiß bei wenig Last", "°", s.CpuPower < 120 ? s.CpuTemp : s.CpuPower == null ? null : 0, 80, 88, 25, Hint: "Heiß trotz unter 120 W. Pumpe und Radiatorlüfter in iCUE prüfen.");
        // 1,55 V ist Intels Obergrenze für den 14900K seit dem Microcode gegen die Alterungsschäden
        yield return new("vid", "CPU-Spannung", " V", s.CpuVoltage, 1.5f, 1.55f, 10, .03f, Format: "0.00", Hint: "Intel begrenzt den 14900K auf 1,55 V. BIOS-Stand und Spannung prüfen.");
        // 253 W ist Standard, 320 W Intels Extreme-Profil; mehr heißt, das BIOS begrenzt nicht
        yield return new("cpuwatt", "CPU-Leistung", " W", s.CpuPower, 320, None, 30, 15, Hint: "Über Intels höchstem Profil (320 W). Leistungsgrenze im BIOS prüfen.");
        yield return new("gpu", "GPU-Temperatur", "°", s.GpuTemp, 83, 88, 15, Hint: "Die RTX 5090 drosselt bei 90°.");
        yield return new("vram", "GPU-Speichertemperatur", "°", s.GpuMemTemp, 96, 104, 15, Hint: "GDDR7 der RTX 5090, Grenze etwa 105°.");
        // 12V-2x6 verlangt mindestens 9,2 A je Pin (30° Erwärmung), dort warnt auch ASUS bei seinen Karten. Die 9,5 A mancher
        // Hersteller gelten nur für deren Stecker. Bei 575 W fließen gleichmäßig verteilt knapp 8 A je Pin.
        var worst = s.PinAmps.Where(p => p.Amps != null).MaxBy(p => p.Amps);
        yield return new("pin", "Stromstecker, stärkster Pin", " A", worst?.Amps, 9f, PinLimit, 5, .3f, Format: "0.0", Hint: "12V-2x6 ist für 9,2 A je Pin ausgelegt. Last senken und Stecker prüfen.");
        var amps = s.PinAmps.Select(p => p.Amps).OfType<float>().ToArray();
        float mean = amps.Length > 0 ? amps.Average() : 0;
        bool loaded = amps.Length == 6 && amps.Sum() >= 20;
        yield return new("balance", "Stromstecker, Schieflage", " %", amps.Length < 6 ? null : loaded ? (amps.Max() / mean - 1) * 100 : 0, 25, 50, 10, 5, Hint: "Ein Pin trägt deutlich mehr als die anderen. PC ausschalten und Stecker neu einsetzen.");
        yield return new("pinlos", "Stromstecker, schwächster Pin", " %", amps.Length < 6 ? null : loaded ? amps.Min() / mean * 100 : 100, 60, 30, 10, 5, Below: true, Hint: "Ein Pin leitet kaum Strom. PC ausschalten und Stecker neu einsetzen.");
        yield return new("stecker", "Stromstecker gesamt", " A", s.ConnectorAmps, 50, 55, 10, 2, Format: "0.0", Hint: "600 W sind 50 A, mehr ist für den Stecker nicht vorgesehen.");
        // Die Riegel melden 55° als eigene Vorwarnung und 85° als Grenze; mit XMP 6000 werden sie ab etwa 65° unzuverlässig
        yield return new("dimm", "RAM-Temperatur", "°", s.DimmTemps.Length > 0 ? s.DimmTemps.Max() : null, 65, 80, 20, Hint: "DDR5-6000 mit XMP kann ab hier Fehler machen.");
        yield return new("ram", "RAM belegt", " %", s.RamTotal > 0 ? s.RamUsed / s.RamTotal * 100 : null, 92, 97, 30, 3);
        // Außerhalb von Spielen ist voller Grafikspeicher bei lokalen Sprachmodellen Absicht
        yield return new("vramvoll", "Grafikspeicher im Spiel", " %", s.VramTotal > 0 ? game ? s.VramUsed / s.VramTotal * 100 : 0 : null, 97, None, 30, 3, Hint: "Texturen auslagern kostet Bilder pro Sekunde.");
        yield return new("vrm", "Spannungswandler-Temperatur", "°", s.VrmTemp, 90, 105, 15);
        yield return new("pch", "Chipsatz-Temperatur", "°", s.PchTemp, 80, 95, 20);
        yield return new("case", "Gehäusetemperatur", "°", s.CaseTemp, 52, 62, 30, Hint: "Gehäuselüfter in iCUE prüfen.");
        // ATX erlaubt ±5 %
        yield return new("12v", "12-Volt-Schiene", " V", s.Rail12, 11.6f, 11.4f, 5, .05f, true, "0.00", "ATX erlaubt mindestens 11,4 V. Netzteil prüfen.");
        yield return new("5v", "5-Volt-Schiene", " V", s.Rail5, 4.85f, 4.75f, 5, .03f, true, "0.00", "ATX erlaubt mindestens 4,75 V. Netzteil prüfen.");
        yield return new("batterie", "BIOS-Batterie", " V", s.Battery, 2.8f, 2.6f, 60, .05f, true, "0.00", "Knopfzelle CR2032 auf dem Mainboard tauschen.");

        foreach (var d in s.Drives.DistinctBy(d => d.Disk ?? d.Letter))
        {
            // 980 Pro meldet selbst 81° und 84°, zugelassen ist sie bis 70°. Die SATA-SSDs sind bis 70° zugelassen.
            yield return new("ssd" + d.Letter, "SSD " + d.Letter + " Temperatur", "°", d.Temp, d.Nvme ? 70 : 60, d.Nvme ? 80 : 70, 20);
            yield return new("life" + d.Letter, "SSD " + d.Letter + " Restlebensdauer", " %", d.LifePercent, 15, 5, 60, 0, true, Hint: "Daten sichern und Austausch planen.");
            yield return new("spare" + d.Letter, "SSD " + d.Letter + " Reserveblöcke", " %", d.SparePercent, 30, 10, 60, 0, true, Hint: "Daten sofort sichern, die SSD fällt bald aus.");
        }
        foreach (var d in s.Drives)
        {
            bool system = Environment.SystemDirectory.StartsWith(d.Letter, StringComparison.OrdinalIgnoreCase);
            yield return new("frei" + d.Letter, d.Letter + " freier Platz", " GB", (float)(d.TotalGb - d.UsedGb), system ? 60 : 30, system ? 20 : 5, 30, 2, true);
        }

        foreach (var f in s.Fans)
        {
            if (settings.IgnoredFans.Contains(f.Name)) continue;
            // Grafikkarten dürfen ihre Lüfter kühl abschalten, warm nicht
            if (f.Gpu) yield return new("fan" + f.Name, FanName(f.Name), "", s.GpuTemp is { } t && t < 62 ? 9999 : f.Rpm, 0, 250, 20, 50, true, "#,0", "GPU ist warm, aber der Lüfter steht.", f.Name);
            else if (!settings.KnownFans.Contains(f.Name)) continue;
            // An CPU_FAN hängt hier mit konstant 3000 U/min bei 100 % sehr wahrscheinlich die Pumpe
            else if (f.Name is "CPU Fan" or "Pump Fan") yield return new("fan" + f.Name, FanName(f.Name), "", f.Rpm, 1500, 400, 6, 100, true, "#,0", "Pumpe oder CPU-Lüfter steht fast. PC herunterfahren und prüfen.", f.Name);
            else yield return new("fan" + f.Name, FanName(f.Name), "", f.Rpm, 150, -1, 20, 50, true, "#,0", "Der Lüfter lief schon und steht jetzt.", f.Name);
        }
    }

    public static string FanName(string name) =>
        name.Replace("System Fan", "Gehäuse").Replace("CPU Fan", "CPU / Pumpe").Replace("GPU Fan", "GPU").Replace("Pump Fan", "Pumpe").Replace("#", "");

    public void Feed(Snapshot s, bool game)
    {
        Learn(s);
        bool changed = false;
        Rules = [.. Build(s, _settings, game)];
        foreach (var r in Rules) changed |= Check(r, s.Time);
        // Laufwerk abgezogen, Lüfter nicht mehr überwacht: offene Alarme dazu schließen
        foreach (var (key, st) in _states.Where(x => x.Value.Open != null && x.Key != SensorKey && Rules.All(r => r.Key != x.Key)).ToList())
        {
            Close(st, s.Time); changed = true;
        }
        if (changed) Notify();
    }

    void Learn(Snapshot s)
    {
        foreach (var f in s.Fans.Where(f => !f.Gpu && !_settings.KnownFans.Contains(f.Name)))
            if (!(f.Rpm > 200)) _spinning.Remove(f.Name);
            else if (!_spinning.TryGetValue(f.Name, out var since)) _spinning[f.Name] = s.Time;
            else if (s.Time - since > TimeSpan.FromSeconds(60)) { _settings.KnownFans.Add(f.Name); _settings.Save(); }
    }

    bool Check(Rule r, DateTime now)
    {
        var st = _states.TryGetValue(r.Key, out var x) ? x : _states[r.Key] = new();
        // Ein fehlender Wert ist keine Entwarnung und kein Alarm
        if (r.Value is not { } v || float.IsNaN(v)) return false;
        var level = r.Rate(v);
        st.Warn = level >= Level.Warn ? st.Warn ?? now : null;
        st.Critical = level == Level.Critical ? st.Critical ?? now : null;
        bool Held(DateTime? since) => since is { } t && (now - t).TotalSeconds >= r.Hold;
        var due = Held(st.Critical) ? Level.Critical : Held(st.Warn) ? Level.Warn : Level.Ok;

        if (st.Open == null)
        {
            if (due == Level.Ok) return false;
            st.Open = new() { Key = r.Key, Title = r.Name, Detail = r.Hint, Level = due, Start = (st.Critical ?? st.Warn)!.Value, Peak = v, Now = v, Unit = r.Unit, Format = r.Format, Fan = r.Fan };
            if (due == Level.Warn) st.Open.Start = st.Warn!.Value;
            st.Calm = null;
            Record(st.Open);
            return true;
        }
        var open = st.Open;
        open.Now = v;
        if (r.Below ? v < open.Peak : v > open.Peak) open.Peak = v;
        if (due > open.Level) { open.Level = due; open.Muted = false; Unseen++; return true; }
        st.Calm = r.Rate(v, r.Slack) == Level.Ok ? st.Calm ?? now : null;
        if (st.Calm is { } calm && (now - calm).TotalSeconds >= ClearSeconds) { Close(st, calm); return true; }
        return false;
    }

    static void Close(State st, DateTime at)
    {
        st.Open!.End = at < st.Open.Start ? st.Open.Start : at;
        st.Open = null; st.Warn = st.Critical = st.Calm = null;
    }

    // ---------- Ausfall der Messung ----------

    const string SensorKey = "sensoren";
    public void SensorsDown(string reason, DateTime since)
    {
        var st = _states.TryGetValue(SensorKey, out var x) ? x : _states[SensorKey] = new();
        if (st.Open != null) return;
        st.Open = new() { Key = SensorKey, Title = "Keine Messwerte", Detail = reason, Level = Level.Critical, Start = since };
        Record(st.Open); Notify();
    }

    public void SensorsUp(DateTime now)
    {
        if (_states.TryGetValue(SensorKey, out var st) && st.Open != null) { Close(st, now); Notify(); }
    }

    // ---------- Protokoll ----------

    /// <summary>Einzelner Eintrag ohne laufenden Alarm. Gleiche Meldungen innerhalb von zehn Minuten werden zusammengezählt.</summary>
    public void Post(Incident i)
    {
        if (i.Kind == "system" && Log.LastOrDefault(l => l.Kind == "system" && l.Key == i.Key && i.Start - (l.End ?? l.Start) < TimeSpan.FromMinutes(10)) is { } same)
        {
            same.End = i.Start; same.Peak = (same.Peak ?? 1) + 1; same.Unit = "×";
        }
        else Record(i, i.Level > Level.Ok);
        Notify();
    }

    void Record(Incident i, bool count = true)
    {
        Log.Add(i);
        if (Log.Count > MaxLog) Log.RemoveRange(0, Log.Count - MaxLog);
        if (count) Unseen++;
    }

    public void Seen() { if (Unseen == 0) return; Unseen = 0; Changed?.Invoke(); }
    public void Mute(Incident i) { i.Muted = true; Changed?.Invoke(); }
    public void IgnoreFan(Incident i)
    {
        if (i.Fan == null) return;
        _settings.IgnoredFans.Add(i.Fan); _settings.Save();
        if (_states.TryGetValue(i.Key, out var st) && st.Open != null) Close(st, DateTime.Now);
        Notify();
    }
    public void ClearLog() { Log.RemoveAll(i => i.End != null); Unseen = 0; Notify(); }

    void Notify() { Store.Save(LogFile, Log); Changed?.Invoke(); }
    public void Save() => Store.Save(LogFile, Log);
}

/// <summary>Hardwarefehler, die Windows selbst bemerkt: WHEA, Grafiktreiber, Datenträger, Absturz. Beim i9-14900K sind WHEA-Meldungen das früheste Zeichen für Instabilität.</summary>
public sealed class SystemLogWatcher : IDisposable
{
    const string Query = """
        *[System[(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3))
        or (Provider[@Name='nvlddmkm'] and (EventID=13 or EventID=14 or EventID=153))
        or (Provider[@Name='Display'] and EventID=4101)
        or (Provider[@Name='disk'] and (EventID=7 or EventID=11 or EventID=51 or EventID=153))
        or (Provider[@Name='stornvme'] and (EventID=11 or EventID=129))
        or (Provider[@Name='storahci'] and EventID=129)
        or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)]]
        """;
    EventLogWatcher? _watcher;
    public event Action<Incident>? Found;

    public void Start(DateTime since)
    {
        try
        {
            // Was seit dem letzten Lauf passiert ist, etwa ein Absturz, der den PC neu gestartet hat
            using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, Query) { ReverseDirection = true }))
            {
                var missed = new List<Incident>();
                while (missed.Count < 50 && reader.ReadEvent() is { } e)
                    using (e) { if (e.TimeCreated is not { } t || t <= since) break; missed.Add(Convert(e)); }
                missed.Reverse();
                missed.ForEach(i => Found?.Invoke(i));
            }
            _watcher = new(new EventLogQuery("System", PathType.LogName, Query));
            _watcher.EventRecordWritten += (_, a) => { if (a.EventRecord is { } e) using (e) Found?.Invoke(Convert(e)); };
            _watcher.Enabled = true;
        }
        catch (Exception e) { Log.Write($"Ereignisanzeige: {e.Message}"); }
    }

    public static Incident Convert(EventRecord e)
    {
        var (title, detail, level) = (e.ProviderName, e.Id) switch
        {
            ("Microsoft-Windows-WHEA-Logger", _) => ("Hardwarefehler (WHEA)", "CPU, RAM oder PCIe hat einen Fehler gemeldet. Häufen sich diese, ist das System instabil.", e.Level <= 2 ? Level.Critical : Level.Warn),
            ("nvlddmkm", _) or ("Display", _) => ("Grafiktreiber-Fehler", "Der Treiber hat einen Fehler gemeldet oder wurde neu gestartet.", Level.Warn),
            ("Microsoft-Windows-Kernel-Power", _) => ("PC unerwartet ausgegangen", "Absturz, Stromausfall oder Ausschalten von Hand.", Level.Warn),
            _ => ("Datenträgerfehler", "Ein Laufwerk hat verspätet oder fehlerhaft geantwortet. Daten sichern und SMART prüfen.", Level.Critical),
        };
        var at = e.TimeCreated ?? DateTime.Now;
        return new() { Kind = "system", Key = e.ProviderName + e.Id, Title = title, Detail = $"{detail} (Windows-Ereignis {e.Id})", Level = level, Start = at, End = at };
    }

    public void Dispose() => _watcher?.Dispose();
}
