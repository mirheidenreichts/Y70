namespace Y70Panel;

/// <summary>Verbindet Messung, Verlauf, Alarme und Spielerkennung. Läuft komplett auf dem UI-Thread.</summary>
public sealed class Hub : IDisposable
{
    sealed class Life { public DateTime Seen { get; set; } }
    const string LifeFile = "lauf.json";

    public Settings Settings { get; }
    public History History { get; } = new();
    public AlarmService Alarms { get; }
    public GameWatcher Games { get; }
    public FrameMeter Frames { get; } = new();
    public MomentService Moments { get; }
    public CompareService Compare { get; }
    public Snapshot? Last { get; private set; }
    public FrameStats? Fps { get; private set; }
    readonly SystemLogWatcher _system = new();
    readonly System.Windows.Threading.Dispatcher _ui;
    DateTime _lastData, _lastTick = DateTime.Now;
    int _ticks;
    public Game? Game => Games.Current;
    public event Action? GameChanged;

    public Hub(Settings settings, System.Windows.Threading.Dispatcher ui)
    {
        (Settings, _ui) = (settings, ui);
        Alarms = new(settings);
        Games = new(settings);
        Moments = new(History, Frames, Alarms);
        Compare = new(History, settings);
        _lastData = DateTime.Now.AddSeconds(40);        // der erste Sensorstart dauert
        _system.Found += i => _ui.BeginInvoke(() => Alarms.Post(i));
    }

    /// <summary>Nur im echten Betrieb: Windows-Ereignisse mitlesen, auch die seit dem letzten Lauf.</summary>
    public void Start()
    {
        var since = Store.Load<Life>(LifeFile)?.Seen ?? DateTime.Now;
        Task.Run(() => _system.Start(since));
    }

    public void Ingest(Snapshot s)
    {
        Last = s; _lastData = s.Time;
        Alarms.SensorsUp(s.Time);
        Fps = Game == null ? null : Frames.Stats(DateTime.Now);
        History.Add(Sample.From(s, Fps?.Fps, Fps?.Low));
        Alarms.Feed(s, Game != null);
    }

    public void SensorsFailed(string message) => Alarms.SensorsDown(message, DateTime.Now);

    public void Tick()
    {
        var now = DateTime.Now;
        // Nach dem Aufwachen aus dem Standby ist die letzte Messung zwangsläufig alt
        if (now - _lastTick > TimeSpan.FromSeconds(10)) _lastData = now;
        _lastTick = now;
        if (now - _lastData > TimeSpan.FromSeconds(Math.Max(20, Settings.IntervalSeconds * 6)))
            Alarms.SensorsDown($"Seit {_lastData:HH:mm:ss} kommt nichts mehr an. Die Anzeige ist veraltet.", _lastData);
        if (++_ticks % 2 == 0) PollGame();
        Moments.Tick(now);
        Compare.Tick(now, Game?.Name);
        if (_ticks % 300 == 1) Store.Save(LifeFile, new Life { Seen = now });
    }

    void PollGame()
    {
        var before = Game;
        if (!Games.Poll()) return;
        if (before != null) EndSession(before);
        if (Game != null) Frames.Start(Game.Pid); else { Frames.Stop(); Fps = null; }
        GameChanged?.Invoke();
    }

    public void NotAGame()
    {
        if (Game is not { } g) return;
        Settings.IgnoredGames.Add(g.Path); Settings.Save();
        Games.Forget(); Frames.Stop(); Fps = null;
        GameChanged?.Invoke();
    }

    void EndSession(Game g)
    {
        if (Session(g) is { } i) Alarms.Post(i);
    }

    public Incident? Session(Game g)
    {
        var now = DateTime.Now;
        if (now - g.Start < TimeSpan.FromMinutes(2)) return null;
        var samples = History.Between(g.Start, now);
        var parts = new List<string>();
        if (History.Stats(samples, M.Fps) is { } fps) parts.Add($"Ø {fps.Avg:0} FPS");
        if (History.Stats(samples, M.FpsLow) is { } low) parts.Add($"1 % Low {low.Avg:0}");
        if (History.Stats(samples, M.GpuTemp) is { } gpu) parts.Add($"GPU max {gpu.Max:0}°");
        if (History.Stats(samples, M.CpuTemp) is { } cpu) parts.Add($"CPU max {cpu.Max:0}°");
        if (History.Stats(samples, M.GpuPower) is { } watt) parts.Add($"GPU Ø {watt.Avg:0} W");
        return new() { Kind = "spiel", Key = g.Name, Title = g.Name, Detail = string.Join("  ·  ", parts), Start = g.Start, End = now };
    }

    public void Dispose()
    {
        if (Game is { } g) EndSession(g);
        _system.Dispose(); Frames.Dispose();
        Alarms.Save();
        Store.Save(LifeFile, new Life { Seen = DateTime.Now });
    }
}
