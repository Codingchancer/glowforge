using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GlowForge.Engine;

// An OpenRGB SDK server on 127.0.0.1, so apps that speak the OpenRGB protocol (Artemis, scripts, other RGB apps)
// can drive the devices GlowForge runs. Written from the protocol's documented packet layout (protocol versions
// 0–4), not from OpenRGB's code. Colours a client sets are held until it disconnects; GlowForge's own effect shows
// again after that. Off by default (Settings).
public sealed class OrgbServer : IDisposable
{
    public const int DefaultPort = 6742;
    const uint MaxProto = 4;
    const uint ReqCount = 0, ReqData = 1, ReqProto = 40, SetName = 50, ListUpdated = 100,
               ProfileList = 150, ResizeZone = 1000, UpdateLeds = 1050, UpdateZoneLeds = 1051, UpdateSingleLed = 1052,
               SetCustomMode = 1100, UpdateMode = 1101, SaveMode = 1102;
    readonly LightEngine eng;
    readonly TcpListener listener;
    volatile bool run = true;
    public int Port { get; }
    public string Error { get; private set; }
    int clients;
    public int Clients => clients;
    readonly List<TcpClient> open = new();

    public OrgbServer(LightEngine engine, int port)
    {
        eng = engine;
        Port = port;
        listener = new TcpListener(IPAddress.Loopback, port);
    }

    public bool Start()
    {
        try { listener.Start(); }
        catch (Exception ex) { Error = ex.Message; return false; }
        new Thread(Accept) { IsBackground = true, Name = "GlowForge OpenRGB server" }.Start();
        return true;
    }

    void Accept()
    {
        while (run)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); } catch { return; }
            new Thread(() => Serve(c)) { IsBackground = true, Name = "GlowForge OpenRGB client" }.Start();
        }
    }

    void Serve(TcpClient c)
    {
        Interlocked.Increment(ref clients);
        lock (open) open.Add(c);
        var touched = new HashSet<RgbDevice>();
        uint proto = 0;
        try
        {
            c.NoDelay = true;
            var ns = c.GetStream();
            var head = new byte[16];
            while (run)
            {
                if (!ReadAll(ns, head) || !run) break;
                if (head[0] != 'O' || head[1] != 'R' || head[2] != 'G' || head[3] != 'B') break;
                uint dev = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8));
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12));
                if (size > 8 * 1024 * 1024) break;
                var body = new byte[size];
                if (size > 0 && !ReadAll(ns, body)) break;
                switch (id)
                {
                    case ReqProto:
                        proto = Math.Min(MaxProto, size >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(body) : 0);
                        Reply(ns, 0, ReqProto, U32(proto));
                        break;
                    case ReqCount:
                        Reply(ns, 0, ReqCount, U32((uint)Snapshot().Count));
                        break;
                    case ReqData:
                    {
                        uint p = size >= 4 ? Math.Min(proto, BinaryPrimitives.ReadUInt32LittleEndian(body)) : 0;
                        var list = Snapshot();
                        if (dev < list.Count) Reply(ns, dev, ReqData, Describe(list[(int)dev], p));
                        break;
                    }
                    case ProfileList:
                        Reply(ns, 0, ProfileList, new byte[] { 2, 0, 0, 0, 0, 0 });   // size 2, no profiles
                        break;
                    case UpdateLeds:
                    {
                        var d = Device(dev);
                        if (d == null || size < 6) break;
                        int n = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4));
                        var ext = Current(d);
                        for (int i = 0; i < n && i < ext.Length && 6 + 4 * i + 4 <= size; i++) ext[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(6 + 4 * i));
                        Set(d, ext, touched);
                        break;
                    }
                    case UpdateZoneLeds:
                    {
                        var d = Device(dev);
                        if (d == null || size < 10) break;
                        int z = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
                        int n = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(8));
                        if (z < 0 || z >= d.Zones.Count) break;
                        var ext = Current(d);
                        int start = d.Zones[z].Start;
                        for (int i = 0; i < n && i < d.Zones[z].Count && start + i < ext.Length && 10 + 4 * i + 4 <= size; i++)
                            ext[start + i] = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(10 + 4 * i));
                        Set(d, ext, touched);
                        break;
                    }
                    case UpdateSingleLed:
                    {
                        var d = Device(dev);
                        if (d == null || size < 8) break;
                        int led = BinaryPrimitives.ReadInt32LittleEndian(body);
                        var ext = Current(d);
                        if (led >= 0 && led < ext.Length) ext[led] = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
                        Set(d, ext, touched);
                        break;
                    }
                    // names, modes and zone sizes are GlowForge's to manage: accepted and ignored
                    case SetName: case SetCustomMode: case UpdateMode: case SaveMode: case ResizeZone: break;
                }
            }
        }
        catch { }
        finally
        {
            foreach (var d in touched) d.External = null;   // the client is gone: GlowForge's own lighting comes back
            eng.Touch();
            Interlocked.Decrement(ref clients);
            lock (open) open.Remove(c);
            try { c.Dispose(); } catch { }
        }
    }

    List<RgbDevice> Snapshot() { lock (eng.Sync) return eng.Devices.ToList(); }
    RgbDevice Device(uint i) { var l = Snapshot(); return i < l.Count ? l[(int)i] : null; }
    // a client's first partial update starts from black: d.Out already has GlowForge's brightness in it,
    // and External is scaled by brightness again when it's shown
    static uint[] Current(RgbDevice d) => d.External is { } e && e.Length == d.LedCount ? (uint[])e.Clone() : new uint[d.LedCount];

    void Set(RgbDevice d, uint[] ext, HashSet<RgbDevice> touched)
    {
        d.External = ext;
        touched.Add(d);
        eng.Touch();
    }

    static bool ReadAll(NetworkStream s, byte[] b)
    {
        int n = 0;
        while (n < b.Length) { int r = s.Read(b, n, b.Length - n); if (r <= 0) return false; n += r; }
        return true;
    }

    static void Reply(NetworkStream s, uint dev, uint id, byte[] payload)
    {
        var b = new byte[16 + payload.Length];
        b[0] = (byte)'O'; b[1] = (byte)'R'; b[2] = (byte)'G'; b[3] = (byte)'B';
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), dev);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), id);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), (uint)payload.Length);
        payload.CopyTo(b, 16);
        lock (s) s.Write(b);
    }

    static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }

    // The controller description: header strings, one "Direct" mode, zones, LEDs and current colours.
    static byte[] Describe(RgbDevice d, uint proto)
    {
        var w = new MemoryStream();
        var bw = new BinaryWriter(w);
        void Str(string s) { var b = Encoding.UTF8.GetBytes(s ?? ""); bw.Write((ushort)(b.Length + 1)); bw.Write(b); bw.Write((byte)0); }
        bw.Write(0u);                                   // total size, filled in at the end
        bw.Write(d.Type);
        Str(d.ShortName ?? d.Name);
        if (proto >= 1) Str(string.IsNullOrEmpty(d.Vendor) ? "GlowForge" : d.Vendor);
        Str(string.IsNullOrEmpty(d.Description) ? "Shared by GlowForge" : d.Description);
        Str("GlowForge");                               // version
        Str(d.Serial);
        Str(string.IsNullOrEmpty(d.Location) ? "GlowForge" : d.Location);

        bw.Write((ushort)1);                            // one mode
        bw.Write(0);                                    // active mode
        Str("Direct");
        bw.Write(0);                                    // value
        bw.Write(1u << 5);                              // flags: per-LED colour
        bw.Write(0u); bw.Write(0u);                     // speed min/max
        if (proto >= 3) { bw.Write(0u); bw.Write(0u); } // brightness min/max
        bw.Write(0u); bw.Write(0u);                     // colours min/max
        bw.Write(0u);                                   // speed
        if (proto >= 3) bw.Write(0u);                   // brightness
        bw.Write(0u);                                   // direction
        bw.Write(1u);                                   // colour mode: per LED
        bw.Write((ushort)0);                            // no mode colours

        var zones = d.Zones.Count > 0 ? d.Zones : new List<Zone> { new() { Name = "All", Type = 1, Count = d.LedCount } };
        bw.Write((ushort)zones.Count);
        foreach (var z in zones)
        {
            Str(z.Name);
            bw.Write(z.Matrix != null ? 2 : z.Type == 0 && z.Count == 1 ? 0 : 1);   // single, linear, matrix
            bw.Write((uint)z.Count); bw.Write((uint)z.Count); bw.Write((uint)z.Count);
            if (z.Matrix != null)
            {
                bw.Write((ushort)(8 + 4 * z.Matrix.Length));
                bw.Write((uint)z.MatrixH); bw.Write((uint)z.MatrixW);
                foreach (var m in z.Matrix) bw.Write(m);
            }
            else bw.Write((ushort)0);
            if (proto >= 4) bw.Write((ushort)0);        // no segments
        }

        var names = d.LedNames.ToArray();   // a copy: the list can change while a scan runs
        int count = names.Length;
        bw.Write((ushort)count);
        for (int i = 0; i < count; i++) { Str(names[i]); bw.Write((uint)i); }
        var cols = d.External ?? d.Out;
        bw.Write((ushort)count);
        for (int i = 0; i < count; i++) bw.Write(i < cols.Length ? cols[i] : 0u);

        bw.Flush();
        var data = w.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
        return data;
    }

    public void Dispose()
    {
        run = false;
        try { listener.Stop(); } catch { }
        lock (open) { foreach (var c in open) try { c.Close(); } catch { } open.Clear(); }
        List<RgbDevice> devs;
        lock (eng.Sync) devs = eng.Devices.ToList();
        foreach (var d in devs) d.External = null;
        eng.Touch();
    }
}
