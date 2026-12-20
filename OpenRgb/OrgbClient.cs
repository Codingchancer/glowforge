using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using GlowForge.Engine;

namespace GlowForge.OpenRgb;

// Minimal client for the OpenRGB SDK server protocol (TCP, default port 6742).
public sealed class OrgbClient : IDisposable
{
    const uint MaxProto = 4;
    const uint ReqCount = 0, ReqData = 1, ReqProto = 40, SetName = 50, ListUpdated = 100,
               UpdateLedsId = 1050, SetCustomMode = 1100;

    TcpClient tcp;
    NetworkStream ns;
    readonly object io = new();

    public uint Proto { get; private set; }
    public volatile bool DeviceListChanged;
    public bool Connected => tcp != null && tcp.Connected;

    public void Connect(string host, int port, string clientName)
    {
        Close();
        var t = new TcpClient { NoDelay = true };
        var ar = t.BeginConnect(host, port, null, null);
        if (!ar.AsyncWaitHandle.WaitOne(1500)) { t.Close(); throw new IOException("Connection timed out"); }
        t.EndConnect(ar);
        tcp = t;
        ns = t.GetStream();
        ns.ReadTimeout = 2500;
        ns.WriteTimeout = 2500;
        try
        {
            var r = Request(0, ReqProto, U32(MaxProto), ReqProto);
            Proto = Math.Min(MaxProto, BinaryPrimitives.ReadUInt32LittleEndian(r));
        }
        catch (IOException) { Proto = 0; }
        Send(0, SetName, Encoding.ASCII.GetBytes(clientName + "\0"));
    }

    public int ControllerCount() => (int)BinaryPrimitives.ReadUInt32LittleEndian(Request(0, ReqCount, Array.Empty<byte>(), ReqCount));

    public RgbDevice Controller(int index)
    {
        var data = Request((uint)index, ReqData, U32(Proto), ReqData);
        return Parse(data, index, Proto);
    }

    public void SetCustom(int index) => Send((uint)index, SetCustomMode, Array.Empty<byte>());

    public void UpdateLeds(int index, uint[] colors)
    {
        int n = colors.Length;
        int size = 4 + 2 + 4 * n;
        var buf = new byte[16 + size];
        Header(buf, (uint)index, UpdateLedsId, (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16), (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20), (ushort)n);
        for (int i = 0; i < n; i++) BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(22 + 4 * i), colors[i]);
        lock (io) ns.Write(buf);
    }

    // Reads unsolicited packets (device list changes) without blocking.
    public void Poll()
    {
        lock (io)
        {
            while (tcp != null && tcp.Available >= 16)
            {
                ReadPacket(out uint id);
                if (id == ListUpdated) DeviceListChanged = true;
            }
        }
    }

    public void Close()
    {
        try { ns?.Dispose(); } catch { }
        try { tcp?.Close(); } catch { }
        ns = null; tcp = null;
    }

    public void Dispose() => Close();

    byte[] Request(uint dev, uint id, byte[] payload, uint expect)
    {
        lock (io)
        {
            Send(dev, id, payload);
            while (true)
            {
                var data = ReadPacket(out uint got);
                if (got == ListUpdated) { DeviceListChanged = true; if (expect != ListUpdated) continue; }
                if (got == expect) return data;
            }
        }
    }

    void Send(uint dev, uint id, byte[] payload)
    {
        var buf = new byte[16 + payload.Length];
        Header(buf, dev, id, (uint)payload.Length);
        payload.CopyTo(buf, 16);
        lock (io) ns.Write(buf);
    }

    byte[] ReadPacket(out uint id)
    {
        var h = new byte[16];
        ns.ReadExactly(h);
        if (h[0] != 'O' || h[1] != 'R' || h[2] != 'G' || h[3] != 'B') throw new IOException("Bad OpenRGB packet");
        id = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(8));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12));
        var data = new byte[size];
        if (size > 0) ns.ReadExactly(data);
        return data;
    }

    static void Header(byte[] b, uint dev, uint id, uint size)
    {
        b[0] = (byte)'O'; b[1] = (byte)'R'; b[2] = (byte)'G'; b[3] = (byte)'B';
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), dev);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), id);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), size);
    }

    static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }

    sealed class Reader
    {
        readonly byte[] d; int p;
        public Reader(byte[] data) { d = data; }
        public uint U32() { var v = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p)); p += 4; return v; }
        public int I32() => (int)U32();
        public ushort U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p)); p += 2; return v; }
        public string Str()
        {
            int len = U16();
            var s = len > 0 ? Encoding.UTF8.GetString(d, p, Math.Max(0, len - 1)) : "";
            p += len;
            return s;
        }
        public void Skip(int n) => p += n;
    }

    static RgbDevice Parse(byte[] data, int index, uint proto)
    {
        var r = new Reader(data);
        var dev = new RgbDevice { Index = index };
        r.U32();
        dev.Type = r.I32();
        dev.Name = r.Str();
        if (proto >= 1) dev.Vendor = r.Str();
        dev.Description = r.Str();
        r.Str();
        dev.Serial = r.Str();
        dev.Location = r.Str();

        int modes = r.U16();
        r.I32();
        for (int m = 0; m < modes; m++)
        {
            r.Str(); r.I32(); r.U32(); r.U32(); r.U32();
            if (proto >= 3) { r.U32(); r.U32(); }
            r.U32(); r.U32(); r.U32();
            if (proto >= 3) r.U32();
            r.U32(); r.U32();
            int nc = r.U16();
            r.Skip(nc * 4);
        }

        int zones = r.U16();
        int start = 0;
        for (int z = 0; z < zones; z++)
        {
            var zone = new Zone { Name = r.Str(), Type = r.I32() };
            r.U32(); r.U32();
            zone.Count = (int)r.U32();
            int mlen = r.U16();
            if (mlen > 0)
            {
                zone.MatrixH = (int)r.U32();
                zone.MatrixW = (int)r.U32();
                zone.Matrix = new uint[zone.MatrixH * zone.MatrixW];
                for (int i = 0; i < zone.Matrix.Length; i++) zone.Matrix[i] = r.U32();
            }
            if (proto >= 4)
            {
                int segs = r.U16();
                for (int s = 0; s < segs; s++) { r.Str(); r.I32(); r.U32(); r.U32(); }
            }
            zone.Start = start;
            start += zone.Count;
            dev.Zones.Add(zone);
        }

        int leds = r.U16();
        for (int i = 0; i < leds; i++) { dev.LedNames.Add(r.Str()); r.U32(); }
        dev.Finish();
        return dev;
    }
}
