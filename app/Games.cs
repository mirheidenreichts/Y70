using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Y70Panel;

public sealed record Game(int Pid, string Path, string Name, DateTime Start);

/// <summary>Erkennt, ob ein Spiel läuft: Windows führt selbst Buch über Spiele (Game Bar), dazu kommen die Ordner der Spieleplattformen.</summary>
public sealed partial class GameWatcher(Settings settings)
{
    public Game? Current { get; private set; }
    HashSet<string> _known = [];
    DateTime _nextKnown = DateTime.MinValue;
    (int Pid, string? Path) _front;

    /// <summary>Alle zwei Sekunden vom UI-Thread. True, wenn ein Spiel begonnen oder aufgehört hat.</summary>
    public bool Poll()
    {
        var before = Current;
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        if (pid != 0 && pid != Environment.ProcessId && pid != Current?.Pid)
        {
            if (_front.Pid != pid) _front = (pid, PathOf(pid));
            if (_front.Path is { } path && IsGame(path)) Current = new(pid, path, NameOf(path), DateTime.Now);
        }
        // Ein Spiel bleibt eines, auch wenn man kurz in den Browser wechselt
        if (Current == before && Current is { } c && PathOf(c.Pid) != c.Path) Current = null;
        return Current != before;
    }

    /// <summary>Programm im Vordergrund, um es von Hand als Spiel zu merken.</summary>
    public static string? Foreground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return pid == 0 || pid == Environment.ProcessId ? null : PathOf(pid);
    }

    public void Forget() => Current = null;
    internal void Pretend(Game? g) => Current = g;      // nur für Testdaten

    public bool IsGame(string path)
    {
        if (settings.IgnoredGames.Contains(path)) return false;
        if (settings.ExtraGames.Contains(path)) return true;
        if (NoGame().IsMatch(path)) return false;
        if (DateTime.UtcNow >= _nextKnown) { _nextKnown = DateTime.UtcNow.AddMinutes(1); _known = WindowsGames(); }
        return _known.Contains(path) || Library().IsMatch(path);
    }

    static HashSet<string> WindowsGames()
    {
        var games = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (var name in root?.GetSubKeyNames() ?? [])
                using (var key = root!.OpenSubKey(name))
                    if (key?.GetValue("MatchedExeFullPath") is string path) games.Add(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Write($"Spieleliste: {e.Message}"); }
        return games;
    }

    /// <summary>Ordnername in der Bibliothek ist fast immer der Spieltitel; Dateinamen wie "Pal-Win64-Shipping" sind es nicht.</summary>
    public static string NameOf(string path)
    {
        if (path.Contains("Microsoft.4297127D64EC6", StringComparison.OrdinalIgnoreCase)) return "Minecraft";
        if (Library().Match(path) is { Success: true } m && m.Groups["name"].Value is { Length: > 0 } folder) return folder;
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    static string? PathOf(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);      // nur Name und Status, das erlauben auch Spiele mit Anti-Cheat
        if (h == IntPtr.Zero) return null;
        try
        {
            if (GetExitCodeProcess(h, out int code) && code != 259) return null;
            var text = new StringBuilder(1024); int size = text.Capacity;
            return QueryFullProcessImageName(h, 0, text, ref size) ? text.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [GeneratedRegex(@"\\(steamapps\\common|XboxGames|Epic Games|EA Games|GOG Games|GOG Galaxy\\Games|Riot Games|Ubisoft Game Launcher\\games)\\(?<name>[^\\]+)\\|^[A-Z]:\\(Games|Spiele)\\(?<name>[^\\]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex Library();
    [GeneratedRegex(@"\\(Minecraft Launcher|Launcher|Riot Client|Steamworks Shared|SteamVR|wallpaper_engine|DirectXRedist|GameInputRedist)\\|\\[^\\]*(launcher|crash|setup|install|redist|updater|anticheat)[^\\]*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex NoGame();

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder text, ref int size);
}

public readonly record struct Frame(DateTime T, float Ms);
public sealed record FrameStats(float Fps, float Low, float Ms, float Worst);

/// <summary>
/// Bildzeiten des laufenden Spiels über PresentMon (Intel). Das liest nur Windows-Ereignisse mit und greift nicht ins Spiel ein.
/// </summary>
public sealed class FrameMeter : IDisposable
{
    static readonly TimeSpan Keep = TimeSpan.FromMinutes(3);
    readonly object _gate = new();
    readonly Queue<(Frame Frame, string Chain)> _frames = new();
    Process? _process;
    readonly IntPtr _job = CreateKillJob();
    public string? Problem { get; private set; }

    static string Exe => Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");

    public void Start(int pid)
    {
        Stop();
        if (!Environment.IsPrivilegedProcess) { Problem = "FPS brauchen Adminrechte"; return; }
        if (!File.Exists(Exe)) { Problem = "PresentMon.exe fehlt"; return; }
        try
        {
            var info = new ProcessStartInfo(Exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "--process_id", pid.ToString(CultureInfo.InvariantCulture), "--output_stdout", "--session_name", "Y70Panel", "--stop_existing_session", "--no_track_input", "--no_track_gpu", "--terminate_on_proc_exit" })
                info.ArgumentList.Add(a);
            var p = _process = Process.Start(info)!;
            AssignProcessToJobObject(_job, p.Handle);       // stirbt mit dem Panel, auch bei einem Absturz
            var parser = new Parser();
            p.OutputDataReceived += (_, e) => { if (e.Data != null && parser.Read(e.Data) is { } f) Add(f.Frame, f.Chain); };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && !e.Data.StartsWith("St", StringComparison.Ordinal)) { Log.Write("PresentMon: " + e.Data); Problem = "FPS-Messung gestört, siehe Protokoll"; } };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
        }
        catch (Exception e) { Log.Write(e); Problem = "FPS-Messung ließ sich nicht starten"; }
    }

    public void Stop()
    {
        Problem = null;
        if (_process is { } p)
        {
            _process = null;
            try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            p.Dispose();
        }
        lock (_gate) _frames.Clear();
    }

    public void Add(Frame f, string chain)
    {
        lock (_gate)
        {
            _frames.Enqueue((f, chain));
            while (_frames.TryPeek(out var old) && f.T - old.Frame.T > Keep) _frames.Dequeue();
        }
    }

    /// <summary>Bilder seit dem Zeitpunkt; bei mehreren Bildketten (Overlays, Startfenster) nur die der Hauptkette.</summary>
    public List<Frame> Since(DateTime from)
    {
        lock (_gate)
        {
            var part = _frames.Where(f => f.Frame.T >= from).ToList();
            var main = part.GroupBy(f => f.Chain).MaxBy(g => g.Count())?.Key;
            return [.. part.Where(f => f.Chain == main).Select(f => f.Frame)];
        }
    }

    public FrameStats? Stats(DateTime now)
    {
        var minute = Since(now.AddSeconds(-30));
        var recent = minute.Where(f => f.T >= now.AddSeconds(-1.5)).ToList();
        if (recent.Count < 2) return null;
        float ms = recent.Average(f => f.Ms);
        return new(1000 / ms, LowFps(minute), ms, recent.Max(f => f.Ms));
    }

    /// <summary>1-%-Low: Bildrate, die das langsamste Hundertstel der Bilder noch erreicht.</summary>
    public static float LowFps(IReadOnlyCollection<Frame> frames)
    {
        if (frames.Count == 0) return float.NaN;
        var sorted = frames.Select(f => f.Ms).Order().ToArray();
        return 1000 / sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * .99))];
    }

    public void Dispose() { Stop(); if (_job != IntPtr.Zero) CloseHandle(_job); }

    /// <summary>Liest die CSV-Zeilen anhand der Kopfzeile, damit eine neue PresentMon-Version mit anderer Spaltenfolge nichts verschiebt.</summary>
    public sealed class Parser
    {
        int _chain = -1, _time = -1, _shown = -1, _present = -1;
        DateTime? _zero;

        public (Frame Frame, string Chain)? Read(string line)
        {
            var cells = line.TrimStart('\uFEFF').Split(',');
            if (_present < 0)
            {
                _chain = Array.IndexOf(cells, "SwapChainAddress"); _time = Array.IndexOf(cells, "TimeInMs");
                _shown = Array.IndexOf(cells, "MsBetweenDisplayChange"); _present = Array.IndexOf(cells, "MsBetweenPresents");
                return null;
            }
            if (cells.Length <= Math.Max(_present, Math.Max(_chain, _shown))) return null;
            static float? Num(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 60000 ? v : null;
            // Was auf dem Bildschirm ankommt, zählt: mit Frame Generation kommen Present-Aufrufe stoßweise.
            // Nicht angezeigte Bilder stehen als NA in der Spalte und zählen nicht.
            if (Num(_shown >= 0 ? cells[_shown] : cells[_present]) is not { } ms) return null;
            var now = DateTime.Now;
            if (_time >= 0 && double.TryParse(cells[_time], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
            {
                _zero ??= now.AddMilliseconds(-t);
                var at = _zero.Value.AddMilliseconds(t);
                // Läuft die Uhr auseinander (Abgleich, Standby), neu ansetzen
                if (Math.Abs((now - at).TotalSeconds) > 5) { _zero = now.AddMilliseconds(-t); at = now; }
                now = at;
            }
            return (new(now, ms), _chain >= 0 ? cells[_chain] : "");
        }
    }

    // ---------- Job: Kindprozess endet zusammen mit dem Panel ----------

    static IntPtr CreateKillJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        var limits = new byte[144];                       // JOBOBJECT_EXTENDED_LIMIT_INFORMATION (x64)
        BitConverter.GetBytes(0x2000).CopyTo(limits, 16); // LimitFlags = KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, limits, limits.Length);
        return job;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr sa, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int kind, byte[] info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
