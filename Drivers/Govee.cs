using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Govee Wi-Fi lights through Govee's official LAN API (turn "LAN Control" on for each light in the Govee Home app).
// A scan goes to multicast 239.255.255.250:4001, lights answer on port 4002 and take commands on port 4003.
// The LAN API sets one colour per light. Lights take about 10 commands a second, so colours are sent at most every
// 100 ms and only when they change.
public sealed class GoveeDriver : IRgbDriver
{
    public string Name => "Govee";
    public bool AlwaysSend => true;
    const int ScanPort = 4001, ReplyPort = 4002, CmdPort = 4003;
    const int GapMs = 100;

    sealed class Light { public IPEndPoint Ep; public uint Last = 0xFFFFFFFF; public uint Want; public long NextAt; public bool On; }
    readonly Dictionary<RgbDevice, Light> lights = new();
    readonly UdpClient udp = new();

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (!cfg.Govee) return list;
        var found = new Dictionary<string, (string ip, string sku)>();
        try
        {
            using var rx = new UdpClient();
            rx.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            rx.Client.Bind(new IPEndPoint(IPAddress.Any, ReplyPort));
            var scan = Encoding.UTF8.GetBytes("{\"msg\":{\"cmd\":\"scan\",\"data\":{\"account_topic\":\"reserve\"}}}");
            udp.Send(scan, scan.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), ScanPort));
            long until = Environment.TickCount64 + 1500;
            while (Environment.TickCount64 < until)
            {
                if (!rx.Client.Poll((int)Math.Max(1, until - Environment.TickCount64) * 1000, SelectMode.SelectRead)) break;
                var from = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    using var doc = JsonDocument.Parse(rx.Receive(ref from));
                    var data = doc.RootElement.GetProperty("msg").GetProperty("data");
                    string ip = data.GetProperty("ip").GetString(), id = data.TryGetProperty("device", out var dv) ? dv.GetString() : ip;
                    string sku = data.TryGetProperty("sku", out var sk) ? sk.GetString() : "Govee light";
                    if (ip != null) found[id ?? ip] = (ip, sku);
                }
                catch { }   // not a scan answer
            }
        }
        catch (Exception ex) { DevLog.Write("Govee: scan failed: " + ex.Message); return list; }

        foreach (var (id, (ip, sku)) in found)
        {
            var d = new RgbDevice { Type = 11, Name = $"Govee {sku}", ShortName = $"Govee {sku}", Vendor = "Govee", Location = "govee:" + id, Port = ip, Driver = this };
            d.Zones.Add(new Zone { Name = "Light", Count = 1 });
            d.LedNames.Add("Light");
            d.PreferredSize = new SizeF(10, 10);
            d.Finish();
            var l = new Light { Ep = new IPEndPoint(IPAddress.Parse(ip), CmdPort) };
            Cmd(l, "brightness", "{\"value\":100}");   // brightness is in the colours GlowForge sends
            lock (lights) lights[d] = l;
            list.Add(d);
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        Light l;
        lock (lights) if (!lights.TryGetValue(d, out l)) return false;
        if (colors.Length == 0) return false;
        l.Want = colors[0] & 0xFFFFFF;
        long now = Environment.TickCount64;
        if (l.Want == l.Last || now < l.NextAt) return false;
        l.NextAt = now + GapMs;
        l.Last = l.Want;
        if (l.Want == 0) { Cmd(l, "turn", "{\"value\":0}"); l.On = false; return true; }
        if (!l.On) { Cmd(l, "turn", "{\"value\":1}"); l.On = true; }
        Cmd(l, "colorwc", $"{{\"color\":{{\"r\":{R(l.Want)},\"g\":{G(l.Want)},\"b\":{B(l.Want)}}},\"colorTemInKelvin\":0}}");
        return true;
    }

    // exit or sleep: the last colour (black) must go out at once, even right after another one, or the light stays on
    public void ResetThrottle() { lock (lights) foreach (var l in lights.Values) { l.NextAt = 0; l.Last = 0xFFFFFFFF; } }

    void Cmd(Light l, string cmd, string data)
    {
        var b = Encoding.UTF8.GetBytes($"{{\"msg\":{{\"cmd\":\"{cmd}\",\"data\":{data}}}}}");
        try { udp.Send(b, b.Length, l.Ep); } catch (SocketException) { }
    }

    public void Close()
    {
        lock (lights) lights.Clear();
        udp.Dispose();
    }
}
