using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace GlowForge.Engine;

// What a game tells us right now, through its official local API.
public sealed class GameState
{
    public string Game = "";          // "CS2", "League of Legends", "" = none
    public float Health = 1;          // 0..1
    public float Armor;               // 0..1
    public float Flash;               // 0..1, blinded by a flashbang
    public float Burning;             // 0..1
    public bool Alive = true;
    public string Team = "";          // CS2: CT or T
    public string Round = "";         // CS2: freezetime, live, over
    public string Bomb = "";          // CS2: planted, exploded, defused
    public long BombPlantedAt;        // TickCount64 when the bomb was planted
    public int Kills;                 // round kills (CS2) or total kills (League)
    public long KillAt;               // TickCount64 of the last kill
    public long Updated;              // TickCount64 of the last data

    public GameState Copy() => (GameState)MemberwiseClone();
    public void CopyFrom(GameState s)
    {
        Game = s.Game; Health = s.Health; Armor = s.Armor; Flash = s.Flash; Burning = s.Burning; Alive = s.Alive;
        Team = s.Team; Round = s.Round; Bomb = s.Bomb; BombPlantedAt = s.BombPlantedAt; Kills = s.Kills; KillAt = s.KillAt; Updated = s.Updated;
    }
}

// CS2 Game State Integration (the game POSTs JSON to a local address set in a cfg file) and the
// League of Legends Live Client Data API (https://127.0.0.1:2999 while a match runs). Both are read-only, official,
// and work without admin. Started only while an effect uses them.
public sealed class GameInput : IDisposable
{
    public const int Cs2Port = 3127;
    const string Token = "glowforge";
    readonly object l = new();
    GameState state = new();
    TcpListener cs2;
    Thread cs2Thread, lolThread;
    volatile bool run;
    long wantUntil;

    public static GameInput Shared { get; } = new();
    static readonly GameState Empty = new();

    public void Want()
    {
        wantUntil = Environment.TickCount64 + 5000;
        if (run) return;
        run = true;
        cs2Thread = new Thread(Cs2Loop) { IsBackground = true, Name = "GlowForge CS2 GSI" };
        cs2Thread.Start();
        lolThread = new Thread(() => Survive.Run("League", () => run, LolLoop)) { IsBackground = true, Name = "GlowForge League" };
        lolThread.Start();
    }

    public void Snapshot(GameState into)
    {
        GameState s;
        lock (l) s = state;
        // nothing for 30 s (CS2 sends a heartbeat every 10 s): the game is closed
        bool stale = Environment.TickCount64 - s.Updated > 30000;
        into.CopyFrom(stale ? Empty : s);
    }

    // ---------------- CS2 ----------------

    void Cs2Loop()
    {
        try
        {
            cs2 = new TcpListener(IPAddress.Loopback, Cs2Port);
            cs2.Start();
        }
        catch { return; }   // port taken: another copy or app
        while (run)
        {
            if (Environment.TickCount64 > wantUntil) { Thread.Sleep(500); continue; }
            try
            {
                if (!cs2.Pending()) { Thread.Sleep(20); continue; }
                using var c = cs2.AcceptTcpClient();
                c.ReceiveTimeout = 2000;
                var body = ReadPost(c.GetStream());
                var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                c.GetStream().Write(ok);
                if (body != null) ParseCs2(body);
            }
            catch { }
        }
    }

    static string ReadPost(NetworkStream s)
    {
        var buf = new byte[256 * 1024];
        int n = 0, head = -1, len = 0;
        while (n < buf.Length)
        {
            int r = s.Read(buf, n, buf.Length - n);
            if (r <= 0) break;
            n += r;
            if (head < 0)
            {
                var text = Encoding.ASCII.GetString(buf, 0, n);
                head = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (head >= 0)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(text[..head], @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    len = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                    head += 4;
                }
            }
            if (head >= 0 && n - head >= len) break;
        }
        return head < 0 ? null : Encoding.UTF8.GetString(buf, head, Math.Max(0, n - head));
    }

    public void ParseCs2(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (!(r.TryGetProperty("auth", out var auth) && auth.TryGetProperty("token", out var tok) && tok.GetString() == Token)) return;
        var s = Current().Copy();
        long now = Environment.TickCount64;
        if (r.TryGetProperty("provider", out var prov) && prov.TryGetProperty("appid", out var app) && app.TryGetInt32(out int appId) && appId == 570)
        {
            ParseDota(r, s, now);
            lock (l) state = s;
            return;
        }
        s.Game = "CS2";
        s.Updated = now;
        // the player shown is ourselves only when steamids match; spectating someone else is fine too
        if (r.TryGetProperty("player", out var p))
        {
            if (p.TryGetProperty("team", out var team)) s.Team = team.GetString() ?? "";
            if (p.TryGetProperty("state", out var st))
            {
                float hp = Num(st, "health", 100);
                s.Health = hp / 100f;
                s.Alive = hp > 0;
                s.Armor = Num(st, "armor", 0) / 100f;
                s.Flash = Num(st, "flashed", 0) / 255f;
                s.Burning = Num(st, "burning", 0) / 255f;
                int kills = (int)Num(st, "round_kills", 0);
                if (kills > s.Kills) s.KillAt = now;
                s.Kills = kills;
            }
        }
        if (r.TryGetProperty("round", out var round))
        {
            if (round.TryGetProperty("phase", out var ph)) s.Round = ph.GetString() ?? "";
            string bomb = round.TryGetProperty("bomb", out var b) ? b.GetString() ?? "" : "";
            if (bomb == "planted" && s.Bomb != "planted") s.BombPlantedAt = now;
            s.Bomb = bomb;
        }
        lock (l) state = s;
    }

    // Dota 2 sends the same kind of POST (provider.appid 570): hero health, alive, team, kills.
    static void ParseDota(JsonElement r, GameState s, long now)
    {
        s.Game = "Dota 2";
        s.Updated = now;
        s.Bomb = ""; s.Flash = 0; s.Burning = 0;
        if (r.TryGetProperty("hero", out var h))
        {
            if (h.TryGetProperty("alive", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False) s.Alive = a.GetBoolean();
            s.Health = Num(h, "health_percent", 100) / 100f;
            s.Armor = Num(h, "mana_percent", 0) / 100f;
        }
        if (r.TryGetProperty("player", out var p))
        {
            if (p.TryGetProperty("team_name", out var t)) s.Team = t.GetString() ?? "";
            int k = (int)Num(p, "kills", s.Kills);
            if (k > s.Kills) s.KillAt = now;
            s.Kills = k;
        }
        if (r.TryGetProperty("map", out var m) && m.TryGetProperty("game_state", out var gs)) s.Round = gs.GetString() ?? "";
    }

    static float Num(JsonElement e, string name, float dflt) => e.TryGetProperty(name, out var v) && v.TryGetSingle(out var f) ? f : dflt;
    GameState Current() { lock (l) return state; }

    // Where CS2's cfg folder is: Steam's library list, then each library's game folder.
    public static string Cs2CfgFolder() => GameFolder(Path.Combine("Counter-Strike Global Offensive", "game", "csgo", "cfg"));
    public static string DotaCfgFolder() => GameFolder(Path.Combine("dota 2 beta", "game", "dota", "cfg"));

    static string GameFolder(string sub)
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (steam == null) return null;
        var libs = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var cfg = Path.Combine(lib, "steamapps", "common", sub);
            if (Directory.Exists(cfg)) return cfg;
        }
        return null;
    }

    public static string Cs2CfgFile => Cs2CfgFolder() is { } d ? Path.Combine(d, "gamestate_integration_glowforge.cfg") : null;
    public static string DotaCfgFile => DotaCfgFolder() is { } d ? Path.Combine(d, "gamestate_integration", "gamestate_integration_glowforge.cfg") : null;

    // Writes the cfg files that tell CS2 and Dota 2 to send their state here. Returns a message for the user.
    public static string SetUpGames()
    {
        var done = new List<string>();
        if (Cs2CfgFile is { } cs) { File.WriteAllText(cs, Cfg(cs2: true)); done.Add("CS2"); }
        if (DotaCfgFile is { } dota)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dota)!);
            File.WriteAllText(dota, Cfg(cs2: false));
            done.Add("Dota 2");
        }
        if (done.Count == 0) return "Neither CS2 nor Dota 2 was found in your Steam libraries.";
        var msg = $"{string.Join(" and ", done)} {(done.Count == 1 ? "is" : "are")} set up. Restart the game if it's running; the Game Events effect reacts from the next match.";
        if (done.Contains("Dota 2")) msg += " Dota 2 also needs -gamestateintegration in its Steam launch options.";
        return msg;
    }

    public static bool GamesSetUp => Cs2CfgFile is { } a && File.Exists(a) || DotaCfgFile is { } b && File.Exists(b);

    static string Cfg(bool cs2) => cs2 ? $$"""
            "GlowForge"
            {
                "uri"       "http://127.0.0.1:{{Cs2Port}}"
                "timeout"   "1.0"
                "buffer"    "0.0"
                "throttle"  "0.05"
                "heartbeat" "10.0"
                "auth"      { "token" "{{Token}}" }
                "data"
                {
                    "provider"     "1"
                    "map"          "1"
                    "round"        "1"
                    "player_id"    "1"
                    "player_state" "1"
                }
            }
            """ : $$"""
            "GlowForge"
            {
                "uri"       "http://127.0.0.1:{{Cs2Port}}"
                "timeout"   "1.0"
                "buffer"    "0.0"
                "throttle"  "0.05"
                "heartbeat" "10.0"
                "auth"      { "token" "{{Token}}" }
                "data"
                {
                    "provider" "1"
                    "map"      "1"
                    "player"   "1"
                    "hero"     "1"
                }
            }
            """;

    // ---------------- League of Legends ----------------

    void LolLoop()
    {
        // the API uses a self-signed certificate; it's only accepted for this one local address
        using var http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (req, _, _, _) => req.RequestUri is { Host: "127.0.0.1", Port: 2999 },
        }) { Timeout = TimeSpan.FromSeconds(1) };
        while (run)
        {
            if (Environment.TickCount64 > wantUntil || !Running("League of Legends")) { Thread.Sleep(2000); continue; }
            try
            {
                var json = http.GetStringAsync("https://127.0.0.1:2999/liveclientdata/allgamedata").GetAwaiter().GetResult();
                ParseLol(json);
            }
            catch { }
            Thread.Sleep(250);
        }
    }

    // the Process objects hold handles: released at once instead of waiting for the GC (this runs 4 times a second)
    static bool Running(string name)
    {
        var ps = Process.GetProcessesByName(name);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    public void ParseLol(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var s = Current().Copy();
        long now = Environment.TickCount64;
        s.Game = "League of Legends";
        s.Updated = now;
        if (r.TryGetProperty("activePlayer", out var ap) && ap.TryGetProperty("championStats", out var cs))
        {
            float hp = Num(cs, "currentHealth", 1), max = Math.Max(1, Num(cs, "maxHealth", 1));
            s.Health = Math.Clamp(hp / max, 0, 1);
            s.Alive = hp > 0;
            string me = ap.TryGetProperty("riotIdGameName", out var n) ? n.GetString() : ap.TryGetProperty("summonerName", out var n2) ? n2.GetString() : null;
            if (me != null && r.TryGetProperty("allPlayers", out var all))
                foreach (var pl in all.EnumerateArray())
                {
                    string name = pl.TryGetProperty("riotIdGameName", out var a) ? a.GetString() : pl.TryGetProperty("summonerName", out var b) ? b.GetString() : null;
                    if (name != me) continue;
                    if (pl.TryGetProperty("team", out var t)) s.Team = t.GetString() ?? "";
                    if (pl.TryGetProperty("scores", out var sc))
                    {
                        int k = (int)Num(sc, "kills", 0);
                        if (k > s.Kills) s.KillAt = now;
                        s.Kills = k;
                    }
                }
        }
        lock (l) state = s;
    }

    public void Dispose()
    {
        run = false;
        try { cs2?.Stop(); } catch { }
    }
}
