using System.Net.Http;
using System.Text;
using System.Text.Json;
using GlowForge.Engine;

namespace GlowForge.Drivers;

// SteelSeries keyboards through SteelSeries GG's local GameSense API (GG must be running; it writes its address to
// %PROGRAMDATA%\SteelSeries\SteelSeries Engine 3\coreProps.json). GlowForge registers as a GameSense app and binds
// one "bitmap" event to the keyboard's per-key zones: every frame is 132 colours, 6 rows of 22, the same grid on
// every SteelSeries per-key keyboard. Turned on in Settings › SteelSeries keyboard. A heartbeat keeps the app
// active; on close GlowForge removes itself and GG takes the lights back.
public sealed class SteelSeriesDriver : IRgbDriver
{
    public string Name => "SteelSeries GG";
    public bool AlwaysSend => true;
    const string Game = "GLOWFORGE", Event = "BITMAP";
    const int Rows = 6, Cols = 22;

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };
    string addr;
    RgbDevice dev;
    uint[] last;
    double nextSend, nextBeat;

    // where GG listens, or null when it isn't installed or running
    static string Address()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SteelSeries", "SteelSeries Engine 3", "coreProps.json");
            var test = Environment.GetEnvironmentVariable("GLOWFORGE_GAMESENSE");   // tests point this at a fake server
            if (!string.IsNullOrEmpty(test)) return test;
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.GetProperty("address").GetString();
        }
        catch { return null; }
    }

    void Post(string path, object body)
    {
        using var r = http.PostAsync($"http://{addr}/{path}", new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        if (!r.IsSuccessStatusCode) throw new IOException($"GameSense {path}: {(int)r.StatusCode} {r.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
    }

    // on because a SteelSeries keyboard is plugged in and the user hasn't set the switch (shown ticked in Settings)
    public static volatile bool AutoOn;

    static bool KeyboardPlugged()
    {
        try { return HidDevice.Enumerate(0x1038).Any(h => h.UsagePage == 1 && h.Usage == 6); }
        catch { return false; }
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        AutoOn = false;
        if (!cfg.SteelSeries)
        {
            if (!cfg.SteelSeriesAuto || !KeyboardPlugged() || SteelSeriesApexDriver.Active) return list;   // the USB driver has it
            AutoOn = true;
        }
        addr = Address();
        if (addr == null) { DevLog.Write("SteelSeries: GG not found (coreProps.json missing). Install SteelSeries GG to light the keyboard."); return list; }
        try
        {
            // 60 s without events before GG gives the lights back (the most it allows), so a short stall doesn't flicker
            Post("game_metadata", new { game = Game, game_display_name = "GlowForge", developer = "GlowForge", deinitialize_timer_length_ms = 60000 });
            Post("bind_game_event", new
            {
                game = Game,
                @event = Event,
                value_optional = true,
                handlers = new[] { new Dictionary<string, string> { ["device-type"] = "rgb-per-key-zones", ["mode"] = "bitmap" } },   // GameSense spells it with a hyphen
            });
        }
        catch (Exception ex) { DevLog.Write("SteelSeries: GG didn't accept GlowForge: " + ex.Message); addr = null; return list; }

        var d = new RgbDevice { Type = 5, Name = "SteelSeries keyboard (GG)", ShortName = "SteelSeries keyboard", Vendor = "SteelSeries", Location = "steelseries:keyboard", Port = "SteelSeries GG", Driver = this };
        var matrix = new uint[Rows * Cols];
        for (int i = 0; i < matrix.Length; i++) matrix[i] = (uint)i;
        d.Zones.Add(new Zone { Name = "Keys", Type = 2, Count = Rows * Cols, MatrixW = Cols, MatrixH = Rows, Matrix = matrix });
        for (int i = 0; i < Rows * Cols; i++) d.LedNames.Add($"Row {i / Cols + 1} key {i % Cols + 1}");
        d.PreferredSize = new SizeF(100, 28);
        d.Finish();
        dev = d;
        last = null;
        list.Add(d);
        DevLog.Write("SteelSeries: registered with GG at " + addr);
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (addr == null || d != dev) return false;
        double now = DriverHelp.NowMs();
        bool same = last != null && colors.AsSpan().SequenceEqual(last);
        if (same && now < nextBeat) return false;
        if (now < nextSend) return false;   // GG takes ~30 bitmap frames a second (the USB driver does 60)
        try
        {
            if (same) Post("game_heartbeat", new { game = Game });
            else
            {
                var bitmap = new int[Rows * Cols][];
                for (int i = 0; i < bitmap.Length; i++)
                {
                    uint c = i < colors.Length ? colors[i] : 0;
                    bitmap[i] = new int[] { DriverHelp.R(c), DriverHelp.G(c), DriverHelp.B(c) };
                }
                Post("game_event", new { game = Game, @event = Event, data = new { value = 0, frame = new { bitmap } } });
                last = (uint[])colors.Clone();
            }
        }
        catch (HttpRequestException ex) { throw new IOException("SteelSeries GG stopped answering", ex); }
        catch (TaskCanceledException ex) { throw new IOException("SteelSeries GG stopped answering", ex); }
        nextSend = now + 32;
        nextBeat = now + 10000;
        return true;
    }

    public void Close()
    {
        if (addr != null) try { Post("remove_game", new { game = Game }); } catch { }
        addr = null;
        dev = null;
    }
}
