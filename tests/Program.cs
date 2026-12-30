using Y70Panel;

// Prüft die Logik ohne Oberfläche und Hardware: dotnet run --project tests
Store.ReadOnly = Store.Isolated = true;
int failed = 0, passed = 0;
void Is(bool ok, string what) { if (ok) passed++; else { failed++; Console.WriteLine("FEHLER: " + what); } }
var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
Snapshot Calm(int sec) => new()
{
    Time = t0.AddSeconds(sec), CpuTemp = 60, CpuPower = 100, CpuVoltage = 1.3f, CpuLoad = 20, GpuTemp = 60, GpuMemTemp = 70, GpuLoad = 95, GpuPower = 500, GpuClock = 2700,
    VramUsed = 14, VramTotal = 32, RamUsed = 20, RamTotal = 64, DimmTemps = [48], ConnectorAmps = 42, PinAmps = [.. Enumerable.Range(1, 6).Select(i => new Pin("Pin " + i, 7))],
    CoreLoads = [30, 30], Rail12 = 12.07f, Rail5 = 5.02f, Battery = 3.12f, CaseTemp = 40, VrmTemp = 45, PchTemp = 55,
    Drives = [new("C:", "System", 700, 1800, 46, 1e6, 1e6) { Disk = "2 C:", Nvme = true, LifePercent = 98, SparePercent = 100 }],
    Fans = [new("CPU Fan", 3007), new("System Fan #1", 0), new("GPU Fan 1", 0, true)],
};
List<string> Run(AlarmService a, int from, int to, Action<Snapshot, int>? change = null, bool game = false)
{
    for (int i = from; i < to; i++) { var s = Calm(i); change?.Invoke(s, i); a.Feed(s, game); }
    return [.. a.Active.Select(x => x.Key + ":" + x.Level)];
}

// --- Alarme ---
{
    var a = new AlarmService(new());
    Is(Run(a, 0, 120).Count == 0, "Normalbetrieb darf nicht warnen: " + string.Join(",", a.Active.Select(x => x.Key)));
    Is(Run(a, 120, 130, (s, _) => s.CpuTemp = 96).Count == 0, "CPU 96° für 10 s ist noch kein Alarm");
    Is(Run(a, 130, 140, (s, _) => { s.CpuTemp = 96; s.CpuPower = 280; }).Contains("cpu:Warn"), "CPU 96° für 20 s warnt");
    Is(Run(a, 140, 160, (s, _) => { s.CpuTemp = null; }).Contains("cpu:Warn"), "fehlender Wert ist keine Entwarnung");
    Is(Run(a, 160, 180, (s, _) => { s.CpuTemp = 100; s.CpuPower = 280; }).Contains("cpu:Critical"), "100° steigert auf kritisch");
    Is(Run(a, 180, 200, (s, _) => { s.CpuTemp = 94; s.CpuPower = 280; }).Contains("cpu:Critical"), "knapp unter der Grenze bleibt der Alarm stehen");
    Is(!Run(a, 200, 215).Any(), "Abkühlung beendet den Alarm");
    var e = a.Log.Single(x => x.Key == "cpu");
    Is(e.Peak == 100 && e.End != null && e.End > e.Start, $"Protokoll mit Spitze und Ende: {e.Peak} {e.Start:T}-{e.End:T}");
}
{
    var a = new AlarmService(new());
    Is(Run(a, 0, 40, (s, _) => { s.CpuTemp = 90; s.CpuPower = 90; }).Contains("kühlung:Critical"), "90° bei 90 W verrät ausgefallene Kühlung");
}
{
    var a = new AlarmService(new());
    Is(Run(a, 0, 20, (s, _) => s.PinAmps[2] = new("Pin 3", 9.7f)).Contains("pin:Critical"), "9,7 A auf einem Pin ist kritisch");
    a = new(new());
    Is(Run(a, 0, 20, (s, _) => s.PinAmps[2] = new("Pin 3", 9.1f)) is ["pin:Warn"], "9,1 A auf einem Pin warnt nur");
    a = new(new());
    Is(Run(a, 0, 20, (s, _) => s.PinAmps[2] = new("Pin 3", 9.3f)).Contains("pin:Critical"), "über 9,2 A ist kritisch");
    a = new(new());
    Is(!Run(a, 0, 60, (s, _) => { for (int i = 0; i < 6; i++) s.PinAmps[i] = new("P", 7.5f + i * .2f); s.ConnectorAmps = 48; }).Any(), "Volllast mit normaler Streuung bleibt still");
    a = new(new());
    Is(Run(a, 0, 20, (s, _) => s.PinAmps[2] = new("Pin 3", 0.2f)).Contains("pinlos:Critical"), "toter Pin unter Last ist kritisch");
    a = new(new());
    Is(!Run(a, 0, 60, (s, _) => { for (int i = 0; i < 6; i++) s.PinAmps[i] = new("P", i == 0 ? 1.6f : .9f); }).Any(), "Schieflage im Leerlauf ist egal");
}
{
    var settings = new Settings(); var a = new AlarmService(settings);
    Run(a, 0, 90);
    Is(settings.KnownFans.SetEquals(["CPU Fan"]), "nur laufende Lüfter werden gelernt");
    Is(Run(a, 90, 100, (s, _) => s.Fans[0] = new("CPU Fan", 0)).Contains("fanCPU Fan:Critical"), "stehende Pumpe ist nach Sekunden kritisch");
    var i = a.Active.Single(); a.IgnoreFan(i);
    Is(!Run(a, 100, 130, (s, _) => s.Fans[0] = new("CPU Fan", 0)).Any(), "ignorierter Lüfter bleibt still");
    a = new(new() { KnownFans = ["CPU Fan"] });
    Is(Run(a, 0, 10, (s, _) => s.Fans[0] = new("CPU Fan", 0)).Any(), "Pumpe, die schon beim Start steht, fällt auf");
    a = new(new());
    Is(Run(a, 0, 40, (s, _) => s.GpuTemp = 70).Contains("fanGPU Fan 1:Critical"), "GPU warm und Lüfter steht");
    a = new(new());
    Is(!Run(a, 0, 90, (s, _) => s.VramUsed = 31.9f).Any(), "voller Grafikspeicher außerhalb von Spielen ist Absicht");
    Is(Run(a, 90, 130, (s, _) => s.VramUsed = 31.9f, true).Contains("vramvoll:Warn"), "voller Grafikspeicher im Spiel warnt");
    a.SensorsDown("Test", t0); Is(a.Active.Any(x => x.Key == "sensoren"), "Sensorausfall wird gemeldet");
    Run(a, 130, 132, null, true); Is(a.Active.Any(x => x.Key == "sensoren"), "Sensoralarm wird nicht nebenbei geschlossen");
    a.SensorsUp(t0.AddSeconds(200)); Is(!a.Active.Any(x => x.Key == "sensoren"), "Sensorausfall endet");
    a.Post(new() { Kind = "system", Key = "w", Start = t0 }); a.Post(new() { Kind = "system", Key = "w", Start = t0.AddMinutes(1) });
    Is(a.Log.Count(x => x.Key == "w") == 1 && a.Log.Single(x => x.Key == "w").Peak == 2, "gleiche Systemmeldungen werden gezählt");
}

// --- Nacht ---
{
    var s = new Settings(); DateTime At(int h, int m = 0) => new(2026, 1, 1, h, m, 0);
    Is(s.IsNight(At(23)) && s.IsNight(At(3)) && !s.IsNight(At(7)) && !s.IsNight(At(22, 59)), "Nacht über Mitternacht");
    s.NightFrom = 60; s.NightTo = 300; Is(s.IsNight(At(2)) && !s.IsNight(At(0, 30)) && !s.IsNight(At(5)), "Nacht am selben Tag");
    s.NightTo = 60; Is(!s.IsNight(At(1)), "gleiche Zeiten heißen nie");
}

// --- Spielerkennung ---
{
    var g = new GameWatcher(new() { IgnoredGames = new(StringComparer.OrdinalIgnoreCase) { @"F:\SteamLibrary\steamapps\common\Muck\Muck.exe" } });
    Is(g.IsGame(@"F:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe"), "Steam-Spiel");
    Is(g.IsGame(@"F:\SteamLibrary\steamapps\common\The Witcher 3\bin\x64_dx12\witcher3.exe"), "Steam-Spiel, das Windows nicht kennt");
    Is(!g.IsGame(@"f:\steamlibrary\steamapps\common\muck\muck.exe"), "ignoriertes Spiel, Groß/Klein egal");
    Is(!g.IsGame(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), "Browser ist kein Spiel");
    Is(!g.IsGame(@"C:\XboxGames\Minecraft Launcher\Content\Minecraft.exe"), "Launcher ist kein Spiel");
    Is(!g.IsGame(@"C:\Program Files\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"), "Epic Launcher ist kein Spiel");
    Is(!g.IsGame(@"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe"), "Wallpaper Engine ist kein Spiel");
    Is(GameWatcher.NameOf(@"F:\SteamLibrary\steamapps\common\Palworld\Pal\Binaries\Win64\Palworld-Win64-Shipping.exe") == "Palworld", "Spielname aus dem Ordner");
    Is(GameWatcher.NameOf(@"F:\Games\Foo\foo.exe") == "Foo", "Spielname in eigenem Ordner");
}

// --- FPS ---
{
    var p = new FrameMeter.Parser();
    Is(p.Read("\uFEFFApplication,ProcessID,SwapChainAddress,TimeInMs,MsBetweenPresents,MsBetweenDisplayChange") == null, "Kopfzeile");
    Is(p.Read("game.exe,1,0xA,100.0,8.0,10.5") is { } f && Math.Abs(f.Frame.Ms - 10.5f) < .01 && f.Chain == "0xA", "angezeigte Bildzeit zählt, Dezimalpunkt");
    Is(p.Read("game.exe,1,0xA,110.0,8.0,NA") == null, "nicht angezeigtes Bild zählt nicht");
    Is(p.Read("kaputt") == null, "unvollständige Zeile");
    using var m = new FrameMeter(); var now = DateTime.Now;
    for (int i = 0; i < 1000; i++) m.Add(new(now.AddMilliseconds(-10 * (1000 - i)), i % 50 == 0 ? 40 : 10), "a");
    m.Add(new(now, 500), "overlay");
    var st = m.Stats(now)!;
    Is(st.Fps is > 90 and < 98 && Math.Abs(st.Low - 25) < .1, $"FPS und 1-%-Low, Overlay zählt nicht: {st}");
}

// --- Verlauf, Momente, Vergleich ---
{
    var h = new History();
    for (int i = 0; i < 7 * 3600; i++) h.Add(new(t0.AddSeconds(i), new float[22], []));
    Is(h.All.Count is > 6 * 3600 - 5 and < 6 * 3600 + 120, "Verlauf behält sechs Stunden: " + h.All.Count);
    Is(h.Between(t0.AddHours(6), t0.AddHours(6).AddSeconds(9)).Count == 10, "Zeitausschnitt");
    h.Add(new(t0.AddHours(6.5), new float[22], [])); Is(h.All.Zip(h.All.Skip(1)).All(x => x.First.T < x.Second.T), "Uhr zurückgestellt: Zeiten bleiben aufsteigend");

    Sample S(int sec, bool spike) { var s = Calm(sec); if (spike) { s.GpuLoad = 30; s.Drives = [s.Drives[0] with { ReadBps = 1.5e9 }]; } s.Top = [new("spiel", 6, 0), new("MsMpEng", spike ? 4 : .1f, 0)]; return Sample.From(s, 100, 80); }
    var m = new Moment { At = t0.AddSeconds(400), Game = "spiel", Samples = [.. Enumerable.Range(340, 90).Select(i => S(i, i == 390))] };
    m.Frames = [.. Enumerable.Range(0, 5000).Select(i => new Frame(t0.AddSeconds(340).AddMilliseconds(i * 12), i == 4170 ? 150 : 10))];
    var found = string.Join("\n", Analysis.Explain(m, [.. Enumerable.Range(40, 299).Select(i => S(i, false))], []));
    Is(found.Contains("150 ms") && found.Contains("GPU-Last fiel auf 30") && found.Contains("MsMpEng") && found.Contains("1,5 GB/s") && !found.Contains("spiel belegte"), "Ruckler wird erklärt:\n" + found);
    m.Samples = [.. Enumerable.Range(340, 90).Select(i => S(i, false))]; m.Frames = [];
    Is(Analysis.Explain(m, [.. Enumerable.Range(40, 299).Select(i => S(i, false))], []) is [var only] && only.Contains("üblichen Bereich"), "ruhiger Moment bleibt ruhig");
    var json = System.Text.Json.JsonSerializer.Serialize(new Frame(t0, 5)); Is(System.Text.Json.JsonSerializer.Deserialize<Frame>(json) == new Frame(t0, 5), "Bildzeit überlebt das Speichern");
    var one = Calm(0); one.Drives = [one.Drives[0], one.Drives[0] with { Letter = "D:" }]; Is(Sample.From(one, null, null)[M.DiskRead] == 1e6f, "Partitionen derselben SSD zählen einmal");

    Benchmark B(float temp, float watt, int room) => new() { Room = room, Avg = new() { [M.GpuTemp] = temp, [M.GpuPower] = watt } };
    float? K(Benchmark b) => CompareService.PerHundredWatt(b, M.GpuTemp, M.GpuPower, 150);
    Is(CompareService.Verdict("GPU", K(B(74, 540, 20)), K(B(78, 540, 24))).Better == null, "wärmerer Raum ist keine schlechtere Kühlung");
    Is(CompareService.Verdict("GPU", K(B(74, 540, 21)), K(B(68, 540, 21))).Better == true, "sechs Grad kühler ist besser");
    Is(K(B(50, 60, 21)) == null, "ohne Last keine Aussage");
    Is(CompareService.Caveat(B(74, 540, 21), B(60, 300, 21)) != null, "verschiedene Last wird erwähnt");
    Is(TimeChart.NiceMax(342) == 400 && TimeChart.NiceMax(0) == 1 && TimeChart.NiceMax(100) == 100, "Achsenende");
}
// --- Prozesse auf diesem PC ---
{
    var p = new ProcessSampler(); p.Sample(); var until = DateTime.Now.AddMilliseconds(700); while (DateTime.Now < until) { }
    var top = p.Sample(); var me = top.FirstOrDefault(x => x.Name == "Tests");
    Is(me.Cores is > .7f and < 1.3f, "eigene Rechenlast wird als ein Thread gemessen: " + string.Join(", ", top));
}
Console.WriteLine($"{passed} bestanden, {failed} fehlgeschlagen");
return failed;
