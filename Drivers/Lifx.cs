using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// LIFX bulbs and strips through LIFX's official LAN protocol (UDP 56700, binary, little-endian).
// Found with a GetService broadcast; strips and beams (multizone) get one LED per zone through SetExtendedColorZones,
// other lights one colour through SetColor. LIFX asks for at most 20 messages a second per light: one every 50 ms.
public sealed class LifxDriver : IRgbDriver
{
    public string Name => "LIFX";
    public bool AlwaysSend => true;
    const int Port = 56700, GapMs = 50, Kelvin = 3500;
    const ushort GetService = 2, StateService = 3, SetPowerMsg = 21, GetLabel = 23, StateLabel = 25, SetColorMsg = 102,
                 SetExtZones = 510, GetExtZones = 511, StateExtZones = 512;

    sealed class Bulb { public IPEndPoint Ep; public ulong Target; public int Zones; public uint[] Last; public long NextAt; public byte Seq; }
    readonly Dictionary<RgbDevice, Bulb> bulbs = new();
    readonly UdpClient udp = new(0) { EnableBroadcast = true };
    readonly uint source = (uint)Random.Shared.Next(2, int.MaxValue);

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (!cfg.Lifx) return list;
        var found = new Dictionary<ulong, IPEndPoint>();
        try
        {
            udp.Send(Packet(GetService, 0, tagged: true, ReadOnlySpan<byte>.Empty), new IPEndPoint(IPAddress.Broadcast, Port));
            foreach (var (from, type, target, _) in Receive(1200))
                if (type == StateService) found[target] = new IPEndPoint(from.Address, Port);
        }
        catch (Exception ex) { DevLog.Write("LIFX: scan failed: " + ex.Message); return list; }

        foreach (var (target, ep) in found)
        {
            string label = "LIFX light";
            int zones = 0;
            try
            {
                udp.Send(Packet(GetLabel, target, false, ReadOnlySpan<byte>.Empty), ep);
                udp.Send(Packet(GetExtZones, target, false, ReadOnlySpan<byte>.Empty), ep);
                foreach (var (_, type, from, payload) in Receive(400))
                {
                    if (from != target) continue;
                    if (type == StateLabel && payload.Length >= 32) label = Encoding.UTF8.GetString(payload, 0, 32).TrimEnd('\0').Trim();
                    if (type == StateExtZones && payload.Length >= 2) zones = BinaryPrimitives.ReadUInt16LittleEndian(payload);
                }
            }
            catch { }
            if (label.Length == 0) label = "LIFX light";
            int n = Math.Clamp(zones, 1, 256);
            var d = new RgbDevice { Type = zones > 1 ? 4 : 11, Name = label + " (LIFX)", ShortName = label, Vendor = "LIFX", Location = $"lifx:{target:X12}", Port = ep.Address.ToString(), Driver = this };
            d.Zones.Add(new Zone { Name = zones > 1 ? "Zones" : "Light", Type = zones > 1 ? 1 : 0, Count = n });
            for (int i = 0; i < n; i++) d.LedNames.Add(n == 1 ? "Light" : $"Zone {i + 1}");
            if (n == 1) d.PreferredSize = new SizeF(10, 10);
            d.Finish();
            var b = new Bulb { Ep = ep, Target = target, Zones = zones > 1 ? n : 0 };
            var power = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(power, 65535);
            try { udp.Send(Packet(SetPowerMsg, target, false, power), ep); } catch (SocketException) { }
            lock (bulbs) bulbs[d] = b;
            list.Add(d);
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        Bulb b;
        lock (bulbs) if (!bulbs.TryGetValue(d, out b)) return false;
        if (colors.Length == 0) return false;
        long now = Environment.TickCount64;
        if (now < b.NextAt || (b.Last != null && colors.AsSpan().SequenceEqual(b.Last))) return false;
        b.NextAt = now + GapMs;
        b.Last = (uint[])colors.Clone();
        try
        {
            if (b.Zones == 0)
            {
                var p = new byte[13];
                Hsbk(colors[0], p.AsSpan(1));
                BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(9), 0);   // no fade: GlowForge animates
                udp.Send(Packet(SetColorMsg, b.Target, false, p, b.Seq++), b.Ep);
                return true;
            }
            for (int start = 0; start < b.Zones; start += 82)
            {
                int count = Math.Min(82, b.Zones - start);
                var p = new byte[4 + 1 + 2 + 1 + 82 * 8];
                p[4] = (byte)(start + count >= b.Zones ? 1 : 0);   // apply with the last part only
                BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(5), (ushort)start);
                p[7] = (byte)count;
                for (int i = 0; i < count; i++) Hsbk(colors[start + i], p.AsSpan(8 + i * 8));
                udp.Send(Packet(SetExtZones, b.Target, false, p, b.Seq++), b.Ep);
            }
            return true;
        }
        catch (SocketException) { return false; }
    }

    // exit or sleep: the last colour (black) must go out at once, even right after another one, or the light stays on
    public void ResetThrottle() { lock (bulbs) foreach (var b in bulbs.Values) { b.NextAt = 0; b.Last = null; } }

    public static ushort[] HsbkOf(uint c)
    {
        Span<byte> b = stackalloc byte[8];
        Hsbk(c, b);
        return new[] { BinaryPrimitives.ReadUInt16LittleEndian(b), BinaryPrimitives.ReadUInt16LittleEndian(b[2..]),
                       BinaryPrimitives.ReadUInt16LittleEndian(b[4..]), BinaryPrimitives.ReadUInt16LittleEndian(b[6..]) };
    }

    // 0xBBGGRR -> hue, saturation, brightness (0..65535 each) and a white point
    static void Hsbk(uint c, Span<byte> dst)
    {
        float r = R(c) / 255f, g = G(c) / 255f, bl = B(c) / 255f;
        float max = MathF.Max(r, MathF.Max(g, bl)), min = MathF.Min(r, MathF.Min(g, bl)), delta = max - min;
        float h = 0;
        if (delta > 0)
        {
            if (max == r) h = ((g - bl) / delta) % 6;
            else if (max == g) h = (bl - r) / delta + 2;
            else h = (r - g) / delta + 4;
            h /= 6;
            if (h < 0) h += 1;
        }
        float s = max <= 0 ? 0 : delta / max;
        BinaryPrimitives.WriteUInt16LittleEndian(dst, (ushort)(h * 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[2..], (ushort)(s * 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[4..], (ushort)(max * 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[6..], Kelvin);
    }

    // 36-byte header: frame (size, protocol 1024 + addressable + tagged, source), frame address (target, sequence),
    // protocol header (message type), then the payload
    byte[] Packet(ushort type, ulong target, bool tagged, ReadOnlySpan<byte> payload, byte seq = 0)
    {
        var p = new byte[36 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(p, (ushort)p.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2), (ushort)(1024 | 0x1000 | (tagged ? 0x2000 : 0)));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), source);
        BinaryPrimitives.WriteUInt64LittleEndian(p.AsSpan(8), target);
        p[23] = seq;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(32), type);
        payload.CopyTo(p.AsSpan(36));
        return p;
    }

    IEnumerable<(IPEndPoint from, ushort type, ulong target, byte[] payload)> Receive(int ms)
    {
        var got = new List<(IPEndPoint, ushort, ulong, byte[])>();
        long until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            if (!udp.Client.Poll((int)Math.Max(1, until - Environment.TickCount64) * 1000, SelectMode.SelectRead)) break;
            var from = new IPEndPoint(IPAddress.Any, 0);
            byte[] buf;
            try { buf = udp.Receive(ref from); } catch (SocketException) { continue; }
            if (buf.Length < 36 || BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4)) != source) continue;
            got.Add((from, BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32)),
                     BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8)), buf[36..]));
        }
        return got;
    }

    public void Close()
    {
        lock (bulbs) bulbs.Clear();
        udp.Dispose();
    }
}
