using System.Net.Http;
using System.Text;
using System.Text.Json;
using GlowForge.Engine;

namespace GlowForge.Drivers;

// Philips Hue lights through the bridge's local REST API (v1). Paired once in Settings › Philips Hue (the user
// presses the bridge's link button); every colour light becomes a one-LED device. The bridge takes about
// 10 light commands a second, so the driver keeps the wanted colour of each light and sends at most one
// command every 100 ms, to the light that changed longest ago, with a 100 ms fade so steps look smooth.
// (The Entertainment API streams faster but needs DTLS; not used.)
public sealed class HueDriver : IRgbDriver
{
    public string Name => "Philips Hue";
    public bool AlwaysSend => true;

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(3) };
    sealed class Light { public string Id; public uint Want, Sent = 0xFFFFFFFF; public long ChangedAt; }
    readonly Dictionary<RgbDevice, Light> lights = new();
    string baseUrl;
    long nextSend;
    Task inFlight = Task.CompletedTask;

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (string.IsNullOrWhiteSpace(cfg.HueBridge) || string.IsNullOrWhiteSpace(cfg.HueUser)) return list;
        baseUrl = $"http://{cfg.HueBridge}/api/{cfg.HueUser}";
        string json;
        try { json = http.GetStringAsync(baseUrl + "/lights").GetAwaiter().GetResult(); }
        catch (Exception ex) { DevLog.Write("Hue: bridge not reachable: " + ex.Message); return list; }
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) { DevLog.Write("Hue: the bridge refused the saved pairing; pair again in Settings"); return list; }
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var l = p.Value;
            // colour lights only: white-only bulbs have no "xy"
            if (!l.TryGetProperty("state", out var st) || !st.TryGetProperty("xy", out _)) continue;
            string name = l.TryGetProperty("name", out var n) ? n.GetString() : "Hue light " + p.Name;
            var d = new RgbDevice { Type = 11, Name = name + " (Hue)", ShortName = name, Vendor = "Philips Hue", Location = "hue:" + p.Name, Port = cfg.HueBridge, Driver = this };
            d.Zones.Add(new Zone { Name = "Light", Count = 1 });
            d.LedNames.Add("Light");
            d.PreferredSize = new SizeF(10, 10);
            d.Finish();
            lock (lights) lights[d] = new Light { Id = p.Name };
            list.Add(d);
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (colors.Length == 0) return false;
        lock (lights)
        {
            if (!lights.TryGetValue(d, out var l)) return false;
            if (l.Want != colors[0]) { l.Want = colors[0]; l.ChangedAt = Environment.TickCount64; }
            return l.Want != l.Sent;   // still to send: the worker then calls Flush, which sends
        }
    }

    public void Flush()
    {
        long now = Environment.TickCount64;
        if (now < nextSend || !inFlight.IsCompleted || baseUrl == null) return;
        Light pick = null;
        lock (lights)
            foreach (var l in lights.Values)
                if (l.Want != l.Sent && (pick == null || l.ChangedAt < pick.ChangedAt)) pick = l;
        if (pick == null) return;
        nextSend = now + 100;
        uint c = pick.Want;
        pick.Sent = c;
        string body = Body(c);
        string url = $"{baseUrl}/lights/{pick.Id}/state";
        // sent in the background, one at a time: a slow bridge never holds up the lighting thread
        inFlight = Task.Run(async () =>
        {
            try { using var r = await http.PutAsync(url, new StringContent(body, Encoding.UTF8, "application/json")); }
            catch { pick.Sent = 0xFFFFFFFF; }   // try again next time
        });
    }

    // Every light still waiting for its colour gets it now (the "off" at exit), still one at a time.
    public void Drain(int ms)
    {
        long until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            bool waiting;
            lock (lights) waiting = lights.Values.Any(l => l.Want != l.Sent);
            if (!waiting && inFlight.IsCompleted) return;   // a failed command sets Sent back, so it counts as waiting again
            Flush();
            Thread.Sleep(10);
        }
    }

    // sRGB -> CIE xy (Philips' wide-gamut formula) and brightness; black turns the light off
    static string Body(uint c)
    {
        float r = DriverHelp.R(c) / 255f, g = DriverHelp.G(c) / 255f, b = DriverHelp.B(c) / 255f;
        float max = MathF.Max(r, MathF.Max(g, b));
        if (max < 0.02f) return "{\"on\":false,\"transitiontime\":1}";
        static float Lin(float v) => v > 0.04045f ? MathF.Pow((v + 0.055f) / 1.055f, 2.4f) : v / 12.92f;
        float R = Lin(r), G = Lin(g), B = Lin(b);
        float X = R * 0.664511f + G * 0.154324f + B * 0.162028f;
        float Y = R * 0.283881f + G * 0.668433f + B * 0.047685f;
        float Z = R * 0.000088f + G * 0.072310f + B * 0.986039f;
        float s = X + Y + Z;
        float x = s > 0 ? X / s : 0.3227f, y = s > 0 ? Y / s : 0.329f;
        int bri = Math.Clamp((int)MathF.Round(max * 254), 1, 254);
        return FormattableString.Invariant($"{{\"on\":true,\"xy\":[{x:0.####},{y:0.####}],\"bri\":{bri},\"transitiontime\":1}}");
    }

    public void Close()
    {
        lock (lights) lights.Clear();
        baseUrl = null;
    }

    // ---------------- pairing (Settings › Philips Hue) ----------------

    // Bridges on this network, from Philips' discovery service (the bridge reports its local address there).
    public static async Task<List<string>> FindBridges()
    {
        try
        {
            var json = await http.GetStringAsync("https://discovery.meethue.com/");
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(e => e.GetProperty("internalipaddress").GetString()).Where(s => !string.IsNullOrEmpty(s)).ToList();
        }
        catch { return new List<string>(); }
    }

    // Asks the bridge for a user name; works only within 30 s of the link button being pressed. Tries for `seconds`.
    public static async Task<(string user, string error)> Pair(string bridge, int seconds)
    {
        string last = "no answer from the bridge";
        for (int i = 0; i < seconds; i++)
        {
            try
            {
                using var r = await http.PostAsync($"http://{bridge}/api", new StringContent("{\"devicetype\":\"glowforge#pc\"}", Encoding.UTF8, "application/json"));
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                var first = doc.RootElement[0];
                if (first.TryGetProperty("success", out var ok)) return (ok.GetProperty("username").GetString(), null);
                if (first.TryGetProperty("error", out var err)) last = err.GetProperty("description").GetString();
            }
            catch (Exception ex) { last = ex.Message; }
            await Task.Delay(1000);
        }
        return (null, last);
    }
}
