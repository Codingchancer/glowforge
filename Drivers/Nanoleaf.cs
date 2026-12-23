using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Nanoleaf panels (Shapes, Canvas, Elements, Lines, Light Panels) through Nanoleaf's official OpenAPI on port 16021.
// Pairing: hold the controller's power button for 5–7 s, then POST /api/v1/new returns a token (Settings › Nanoleaf).
// Each panel is one LED, placed where it really is (the layout comes from the panels). Colours stream over UDP
// port 60222 in "extControl v2" mode, one packet for all panels, at most every 50 ms and only when they change.
public sealed class NanoleafDriver : IRgbDriver
{
    public string Name => "Nanoleaf";
    public bool AlwaysSend => true;
    const int ApiPort = 16021, StreamPort = 60222, GapMs = 50;
    // controllers, connectors and power plugs have no light of their own
    static readonly HashSet<int> NoLight = new() { 1, 3, 4, 12, 16, 19, 20 };

    sealed class Panels { public IPEndPoint Ep; public ushort[] Ids; public uint[] Last; public long NextAt; }
    readonly Dictionary<RgbDevice, Panels> devs = new();
    readonly UdpClient udp = new();

    public static IEnumerable<(string host, string token)> Parse(IEnumerable<string> entries)
    {
        foreach (var e in entries)
        {
            var p = e.Split('|');
            if (p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0) yield return (p[0].Trim(), p[1].Trim());
        }
    }

    // Hold the power button 5–7 s first (the LEDs flash); this asks for a token for up to `seconds`.
    public static async Task<(string token, string error)> Pair(string host, int seconds)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        string err = "no answer";
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            try
            {
                var r = await http.PostAsync($"http://{host}:{ApiPort}/api/v1/new", new StringContent(""));
                if (r.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                    return (doc.RootElement.GetProperty("auth_token").GetString(), null);
                }
                err = r.StatusCode == HttpStatusCode.Forbidden ? "the power button wasn't held long enough" : $"HTTP {(int)r.StatusCode}";
            }
            catch (Exception ex) { err = ex.Message; }
            await Task.Delay(1500);
        }
        return (null, err);
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        var entries = Parse(cfg.Nanoleaf).ToList();
        if (entries.Count == 0) return list;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        foreach (var (host, token) in entries)
        {
            try
            {
                var json = http.GetStringAsync($"http://{host}:{ApiPort}/api/v1/{token}/").GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                string name = root.TryGetProperty("name", out var n) ? n.GetString() : "Nanoleaf";
                var ids = new List<ushort>();
                var pts = new List<PointF>();
                foreach (var p in root.GetProperty("panelLayout").GetProperty("layout").GetProperty("positionData").EnumerateArray())
                {
                    int shape = p.TryGetProperty("shapeType", out var st) ? st.GetInt32() : 0;
                    if (NoLight.Contains(shape)) continue;
                    ids.Add((ushort)p.GetProperty("panelId").GetInt32());
                    pts.Add(new PointF(p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle()));
                }
                if (ids.Count == 0) continue;

                // stream mode: the panels show what arrives on UDP 60222 until another effect is picked
                var body = "{\"write\":{\"command\":\"display\",\"animType\":\"extControl\",\"extControlVersion\":\"v2\"}}";
                var put = http.PutAsync($"http://{host}:{ApiPort}/api/v1/{token}/effects", new StringContent(body, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                if (!put.IsSuccessStatusCode) { DevLog.Write($"Nanoleaf {host}: stream mode refused (HTTP {(int)put.StatusCode})"); continue; }

                // panel coordinates have y going up: flip, and fit into 0..1 keeping the shape
                float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
                float span = Math.Max(1, Math.Max(maxX - minX, maxY - minY));
                var pos = pts.Select(p => new PointF(0.5f + (p.X - (minX + maxX) / 2) / span * 0.9f, 0.5f - (p.Y - (minY + maxY) / 2) / span * 0.9f)).ToArray();

                var ip = Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);
                var d = new RgbDevice { Type = 11, Name = name + " (Nanoleaf)", ShortName = name, Vendor = "Nanoleaf", Location = "nanoleaf:" + host, Port = host, Driver = this, CustomPos = pos };
                d.Zones.Add(new Zone { Name = "Panels", Count = ids.Count });
                for (int i = 0; i < ids.Count; i++) d.LedNames.Add($"Panel {ids[i]}");
                float aspect = Math.Max(0.3f, (maxX - minX + 1) / Math.Max(1, maxY - minY + 1));
                d.PreferredSize = aspect >= 1 ? new SizeF(40, Math.Max(10, 40 / aspect)) : new SizeF(Math.Max(10, 40 * aspect), 40);
                d.Finish();
                lock (devs) devs[d] = new Panels { Ep = new IPEndPoint(ip, StreamPort), Ids = ids.ToArray() };
                list.Add(d);
            }
            catch (Exception ex) { DevLog.Write($"Nanoleaf {host}: {ex.Message}"); }
        }
        return list;
    }

    // exit or sleep: the last colour (black) must go out at once, even right after another one, or the light stays on
    public void ResetThrottle() { lock (devs) foreach (var p in devs.Values) { p.NextAt = 0; p.Last = null; } }

    public bool Send(RgbDevice d, uint[] colors)
    {
        Panels p;
        lock (devs) if (!devs.TryGetValue(d, out p)) return false;
        long now = Environment.TickCount64;
        if (now < p.NextAt || (p.Last != null && colors.AsSpan().SequenceEqual(p.Last))) return false;
        p.NextAt = now + GapMs;
        p.Last = (uint[])colors.Clone();
        // v2 frame: panel count, then per panel: id, R, G, B, W, transition time (in 100 ms; 1 = smooth between frames)
        var b = new byte[2 + p.Ids.Length * 8];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)p.Ids.Length);
        for (int i = 0; i < p.Ids.Length; i++)
        {
            int o = 2 + i * 8;
            uint c = i < colors.Length ? colors[i] : 0;
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(o), p.Ids[i]);
            b[o + 2] = R(c); b[o + 3] = G(c); b[o + 4] = B(c); b[o + 5] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(o + 6), 1);
        }
        try { udp.Send(b, b.Length, p.Ep); } catch (SocketException) { return false; }
        return true;
    }

    public void Close()
    {
        lock (devs) devs.Clear();
        udp.Dispose();
    }
}
