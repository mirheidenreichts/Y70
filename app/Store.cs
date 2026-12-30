using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Y70Panel;

/// <summary>Kleine JSON-Ablage unter %AppData%\Y70Panel. Geschrieben wird über eine Zwischendatei, damit ein Absturz nichts halb Geschriebenes hinterlässt.</summary>
public static class Store
{
    static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly JsonSerializerOptions Readable = new(Json) { WriteIndented = true };   // für Dateien, die man auch von Hand ändert

    /// <summary>Im Diagnosemodus bleibt alles im Speicher, damit Testdaten nie in den echten Dateien landen.</summary>
    public static bool ReadOnly { get; set; }
    /// <summary>Für Testdaten: auch nichts Gespeichertes laden.</summary>
    public static bool Isolated { get; set; }

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Y70Panel");
    public static string PathOf(string name) => Path.Combine(Folder, name);

    public static T? Load<T>(string name) where T : class
    {
        if (Isolated) return null;
        try { return File.Exists(PathOf(name)) ? JsonSerializer.Deserialize<T>(File.ReadAllText(PathOf(name)), Json) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"{name}: {e.Message}");
            // Beschädigte Datei aufheben, statt sie beim nächsten Speichern zu überschreiben
            if (e is JsonException && !ReadOnly) try { File.Move(PathOf(name), PathOf(name) + ".defekt", true); } catch { }
            return null;
        }
    }

    public static void Save<T>(string name, T value)
    {
        if (ReadOnly) return;
        try
        {
            var path = PathOf(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".neu", JsonSerializer.Serialize(value, value is Settings ? Readable : Json));
            File.Move(path + ".neu", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"{name}: {e.Message}"); }
    }

    public static void Delete(string name)
    {
        if (ReadOnly) return;
        try { File.Delete(PathOf(name)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"{name}: {e.Message}"); }
    }
}
