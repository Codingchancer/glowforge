using System.Diagnostics;
using System.IO.MemoryMappedFiles;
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
//
// It also covers a GlowForge that hangs without ending: the fan thread beats a shared-memory heartbeat every loop.
// If the beat stops for HangMs while GlowForge controls fans, the guard hands them to the BIOS and raises a flag.
// A copy that recovers sees the flag, saves the restore file again and only then takes the fans back, so the two
// never fight and the fans are never left unguarded.
static class FanGuard
{
    const int HangMs = 20000;
    const string BeatName = "GlowForge_FanHeartbeat";   // [0] TickCount64 of the last beat, [8] 1 = guard handed the fans back
    static MemoryMappedFile beatFile;
    static MemoryMappedViewAccessor beat;

    static MemoryMappedViewAccessor BeatView(bool create)
    {
        if (beat != null) return beat;
        try
        {
            beatFile = create ? MemoryMappedFile.CreateOrOpen(BeatName, 16) : MemoryMappedFile.OpenExisting(BeatName);
            beat = beatFile.CreateViewAccessor(0, 16);
        }
        catch { beatFile?.Dispose(); beatFile = null; }
        return beat;
    }

    // Called by the fan thread every loop.
    public static void Beat() => BeatView(true)?.Write(0, Environment.TickCount64);

    // True once after the guard handed the fans back while GlowForge was hung.
    public static bool TakeHandedBack()
    {
        var v = BeatView(true);
        if (v == null || v.ReadInt32(8) == 0) return false;
        v.Write(8, 0);
        return true;
    }

    // ms since the last beat, or -1 if GlowForge never beat (an older version, or fan control not started)
    static long SinceBeat()
    {
        var v = BeatView(false);
        long t = v?.ReadInt64(0) ?? 0;
        return t == 0 ? -1 : Environment.TickCount64 - t;
    }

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

    // Writes fans.restore.json with every fan chip that has a header under software control (many AM5 boards have
    // two Super I/O chips, e.g. Gigabyte's IT8696E + IT87952E), or deletes it when none has. Returns false if it couldn't.
    public static bool Save(IReadOnlyList<object> chips)
    {
        if (chips == null || chips.Count == 0) return false;
        try
        {
            var list = new List<Saved>();
            foreach (var chip in chips)
            {
                if (!Dirty(chip).Any(x => x)) continue;
                var s = new Saved { Pid = Environment.ProcessId, BootUtc = BootUtc, Chip = ChipName(chip) };
                foreach (var f in StateFields(chip))
                    if (f.GetValue(chip) is bool[] b) s.Bools[f.Name] = b;
                    else if (f.GetValue(chip) is byte[] y) s.Bytes[f.Name] = y;
                var (ec, init) = Ec(chip);
                if (init != null) s.EcEnabled = (bool?)init.GetValue(ec);
                list.Add(s);
            }
            if (list.Count == 0) { File.Delete(FilePath); return true; }
            var tmp = FilePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, list, Opts);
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
    public static bool RestoreChips(IReadOnlyList<object> chips)
    {
        bool ok = true;
        foreach (var chip in chips ?? Array.Empty<object>()) ok &= RestoreChip(chip);
        return ok;
    }

    static bool RestoreChip(object chip)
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
        List<Saved> saved;
        try
        {
            if (!File.Exists(FilePath)) return null;
            string json = File.ReadAllText(FilePath);
            // one entry per chip; files from before that held a single chip
            saved = json.TrimStart().StartsWith("[") ? JsonSerializer.Deserialize<List<Saved>>(json, Opts)
                  : new List<Saved> { JsonSerializer.Deserialize<Saved>(json, Opts) };
        }
        catch (Exception ex) { return "couldn't read fans.restore.json: " + ex.Message; }
        saved = saved?.Where(x => x != null).ToList();
        // the PC restarted since: the BIOS has already set up the fans itself
        if (saved == null || saved.Count == 0 || saved.Any(s => Math.Abs((BootUtc - s.BootUtc).TotalSeconds) > 60)) { TryDelete(); return "fans.restore.json is from before a restart, ignored"; }

        var notes = new List<string>();
        bool all = true;
        var used = new HashSet<object>();
        foreach (var s in saved)
        {
            string note = "fan chip " + s.Chip + " not found, nothing restored";
            bool ok = false;
            foreach (var h in FanService.All(pc.Hardware))
            {
                if (h.HardwareType != HardwareType.SuperIO || ChipOf(h) is not { } chip || used.Contains(chip) || ChipName(chip) != s.Chip) continue;
                used.Add(chip);
                note = Restore(chip, s, out ok);
                break;
            }
            all &= ok;
            notes.Add(note);
        }
        if (all) TryDelete();
        return string.Join("; ", notes);
    }

    static string Restore(object chip, Saved s, out bool ok)
    {
        ok = false;
        foreach (var f in StateFields(chip))
        {
            Array from = s.Bools.TryGetValue(f.Name, out var b) ? b : s.Bytes.TryGetValue(f.Name, out var y) ? y : null;
            if (f.GetValue(chip) is not Array to || !(to is bool[] or byte[])) continue;
            if (from == null || from.Length != to.Length || from.GetType() != to.GetType()) return $"fans.restore.json doesn't fit {s.Chip} ({f.Name})";
            Array.Copy(from, to, to.Length);
        }
        var (ec, init) = Ec(chip);
        if (init != null && s.EcEnabled != null) init.SetValue(ec, s.EcEnabled);
        ok = RestoreChip(chip);
        return ok ? $"{s.Chip}: fans handed back to the BIOS after GlowForge ended unexpectedly" : $"{s.Chip}: the fan chip didn't accept the BIOS values";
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

    // Not an unrelated program that got the same process id: it runs from this folder. The exe's own name doesn't
    // matter, a setup file that's "just run" is called GlowForge-Setup-<version>.exe.
    static bool IsGlowForge(Process p)
    {
        try { return string.Equals(Path.GetDirectoryName(p.MainModule!.FileName), AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch { return p.ProcessName.StartsWith("GlowForge", StringComparison.OrdinalIgnoreCase); }
    }

    public static void Guard(int pid)
    {
        using var alive = new Mutex(true, AliveName, out bool first);
        if (!first) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (IsGlowForge(p))
            {
                bool hung = false;
                long nextTry = 0;
                while (!p.WaitForExit(2000))
                {
                    long since = SinceBeat();
                    if (since >= 0 && since < HangMs) { if (hung) FanService.Log("guard: GlowForge is responding again"); hung = false; continue; }
                    if (since < 0 || !File.Exists(FilePath) || Environment.TickCount64 < nextTry) continue;
                    if (!hung) FanService.Log($"guard: GlowForge's fan thread hasn't answered for {since / 1000} s, handing the fans to the BIOS");
                    hung = true;
                    nextTry = Environment.TickCount64 + 5000;
                    RestoreNow();
                    if (!File.Exists(FilePath)) BeatView(false)?.Write(8, 1);
                }
            }
        }
        catch (ArgumentException) { }          // already gone
        if (!File.Exists(FilePath)) return;    // clean exit: GlowForge gave the fans back itself

        for (int attempt = 0; attempt < 5 && File.Exists(FilePath); attempt++)
        {
            if (attempt > 0) Thread.Sleep(1000);
            RestoreNow();
        }
    }

    static void RestoreNow()
    {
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
