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
    public float Min = 30;                          // never below this (and never below FanService.HardMin)
}

// One fan header the board lets software control.
public sealed class FanHeader
{
    public string Id = "", Name = "";
    public float? Rpm, Percent, Temp;
    public bool Software;           // true while GlowForge (not the BIOS) drives it
    public string Note = "";        // why it's at the speed it's at
    internal ISensor Control, Fan;
    internal long SpinUntil;
    internal float LastPct = -1, RiseTemp;
    internal long NoTempSince;
}

public sealed record TempReading(string Key, string Name, float Value);

// Fan control through LibreHardwareMonitor + the PawnIO driver.
// All hardware access happens on one thread under `hw`; every way out hands the fans back to the BIOS.
public sealed class FanService : IDisposable
{
    public const string CpuKey = "cpu", GpuKey = "gpu", MaxKey = "max";
    public const float HardMin = 20;        // floor for any software speed (stall protection until calibration exists)
    const float Hysteresis = 3;             // °C the temperature must fall before a curve lowers the speed
    const int ApplyMs = 2000;

    public static FanService Current { get; private set; }

    readonly AppConfig cfg;
    readonly object hw = new();
    Computer computer;
    Thread thread;
    volatile bool run = true, suspended;
    long nextApply;
    object chip;                             // LHM's fan chip object, for the fan guard
    volatile bool guarded;

    public volatile string Status = "Starting…";
    public volatile bool Ready;              // fans found and control allowed
    public volatile FanHeader[] Headers = Array.Empty<FanHeader>();
    public volatile TempReading[] Temps = Array.Empty<TempReading>();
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
        if (!IsAdmin) { Status = "Fan control needs administrator rights."; return; }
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

        Discover();
        long nextDiscover = Environment.TickCount64 + 10000;
        while (run)
        {
            // nothing found yet (e.g. PawnIO was started after GlowForge): look again every 10 s
            if (Headers.Length == 0 && Environment.TickCount64 >= nextDiscover)
            {
                nextDiscover = Environment.TickCount64 + 10000;
                try { lock (hw) { computer.Close(); computer.Open(); } } catch (Exception ex) { Log("reopen failed: " + ex.Message); }
                Discover();
            }
            try { Tick(); }
            catch (Exception ex)
            {
                // reading or writing the chip failed: hand everything back to the BIOS and stop controlling
                RestoreAll();
                Ready = false;
                Status = "Fan control stopped after an error, BIOS has the fans: " + ex.Message;
                Log(ex.ToString());
            }
            Thread.Sleep(1000);
        }
    }

    void Discover()
    {
        chip = null;
        var list = new List<FanHeader>();
        var log = new System.Text.StringBuilder();
        try { log.AppendLine($"PawnIO installed {LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled}, version {LibreHardwareMonitor.PawnIo.PawnIo.Version}"); }
        catch (Exception ex) { log.AppendLine("PawnIO check failed: " + ex.Message); }
        lock (hw)
        {
            foreach (var h in All(computer.Hardware))
            {
                h.Update();
                log.AppendLine($"{h.HardwareType} \"{h.Name}\": {h.Sensors.Count(s => s.SensorType == SensorType.Fan)} fans, {h.Sensors.Count(s => s.SensorType == SensorType.Control)} controls, {h.Sensors.Count(s => s.SensorType == SensorType.Temperature)} temps");
                // only the motherboard's Super I/O chip: GPU fan control is experimental, left alone on purpose
                if (h.HardwareType != HardwareType.SuperIO) continue;
                chip ??= FanGuard.ChipOf(h);
                var fans = h.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
                foreach (var c in h.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null))
                    list.Add(new FanHeader
                    {
                        Id = c.Identifier.ToString(),
                        Name = c.Name,
                        Control = c,
                        Fan = fans.FirstOrDefault(f => f.Index == c.Index),
                    });
            }
        }
        Headers = list.ToArray();
        foreach (var f in list) log.AppendLine($"  header {f.Name} ({f.Id}) rpm sensor {(f.Fan != null ? f.Fan.Name : "none")}");
        if (list.Count > 0 && chip == null) log.AppendLine("fan guard not available for this chip");
        Log(log.ToString());
        if (list.Count == 0) Status = "No controllable fan headers found (is PawnIO installed and running?).";
        else Status = $"{list.Count} fan headers found.";
    }

    // fans.log next to the exe: what was found, and any error (the window of an admin app can't be inspected from outside)
    internal static void Log(string text)
    {
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "fans.log"), $"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}"); } catch { }
    }

    internal static IEnumerable<IHardware> All(IEnumerable<IHardware> hs)
    {
        foreach (var h in hs)
        {
            yield return h;
            foreach (var s in All(h.SubHardware)) yield return s;
        }
    }

    void Tick()
    {
        var temps = new List<TempReading>();
        float? cpu = null, gpu = null;
        lock (hw)
        {
            if (computer == null) return;
            foreach (var h in All(computer.Hardware))
            {
                h.Update();
                foreach (var s in h.Sensors)
                {
                    if (s.SensorType != SensorType.Temperature || s.Value is not float v || float.IsNaN(v) || v <= 0) continue;
                    temps.Add(new TempReading(s.Identifier.ToString(), $"{h.Name}: {s.Name}", v));
                    if (h.HardwareType == HardwareType.Cpu && (s.Name.Contains("Tctl") || s.Name.Contains("Package"))) cpu ??= v;
                    if (h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel && s.Name == "GPU Core") gpu ??= v;
                }
            }
            foreach (var f in Headers)
            {
                f.Rpm = f.Fan?.Value;
                f.Percent = f.Control.Value;
            }
        }
        if (cpu is float c) temps.Insert(0, new TempReading(CpuKey, "CPU", c));
        if (gpu is float g) temps.Insert(cpu != null ? 1 : 0, new TempReading(GpuKey, "GPU", g));
        Temps = temps.ToArray();

        if (suspended || Headers.Length == 0) return;
        string conflict = ConflictingFanApp();
        if (conflict != null)
        {
            if (Ready) RestoreAll();
            Ready = false;
            Status = $"Close {conflict} first: two programs driving the same fan chip fight. The BIOS has the fans.";
            return;
        }
        Ready = true;
        long now = Environment.TickCount64;
        bool spinning = Headers.Any(h => h.SpinUntil > 0);
        if (now < nextApply && !spinning) return;
        nextApply = now + ApplyMs;

        var byKey = temps.GroupBy(t => t.Key).ToDictionary(t => t.Key, t => t.First().Value);
        lock (hw)
            foreach (var f in Headers) Apply(f, byKey, now);
        // somebody ended the guard: start it again
        if (Headers.Any(h => h.Software) && !FanGuard.Running) guarded = chip != null && FanGuard.Ensure();
        Status = $"{Headers.Length} fan headers · {Headers.Count(h => h.Software)} controlled by GlowForge"
            + (Headers.Any(h => h.Software) && !guarded ? " · ⚠ the fan guard isn't running" : "");
    }

    void Apply(FanHeader f, Dictionary<string, float> temps, long now)
    {
        FanSetting s;
        lock (cfg) cfg.Fans.TryGetValue(f.Id, out s);
        s ??= new FanSetting();

        if (f.SpinUntil > now) { Set(f, 100); f.Note = "Spin test"; return; }
        if (f.SpinUntil > 0) { f.SpinUntil = 0; f.LastPct = -1; }   // spin test over: fall through to the normal setting

        float floor = Math.Max(HardMin, s.Min);
        switch (s.Mode)
        {
            case "Fixed":
                Set(f, Math.Clamp(s.Fixed, floor, 100));
                f.Note = "Fixed speed";
                break;
            case "Curve":
            {
                float? t = TempFor(s.Sensor, temps);
                f.Temp = t;
                if (t == null)
                {
                    // sensor gone: run flat out rather than guess (after 5 s, so one missed read doesn't spike the fans)
                    if (f.NoTempSince == 0) f.NoTempSince = now;
                    if (now - f.NoTempSince >= 5000) { Set(f, 100); f.Note = "Sensor lost: 100%"; }
                    return;
                }
                f.NoTempSince = 0;
                float target = Math.Clamp(Curve(s.Points, t.Value), floor, 100);
                if (f.LastPct < 0 || target >= f.LastPct) f.RiseTemp = t.Value;
                else if (t.Value > f.RiseTemp - Hysteresis) target = f.LastPct;   // hold until it has really cooled down
                else f.RiseTemp = t.Value;
                Set(f, target);
                f.Note = $"Curve at {t.Value:0} °C";
                break;
            }
            default:
                if (f.Software) { f.Control.Control.SetDefault(); f.Software = false; FanGuard.Save(chip); }
                f.LastPct = -1;
                f.Note = "BIOS curve";
                break;
        }
    }

    void Set(FanHeader f, float pct)
    {
        var ctl = f.Control.Control;
        // re-send when the value changed, or when something (sleep, BIOS) took the header back from us
        if (!f.Software || ctl.ControlMode != ControlMode.Software || Math.Abs(f.LastPct - pct) >= 1)
        {
            // the guard must be on duty before the BIOS loses this fan
            if (!f.Software) guarded = chip != null && FanGuard.Ensure();
            ctl.SetSoftware(pct);
            if (!f.Software) guarded &= FanGuard.Save(chip);
        }
        f.Software = true;
        f.LastPct = pct;
    }

    static float? TempFor(string key, Dictionary<string, float> temps)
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

    // Applies a setting change on the next tick instead of waiting up to 2 s.
    public void Nudge() => nextApply = 0;

    // Windows is going to sleep: the BIOS keeps the fans safe while we're not running.
    public void Sleep()
    {
        suspended = true;
        RestoreAll();
    }

    // Woke up: the chip may have been reset, so every header is set again on the next tick.
    public void Wake()
    {
        foreach (var f in Headers) { f.Software = false; f.LastPct = -1; }
        suspended = false;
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
                try { if (f.Software) f.Control.Control.SetDefault(); } catch { }
                f.Software = false;
                f.LastPct = -1;
            }
            if (!FanGuard.RestoreChip(chip)) Log("the fan chip didn't accept the BIOS values");
            FanGuard.Save(chip);   // deletes the restore file when everything is back; otherwise the guard tries again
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
        }
    }
}
