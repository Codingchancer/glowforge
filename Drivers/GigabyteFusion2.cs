using System.Text;
using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Gigabyte RGB Fusion 2 USB controller (ITE IT5702 / IT8297) on the motherboard.
// Feature reports, report id 0xCC, 64 bytes. Onboard LEDs + addressable headers D_LED1/D_LED2, and D_LED3 on the
// IT5711 (AM5 boards such as the B850 GAMING WIFI6): direct packets 0x62, byte order in the 0x61 calibration reply
// at 4..7, strip-mode bit 0x08. Its LED count can't be scanned or set with 0x34: it comes from Settings (default 60).
public sealed class GigabyteFusion2Driver : IRgbDriver
{
    public string Name => "Gigabyte RGB Fusion 2";
    HidDevice hid;
    int len = 64;
    readonly int[][] order = new int[3][];   // [header] -> {r, g, b} byte positions
    // IT5711: the onboard strips (I/O cover 0x64, chipset 0x65, 32 LEDs each) also take direct packets; Gigabyte's
    // software leaves them in direct mode, where the 0x20/0x28 effect packets are ignored, so both are sent
    int[][] onboardDirect;   // null on other chips; else byte order for 0x64 and 0x65

    sealed class Part { public int Kind; public byte Header; public int Strip; }
    const int OnboardLeds = 32;

    byte[] Pkt() { var b = new byte[len]; b[0] = 0xCC; return b; }

    bool Cmd(byte cmd, byte a = 0, byte b = 0, byte c = 0)
    {
        var p = Pkt(); p[1] = cmd; p[2] = a; p[3] = b; p[4] = c;
        return hid.SetFeature(p);
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var found = new List<RgbDevice>();
        var dev = HidDevice.Enumerate(0x048D)
            .Where(d => d.Pid is 0x5702 or 0x8297 or 0x5711 && d.FeatLen >= 64)
            .OrderByDescending(d => d.FeatLen == 64)
            .FirstOrDefault();
        if (dev == null || !dev.Open()) return found;
        hid = dev;
        len = dev.FeatLen;

        // info block
        Cmd(0x60);
        var info = Pkt();
        if (!hid.GetFeature(info)) { Close(); return found; }
        string product = Encoding.ASCII.GetString(info, 12, 28).Split('\0')[0].Trim();
        if (product.Length == 0) product = "Gigabyte motherboard";
        byte flags = info[11];
        order[0] = Calib(info, 44);
        order[1] = Calib(info, 48);
        order[2] = new[] { 0, 1, 2 };
        onboardDirect = null;
        int headers = dev.Pid == 0x5711 ? 3 : 2;
        if (headers == 3)
        {
            Cmd(0x61);
            var cal = Pkt();
            bool got = hid.GetFeature(cal);
            if (got) order[2] = Calib(cal, 4);
            onboardDirect = got ? new[] { Calib(cal, 12), Calib(cal, 16) } : new[] { new[] { 0, 1, 2 }, new[] { 0, 1, 2 } };
        }

        if ((flags & 0x02) != 0) Cmd(0x48, 0);          // lamp array (Windows Dynamic Lighting) off
        for (byte z = 0x20; z <= 0x27; z++) Cmd(z);      // reset onboard zones
        Cmd(0x28, 0xFF);
        Cmd(0x31, 0);                                    // beat/music sync off

        // count LEDs on the addressable headers
        int[] counts = new int[headers];
        for (int s = 0; s < headers; s++)
        {
            int manual = cfg.ArgbLeds != null && cfg.ArgbLeds.Length > s ? cfg.ArgbLeds[s] : 0;
            if (s == cfg.CountingHeader) { counts[s] = AppConfig.CountMax; continue; }   // counting: room for the longest chain
            int scanned = manual > 0 || s > 1 ? 0 : Scan(s);
            // the scan often reports nothing for plain ARGB fans: fall back to 60 like SignalRGB
            counts[s] = manual > 0 ? manual : scanned > 0 ? scanned : 60;
        }
        byte Bucket(int c) => (byte)(c <= 32 ? 0 : c <= 64 ? 1 : c <= 256 ? 2 : c <= 512 ? 3 : 4);
        Cmd(0x34, (byte)((Bucket(counts[1]) << 4) | Bucket(counts[0])));
        Sleep(20);
        Cmd(0x47, 0);                                    // don't keep app colours after power-off
        Sleep(20);
        Cmd(0x32, (byte)(headers == 3 ? 0x0B : 0x03));   // built-in effect off on D_LED1 + D_LED2 (+ D_LED3)
        Sleep(50);

        var onboard = new RgbDevice { Type = 0, Name = product + " (board LEDs)", ShortName = "Motherboard", Port = "on the board", Vendor = "Gigabyte", Location = "fusion2:onboard", Driver = this, Tag = new Part { Kind = 0 } };
        onboard.Zones.Add(new Zone { Name = "Board", Count = 1 });
        onboard.LedNames.Add("Board LEDs");
        onboard.Finish();
        found.Add(onboard);

        for (int s = 0; s < headers; s++)
        {
            if (counts[s] <= 0) continue;
            var d = new RgbDevice { Type = 4, Name = $"{product} D_LED{s + 1}", ShortName = $"ARGB header {s + 1}", Port = $"D_LED{s + 1} header", Vendor = "Gigabyte", Location = $"fusion2:dled{s + 1}", Driver = this, Tag = new Part { Kind = 1, Header = (byte)(s < 2 ? 0x58 + s : 0x62), Strip = s } };
            d.Zones.Add(new Zone { Name = $"D_LED{s + 1}", Count = counts[s] });
            for (int i = 0; i < counts[s]; i++) d.LedNames.Add($"LED {i + 1}");
            d.Finish();
            found.Add(d);
        }
        return found;
    }

    int Scan(int slot)
    {
        byte scan = (byte)(slot == 0 ? 0x3C : 0x3D);
        Cmd(scan);
        Sleep(700);
        Cmd((byte)(scan + 2));
        var r = Pkt();
        if (!hid.GetFeature(r)) return 0;
        int segs = Math.Min((int)r[1], 15), total = 0;
        for (int k = 0; k < segs; k++) total += r[2 + 2 * k] | (r[3 + 2 * k] << 8);
        return Math.Clamp(total, 0, 1024);
    }

    // calibration word: byte0 = position of blue, byte1 = green, byte2 = red
    static int[] Calib(byte[] info, int at)
    {
        int b = info[at], g = info[at + 1], r = info[at + 2];
        bool valid = r < 3 && g < 3 && b < 3 && r != g && g != b && r != b;
        return valid ? new[] { r, g, b } : new[] { 0, 1, 2 };
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (hid == null || d.Tag is not Part part) return false;
        // called every frame (AlwaysSend): skip what hasn't changed since it was really sent
        if (sent.TryGetValue(d, out var prev) && prev.AsSpan().SequenceEqual(colors)) return false;
        if (part.Kind == 0)
        {
            // one LED, and each change restarts the board's static effect: 20 updates a second is plenty
            long now = Environment.TickCount64;
            if (now < nextOnboard) return false;
            nextOnboard = now + (onboardDirect != null ? 100 : 50);   // IT5711 sends 6 packets per change: 10 a second leaves the headers their rate
            sent[d] = (uint[])colors.Clone();
            uint c = colors[0];
            var p = Pkt();
            p[1] = 0x20;
            p[2] = 0xFF;                 // zone mask: all onboard zones
            p[11] = 1;                   // static
            p[12] = 0xFF; p[13] = 0;     // max / min brightness
            p[14] = B(c); p[15] = G(c); p[16] = R(c);
            queue.Add(p);
            var apply = Pkt(); apply[1] = 0x28; apply[2] = 0xFF;
            if (onboardDirect != null) apply[3] = 0x06;   // IT5711: also zones 9 and 10 (I/O cover, chipset)
            queue.Add(apply);
            if (onboardDirect != null)
                for (int k = 0; k < 2; k++)
                    for (int start = 0; start < OnboardLeds; start += 19)
                    {
                        int cnt = Math.Min(19, OnboardLeds - start);
                        var dp = Pkt();
                        dp[1] = (byte)(0x64 + k);
                        int boff = start * 3;
                        dp[2] = (byte)(boff & 0xFF); dp[3] = (byte)(boff >> 8);
                        dp[4] = (byte)(cnt * 3);
                        var oo = onboardDirect[k];
                        for (int i = 0; i < cnt; i++)
                        {
                            int at = 5 + i * 3;
                            dp[at + oo[0]] = R(c); dp[at + oo[1]] = G(c); dp[at + oo[2]] = B(c);
                        }
                        queue.Add(dp);
                    }
            return true;
        }
        // each packet writes 19 LEDs at its own offset, so only the packets whose LEDs changed are sent: the
        // controller takes ~4 ms per packet, and a long chain (the LED counter drives 300) would otherwise send
        // 16 packets for every change and hold up the board and the other header
        uint[] before = prev != null && prev.Length == colors.Length ? prev : null;
        sent[d] = (uint[])colors.Clone();
        var o = order[part.Strip];
        int n = d.LedCount;
        for (int start = 0; start < n; start += 19)
        {
            int cnt = Math.Min(19, n - start);
            if (before != null && before.AsSpan(start, cnt).SequenceEqual(colors.AsSpan(start, cnt))) continue;
            var p = Pkt();
            p[1] = part.Header;
            int boff = start * 3;
            p[2] = (byte)(boff & 0xFF); p[3] = (byte)(boff >> 8);
            p[4] = (byte)(cnt * 3);
            for (int i = 0; i < cnt; i++)
            {
                uint c = colors[start + i];
                int at = 5 + i * 3;
                p[at + o[0]] = R(c); p[at + o[1]] = G(c); p[at + o[2]] = B(c);
            }
            queue.Add(p);
        }
        return true;
    }

    readonly List<byte[]> queue = new();
    readonly Dictionary<RgbDevice, uint[]> sent = new();
    long nextOnboard;
    public bool AlwaysSend => true;
    public void ResetThrottle() => nextOnboard = 0;

    // sends everything queued this frame in one go
    public void Flush()
    {
        if (hid == null || queue.Count == 0) { queue.Clear(); return; }
        try
        {
            if (hid.SetFeatures(queue)) return;
            // the batched send failed part-way: resend one by one, and give up if the controller still refuses
            foreach (var p in queue)
                if (!hid.SetFeature(p))
                {
                    // a frame that didn't arrive must be sent again, not skipped as "unchanged"
                    sent.Clear();
                    throw new IOException("RGB Fusion controller didn't accept the data");
                }
        }
        finally { queue.Clear(); }
    }

    public void Close() { hid?.Dispose(); hid = null; }
}
