using System.Net;
using System.Net.Sockets;
using System.Text;
using GlowForge.Engine;

namespace GlowForge.Drivers;

// E1.31 (sACN) controllers: Settings › E1.31 devices, one "host:start universe:LED count" per device
// (e.g. 192.168.1.60:1:300). RGB, 170 LEDs per universe, unicast UDP 5568, data packets per ANSI E1.31.
// Frames are resent at least once a second, since receivers fall back to their own lighting after a timeout.
public sealed class E131Driver : IRgbDriver
{
    public string Name => "E1.31";
    public bool AlwaysSend => true;
    const int Port = 5568, PerUniverse = 170;
    readonly UdpClient udp = new();
    readonly byte[] cid = Guid.NewGuid().ToByteArray();
    readonly Dictionary<RgbDevice, Target> targets = new();

    sealed class Target { public IPEndPoint Ep; public int Universe; public byte[] Last; public long SentAt; public byte Seq; }

    public static bool TryParse(string entry, out string host, out int universe, out int leds)
    {
        host = null; universe = 1; leds = 0;
        var p = entry.Trim().Split(':');
        if (p.Length != 3 || p[0].Length == 0) return false;
        host = p[0];
        return int.TryParse(p[1], out universe) && universe is >= 1 and <= 63999 && int.TryParse(p[2], out leds) && leds is >= 1 and <= 170 * 64;
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        foreach (var e in cfg.E131.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!TryParse(e, out var host, out int uni, out int leds)) continue;
            IPAddress ip;
            try { ip = IPAddress.TryParse(host, out var a) ? a : Dns.GetHostAddresses(host).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork); }
            catch { continue; }
            if (ip == null) continue;
            var d = new RgbDevice { Type = 4, Name = $"E1.31 {host} (universe {uni})", ShortName = $"E1.31 {host}", Vendor = "E1.31", Location = $"e131:{host}:{uni}", Port = $"{host} · universe {uni}", Driver = this };
            d.Zones.Add(new Zone { Name = "Strip", Type = 1, Count = leds });
            for (int i = 0; i < leds; i++) d.LedNames.Add($"LED {i + 1}");
            d.Finish();
            lock (targets) targets[d] = new Target { Ep = new IPEndPoint(ip, Port), Universe = uni };
            list.Add(d);
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        Target t;
        lock (targets) if (!targets.TryGetValue(d, out t)) return false;
        var rgb = new byte[colors.Length * 3];
        for (int i = 0; i < colors.Length; i++)
        {
            rgb[i * 3] = DriverHelp.R(colors[i]); rgb[i * 3 + 1] = DriverHelp.G(colors[i]); rgb[i * 3 + 2] = DriverHelp.B(colors[i]);
        }
        long now = Environment.TickCount64;
        if (t.Last != null && rgb.AsSpan().SequenceEqual(t.Last) && now - t.SentAt < 1000) return false;
        for (int off = 0, u = t.Universe; off < rgb.Length; off += PerUniverse * 3, u++)
        {
            int slots = Math.Min(PerUniverse * 3, rgb.Length - off);
            var p = Packet(u, t.Seq++, rgb.AsSpan(off, slots));
            try { udp.Send(p, p.Length, t.Ep); } catch (SocketException) { }
        }
        t.Last = rgb; t.SentAt = now;
        return true;
    }

    byte[] Packet(int universe, byte seq, ReadOnlySpan<byte> data)
    {
        int len = 126 + data.Length;
        var p = new byte[len];
        void U16(int at, int v) { p[at] = (byte)(v >> 8); p[at + 1] = (byte)v; }
        void U32(int at, uint v) { p[at] = (byte)(v >> 24); p[at + 1] = (byte)(v >> 16); p[at + 2] = (byte)(v >> 8); p[at + 3] = (byte)v; }
        // root layer
        U16(0, 0x0010); U16(2, 0);
        Encoding.ASCII.GetBytes("ASC-E1.17").CopyTo(p, 4);           // 12-byte identifier, zero padded
        U16(16, 0x7000 | (len - 16));
        U32(18, 0x00000004);
        cid.CopyTo(p, 22);
        // framing layer
        U16(38, 0x7000 | (len - 38));
        U32(40, 0x00000002);
        Encoding.ASCII.GetBytes("GlowForge").CopyTo(p, 44);          // 64-byte source name
        p[108] = 100;                                                // priority
        U16(109, 0);                                                 // no synchronization
        p[111] = seq;
        p[112] = 0;                                                  // options
        U16(113, universe);
        // DMP layer
        U16(115, 0x7000 | (len - 115));
        p[117] = 0x02; p[118] = 0xA1;
        U16(119, 0); U16(121, 1);
        U16(123, data.Length + 1);
        p[125] = 0;                                                  // DMX start code
        data.CopyTo(p.AsSpan(126));
        return p;
    }

    public void Close() { lock (targets) targets.Clear(); }
}
