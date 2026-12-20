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
            if (Values.TryGetValue(p.Key, out var v)) p.Load(v);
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
    public List<string> Wled = new();                     // WLED controllers, by IP address or host name
    public bool ApiEnabled;                               // local HTTP API (Settings), off by default
    public int ApiPort = LocalApi.DefaultPort;
    public string ApiToken = "";
    public bool UseOpenRgb;
    public int[] ArgbLeds = { 0, 0 };   // D_LED1/D_LED2 LED counts, 0 = detect
    public string ActiveProfile = "Rainbow + Ripples";
    public Dictionary<string, DeviceLayout> Layouts = new();
    public Dictionary<string, FanSetting> Fans = new();   // fan header id -> setting (lock the AppConfig to change)
    public List<FanCurve> Curves = new();
    public List<string> Pinned = new();
    public List<AutoRule> Rules = new();                  // automation, checked top to bottom
    public Playlist Playlist = new();                   // sensor keys pinned on the Monitoring page                 // shared fan curves (lock the AppConfig to change)
    public List<string> Favourites = new();               // effect ids starred on the Effects page
    public List<LedZone> Zones = new();                   // named groups of LEDs, made by box-selecting on the canvas
    public List<Profile> Profiles = new();

    static readonly JsonSerializerOptions Opts = new() { IncludeFields = true, WriteIndented = true };
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "glowforge.json");

    public static AppConfig Load()
    {
        AppConfig c = null;
        try { if (File.Exists(FilePath)) c = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Opts); }
        catch { }
        c ??= new AppConfig();
        if (c.Version < 1) { c.Fps = 60; c.Version = 1; }
        if (c.Profiles.Count == 0) c.Profiles.AddRange(Defaults());
        foreach (var p in c.Profiles) foreach (var l in p.Layers) l.Bind();
        return c;
    }

    public void Save()
    {
        foreach (var p in Profiles) foreach (var l in p.Layers) l.Capture();
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, FilePath, true);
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
