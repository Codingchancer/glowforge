using System.Diagnostics;

namespace GlowForge.Engine;

// Apps that drive the same lights or fan chip as GlowForge. Two programs writing the same device make it flicker
// between them (or fans jump), so with Settings › "Close apps that fight GlowForge" on (the default) GlowForge
// closes them when it starts, at every device scan and every 15 s after: a polite close first, then end the process.
// The SignalRGB service is stopped (as admin) but not disabled. The maker apps GlowForge now works through
// (Razer Synapse, SteelSeries GG, Logitech G HUB) are never touched, and OpenRGB is left alone while GlowForge uses it.
// Fan-only apps (FanControl, SIV) are closed only while GlowForge has a fan on its own curve or fixed speed: with
// every fan on the BIOS curve there's nothing to fight over, and GlowForge's fan control steps aside by itself while
// one of them runs (FanService.ConflictingFanApp).
public static class Conflicts
{
    public static readonly (string Proc, string Name)[] Apps =
    {
        ("SignalRgb", "SignalRGB"), ("SignalRgbLauncher", "SignalRGB"), ("VortxEngine", "SignalRGB"), ("SignalRgbService", "SignalRGB"),
        ("iCUE", "iCUE"), ("RGBFusion", "RGB Fusion"), ("GigabyteControlCenter", "Gigabyte Control Center"),
        ("OpenRGB", "OpenRGB"), ("FanControl", "FanControl"), ("SIV64X", "SIV"),
    };
    static readonly HashSet<string> FanOnly = new(StringComparer.OrdinalIgnoreCase) { "FanControl", "SIV64X" };
    static readonly (string Service, string Name)[] Services = { ("SignalRgb.Service", "SignalRGB"), ("SignalRgbService", "SignalRGB") };

    // Closes what's running. Returns what was closed and what couldn't be, for the status line; null if nothing ran.
    // services: also stop the SignalRGB service (runs sc.exe, so only at device scans, not every 15 s)
    public static string CloseAll(AppConfig cfg, bool services = true)
    {
        var closed = new List<string>();
        var failed = new List<string>();
        bool admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        // the service first: it would restart SignalRGB's app
        foreach (var (svc, name) in services ? Services : Array.Empty<(string, string)>())
        {
            if (!ServiceRunning(svc)) continue;
            if (admin && Sc($"stop \"{svc}\"") == 0) closed.Add(name); else failed.Add(name + " (its service needs administrator rights to stop)");
        }

        bool fansInUse;
        lock (cfg) fansInUse = cfg.Fans.Values.Any(f => f != null && f.Mode != "BIOS");

        foreach (var (proc, name) in Apps)
        {
            if (FanOnly.Contains(proc) && !fansInUse) continue;  // GlowForge drives no fan: nothing to fight over
            if (proc == "OpenRGB" && cfg.UseOpenRgb) continue;   // GlowForge talks to it
            if (proc == "iCUE" && cfg.Icue) continue;            // GlowForge goes through its SDK
            Process[] ps;
            try { ps = Process.GetProcessesByName(proc); } catch { continue; }
            foreach (var p in ps)
                using (p)
                {
                    try
                    {
                        // a window: ask it to close (saves its settings); tray apps and stubborn ones are ended
                        if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow() && p.WaitForExit(3000)) { closed.Add(name); continue; }
                        p.Kill();
                        p.WaitForExit(3000);
                        closed.Add(name);
                    }
                    catch (InvalidOperationException) { closed.Add(name); }   // it ended by itself meanwhile
                    catch { failed.Add(name + " (needs administrator rights)"); }
                }
        }
        if (closed.Count == 0 && failed.Count == 0) return null;
        string msg = "";
        if (closed.Count > 0) msg = "Closed " + string.Join(", ", closed.Distinct()) + " so it doesn't fight over the lights and fans";
        if (failed.Count > 0) msg += (msg.Length > 0 ? " · " : "") + "⚠ couldn't close " + string.Join(", ", failed.Distinct());
        if (msg != lastMsg) DevLog.Write(msg);   // a failure that repeats every 15 s is logged once
        lastMsg = msg;
        return msg;
    }

    static string lastMsg;

    static bool ServiceRunning(string svc)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", $"query \"{svc}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            string o = p!.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return o.Contains("RUNNING") || o.Contains("START_PENDING");
        }
        catch { return false; }
    }

    static int Sc(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            p!.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
