using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;

namespace GlowForge.Engine;

// What the user picked for one fan header (saved in glowforge.json, keyed by the header's LHM identifier).
public sealed class FanSetting
{
    public string Label = "";                       // user's own name, e.g. "Case fans"
    public string Mode = "BIOS";                    // BIOS, Fixed, Curve
    public float Fixed = 50;                        // % for Fixed
    public string Sensor = FanService.CpuKey;       // temperature that drives the curve
    public string Points = "40:30, 60:45, 75:70, 85:100";   // temp °C : speed %
    public float Min = DefaultMin;                     // never below this (and never below FanService.HardMin)
    public string CurveId = "";                     // Mode "Shared": a curve from AppConfig.Curves
    public float StepUp = 10, StepDown = 3;         // most the speed may change per second, in %; 0 = at once
    public FanCalibration Cal;                      // what calibration measured, or null

    public const float DefaultMin = 30;             // a careful guess for a fan nobody measured

    // Calibration showed the fan still turns well below the careful guess: a quiet curve may go down to HardMin.
    // A limit the user picked stays.
    public void LowerDefaultMin()
    {
        if (Min == DefaultMin && Cal is { NoFan: false, NoControl: false } c && Math.Max(c.StopPct, c.StartPct) + 5 <= FanService.HardMin) Min = FanService.HardMin;
    }
}

// One fan header the board lets software control.
public sealed class FanHeader
{
    public string Id = "", Name = "";
    public float? Rpm, Percent, Temp;
    public bool Software;           // true while GlowForge (not the BIOS) drives it
    public string Note = "";        // why it's at the speed it's at
    internal IFanPort Port;
    public bool IsPump => Port?.IsPump == true;
    internal long SpinUntil;
    internal float LastPct = -1, RiseTemp;
    internal long NoTempSince, LastSetAt, KickSince;
    internal bool Kicking, HotHold;
}

// One reading for the Monitoring page.
public sealed record SensorReading(string Key, string Group, string Name, string Type, float Value);

// Last 5 minutes of every sensor, one sample a second.
public sealed class SensorHistory
{
    public const int Length = 300;
    readonly Dictionary<string, float[]> data = new();
    int pos;
    public int Count { get; private set; }

    public void Add(IEnumerable<SensorReading> now)
    {
        lock (data)
        {
            foreach (var r in now)
            {
                if (!data.TryGetValue(r.Key, out var a)) { a = new float[Length]; Array.Fill(a, float.NaN); data[r.Key] = a; }
                a[pos] = r.Value;
            }
            foreach (var (k, a) in data) if (!now.Any(r => r.Key == k)) a[pos] = float.NaN;
            pos = (pos + 1) % Length;
            Count = Math.Min(Length, Count + 1);
        }
    }

    // oldest first; NaN where there was no reading
    public float[] Get(string key)
    {
        lock (data)
        {
            if (!data.TryGetValue(key, out var a)) return Array.Empty<float>();
            var r = new float[Count];
            for (int i = 0; i < Count; i++) r[i] = a[(pos - Count + i + Length) % Length];
            return r;
        }
    }
}

// A calibration run on one header: full speed, then down in steps until the fan stalls, then up until it starts again.
public sealed class CalibrationRun
{
    public FanHeader Header;
    public int Phase;               // 0 full speed, 1 going down, 2 going up, 3 done
    public float Pct = 100;
    public int Ticks;
    public float MaxRpm, StopPct, StartTemp;
    public int Stopped;             // s the fan has stood still in phase 2
    public readonly List<float> Recent = new();
    public readonly List<(float pct, float rpm)> Table = new();
    public volatile bool Cancel;
    public string Status = "Starting…";
    public FanCalibration Result;
    public string Error;
}

public sealed record TempReading(string Key, string Name, float Value);

// Fan control through LibreHardwareMonitor + the PawnIO driver.
// All hardware access happens on one thread under `hw`; every way out hands the fans back to the BIOS.
public sealed class FanService : IDisposable
{
    public const string CpuKey = "cpu", GpuKey = "gpu", MaxKey = "max";
    public const float HardMin = 20;        // floor for any software speed (stall protection until calibration exists)
    public const float FixedHotTemp = 85;   // °C on the CPU or GPU: a Fixed fan goes to 100% (see Apply)
    const float Hysteresis = 3;            // °C the temperature must fall before a curve lowers the speed
    const int ApplyMs = 2000;

    public static FanService Current { get; private set; }

    readonly AppConfig cfg;
    readonly object hw = new();
    Computer computer;
    Thread thread;
    volatile bool run = true, suspended;
    volatile string halted;                  // the error that stopped fan control; the BIOS has the fans until Nudge()
    string lastFound;                        // what the last Discover() logged
    long nextApply;
    // LHM's fan chip objects (one per Super I/O chip), for the fan guard; replaced whole, so other threads can read it
    volatile IReadOnlyList<object> chips = Array.Empty<object>();
    List<FanHub> hubs = new();               // USB fan hubs and AIO coolers (under `hw`)
    volatile bool rediscover;

    // Look for fan headers, hubs and coolers again (Settings › Fan hubs and AIO coolers was switched).
    public void Rediscover() => rediscover = true;
    volatile bool guarded;

    public volatile string Status = "Starting…";
    public volatile bool Ready;              // fans found and control allowed
    public volatile FanHeader[] Headers = Array.Empty<FanHeader>();
    public volatile TempReading[] Temps = Array.Empty<TempReading>();
    public volatile SensorReading[] Sensors = Array.Empty<SensorReading>();
    public readonly SensorHistory History = new();
    readonly FanAuto auto = new();
    string autoCurve;                        // the curve automatic switching has picked; null = each fan's own
    public volatile string AutoText;         // what it's doing now, for the Cooling page
    public volatile bool Watching;           // a page shows sensors: without admin they're only read while it does
    public long WatchUntil;                  // the API asked for sensors: keep reading them until then
    public volatile CalibrationRun Calibrating;
    public event Action<CalibrationRun> CalibrationEnded;
    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public FanService(AppConfig config)
    {
        cfg = config;
        Current = this;
    }

    public void Start()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "GlowForge fans" };
        thread.Start();
    }

    // Other fan software writing the same chip makes fans jump between two controllers (or stick at 100%).
    public static string ConflictingFanApp()
    {
        foreach (var (proc, name) in new[] { ("SignalRgb", "SignalRGB"), ("SignalRgbService", "the SignalRGB service"), ("VortxEngine", "SignalRGB"),
                                             ("FanControl", "FanControl"), ("GigabyteControlCenter", "Gigabyte Control Center"), ("SIV64X", "SIV") })
        {
            try { if (Process.GetProcessesByName(proc).Length > 0) return name; } catch { }
        }
        return null;
    }

    void Loop()
    {
        Qos.Set(Qos.Level.Eco);   // a few sensor reads a second: no need for a fast core
        if (!IsAdmin) { MonitorOnly(); return; }
        FanGuard.WaitForPrevious();
        try
        {
            lock (hw)
            {
                computer = new Computer { IsMotherboardEnabled = true, IsCpuEnabled = true, IsGpuEnabled = true };
                computer.Open();
                if (FanGuard.RestoreLeftover(computer) is { } note) Log(note);
            }
        }
        catch (Exception ex) { Status = "Couldn't open the hardware: " + ex.Message; Log(ex.ToString()); return; }

        TryDiscover();
        long nextDiscover = Environment.TickCount64 + 10000;
        int beat = 0;
        while (run)
        {
            FanGuard.Beat();
            HandedBackCheck();
            if (rediscover)
            {
                rediscover = false;
                RestoreAll();   // everything back to the BIOS / the hubs' own control before the list changes
                TryDiscover();
            }
            // nothing found yet (e.g. PawnIO was started after GlowForge): look again every 10 s
            if (Headers.Length == 0 && Environment.TickCount64 >= nextDiscover)
            {
                nextDiscover = Environment.TickCount64 + 10000;
                try { lock (hw) { computer.Close(); computer.Open(); } } catch (Exception ex) { Log("reopen failed: " + ex.Message); }
                TryDiscover();
            }
            // game mode: every other second, unless someone is watching or a fan test needs quick steps. Curves
            // already change at most every 2 s and lose a sensor only after 5 s, so fans react as before.
            bool slow = GameMode.Active && !Watching && Calibrating == null && !Headers.Any(h => h.SpinUntil > 0 || h.Kicking);
            if (!slow || ++beat % 2 == 0)
            {
                try { Tick(); }
                catch (Exception ex) { Failed(ex); }
            }
            FanGuard.Beat();
            Thread.Sleep(1000);
        }
    }

    // Reading or writing the chip failed: hand everything back to the BIOS and stop controlling.
    void Failed(Exception ex)
    {
        bool again = halted != null;
        halted = ex.Message;
        if (!again) { RestoreAll(); Log(ex.ToString()); }
        Ready = false;
        Status = HaltedStatus;
    }

    // Stays off until the user changes a fan setting (or restarts): trying again by itself would take and lose the
    // fans over and over while the chip keeps failing.
    string HaltedStatus => $"Fan control stopped after an error, the BIOS has the fans. Change a fan setting to try again. ({halted})";

    // The guard gave the fans to the BIOS while this thread was stuck. Forget that we control them, so the next
    // tick goes through the normal path (guard running, restore file saved) before taking them again.
    void HandedBackCheck()
    {
        if (!FanGuard.TakeHandedBack()) return;
        CancelCalibration();
        // through LHM, not just our own flags: it skips a write when it thinks the header still has that speed
        RestoreAll();
        nextApply = 0;
        Log("fan thread was stuck; the guard gave the fans to the BIOS. Taking them back now.");
    }

    // Without admin rights: no fan chip, but CPU load, GPU and memory sensors still work, for the Monitoring page.
    void MonitorOnly()
    {
        Status = "Fan control needs administrator rights.";
        try
        {
            lock (hw)
            {
                computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
                computer.Open();
            }
        }
        catch (Exception ex) { Log("monitor-only open failed: " + ex.Message); return; }
        while (run)
        {
            if (Watching || Environment.TickCount64 < Interlocked.Read(ref WatchUntil)) try { Read(); } catch (Exception ex) { Log("sensor read failed: " + ex.Message); }
            Thread.Sleep(1000);
        }
    }

    // A sensor that fails during the search may not end the program. The fans found before stay (the BIOS has them at
    // this point); with none found the loop searches again in 10 s.
    void TryDiscover()
    {
        try { Discover(); }
        catch (Exception ex) { Log("fan search failed: " + ex); }
    }

    void Discover()
    {
        var found = new List<object>();
        var list = new List<FanHeader>();
        var log = new System.Text.StringBuilder();
        try { log.AppendLine($"PawnIO installed {LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled}, version {LibreHardwareMonitor.PawnIo.PawnIo.Version}"); }
        catch (Exception ex) { log.AppendLine("PawnIO check failed: " + ex.Message); }
        lock (hw)
        {
            foreach (var h in All(computer.Hardware))
            {
                Update(h);
                log.AppendLine($"{h.HardwareType} \"{h.Name}\": {h.Sensors.Count(s => s.SensorType == SensorType.Fan)} fans, {h.Sensors.Count(s => s.SensorType == SensorType.Control)} controls, {h.Sensors.Count(s => s.SensorType == SensorType.Temperature)} temps");
                // only the motherboard's Super I/O chip: GPU fan control is experimental, left alone on purpose
                if (h.HardwareType != HardwareType.SuperIO) continue;
                // every chip, not just the first: AM5 boards often have a second one for the extra headers
                var chip = FanGuard.ChipOf(h);
                if (chip != null && !found.Contains(chip)) found.Add(chip);
                else if (chip == null) log.AppendLine($"  fan guard can't cover \"{h.Name}\": its headers get no hand-back if GlowForge is killed");
                var fans = h.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
                foreach (var c in h.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null))
                    list.Add(new FanHeader
                    {
                        Id = c.Identifier.ToString(),
                        Name = c.Name,
                        Port = new LhmFanPort(c, fans.FirstOrDefault(f => f.Index == c.Index), chip != null),
                    });
            }
            // USB fan hubs and AIO coolers (Settings › Fan hubs and AIO coolers)
            foreach (var old in hubs) try { old.Dispose(); } catch { }
            hubs = cfg.FanHubs ? FanHub.Discover() : new List<FanHub>();
            foreach (var hub in hubs)
            {
                log.AppendLine($"USB hub \"{hub.Name}\": {hub.Ports.Count} outputs");
                foreach (var (id, name, port) in hub.Ports) list.Add(new FanHeader { Id = id, Name = name, Port = port });
            }
        }
        chips = found;
        Headers = list.ToArray();
        foreach (var f in list) log.AppendLine($"  header {f.Name} ({f.Id}) rpm sensor {(f.Port is LhmFanPort l ? l.RpmName ?? "none" : "its own")}");
        if (list.Count > 0 && chips.Count == 0) log.AppendLine("fan guard not available for this chip");
        // looked for again every 10 s while there are none: only log what's new
        if (log.ToString() != lastFound) Log(lastFound = log.ToString());
        if (list.Count == 0) Status = "No controllable fan headers found (is PawnIO installed and running?).";
        else Status = $"{list.Count} fan headers found.";
    }

    // fans.log next to the exe: what was found, and any error (the window of an admin app can't be inspected from outside)
    internal static void Log(string text)
    {
        DevLog.Append("fans.log", $"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
    }

    // NVIDIA sensors go through NVAPI, like the GPU's RGB chip: one at a time, so a sensor read never lands in the
    // middle of an I2C colour write (overlapping NVAPI calls are a known source of stutter and failed writes)
    public static void Update(IHardware h)
    {
        if (h.HardwareType == HardwareType.GpuNvidia) lock (Drivers.NvApi.IoLock) h.Update();
        else h.Update();
        // LibreHardwareMonitor logs 24 h of every sensor by default (~0.5 MB each). Nothing here reads that log
        // (SensorHistory keeps its own 5 minutes). Checked on each read because a sensor can turn up later.
        foreach (var s in h.Sensors)
            if (s.ValuesTimeWindow != TimeSpan.Zero) { s.ValuesTimeWindow = TimeSpan.Zero; s.ClearValues(); }
    }

    internal static IEnumerable<IHardware> All(IEnumerable<IHardware> hs)
    {
        foreach (var h in hs)
        {
            yield return h;
            foreach (var s in All(h.SubHardware)) yield return s;
        }
    }

    static readonly SensorType[] Shown = { SensorType.Temperature, SensorType.Load, SensorType.Fan, SensorType.Control, SensorType.Power, SensorType.Clock, SensorType.Data, SensorType.SmallData, SensorType.Voltage };

    // Reads every sensor once: temperatures for the curves, everything for the Monitoring page.
    List<TempReading> Read()
    {
        var temps = new List<TempReading>();
        var all = new List<SensorReading>();
        float? cpu = null, gpu = null;
        lock (hw)
        {
            if (computer == null) return temps;
            foreach (var h in All(computer.Hardware))
            {
                Update(h);
                foreach (var s in h.Sensors)
                {
                    if (s.Value is not float v || float.IsNaN(v)) continue;
                    if (Array.IndexOf(Shown, s.SensorType) >= 0)
                        all.Add(new SensorReading(s.Identifier.ToString(), h.Name, s.Name, s.SensorType.ToString(), v));
                    if (s.SensorType != SensorType.Temperature || v <= 0) continue;
                    temps.Add(new TempReading(s.Identifier.ToString(), $"{h.Name}: {s.Name}", v));
                    if (h.HardwareType == HardwareType.Cpu && (s.Name.Contains("Tctl") || s.Name.Contains("Package"))) cpu ??= v;
                    if (h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel && s.Name == "GPU Core") gpu ??= v;
                }
            }
            foreach (var hub in hubs)
            {
                try { hub.Poll(); }
                catch (Exception ex) { Log($"{hub.Name}: read failed: {ex.Message}"); }
                foreach (var (key, name, value) in hub.Temps)
                {
                    if (value is not float v) continue;
                    temps.Add(new TempReading(key, name, v));
                    all.Add(new SensorReading(key, hub.Name, name, "Temperature", v));
                }
                foreach (var (id, name, port) in hub.Ports)
                {
                    if (port.Rpm is float r) all.Add(new SensorReading(id + ":rpm", hub.Name, name, "Fan", r));
                }
            }
            foreach (var f in Headers)
            {
                f.Rpm = f.Port.Rpm;
                f.Percent = f.Port.Percent;
            }
        }
        if (cpu is float c) temps.Insert(0, new TempReading(CpuKey, "CPU", c));
        if (gpu is float g) temps.Insert(cpu != null ? 1 : 0, new TempReading(GpuKey, "GPU", g));
        Temps = temps.ToArray();
        Sensors = all.ToArray();
        History.Add(all);
        return temps;
    }

    void Tick()
    {
        var temps = Read();

        if (halted != null) { Ready = false; Status = HaltedStatus; return; }   // sensors are still read
        if (suspended || !run || Headers.Length == 0) return;
        string conflict = ConflictingFanApp();
        if (conflict != null)
        {
            if (Ready) RestoreAll();
            Ready = false;
            Status = $"Close {conflict} first: two programs driving the same fan chip fight. The BIOS has the fans.";
            return;
        }
        // Sleep(), Dispose() and the others set their flag first and then restore under this lock. Checked in here,
        // a tick that was already on its way can't take a fan back right after they handed it to the BIOS.
        lock (hw)
        {
            if (suspended || !run) return;
            Control(temps);
        }
    }

    void Control(List<TempReading> temps)
    {
        Ready = true;
        long now = Environment.TickCount64;
        if (PickAuto(now)) nextApply = 0;
        bool spinning = Headers.Any(h => h.SpinUntil > 0) || Calibrating != null || Headers.Any(h => h.Software && h.LastPct >= 0 && h.Kicking);
        if (now < nextApply && !spinning) return;
        nextApply = now + ApplyMs;

        var byKey = temps.GroupBy(t => t.Key).ToDictionary(t => t.Key, t => t.First().Value);
        if (Calibrating is { } run) StepCalibration(run, byKey);
        List<FanCurve> curves;
        lock (cfg) curves = cfg.Curves.ToList();
        var solver = new CurveSolver(curves, byKey, PercentOf, now);
        foreach (var f in Headers)
            if (Calibrating?.Header != f) Apply(f, byKey, solver, now);
        // somebody ended the guard: start it again
        if (Headers.Any(h => h.Software && h.Port.Guarded) && !FanGuard.Running) guarded = chips.Count > 0 && FanGuard.Ensure();
        Status = $"{Headers.Length} fan headers · {Headers.Count(h => h.Software)} controlled by GlowForge"
            + (Headers.Any(h => h.Software && h.Port.Guarded) && !guarded ? " · ⚠ the fan guard isn't running" : "");
    }

    // Automatic switching: which shared curve the fans follow right now. True when that changed.
    bool PickAuto(long now)
    {
        string pick = null, text = null;
        try
        {
            FanAutoSetting s;
            lock (cfg) s = cfg.FanAuto;
            if (!s.Enabled) auto.Reset();
            else
            {
                float? busiest = null;
                foreach (var r in Sensors)
                    if (r.Type == "Load" && r.Name is ("GPU Core" or "CPU Total") && !(busiest >= r.Value)) busiest = r.Value;
                var spot = auto.Update(s, busiest, now);
                bool light = auto.Spot != FanSpot.Normal && spot == FanSpot.Normal;   // a game that's light, or still open while away
                string id = spot == FanSpot.Game ? s.Game : spot == FanSpot.Away ? s.Away : s.Normal;
                FanCurve c;
                lock (cfg) c = FanAutoSetting.Usable(id, cfg.Curves) ? cfg.Curves.First(x => x.Id == id) : null;
                pick = c?.Id;
                text = (spot == FanSpot.Game ? $"In a game ({auto.GameName})" : spot == FanSpot.Away ? "You're away" : light ? (auto.Spot == FanSpot.Away ? $"You're away, but {auto.GameName} is running" : $"Light game ({auto.GameName})") : "You're using the PC")
                    + (c != null ? $": {c.Name}" : ": no curve picked, so each fan uses its own");
                // it may have rested for hours: start from the temperature now, not from what it held back then
                if (c != null && pick != autoCurve) c.Reset();
            }
        }
        catch (Exception ex) { pick = null; text = "Couldn't tell what's in front: each fan uses its own curve"; if (AutoText != text) Log("automatic switching: " + ex.Message); }
        AutoText = text;
        if (pick == autoCurve) return false;
        autoCurve = pick;
        Log("automatic switching: " + (text ?? "off"));
        return true;
    }

    float? PercentOf(string id) => Headers.FirstOrDefault(h => h.Id == id) is { } h ? (h.Software && h.LastPct >= 0 ? h.LastPct : h.Percent) : null;

    void Apply(FanHeader f, Dictionary<string, float> temps, CurveSolver solver, long now)
    {
        FanSetting s;
        lock (cfg) cfg.Fans.TryGetValue(f.Id, out s);
        s ??= new FanSetting();

        if (f.SpinUntil > now) { Set(f, 100); f.Note = "Spin test"; return; }
        if (f.SpinUntil > 0) { f.SpinUntil = 0; f.LastPct = -1; }   // spin test over: fall through to the normal setting

        // calibration tells how low this fan can go and still turn: stay a little above that
        var cal = s.Cal is { NoFan: false, NoControl: false } c ? c : null;
        float floor = Math.Max(f.Port.MinPercent, Math.Max(s.Min, cal != null ? Math.Min(100, cal.StopPct + 5) : 0));
        float target;
        switch (s.Mode)
        {
            case "Fixed":
                target = Math.Clamp(s.Fixed, floor, 100);
                f.Note = "Fixed speed";
                // a fixed speed knows nothing about heat (and a script or an AI may have set it): when the CPU or GPU
                // gets this hot it runs at full speed, until they are 5 °C cooler again
                if (TempFor(MaxKey, temps) is float hot && (hot >= FixedHotTemp || (f.HotHold && hot > FixedHotTemp - 5)))
                {
                    f.HotHold = true;
                    target = 100;
                    f.Note = $"Fixed, but {hot:0} °C: 100%";
                }
                else f.HotHold = false;
                break;
            case "Curve":
            {
                float? t = TempFor(s.Sensor, temps);
                f.Temp = t;
                if (t == null) { Lost(f, now); return; }
                f.NoTempSince = 0;
                target = Math.Clamp(Curve(s.Points, t.Value), floor, 100);
                if (f.LastPct < 0 || target >= f.LastPct) f.RiseTemp = t.Value;
                else if (t.Value > f.RiseTemp - Hysteresis) target = f.LastPct;   // hold until it has really cooled down
                else f.RiseTemp = t.Value;
                f.Note = $"Curve at {t.Value:0} °C";
                break;
            }
            case "Shared":
            {
                FanCurve curve;
                string id = autoCurve ?? s.CurveId;
                lock (cfg) curve = cfg.Curves.FirstOrDefault(x => x.Id == id);
                f.Temp = curve is { Kind: "Graph" or "Linear" or "Trigger" } ? solver.Temp(curve.Sensor) : null;
                if (solver.Speed(id) is not float v) { Lost(f, now, curve == null ? "Curve missing: 100%" : null); return; }
                f.NoTempSince = 0;
                target = Math.Clamp(v, floor, 100);
                f.Note = curve.Name + (f.Temp is float ft ? $" at {ft:0} °C" : "");
                break;
            }
            default:
                if (f.Software) { f.Port.SetDefault(); f.Software = false; FanGuard.Save(chips); }
                f.LastPct = -1;
                f.Kicking = false;
                f.Note = "BIOS curve";
                return;
        }

        // a stopped fan may need more than its running minimum to start turning
        f.Kicking = cal != null && f.Rpm is float rpm && rpm < 50 && target < cal.StartPct;
        if (!f.Kicking) f.KickSince = 0;
        else
        {
            if (f.KickSince == 0) f.KickSince = now;
            // didn't start within 5 s: full speed is the safe guess (stuck or failed fan)
            bool failed = now - f.KickSince > 5000;
            Set(f, failed ? 100 : Math.Min(100, cal.StartPct + 5));
            f.Note = failed ? "Fan isn't turning: 100%" : "Starting the fan";
            return;
        }

        // ramp: at most StepUp / StepDown % per second, so fans don't jump
        if (f.Software && f.LastPct >= 0 && f.LastSetAt > 0)
        {
            float dt = Math.Max(0.1f, (now - f.LastSetAt) / 1000f);
            if (target > f.LastPct && s.StepUp > 0) target = Math.Min(target, f.LastPct + s.StepUp * dt);
            if (target < f.LastPct && s.StepDown > 0) target = Math.Max(target, f.LastPct - s.StepDown * dt);
        }
        Set(f, target);
    }

    // sensor or curve gone: run flat out rather than guess (after 5 s, so one missed read doesn't spike the fans)
    void Lost(FanHeader f, long now, string why = null)
    {
        if (f.NoTempSince == 0) f.NoTempSince = now;
        if (now - f.NoTempSince >= 5000 || why != null) { Set(f, 100); f.Note = why ?? "Sensor lost: 100%"; }
    }

    void Set(FanHeader f, float pct)
    {
        var port = f.Port;
        if (port.IsPump) pct = Math.Max(pct, port.MinPercent);   // also during a spin test or when a curve asks for less
        // re-send when the value changed, or when something (sleep, BIOS) took the header back from us
        if (!f.Software || !port.InSoftware || Math.Abs(f.LastPct - pct) >= 1)
        {
            // the guard must be on duty before the BIOS loses this fan
            if (!f.Software && port.Guarded) guarded = chips.Count > 0 && FanGuard.Ensure();
            if (suspended || !run) return;   // starting the guard can take seconds: sleep or exit may have begun
            port.SetSoftware(pct);
            if (!f.Software && port.Guarded) guarded &= FanGuard.Save(chips);
        }
        f.Software = true;
        f.LastPct = pct;
        f.LastSetAt = Environment.TickCount64;
    }

    public static float? TempFor(string key, Dictionary<string, float> temps)
    {
        if (key == MaxKey)
        {
            bool c = temps.TryGetValue(CpuKey, out var cv), g = temps.TryGetValue(GpuKey, out var gv);
            return c && g ? Math.Max(cv, gv) : c ? cv : g ? gv : null;
        }
        return temps.TryGetValue(key ?? CpuKey, out var v) ? v : null;
    }

    // "40:30, 60:45, 75:70" -> straight lines between the points, flat outside them
    public static float Curve(string points, float temp) => Curve(ParsePoints(points), temp);

    public static float Curve(List<(float t, float p)> pts, float temp)
    {
        if (pts.Count == 0) return 100;
        if (temp <= pts[0].t) return pts[0].p;
        for (int i = 1; i < pts.Count; i++)
            if (temp <= pts[i].t)
            {
                var (t0, p0) = pts[i - 1]; var (t1, p1) = pts[i];
                return p0 + (p1 - p0) * (temp - t0) / Math.Max(0.01f, t1 - t0);
            }
        return pts[^1].p;
    }

    // "%:rpm" pairs without clamping (calibration tables)
    public static List<(float, float)> ParsePairs(string s)
    {
        var list = new List<(float, float)>();
        foreach (var part in (s ?? "").Split(',', ';'))
        {
            var kv = part.Split(':');
            if (kv.Length == 2
                && float.TryParse(kv[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                && float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
                list.Add((a, b));
        }
        return list;
    }

    public static List<(float t, float p)> ParsePoints(string s)
    {
        var list = new List<(float, float)>();
        foreach (var part in (s ?? "").Split(',', ';'))
        {
            var kv = part.Split(':');
            if (kv.Length == 2
                && float.TryParse(kv[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var t)
                && float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
                list.Add((t, Math.Clamp(p, 0, 100)));
        }
        return list.OrderBy(x => x.Item1).ToList();
    }

    public void SpinTest(FanHeader f)
    {
        if (!Ready) return;
        f.SpinUntil = Environment.TickCount64 + 3000;
    }

    // ---------------- calibration ----------------
    // Each step waits until the RPM stops changing (at least 3 s, at most 10 s): big fans take a while to slow down.
    const int SettleMin = 3, SettleMax = 20;
    const float StepPct = 5;
    const float AbortTemp = 80;         // °C on the CPU or GPU: stop calibrating and hand the fan back
    const float AbortRise = 10;         // °C the hottest of CPU/GPU may rise during a run
    const int StoppedMax = 10;          // s a fan may stand still while we look for its start %

    // settled when the last 3 readings (2 s) span less than 3% (at least 25 RPM): a fan still coasting down isn't
    static bool Settled(CalibrationRun r, float rpm)
    {
        r.Recent.Add(rpm);
        if (r.Recent.Count > 3) r.Recent.RemoveAt(0);
        bool stable = r.Ticks >= SettleMin && r.Recent.Count == 3 && r.Recent.Max() - r.Recent.Min() <= Math.Max(25, rpm * 0.03f);
        return stable || r.Ticks >= SettleMax;
    }

    static void NextStep(CalibrationRun r) { r.Ticks = 0; r.Recent.Clear(); }

    public bool StartCalibration(FanHeader f)
    {
        if (!Ready || Calibrating != null || f.IsPump) return false;   // a pump is never stopped to find its minimum
        Calibrating = new CalibrationRun { Header = f, StartTemp = float.NaN };
        nextApply = 0;
        return true;
    }

    public void CancelCalibration() { if (Calibrating is { } r) r.Cancel = true; }

    // Runs once a second on the fan thread while a calibration is going.
    void StepCalibration(CalibrationRun r, Dictionary<string, float> temps)
    {
        var f = r.Header;
        float hot = TempFor(MaxKey, temps) ?? float.NaN;
        if (float.IsNaN(r.StartTemp)) r.StartTemp = hot;
        string abort = r.Cancel ? "Cancelled"
            : !float.IsNaN(hot) && hot >= AbortTemp ? $"Stopped: {hot:0} °C is too hot to calibrate"
            : !float.IsNaN(hot) && !float.IsNaN(r.StartTemp) && hot - r.StartTemp >= AbortRise ? $"Stopped: temperature rose {hot - r.StartTemp:0} °C"
            : !Headers.Contains(f) ? "Stopped: the header went away" : null;
        if (abort != null) { EndCalibration(r, abort); return; }

        float rpm = f.Rpm ?? 0;
        float stall = Math.Max(100, r.MaxRpm * 0.05f);
        r.Ticks++;
        switch (r.Phase)
        {
            case 0:
                Set(f, 100);
                r.Status = $"Full speed: {rpm:0} RPM";
                if (!Settled(r, rpm) || r.Ticks < 5) return;
                r.MaxRpm = rpm;
                r.Table.Add((100, rpm));
                if (rpm < 100) { r.Result = new FanCalibration { When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), NoFan = true }; EndCalibration(r, "No fan turns on this header"); return; }
                r.Phase = 1; r.Pct = 100 - StepPct; NextStep(r);
                Set(f, r.Pct);
                return;
            case 1:
                Set(f, r.Pct);
                r.Status = $"Slowing down: {r.Pct:0}%, {rpm:0} RPM";
                if (rpm >= stall && !Settled(r, rpm)) return;
                if (rpm < stall && r.Ticks < SettleMin) return;
                r.Table.Add((r.Pct, rpm));
                if (rpm < stall)
                {
                    // stalled: the step above was the lowest that turns. Wait until it has really stopped (phase 4),
                    // so a fan still coasting isn't taken for one that started again.
                    r.StopPct = Math.Min(100, r.Pct + StepPct);
                    r.Phase = 4; NextStep(r);
                    return;
                }
                if (r.Pct <= 0)
                {
                    // never stopped. If the RPM hardly moved at all, the header doesn't control this fan (DC/PWM mode)
                    float low = r.Table.Min(x => x.rpm);
                    if (low > r.MaxRpm * 0.85f)
                    {
                        r.Result = new FanCalibration { When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), MaxRpm = r.MaxRpm, NoControl = true,
                            Table = string.Join(", ", r.Table.Select(x => FormattableString.Invariant($"{x.pct:0}:{x.rpm:0}"))) };
                        EndCalibration(r, "This fan keeps its speed whatever GlowForge sets. Check the header's DC/PWM mode in the BIOS.");
                        return;
                    }
                    r.StopPct = 0; Finish(r, 0); return;
                }
                r.Pct = Math.Max(0, r.Pct - StepPct); NextStep(r);
                return;
            case 4:
                Set(f, r.Pct);
                r.Status = $"Waiting for it to stop: {rpm:0} RPM";
                r.Stopped = rpm < 50 ? r.Stopped + 1 : 0;
                if (r.Stopped >= 2 || r.Ticks >= SettleMax)
                {
                    r.Phase = 2; r.Pct = r.StopPct; r.Stopped = 0; NextStep(r);
                    Set(f, r.Pct);
                }
                return;
            case 2:
                Set(f, r.Pct);
                r.Status = $"Starting again: {r.Pct:0}%, {rpm:0} RPM";
                if (rpm < stall) r.Stopped++;
                else { Finish(r, r.Pct); return; }
                // never leave a fan standing for long: give up the search, play safe with a high start %
                if (r.Stopped >= StoppedMax) { Finish(r, Math.Min(100, r.Pct + 2 * StepPct)); return; }
                if (r.Ticks < SettleMin + 1) return;
                r.Pct = Math.Min(100, r.Pct + StepPct); NextStep(r);
                return;
        }
    }

    void Finish(CalibrationRun r, float startPct)
    {
        r.Result = new FanCalibration
        {
            When = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            MaxRpm = r.MaxRpm,
            StopPct = r.StopPct,
            StartPct = Math.Max(startPct, r.StopPct),
            Table = string.Join(", ", r.Table.Select(x => FormattableString.Invariant($"{x.pct:0}:{x.rpm:0}"))),
        };
        EndCalibration(r, $"Done: turns down to {r.StopPct:0}%, starts at {r.Result.StartPct:0}%, {r.MaxRpm:0} RPM at full speed");
    }

    void EndCalibration(CalibrationRun r, string status)
    {
        r.Status = status;
        r.Phase = 3;
        if (r.Result != null) lock (cfg) { if (!cfg.Fans.TryGetValue(r.Header.Id, out var s)) cfg.Fans[r.Header.Id] = s = new FanSetting(); bool first = s.Cal == null; s.Cal = r.Result; if (first) s.LowerDefaultMin(); }
        // back to whatever the user set, at once (no ramp from the test speed)
        r.Header.LastPct = -1;
        r.Header.LastSetAt = 0;
        Calibrating = null;
        nextApply = 0;
        Log($"calibration {r.Header.Name}: {status} [{r.Result?.Table}]");
        try { CalibrationEnded?.Invoke(r); } catch { }
    }

    // Applies a setting change on the next tick instead of waiting up to 2 s.
    // After an error it also starts fan control again.
    public void Nudge() { halted = null; nextApply = 0; }

    // Windows is going to sleep: the BIOS keeps the fans safe while we're not running.
    public void Sleep()
    {
        suspended = true;
        CancelCalibration();
        RestoreAll();
    }

    // Woke up: the chip may have been reset, so every header is set again on the next tick.
    public void Wake()
    {
        foreach (var f in Headers) { f.Software = false; f.LastPct = -1; }
        suspended = false;
        halted = null;
        nextApply = 0;
    }

    // Hands every header GlowForge touched back to the BIOS. Safe to call from any thread, more than once.
    public void RestoreAll()
    {
        bool got = false;
        try
        {
            Monitor.TryEnter(hw, 3000, ref got);   // if the fan thread is stuck, restore anyway
            foreach (var f in Headers)
            {
                try { if (f.Software) f.Port.SetDefault(); } catch { }
                f.Software = false;
                f.LastPct = -1;
            }
            if (!FanGuard.RestoreChips(chips)) Log("the fan chip didn't accept the BIOS values");
            FanGuard.Save(chips);   // deletes the restore file when everything is back; otherwise the guard tries again
        }
        finally { if (got) Monitor.Exit(hw); }
    }

    // Crash or app exit: stop controlling for good and give the fans to the BIOS.
    public void EmergencyStop()
    {
        run = false;
        Ready = false;
        RestoreAll();
        Status = "Fan control stopped after an error. The BIOS has the fans; restart GlowForge to control them again.";
    }

    public void Dispose()
    {
        run = false;
        RestoreAll();
        thread?.Join(3000);
        lock (hw)
        {
            try { computer?.Close(); } catch { }   // LHM also restores the saved BIOS registers here
            computer = null;
            foreach (var hub in hubs) try { hub.Dispose(); } catch { }
            hubs.Clear();
        }
    }
}
