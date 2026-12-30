using System.IO;

namespace Y70Panel;

/// <summary>Einstellungen, gespeichert unter %AppData%\Y70Panel\settings.json.</summary>
public sealed class Settings
{
    const string FileName = "settings.json";

    public string Accent { get; set; } = Theme.DefaultAccent;
    public string BackgroundImage { get; set; } = "";
    public int IntervalSeconds { get; set; } = 1;
    public int Brightness { get; set; } = 100;
    public bool Topmost { get; set; } = true;
    public HashSet<string> HiddenSections { get; set; } = [];

    public bool Night { get; set; } = true;
    public int NightFrom { get; set; } = 23 * 60;        // Minuten seit Mitternacht
    public int NightTo { get; set; } = 7 * 60;
    public int NightBrightness { get; set; } = 30;
    public bool NightClockOnly { get; set; }

    public bool SwitchToGame { get; set; } = true;
    public HashSet<string> ExtraGames { get; set; } = [];
    public HashSet<string> IgnoredGames { get; set; } = [];

    public HashSet<string> KnownFans { get; set; } = [];     // liefen schon einmal; stehen sie, ist das ein Alarm
    public HashSet<string> IgnoredFans { get; set; } = [];
    public int RoomTemp { get; set; } = 21;

    public static Settings Load()
    {
        var s = Store.Load<Settings>(FileName) ?? new();
        s.IntervalSeconds = s.IntervalSeconds switch { <= 1 => 1, 2 => 2, _ => 5 };
        s.HiddenSections ??= [];
        s.ExtraGames = Paths(s.ExtraGames); s.IgnoredGames = Paths(s.IgnoredGames);
        s.KnownFans ??= []; s.IgnoredFans ??= [];
        s.Brightness = Math.Clamp(s.Brightness, PanelWindow.MinBrightness, 100);
        s.NightBrightness = Math.Clamp(s.NightBrightness, PanelWindow.MinNight, 100);
        s.NightFrom = Math.Clamp(s.NightFrom, 0, 1439); s.NightTo = Math.Clamp(s.NightTo, 0, 1439);
        s.RoomTemp = Math.Clamp(s.RoomTemp, 5, 45);
        s.Accent = Theme.Accents.FirstOrDefault(a => string.Equals(a.Hex, s.Accent, StringComparison.OrdinalIgnoreCase)).Hex ?? Theme.DefaultAccent;
        return s;
    }

    static HashSet<string> Paths(HashSet<string>? set) => new(set ?? [], StringComparer.OrdinalIgnoreCase);

    public void Save() => Store.Save(FileName, this);

    /// <summary>Gilt auch über Mitternacht hinweg; gleiche Zeiten heißen "nie".</summary>
    public bool IsNight(DateTime now)
    {
        if (!Night || NightFrom == NightTo) return false;
        int m = now.Hour * 60 + now.Minute;
        return NightFrom < NightTo ? m >= NightFrom && m < NightTo : m >= NightFrom || m < NightTo;
    }
}

public static class Log
{
    static readonly object Gate = new();
    public static void Write(object message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Store.Folder);
                var file = new FileInfo(Store.PathOf("log.txt"));
                if (file.Exists && file.Length > 1_000_000) file.Delete();
                File.AppendAllText(file.FullName, $"{DateTime.Now:s} {message}{Environment.NewLine}");
            }
        }
        catch { /* Protokoll darf die Anzeige nie stören */ }
    }
}
