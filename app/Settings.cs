using System.IO;
using System.Text.Json;

namespace Y70Panel;

/// <summary>Einstellungen, gespeichert unter %AppData%\Y70Panel\settings.json.</summary>
public sealed class Settings
{
    public string Accent { get; set; } = Theme.DefaultAccent;
    public string BackgroundImage { get; set; } = "";
    public int IntervalSeconds { get; set; } = 1;
    public int Brightness { get; set; } = 100;
    public bool Topmost { get; set; } = true;
    public HashSet<string> HiddenSections { get; set; } = [];

    static string PathName => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Y70Panel", "settings.json");

    public static Settings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathName)) ?? new();
            s.IntervalSeconds = Math.Clamp(s.IntervalSeconds, 1, 10);
            s.HiddenSections ??= [];
            s.Brightness = Math.Clamp(s.Brightness, PanelWindow.MinBrightness, 100);
            s.Accent = Theme.Accents.FirstOrDefault(a => string.Equals(a.Hex, s.Accent, StringComparison.OrdinalIgnoreCase)).Hex ?? Theme.DefaultAccent;
            return s;
        }
        catch { return new(); }   // fehlt oder beschädigt: Standardwerte
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e); }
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
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Y70Panel");
                Directory.CreateDirectory(dir);
                var file = new FileInfo(Path.Combine(dir, "log.txt"));
                if (file.Exists && file.Length > 1_000_000) file.Delete();
                File.AppendAllText(file.FullName, $"{DateTime.Now:s} {message}{Environment.NewLine}");
            }
        }
        catch { /* Protokoll darf die Anzeige nie stören */ }
    }
}
