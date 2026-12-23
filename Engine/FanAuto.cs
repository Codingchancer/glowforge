using System.Runtime.InteropServices;
using System.Text;

namespace GlowForge.Engine;

// Settings: which shared curve the fans follow in a game, normally and while nobody is at the PC.
public sealed class FanAutoSetting
{
    public bool Enabled;
    public string Game = "", Normal = "", Away = "";   // curve ids from AppConfig.Curves
    public float AwayMinutes = 5;
    public float GameLoad = 50;                        // % GPU or CPU a game must use to get its curve; 0 = every game
    public string Apps = "";                           // more programs that count as games (exe names, comma separated)

    // Clearly quieter than Balanced (45:30, 60:45) while the PC does nothing: an idle CPU is often at 50-55 °C.
    public const string SilentPoints = "55:20, 65:35, 75:50, 82:75, 88:100";
    // Until Dec 2026. With the fans' own 30 % limit it came out within a few percent of Balanced at idle.
    const string OldSilentPoints = "50:25, 65:35, 75:50, 82:75, 88:100";

    public static void QuieterSilent(AppConfig cfg)
    {
        foreach (var c in cfg.Curves) if (c.Name == "Silent" && c.Points == OldSilentPoints) c.Points = SilentPoints;
        foreach (var f in cfg.Fans.Values) f.LowerDefaultMin();
    }

    // A curve that follows another fan can't be used here: that fan may follow this very choice, and the two would
    // hold each other at one speed whatever the temperature does.
    public static bool Usable(string id, IReadOnlyList<FanCurve> curves) => Usable(id, curves, new());

    static bool Usable(string id, IReadOnlyList<FanCurve> curves, HashSet<string> seen)
    {
        if (!seen.Add(id ?? "")) return true;
        var c = curves.FirstOrDefault(x => x.Id == id);
        return c != null && c.Kind != "Sync" && (c.Kind != "Mix" || c.Inputs.All(i => curves.All(x => x.Id != i) || Usable(i, curves, seen)));
    }

    // Turning it on: picks the curves called Performance, Balanced and Silent, and adds the ones that don't exist.
    public void FillIn(List<FanCurve> curves)
    {
        string Pick(string id, string name, string points, float down, float response)
        {
            if (Usable(id, curves)) return id;
            var c = curves.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && Usable(x.Id, curves));
            if (c == null) curves.Add(c = new FanCurve { Name = name, Sensor = FanService.MaxKey, Points = points, HystDown = down, Response = response });
            return c.Id;
        }
        Away = Pick(Away, "Silent", SilentPoints, 4, 4);
        Normal = Pick(Normal, "Balanced", "45:30, 60:45, 70:60, 80:85, 85:100", 3, 2);
        Game = Pick(Game, "Performance", "40:45, 55:60, 65:75, 75:90, 80:100", 3, 1);
    }
}

public enum FanSpot { Normal, Game, Away }

// Decides between game, normal and away. No Windows calls in Step, so tests can drive it.
public sealed class FanAuto
{
    public const int LeaveMs = 15000;     // a quick alt-tab doesn't change the fans
    public FanSpot Spot { get; private set; }
    public string GameName { get; private set; }
    long lastGame;
    IntPtr gameWindow;

    // game: a game is in front. open: its window still exists. beside: it shows on another monitor than the app in front.
    public FanSpot Step(bool game, bool open, bool beside, double idleSeconds, float awayMinutes, long now)
    {
        if (game || (Spot == FanSpot.Game && open && beside)) { lastGame = now; return Spot = FanSpot.Game; }
        if (Spot == FanSpot.Game && open && now - lastGame < LeaveMs) return Spot;
        // a game in front wins over "away": a gamepad doesn't count as input in Windows
        return Spot = idleSeconds >= Math.Max(1, awayMinutes) * 60 ? FanSpot.Away : FanSpot.Normal;
    }

    public bool Heavy { get; private set; }
    float load = float.NaN;               // busier of GPU and CPU, averaged over about 10 s
    long loadAt, lightSince;
    public const int LightMs = 60000;     // a menu or loading screen doesn't end a heavy game

    // Is the PC working hard? On when the average reaches the limit; off after a minute well below it.
    // No reading counts as heavy: the louder curve is the safe guess.
    public bool StepLoad(float? now, float limit, long at)
    {
        if (limit <= 0 || now is not float v) { lightSince = 0; return Heavy = true; }
        float dt = Math.Clamp((at - loadAt) / 1000f, 0, 10);
        load = float.IsNaN(load) ? v : load + (v - load) * (1 - MathF.Exp(-dt / 10));
        loadAt = at;
        if (load >= limit) { lightSince = 0; return Heavy = true; }
        if (!Heavy) return false;
        if (load >= limit * 0.7f) { lightSince = 0; return true; }
        if (lightSince == 0) lightSince = at;
        if (at - lightSince >= LightMs) { Heavy = false; lightSince = 0; }
        return Heavy;
    }

    // A light game gets the normal curve, also while nobody touches the PC: a game left farming keeps the GPU and CPU
    // warm, so the quiet away curve has to wait until no game is running, in front or behind other windows.
    public static FanSpot Decide(FanSpot spot, bool heavy, bool gameRunning) =>
        spot == FanSpot.Game ? (heavy ? spot : FanSpot.Normal) : spot == FanSpot.Away && gameRunning ? FanSpot.Normal : spot;

    public bool GameRunning { get; private set; }   // the last game's window still exists

    public void Reset() { Spot = FanSpot.Normal; GameName = null; gameWindow = IntPtr.Zero; GameRunning = false; lastGame = 0; Heavy = false; load = float.NaN; lightSince = 0; }

    // busiest: the higher of the GPU's and CPU's load in %, null when neither can be read
    public FanSpot Update(FanAutoSetting s, float? busiest, long now)
    {
        var h = GetForegroundWindow();
        bool game = GameIn(h, s.Apps, out var name);
        if (game) { gameWindow = h; GameName = name; }
        bool open = gameWindow != IntPtr.Zero && IsWindow(gameWindow) && IsWindowVisible(gameWindow);
        GameRunning = open;
        bool beside = open && !IsIconic(gameWindow) && h != IntPtr.Zero && MonitorFromWindow(h, 2) != MonitorFromWindow(gameWindow, 2);
        double idle = Automation.IdleSeconds();
        return Decide(Step(game, open, beside, idle, s.AwayMinutes, now), StepLoad(busiest, s.GameLoad, now), GameRunning);
    }

    static bool GameIn(IntPtr h, string extra, out string name)
    {
        name = null;
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        var path = PathOf(pid);
        name = path != null ? Path.GetFileNameWithoutExtension(path) : Foreground.ExeName();
        if (name == null) return false;
        var cls = new StringBuilder(64);
        GetClassName(h, cls, cls.Capacity);
        return IsGame(name, path, cls.ToString(), extra, Automation.FullscreenInFront);
    }

    // Folders that hold games; a game from there counts in a window too
    static readonly string[] Folders = { @"\steamapps\common\", @"\XboxGames\", @"\Epic Games\", @"\Riot Games\", @"\GOG Games\", @"\EA Games\", @"\Ubisoft Game Launcher\games\", @"\Grinding Gear Games\" };
    // Full screen, or in those folders, but not a game: browsers, video players, launchers, tools
    static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "zen", "arc", "librewolf", "waterfox", "thorium",
        "vlc", "mpv", "mpvnet", "mpc-hc64", "mpc-hc", "mpc-be64", "PotPlayerMini64", "PotPlayer64", "kodi", "Plex", "Plex HTPC", "stremio", "stremio-shell-ng", "jellyfin", "JellyfinMediaPlayer", "Spotify", "Netflix",
        "Microsoft.Media.Player", "Video.UI", "Photos", "ApplicationFrameHost", "WWAHost", "POWERPNT", "Acrobat", "SumatraPDF",
        "Code", "Cursor", "devenv", "WindowsTerminal", "Discord", "claude", "ScreenClippingHost", "SnippingTool", "mstsc", "TeamViewer", "AnyDesk", "StarDesk", "parsecd", "vmware", "VirtualBoxVM",
        "steam", "steamwebhelper", "wallpaper32", "wallpaper64", "ui32", "LosslessScaling", "blender", "obs64", "Aseprite",
        "EpicGamesLauncher", "EpicWebHelper", "UnrealEditor", "RiotClientServices", "RiotClientUx", "RiotClientUxRender", "Riot Client", "LeagueClientUx", "LeagueClientUxRender",
        "explorer", "LockApp", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost",
    };

    public static bool IsGame(string exe, string path, string windowClass, string extra, Func<bool> fullscreen)
    {
        if (string.IsNullOrEmpty(exe)) return false;
        if (Automation.Names(extra).Contains(exe)) return true;      // the user's own list wins over ours
        if (NotGames.Contains(exe)) return false;
        if (exe.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase)) return true;
        // Minecraft runs as plain Java; its window class tells it from other Java programs
        if (exe.ToLowerInvariant() is "javaw" or "java" && windowClass is "GLFW30" or "LWJGL") return true;
        if (path != null && Folders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase))) return true;
        return fullscreen();
    }

    static string PathOf(uint pid)
    {
        IntPtr p = OpenProcess(0x1000, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int n = sb.Capacity;
            return QueryFullProcessImageName(p, 0, sb, ref n) ? sb.ToString() : null;
        }
        finally { CloseHandle(p); }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr p, uint flags, StringBuilder name, ref int size);
}
