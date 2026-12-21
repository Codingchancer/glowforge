using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Razer devices straight over USB HID, without Razer Synapse or its Chroma SDK. For now: the Lian Li O11 Dynamic
// Razer Edition case (1532:0F13), whose lights Synapse otherwise drives (the Chroma SDK route didn't answer on the
// brother's PC with Synapse 4).
//
// Protocol facts (public, from the openrazer and OpenRGB device notes; no code copied): every command is a 90-byte
// feature report (sent with report id 0 in front, 91 bytes) on interface 2:
//   [0] status 0, [1] transaction id, [2..3] remaining packets 0, [4] protocol 0, [5] data size, [6] command class,
//   [7] command id, [8..87] arguments, [88] XOR of bytes 2..87, [89] 0.
// The case uses the "extended matrix" commands with transaction id 0x1F, 4 rows of 16 LEDs (64 LEDs over the front
// and bottom strips):
//   class 0x0F id 0x03 = custom frame for one row: args [2] row, [3] first column, [4] last column, then RGB,
//                        data size = 5 + 3 x columns;
//   class 0x0F id 0x02 = effect: args [0] storage, [1] LED id (0), [2] effect 0x08 = show the custom frame, size 0x0C;
//   class 0x0F id 0x04 = brightness: args [0] storage, [1] LED id, [2] 0..255, size 3.
public sealed class RazerHidDriver : IRgbDriver
{
    public string Name => "Razer (USB)";
    const ushort Vid = 0x1532;
    const int ReportLen = 91;   // report id + 90

    sealed class Model
    {
        public ushort Pid;
        public string Name;
        public byte Tx;
        public int Rows, Cols, Type;
    }

    static readonly Model[] Models =
    {
        new() { Pid = 0x0F13, Name = "Lian Li O11 Dynamic Razer Edition", Tx = 0x1F, Rows = 4, Cols = 16, Type = 15 },
    };

    // product ids this driver is driving right now (the Chroma SDK route leaves them alone)
    public static volatile ushort[] ActivePids = Array.Empty<ushort>();

    sealed class Unit
    {
        public HidDevice Hid;
        public Model M;
        public uint[] Last;
    }

    readonly Dictionary<RgbDevice, Unit> units = new();

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        ActivePids = Array.Empty<ushort>();
        if (!cfg.RazerUsb) return list;
        List<HidDevice> all;
        try { all = HidDevice.Enumerate(Vid); } catch { return list; }
        var pids = new List<ushort>();
        foreach (var m in Models)
        {
            // the collection that takes the 90-byte command reports, interface 2 first
            var cands = all.Where(d => d.Pid == m.Pid && d.FeatLen >= ReportLen)
                           .OrderByDescending(d => d.Path.Contains("mi_02", StringComparison.OrdinalIgnoreCase)).ToList();
            if (cands.Count == 0)
            {
                if (all.Any(d => d.Pid == m.Pid)) DevLog.Write($"Razer: {m.Name} is plugged in but has no lighting interface Windows lets us open");
                continue;
            }
            var u = new Unit { M = m };
            var tried = new List<string>();
            foreach (var h in cands)
            {
                // interface 2 is a mouse collection to Windows: only a no-access handle opens it (feature reports work)
                if (!h.OpenForFeatures()) { tried.Add($"{Short(h.Path)} (couldn't open, error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})"); continue; }
                u.Hid = h;
                // full brightness for the custom frames (GlowForge does its own brightness)
                if (Command(u, 0x0F, 0x04, 0x03, new byte[] { 0x01, 0x00, 0xFF })) break;
                tried.Add($"{Short(h.Path)} (feature {h.FeatLen} bytes, refused, error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})");
                h.Dispose();
                u.Hid = null;
            }
            if (u.Hid == null) { DevLog.Write($"Razer: {m.Name} found but didn't accept commands: " + string.Join("; ", tried)); continue; }

            var d = new RgbDevice { Type = m.Type, Name = m.Name, ShortName = m.Name, Vendor = "Razer", Location = $"razer:{m.Pid:x4}", Port = "USB", Driver = this };
            int n = m.Rows * m.Cols;
            var pos = new PointF[n];
            for (int r = 0; r < m.Rows; r++)
                for (int c = 0; c < m.Cols; c++)
                {
                    d.LedNames.Add($"Strip {r + 1} LED {c + 1}");
                    pos[r * m.Cols + c] = new PointF(m.Cols == 1 ? 0.5f : c / (float)(m.Cols - 1), m.Rows == 1 ? 0.5f : r / (float)(m.Rows - 1));
                }
            d.Zones.Add(new Zone { Name = "Case LEDs", Type = 1, Count = n });
            d.CustomPos = pos;
            d.PreferredSize = new SizeF(60, 16);
            d.Finish();
            lock (units) units[d] = u;
            list.Add(d);
            pids.Add(m.Pid);
            DevLog.Write($"Razer: {m.Name} driven over USB ({n} LEDs, no Synapse needed)");
        }
        ActivePids = pids.ToArray();
        return list;
    }

    static string Short(string path)
    {
        int i = path.IndexOf("mi_", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? path : path.Substring(i, Math.Min(16, path.Length - i));
    }

    // one 90-byte command; true if the device took it
    static bool Command(Unit u, byte cls, byte id, byte size, ReadOnlySpan<byte> args)
    {
        var b = new byte[ReportLen];
        b[2] = u.M.Tx;          // [1] of the 90-byte report (b[0] is the report id)
        b[6] = size;
        b[7] = cls;
        b[8] = id;
        args.CopyTo(b.AsSpan(9));
        byte crc = 0;
        for (int i = 3; i < 89; i++) crc ^= b[i];   // bytes 2..87 of the report
        b[89] = crc;
        return u.Hid.SetFeature(b) || u.Hid.SetFeature(b);
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        Unit u;
        lock (units) if (!units.TryGetValue(d, out u)) return false;
        var m = u.M;
        var args = new byte[5 + 3 * m.Cols];
        bool all = u.Last == null;
        for (int r = 0; r < m.Rows; r++)
        {
            // rows that didn't change aren't sent again
            if (!all && colors.AsSpan(r * m.Cols, m.Cols).SequenceEqual(u.Last.AsSpan(r * m.Cols, m.Cols))) continue;
            Array.Clear(args);
            args[2] = (byte)r;
            args[3] = 0;
            args[4] = (byte)(m.Cols - 1);
            for (int c = 0; c < m.Cols; c++)
            {
                uint col = colors[r * m.Cols + c];
                args[5 + 3 * c] = R(col); args[6 + 3 * c] = G(col); args[7 + 3 * c] = B(col);
            }
            if (!Command(u, 0x0F, 0x03, (byte)args.Length, args)) throw new IOException($"{m.Name} didn't accept the colours");
        }
        // switch the case to "show the custom frame" once; later frames only update the rows. (Sending this with
        // every frame made the brother's case flicker hard: each one restarts the effect.)
        if (all)
        {
            Span<byte> fx = stackalloc byte[3] { 0x00, 0x00, 0x08 };
            if (!Command(u, 0x0F, 0x02, 0x0C, fx)) throw new IOException($"{m.Name} didn't accept the colours");
        }
        u.Last ??= new uint[m.Rows * m.Cols];
        Array.Copy(colors, u.Last, u.Last.Length);
        return true;
    }

    public void Close()
    {
        lock (units)
        {
            foreach (var u in units.Values) u.Hid?.Dispose();
            units.Clear();
        }
        ActivePids = Array.Empty<ushort>();
    }
}
