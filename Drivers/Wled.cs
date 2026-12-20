using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using GlowForge.Engine;

namespace GlowForge.Drivers;

// WLED controllers on the network (ESP8266/ESP32 LED strips). Addresses come from Settings › WLED devices.
// The LED count is read from http://host/json/info; colours go out as DDP over UDP (port 4048), which WLED
// shows in realtime mode and leaves 2.5 s after the last packet, so frames are resent at least once a second.
public sealed class WledDriver : IRgbDriver
{
    public string Name => "WLED";
    public bool AlwaysSend => true;
    const int DdpPort = 4048, MaxData = 1440;   // 480 RGB LEDs per packet
    readonly UdpClient udp = new();
    readonly Dictionary<RgbDevice, (System.Net.IPEndPoint Ep, byte[] Last, long SentAt, byte Seq)> state = new();

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        var hosts = cfg.Wled.Select(h => h.Trim()).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (hosts.Count == 0) return list;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var found = hosts.AsParallel().Select(h =>
        {
            try
            {
                var json = http.GetStringAsync($"http://{h}/json/info").GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                int count = r.GetProperty("leds").GetProperty("count").GetInt32();
                string name = r.TryGetProperty("name", out var n) ? n.GetString() : "WLED";
                var ip = System.Net.Dns.GetHostAddresses(h.Split(':')[0]).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                return ip == null || count <= 0 ? null : (h, name, count, ip);
            }
            catch { return ((string, string, int, System.Net.IPAddress)?)null; }
        }).ToList();
        foreach (var f in found)
        {
            if (f is not var (h, name, count, ip)) continue;
            var d = new RgbDevice { Type = 4, Name = name + " (WLED)", ShortName = name, Vendor = "WLED", Location = "wled:" + h, Port = h, Driver = this };
            d.Zones.Add(new Zone { Name = "Strip", Type = 1, Count = count });
            for (int i = 0; i < count; i++) d.LedNames.Add($"LED {i + 1}");
            d.Finish();
            lock (state) state[d] = (new System.Net.IPEndPoint(ip, DdpPort), null, 0, 0);
            list.Add(d);
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        (System.Net.IPEndPoint Ep, byte[] Last, long SentAt, byte Seq) s;
        lock (state) if (!state.TryGetValue(d, out s)) return false;
        var rgb = new byte[colors.Length * 3];
        for (int i = 0; i < colors.Length; i++)
        {
            rgb[i * 3] = DriverHelp.R(colors[i]);
            rgb[i * 3 + 1] = DriverHelp.G(colors[i]);
            rgb[i * 3 + 2] = DriverHelp.B(colors[i]);
        }
        long now = Environment.TickCount64;
        if (s.Last != null && rgb.AsSpan().SequenceEqual(s.Last) && now - s.SentAt < 1000) return false;
        s.Seq = (byte)(s.Seq % 15 + 1);
        for (int off = 0; off < rgb.Length; off += MaxData)
        {
            int len = Math.Min(MaxData, rgb.Length - off);
            bool last = off + len >= rgb.Length;
            var p = new byte[10 + len];
            p[0] = (byte)(0x40 | (last ? 0x01 : 0));   // version 1, push on the last packet of the frame
            p[1] = s.Seq;
            p[2] = 0x0B;                              // RGB, 8 bits per channel
            p[3] = 1;                                 // default output
            p[4] = (byte)(off >> 24); p[5] = (byte)(off >> 16); p[6] = (byte)(off >> 8); p[7] = (byte)off;
            p[8] = (byte)(len >> 8); p[9] = (byte)len;
            Buffer.BlockCopy(rgb, off, p, 10, len);
            try { udp.Send(p, p.Length, s.Ep); } catch (SocketException) { }
        }
        lock (state) state[d] = (s.Ep, rgb, now, s.Seq);
        return true;
    }

    public void Close()
    {
        lock (state) state.Clear();
    }
}
