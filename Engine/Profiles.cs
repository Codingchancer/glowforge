using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlowForge.Engine;

public sealed class Layer
{
    public string EffectId;
    public bool Enabled = true;
    public float Opacity = 1;
    public string Blend = "Normal";
    public Dictionary<string, string> Values = new();

    [JsonIgnore] public Effect Effect;

    public static readonly string[] Blends = { "Normal", "Add", "Screen", "Multiply", "Lighten" };

    public static Layer Make(string id, params (string key, string val)[] values)
    {
        var l = new Layer { EffectId = id };
        foreach (var (k, v) in values) l.Values[k] = v;
        l.Bind();
        return l;
    }

    public void Bind()
    {
        Effect = Effects.Create(EffectId) ?? Effects.Create("solid");
        EffectId = Effect.Id;
        foreach (var p in Effect.Params)
            if (Values.TryGetValue(p.Key, out var v) && v != null) p.Load(v);
    }

    // Fills in what a hand-edited or damaged file left out ("Values": null), so Bind can't fail on it.
    public static List<Layer> Clean(List<Layer> layers)
    {
        layers ??= new();
        layers.RemoveAll(l => l == null);
        foreach (var l in layers)
        {
            l.Values ??= new();
            l.EffectId ??= "";
            if (Array.IndexOf(Blends, l.Blend) < 0) l.Blend = "Normal";
        }
        return layers;
    }

    public void Capture() => Values = Effect.Params.ToDictionary(p => p.Key, p => p.Save());

    public Layer Clone()
    {
        Capture();
        var l = new Layer { EffectId = EffectId, Enabled = Enabled, Opacity = Opacity, Blend = Blend, Values = new(Values) };
        l.Bind();
        return l;
    }
}

public sealed class Profile
{
    public string Name;
    public string Apps = "";
    public List<Layer> Layers = new();

    public Profile Clone(string name) => new() { Name = name, Apps = "", Layers = Layers.Select(l => l.Clone()).ToList() };

    // ---- profile files (.glowforge-profile): layers and their settings, to share or keep. App lists stay home. ----
    public const string FileExt = ".glowforge-profile";
    static readonly JsonSerializerOptions FileOpts = new() { IncludeFields = true, WriteIndented = true };
    sealed class FileForm { public int GlowForgeProfile = 1; public string Name; public List<Layer> Layers; }

    public void Export(string path)
    {
        foreach (var l in Layers) l.Capture();
        File.WriteAllText(path, JsonSerializer.Serialize(new FileForm { Name = Name, Layers = Layers }, FileOpts));
    }

    // Returns null and a reason when the file isn't a profile. Layers whose effect this version doesn't have are left out.
    public static Profile Import(string path, out string note)
    {
        note = null;
        FileForm f;
        try { f = JsonSerializer.Deserialize<FileForm>(File.ReadAllText(path), FileOpts); }
        catch { note = "This file isn't a GlowForge profile."; return null; }
        if (f?.Layers == null || f.GlowForgeProfile < 1) { note = "This file isn't a GlowForge profile."; return null; }
        if (f.GlowForgeProfile > 1) { note = "This profile was made by a newer GlowForge."; return null; }
        Layer.Clean(f.Layers);
        var known = Effects.Catalog.Select(e => e.Id).ToHashSet();
        var unknown = f.Layers.Where(l => !known.Contains(l.EffectId)).Select(l => l.EffectId).Distinct().ToList();
        var p = new Profile { Name = string.IsNullOrWhiteSpace(f.Name) ? Path.GetFileNameWithoutExtension(path) : f.Name.Trim(), Layers = f.Layers.Where(l => known.Contains(l.EffectId)).ToList() };
        if (p.Layers.Count == 0) { note = "None of this profile's effects exist in this version of GlowForge."; return null; }
        if (unknown.Count > 0) note = $"Left out effects this version doesn't have: {string.Join(", ", unknown)}.";
        foreach (var l in p.Layers) l.Bind();
        return p;
    }

    public bool MatchesApp(string exe)
    {
        if (string.IsNullOrWhiteSpace(Apps) || string.IsNullOrEmpty(exe)) return false;
        foreach (var raw in Apps.Split(',', ';'))
        {
            var a = raw.Trim();
            if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a = a[..^4];
            if (a.Length > 0 && a.Equals(exe, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

// A named group of LEDs across devices. On with a colour: those LEDs show that colour. On without one: they follow
// the effect (the zone is just a saved selection). Off: those LEDs stay dark.
public sealed class LedZone
{
    public string Name = "";
    public string Color = "";
    public bool Enabled = true;
    public Dictionary<string, List<int>> Leds = new();   // RgbDevice.Key -> LED indices
    public int Count => Leds.Values.Sum(l => l.Count);
}

public sealed class AppConfig
{
    public string Host = "127.0.0.1";
    public int Port = 6742;
    public int Fps = 60;
    public int Version;
    public float Brightness = 1;
    public bool StartMinimized;
    public string Updates = "Auto";                       // updates from GitHub releases: Auto (install by themselves), Ask, Off
    public string UpdatedTo = "";                         // the release tag last installed by the updater (never installed twice)
    public List<string> E131 = new();                     // E1.31 receivers: "host:start universe:LED count"
    public List<string> Wled = new();                     // WLED controllers, by IP address or host name
    public string HueBridge = "", HueUser = "";           // paired Philips Hue bridge (Settings › Philips Hue)
    public bool AutoCloseConflicts = true;                // close SignalRGB, FanControl… that fight over devices
    public bool Govee, Lifx;                              // find Govee / LIFX lights on the network (Settings › Add devices)
    public List<string> Nanoleaf = new();                 // paired Nanoleaf controllers: "host|token"
    public bool Icue, MysticLight, Aura, LogitechSdk;     // makers' SDK bridges (their app must run)
    public bool FanHubs;                                  // USB fan hubs and AIO coolers on the Cooling page (Settings)
    public bool GameMode = true;                          // full-screen game in front: hold GPU lights, read sensors less often
    public bool SteelSeries;                              // SteelSeries keyboard through SteelSeries GG (Settings)
    public bool Ram = true;                               // Kingston FURY RGB RAM over SMBus (only written once its SPD says it is one)
    public bool SteelSeriesAuto = true;                   // ... also on by itself while a SteelSeries keyboard is plugged in, until the user sets it
    public bool SteelSeriesUsb = true;                    // SteelSeries Apex Pro TKL straight over USB at full frame rate (GG then leaves it alone)
    public bool RazerUsb = true;                          // Razer devices GlowForge knows straight over USB (O11 Dynamic Razer Edition case)
    public List<string> Chroma = new();                   // Razer Chroma device kinds the user owns (keyboard, mouse…)
    public bool ChromaAuto = true;                        // ... also Chroma Link by itself while a Razer-made case (O11 Dynamic Razer Edition) is plugged in, until the user sets it
    public bool OrgbServer;                               // share devices with OpenRGB-protocol apps (Settings)
    public int OrgbServerPort = Engine.OrgbServer.DefaultPort;
    public bool ApiEnabled;                               // local HTTP API (Settings), off by default
    public int ApiPort = LocalApi.DefaultPort;
    public string ApiToken = "";
    public bool UseOpenRgb;
    // the OpenRGB address to connect to is the one GlowForge shares its own devices on
    [JsonIgnore] public bool OpenRgbIsUs => Port == OrgbServerPort && (Host is "127.0.0.1" or "::1" || "localhost".Equals(Host, StringComparison.OrdinalIgnoreCase));
    public int[] ArgbLeds = { 0, 0 };   // D_LED1/D_LED2 (and D_LED3 on IT5711 boards) LED counts, 0 = detect
    [JsonIgnore] public int CountingHeader = -1;   // header being counted on the Devices page: driven with CountMax LEDs
    public const int CountMax = 300;
    public string ActiveProfile = "Rainbow + Ripples";
    public Dictionary<string, DeviceLayout> Layouts = new();
    public Dictionary<string, FanSetting> Fans = new();   // fan header id -> setting (lock the AppConfig to change)
    public List<FanCurve> Curves = new();                 // shared fan curves (lock the AppConfig to change)
    public FanAutoSetting FanAuto = new();                // switch curves by itself: in a game, normally, away (lock the AppConfig)
    public List<string> Pinned = new();                   // sensor keys pinned on the Monitoring page
    public List<AutoRule> Rules = new();                  // automation, checked top to bottom
    public Playlist Playlist = new();
    public List<string> Favourites = new();               // effect ids starred on the Effects page
    public bool HeadsetLowWarn = true;                    // tray warning when the headset battery is low
    public List<LedZone> Zones = new();                   // named groups of LEDs, made by box-selecting on the canvas
    public List<Profile> Profiles = new();

    static readonly JsonSerializerOptions Opts = new() { IncludeFields = true, WriteIndented = true };
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "glowforge.json");

    // ---------------- settings file safety ----------------
    // A file that doesn't parse is never overwritten: it is kept as glowforge.broken-<time>.json and the newest
    // backup that parses is used. A backup is made once a day and before every version migration (backups\, 14 kept).
    // "Restore from a backup" puts the chosen file in glowforge.restore.json, which wins on the next start.

    public const int CurrentVersion = 3;
    public static string BackupDir => Path.Combine(AppContext.BaseDirectory, "backups");
    static string RestorePath => Path.Combine(AppContext.BaseDirectory, "glowforge.restore.json");
    public static string LoadProblem { get; private set; }   // shown to the user once the window is up

    static AppConfig Parse(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(file), Opts) : null; }
        catch { return null; }
    }

    public static IEnumerable<string> Backups() =>
        Directory.Exists(BackupDir) ? Directory.GetFiles(BackupDir, "glowforge-*.json").OrderByDescending(File.GetLastWriteTimeUtc) : Enumerable.Empty<string>();

    public static void Backup(string tag)
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            Directory.CreateDirectory(BackupDir);
            var dst = Path.Combine(BackupDir, $"glowforge-{tag}.json");
            if (!File.Exists(dst)) File.Copy(FilePath, dst);
            foreach (var old in Backups().Skip(14)) File.Delete(old);
        }
        catch { }
    }

    public static void ChooseRestore(string backup) => File.Copy(backup, RestorePath, true);

    public static AppConfig Load()
    {
        AppConfig c = null;
        if (File.Exists(RestorePath))
        {
            c = Parse(RestorePath);
            if (c != null) LoadProblem = "Settings were restored from the backup you picked.";
            try { File.Delete(RestorePath); } catch { }
        }
        if (c == null && File.Exists(FilePath))
        {
            c = Parse(FilePath);
            if (c == null)
            {
                var broken = Path.Combine(AppContext.BaseDirectory, $"glowforge.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                try { File.Copy(FilePath, broken, true); } catch { }
                foreach (var b in Backups()) if ((c = Parse(b)) != null) { LoadProblem = $"glowforge.json couldn't be read, so the backup from {File.GetLastWriteTime(b):d MMM HH:mm} is used. The unreadable file is kept as {Path.GetFileName(broken)}."; break; }
                LoadProblem ??= $"glowforge.json couldn't be read and there's no backup, so GlowForge starts with default settings. The unreadable file is kept as {Path.GetFileName(broken)}.";
            }
        }
        c ??= new AppConfig { Version = CurrentVersion };
        Repair(c);
        if (c.Version < CurrentVersion && File.Exists(FilePath)) Backup($"v{c.Version}-before-v{CurrentVersion}");
        if (c.Version < 1) { c.Fps = 60; c.Version = 1; }
        if (c.Version < 2) c.Version = 2;   // v2 (Dec 2026): rules, playlist, curves, API, WLED; all new fields default safely
        if (c.Version < 3) { FanAutoSetting.QuieterSilent(c); c.Version = 3; }
        if (c.Profiles.Count == 0) c.Profiles.AddRange(Defaults());
        foreach (var p in c.Profiles)
        {
            p.Name ??= "Profile";
            p.Layers = Layer.Clean(p.Layers);
            foreach (var l in p.Layers) l.Bind();
        }
        return c;
    }

    // A damaged or hand-edited file can hold null where the program expects a list, a text or a setting ("Zones": null)
    // and then couldn't start. Every such field gets its default back, and empty entries leave their list. Fields that
    // are null by default (a fan's calibration) may stay null.
    static void Repair(object o)
    {
        object fresh = null;
        foreach (var f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (f.FieldType.IsValueType || f.IsInitOnly || f.IsDefined(typeof(JsonIgnoreAttribute), false)) continue;
            var v = f.GetValue(o);
            if (v == null)
            {
                v = f.GetValue(fresh ??= Activator.CreateInstance(o.GetType()));
                if (v == null) continue;
                f.SetValue(o, v);
            }
            if (v is IDictionary d)
            {
                foreach (var k in d.Keys.Cast<object>().Where(k => d[k] == null).ToList()) d.Remove(k);
                foreach (var x in d.Values) if (Ours(x)) Repair(x); else if (x is IList inner) DropNulls(inner);
            }
            else if (v is IList l)
            {
                DropNulls(l);
                foreach (var x in l) if (Ours(x)) Repair(x);
            }
            else if (Ours(v)) Repair(v);
        }
        static bool Ours(object x) => x.GetType() is { IsClass: true } t && t.Assembly == typeof(AppConfig).Assembly;
        static void DropNulls(IList l) { if (!l.IsFixedSize) for (int i = l.Count - 1; i >= 0; i--) if (l[i] == null) l.RemoveAt(i); }
    }

    public void Save()
    {
        foreach (var p in Profiles) foreach (var l in p.Layers) l.Capture();
        Backup(DateTime.Now.ToString("yyyyMMdd"));
        var tmp = FilePath + ".tmp";
        // the fan thread adds a fan's calibration under this lock; without it a save at that moment failed
        string json;
        lock (this) json = JsonSerializer.Serialize(this, Opts);
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, true);
    }

    // Rules and the playlist refer to a profile by its name: a rename takes them along, a delete (to == null)
    // takes it off the playlist. Rules for a deleted profile stay, so the user can point them somewhere else.
    public void ProfileRenamed(string from, string to)
    {
        lock (this)
        {
            if (to != null) foreach (var r in Rules) if (r.Profile == from) r.Profile = to;
            int i = Playlist.Profiles.IndexOf(from);
            if (i < 0) return;
            if (to != null) Playlist.Profiles[i] = to; else Playlist.Profiles.RemoveAt(i);
        }
    }

    static IEnumerable<Profile> Defaults()
    {
        yield return new Profile
        {
            Name = "Rainbow + Ripples",
            Layers = { Layer.Make("rainbow"), Layer.Make("ripple") },
        };
        yield return new Profile
        {
            Name = "Music",
            Layers = { Layer.Make("aurora", ("glow", "0.15")), Layer.Make("spectrum"), Layer.Make("pulse", ("mode", "Flash"), ("sens", "1")) },
        };
        yield return new Profile { Name = "Screen Ambience", Layers = { Layer.Make("screen") } };
        yield return new Profile
        {
            Name = "Chill",
            Layers = { Layer.Make("aurora"), Layer.Make("twinkle", ("bg", "#000000"), ("density", "0.6")) },
        };
        yield return new Profile { Name = "Fire", Layers = { Layer.Make("fire"), Layer.Make("keyglow", ("color", "#FFFFFF")) } };
        yield return new Profile { Name = "Temperature", Layers = { Layer.Make("system", ("source", "GPU temperature")) } };
        yield return new Profile { Name = "Off", Layers = { Layer.Make("solid", ("color", "#000000")) } };
    }
}
