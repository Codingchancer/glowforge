using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace GlowForge.Engine;

// Gives the fans back to the BIOS even when GlowForge is killed outright.
//
// LHM keeps the BIOS's fan registers only in the memory of the process that changed them, so another process
// can't restore them with SetDefault(). While GlowForge controls a fan it therefore keeps a copy of those saved
// values in fans.restore.json, and deletes it once the BIOS has the fans again. A small second process waits for
// GlowForge to end; if the file is still there by then, it puts the values back.
//
// The guard runs from GlowForgeFanGuard.exe (the same program under another name, see the csproj), so
// "taskkill /f /im GlowForge.exe" doesn't take it down too.
static class FanGuard
{
    public const string ProcessName = "GlowForgeFanGuard";
    const string AliveName = "GlowForge_FanGuard";      // mutex that exists while a guard is running
    static string FilePath => Path.Combine(AppContext.BaseDirectory, "fans.restore.json");

    public sealed class Saved
    {
        public int Pid;
        public DateTime BootUtc;
        public string Chip = "";
        public Dictionary<string, bool[]> Bools = new();
        public Dictionary<string, byte[]> Bytes = new();
        public bool? EcEnabled;                         // Gigabyte's own fan controller, switched off during software control
    }

    static readonly JsonSerializerOptions Opts = new() { IncludeFields = true };
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const string DirtyPrefix = "_restoreDefault";

    static DateTime BootUtc => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    // ---------------- LHM's saved values ----------------

    // LHM's chip object (IT87XX, Nct677X…) inside its Super I/O hardware entry, or null if this LHM version looks different.
    public static object ChipOf(IHardware superIo)
    {
        for (var t = superIo?.GetType(); t != null; t = t.BaseType)
            foreach (var f in t.GetFields(Any | BindingFlags.DeclaredOnly))
                if (f.GetValue(superIo) is { } v && v.GetType().GetMethod("SetControl", Any, new[] { typeof(int), typeof(byte?) }) != null
                    && DirtyField(v) != null)
                    return v;
        return null;
    }

    static IEnumerable<FieldInfo> StateFields(object chip) =>
        chip.GetType().GetFields(Any).Where(f => f.Name.StartsWith("_initial") || f.Name.StartsWith(DirtyPrefix));

    static FieldInfo DirtyField(object chip) =>
        chip.GetType().GetFields(Any).FirstOrDefault(f => f.Name.StartsWith(DirtyPrefix) && f.FieldType == typeof(bool[]));

    static bool[] Dirty(object chip) => (bool[])DirtyField(chip).GetValue(chip);

    static (object ec, FieldInfo initial) Ec(object chip)
    {
        var ec = chip.GetType().GetField("_gigabyteController", Any)?.GetValue(chip);
        var f = ec?.GetType().GetFields(Any).FirstOrDefault(x => x.FieldType == typeof(bool?) && x.Name is ("_restoreEnabled" or "_initialState"));
        return (ec, f);
    }

    // Writes fans.restore.json, or deletes it when no header is under software control any more. Returns false if it couldn't.
    public static bool Save(object chip)
    {
        if (chip == null) return false;
        try
        {
            if (!Dirty(chip).Any(x => x)) { File.Delete(FilePath); return true; }
            var s = new Saved { Pid = Environment.ProcessId, BootUtc = BootUtc, Chip = ChipName(chip) };
            foreach (var f in StateFields(chip))
                if (f.GetValue(chip) is bool[] b) s.Bools[f.Name] = b;
                else if (f.GetValue(chip) is byte[] y) s.Bytes[f.Name] = y;
            var (ec, init) = Ec(chip);
            if (init != null) s.EcEnabled = (bool?)init.GetValue(ec);
            var tmp = FilePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, s, Opts);
                fs.Flush(true);
            }
            File.Move(tmp, FilePath, true);
            return true;
        }
        catch (Exception ex) { FanService.Log("guard file: " + ex.Message); return false; }
    }

    static string ChipName(object chip) => chip.GetType().Name + " " + chip.GetType().GetProperty("Chip", Any)?.GetValue(chip);

    // Asks the chip to restore every header that is still marked as changed. LHM silently skips a write when the
    // bus is busy, so this checks the marks and tries again. Returns true when the BIOS has everything back.
    public static bool RestoreChip(object chip)
    {
        if (chip == null) return true;
        var set = chip.GetType().GetMethod("SetControl", Any, new[] { typeof(int), typeof(byte?) });
        for (int attempt = 0; attempt < 50; attempt++)
        {
            var dirty = Dirty(chip);
            if (!dirty.Any(x => x)) return true;
            for (int i = 0; i < dirty.Length; i++)
                if (dirty[i]) try { set!.Invoke(chip, new object[] { i, null }); } catch { }
            if (Dirty(chip).Any(x => x)) Thread.Sleep(20);
        }
        return !Dirty(chip).Any(x => x);
    }

    // Puts back what an earlier GlowForge left behind, if anything. Returns a line for fans.log, or null.
    public static string RestoreLeftover(Computer pc)
    {
        Saved s;
        try
        {
            if (!File.Exists(FilePath)) return null;
            s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath), Opts);
        }
        catch (Exception ex) { return "couldn't read fans.restore.json: " + ex.Message; }
        // the PC restarted since: the BIOS has already set up the fans itself
        if (s == null || Math.Abs((BootUtc - s.BootUtc).TotalSeconds) > 60) { TryDelete(); return "fans.restore.json is from before a restart, ignored"; }

        foreach (var h in FanService.All(pc.Hardware))
        {
            if (h.HardwareType != HardwareType.SuperIO || ChipOf(h) is not { } chip || ChipName(chip) != s.Chip) continue;
            foreach (var f in StateFields(chip))
            {
                Array from = s.Bools.TryGetValue(f.Name, out var b) ? b : s.Bytes.TryGetValue(f.Name, out var y) ? y : null;
                if (f.GetValue(chip) is not Array to || !(to is bool[] or byte[])) continue;
                if (from == null || from.Length != to.Length || from.GetType() != to.GetType()) return $"fans.restore.json doesn't fit this chip ({f.Name})";
                Array.Copy(from, to, to.Length);
            }
            var (ec, init) = Ec(chip);
            if (init != null && s.EcEnabled != null) init.SetValue(ec, s.EcEnabled);
            bool ok = RestoreChip(chip);
            if (ok) TryDelete();
            return ok ? "fans handed back to the BIOS after GlowForge ended unexpectedly" : "the fan chip didn't accept the BIOS values";
        }
        return "fan chip not found, nothing restored";
    }

    static void TryDelete() { try { File.Delete(FilePath); } catch { } }

    // ---------------- the second process ----------------

    public static bool Running
    {
        get
        {
            try { if (!Mutex.TryOpenExisting(AliveName, out var m)) return false; m.Dispose(); return true; }
            catch { return false; }
        }
    }

    // Starts the guard and waits until it's on duty. It is started through a launcher that ends at once,
    // so "End process tree" on GlowForge doesn't reach it.
    public static bool Ensure()
    {
        if (Running) return true;
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, ProcessName + ".exe");
            using var p = Process.Start(new ProcessStartInfo(exe, $"--fan-guard-launch {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true });
            for (int i = 0; i < 100 && !Running; i++) Thread.Sleep(50);
        }
        catch (Exception ex) { FanService.Log("couldn't start the fan guard: " + ex.Message); }
        return Running;
    }

    // A new copy of GlowForge waits here until the guard of the previous one has finished restoring.
    public static void WaitForPrevious()
    {
        for (int i = 0; i < 200 && Running; i++) Thread.Sleep(50);
    }

    public static void Launch(string pid)
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--fan-guard {pid}") { UseShellExecute = false, CreateNoWindow = true });
    }

    public static void Guard(int pid)
    {
        using var alive = new Mutex(true, AliveName, out bool first);
        if (!first) return;
        try { using var p = Process.GetProcessById(pid); if (p.ProcessName == "GlowForge") p.WaitForExit(); }
        catch (ArgumentException) { }          // already gone
        if (!File.Exists(FilePath)) return;    // clean exit: GlowForge gave the fans back itself

        for (int attempt = 0; attempt < 5 && File.Exists(FilePath); attempt++)
        {
            if (attempt > 0) Thread.Sleep(1000);
            try
            {
                // only the motherboard: opening the CPU and GPU too would take longer
                var pc = new Computer { IsMotherboardEnabled = true };
                pc.Open();
                FanService.Log("guard: " + RestoreLeftover(pc));
                pc.Close();
            }
            catch (Exception ex) { FanService.Log("guard: " + ex.Message); }
        }
    }
}
