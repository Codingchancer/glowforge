using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace GlowForge.Engine;

// "When <trigger>, <action>": holds while the trigger is true, and lets go when it isn't.
// Rules are checked top to bottom; for each kind of action the first rule that is on wins.
public sealed class AutoRule
{
    public string Id = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled = true;
    public string Trigger = "App";       // App, Idle, Time, Power, Temp, Locked, Fullscreen
    public string Apps = "";             // App: exe names, comma separated
    public bool AppForeground = true;    // App: in front (true) or just running (false)
    public float Minutes = 10;           // Idle
    public string From = "22:00", To = "07:00";   // Time (wraps past midnight)
    public string Days = "";             // Time: "" = every day, else e.g. "Mon,Tue"
    public string Power = "Battery";     // Power: Battery or Plugged in
    public string Sensor = FanService.GpuKey;      // Temp
    public float Above = 75;             // Temp: on at this °C, off 3 °C below
    public string Action = "Profile";    // Profile, Brightness, Off
    public string Profile = "";          // Profile: name
    public float Brightness = 30;        // Brightness: %

    public static readonly string[] Triggers = { "App", "Fullscreen", "Idle", "Locked", "Time", "Power", "Temp" };
    public static readonly string[] TriggerNames = { "An app is open", "A full-screen app is in front", "I'm away", "The PC is locked", "It's a certain time", "On battery or plugged in", "A temperature is high" };
    public static readonly string[] Actions = { "Profile", "Brightness", "Off" };
    public static readonly string[] ActionNames = { "Switch to a profile", "Set the brightness", "Turn the lights off" };

    public string WhenText(Func<string, string> sensorName) => Trigger switch
    {
        "App" => string.IsNullOrWhiteSpace(Apps) ? "an app (pick one)" : $"{Apps.Trim()} is {(AppForeground ? "in front" : "running")}",
        "Fullscreen" => "a full-screen app or game is in front",
        "Idle" => $"no keyboard or mouse for {Minutes:0} min",
        "Locked" => "the PC is locked",
        "Time" => $"between {From} and {To}" + (Days.Length > 0 ? $" on {Days.Replace(",", ", ")}" : ""),
        "Power" => Power == "Battery" ? "on battery" : "plugged in",
        "Temp" => $"{sensorName(Sensor)} is above {Above:0} °C",
        _ => Trigger,
    };

    public string ThenText() => Action switch
    {
        "Profile" => string.IsNullOrEmpty(Profile) ? "switch profile (pick one)" : $"play \u201C{Profile}\u201D",
        "Brightness" => $"brightness {Brightness:0}%",
        _ => "lights off",
    };
}

// Cycles through profiles while nothing else decides.
public sealed class Playlist
{
    public bool Enabled;
    public float Minutes = 10;
    public List<string> Profiles = new();
}

// What the rules want right now. Null = no rule says anything about it.
public sealed record AutoResult(string Profile, float? Brightness, AutoRule ProfileRule, AutoRule BrightnessRule);

// Reads the PC's state and works out the rules. Runs on the UI thread a few times a second, cheaply:
// the process list is only read when a rule needs it, and at most every 2 s.
public sealed class Automation
{
    readonly AppConfig cfg;
    readonly Func<TempReading[]> temps;
    readonly HashSet<string> tempOn = new();      // Temp rules that are on (hysteresis)
    HashSet<string> running = new(StringComparer.OrdinalIgnoreCase);
    long runningAt;
    public volatile bool Locked;                  // set from SessionSwitch events

    public Automation(AppConfig config, Func<TempReading[]> temps)
    {
        cfg = config;
        this.temps = temps;
    }

    public AutoResult Evaluate(string foregroundExe, DateTime now)
    {
        List<AutoRule> rules;
        lock (cfg) rules = cfg.Rules.Where(r => r.Enabled).ToList();
        AutoRule pr = null, br = null;
        foreach (var r in rules)
        {
            if (pr != null && br != null) break;
            bool wantsProfile = r.Action == "Profile", wantsBright = r.Action is "Brightness" or "Off";
            if ((wantsProfile && pr != null) || (wantsBright && br != null)) continue;
            if (!IsOn(r, foregroundExe, now)) continue;
            if (wantsProfile && !string.IsNullOrEmpty(r.Profile)) pr = r;
            if (wantsBright) br = r;
        }
        float? bright = br == null ? null : br.Action == "Off" ? 0 : Math.Clamp(br.Brightness, 0, 100) / 100f;
        return new AutoResult(pr?.Profile, bright, pr, br);
    }

    public bool IsOn(AutoRule r, string fg, DateTime now)
    {
        switch (r.Trigger)
        {
            case "App":
            {
                var names = Names(r.Apps);
                if (names.Count == 0) return false;
                if (r.AppForeground) return fg != null && names.Contains(fg);
                RefreshRunning();
                return names.Any(running.Contains);
            }
            case "Fullscreen": return FullscreenInFront();
            case "Idle": return IdleSeconds() >= r.Minutes * 60;
            case "Locked": return Locked;
            case "Time": return InTime(r, now);
            case "Power":
            {
                var s = SystemInformation();
                if (s == null) return false;        // desktop without a battery: neither
                return r.Power == "Battery" ? !s.Value : s.Value;
            }
            case "Temp":
            {
                var t = FanService.TempFor(r.Sensor, temps().GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().Value));
                if (t == null) return tempOn.Contains(r.Id);
                if (t >= r.Above) tempOn.Add(r.Id);
                else if (t <= r.Above - 3) tempOn.Remove(r.Id);
                return tempOn.Contains(r.Id);
            }
        }
        return false;
    }

    internal static HashSet<string> Names(string apps) => (apps ?? "").Split(',', ';')
        .Select(a => a.Trim()).Select(a => a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a[..^4] : a)
        .Where(a => a.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    void RefreshRunning()
    {
        if (Environment.TickCount64 - runningAt < 2000) return;
        runningAt = Environment.TickCount64;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses()) { try { set.Add(p.ProcessName); } catch { } finally { p.Dispose(); } }
        running = set;
    }

    public static bool InTime(AutoRule r, DateTime now)
    {
        if (!TimeSpan.TryParseExact(r.From, "h\\:mm", CultureInfo.InvariantCulture, out var from)) return false;
        if (!TimeSpan.TryParseExact(r.To, "h\\:mm", CultureInfo.InvariantCulture, out var to)) return false;
        var t = now.TimeOfDay;
        bool wraps = to <= from;
        bool inside = wraps ? t >= from || t < to : t >= from && t < to;
        if (!inside) return false;
        if (string.IsNullOrWhiteSpace(r.Days)) return true;
        // after midnight in a range that started the day before, it's still "that day"
        var day = wraps && t < to ? now.AddDays(-1).DayOfWeek : now.DayOfWeek;
        return r.Days.Split(',').Any(d => d.Trim().Equals(day.ToString()[..3], StringComparison.OrdinalIgnoreCase));
    }

    // ---------------- Windows state ----------------

    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    public static double IdleSeconds()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref li)) return 0;
        return unchecked((uint)Environment.TickCount - li.dwTime) / 1000.0;
    }

    // true = plugged in, false = on battery, null = no battery (a desktop)
    static bool? SystemInformation()
    {
        if (!GetSystemPowerStatus(out var s)) return null;
        if (s.BatteryFlag == 128 || s.BatteryFlag == 255) return null;
        return s.ACLineStatus == 1;
    }

    // The window in front covers its whole monitor (games, videos), and isn't the desktop.
    public static bool FullscreenInFront()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || h == GetShellWindow() || h == GetDesktopWindow()) return false;
        if (!GetWindowRect(h, out var r)) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return false;
        var m = mi.rcMonitor;
        if (!(r.L <= m.L && r.T <= m.T && r.R >= m.R && r.B >= m.B)) return false;
        // Explorer's desktop and the lock screen also cover the monitor
        var exe = Foreground.ExeName();
        return exe is not (null or "explorer" or "LockApp" or "ShellExperienceHost" or "SearchHost" or "StartMenuExperienceHost");
    }
}
