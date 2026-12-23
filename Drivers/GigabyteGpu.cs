using System.Runtime.InteropServices;
using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Gigabyte RGB Fusion 2 GPU lighting (RTX 4070 SUPER), reached over the card's I2C bus through NVIDIA's own NVAPI.
// Only whitelisted cards are touched. The "save to card" command (0xAA) is never sent.
// These cards use the first-generation "Vision" protocol: ONE colour for the whole card, and every write after the
// 0xAB handshake must be exactly 4 bytes long (mode 88 01 05 63, colour 40 R G B). A wrong length soft-locks the
// chip until the card loses power (with Fast Startup a normal shutdown doesn't do that), after which every NVAPI
// transfer to it fails with status -1. The handshake itself is 8 bytes at address 0x71.
public sealed class GigabyteGpuDriver : IRgbDriver
{
    public string Name => "Gigabyte GPU (NVAPI)";
    public bool AlwaysSend => true;
    public void ResetThrottle() { nextSend = 0; force = true; }
    bool force;

    const uint Rtx4070Super = 0x278310DE;
    static readonly (ushort sub, string name)[] Cards =
    {
        (0x4138, "Gigabyte RTX 4070 SUPER Gaming OC"),
        (0x4139, "Gigabyte RTX 4070 SUPER Aero OC"),
        (0x413A, "Gigabyte RTX 4070 SUPER Eagle OC"),
        (0x4148, "Gigabyte RTX 4070 SUPER Eagle OC Ice"),
    };
    const byte Addr = 0x71;
    const int Zones = 1;

    // a supported card is in the PC but its RGB chip didn't answer at the last scan: the engine retries now and then
    public static volatile bool Missing;

    IntPtr gpu;
    uint[] last = new uint[Zones];
    bool first = true, needMode = true;
    long nextSend;

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var found = new List<RgbDevice>();
        if (!NvApi.Load() || NvApi.Initialize() != 0) return found;
        var handles = new IntPtr[64];
        if (NvApi.EnumPhysicalGPUs(handles, out int count) != 0) return found;
        for (int i = 0; i < count; i++)
        {
            if (NvApi.GetPCIIdentifiers(handles[i], out uint devId, out uint subId, out _, out _) != 0) continue;
            if (devId != Rtx4070Super || (subId & 0xFFFF) != 0x1458) continue;
            var card = Cards.FirstOrDefault(c => c.sub == (subId >> 16));
            if (card.name == null) continue;
            gpu = handles[i];
            needMode = true;
            bool ok = false;
            for (int attempt = 0; attempt < 5 && !ok; attempt++)
            {
                ok = Handshake();
                if (!ok) Sleep(100);
            }
            bool wasMissing = Missing;
            Missing = !ok;
            if (!ok) { if (!wasMissing) DevLog.Write($"GPU: {card.name} found, but its RGB chip didn't answer (NVAPI status {lastStatus})"); gpu = IntPtr.Zero; continue; }

            var d = new RgbDevice { Type = 2, Name = card.name, Vendor = "Gigabyte", Location = "nvapi:gpu" + i, Driver = this };
            d.Zones.Add(new Zone { Name = "GPU", Count = Zones });
            d.LedNames.Add("GPU");
            d.PreferredSize = new SizeF(20, 8);
            d.Finish();
            found.Add(d);
            break;
        }
        return found;
    }

    int lastStatus;

    bool Handshake()
    {
        var w = new byte[8]; w[0] = 0xAB;
        if ((lastStatus = NvApi.WriteStatus(gpu, Addr, w)) != 0) return false;
        var r = new byte[4];
        if ((lastStatus = NvApi.ReadStatus(gpu, Addr, r)) != 0) return false;
        return r[0] == 0xAB && !(r[1] == 0xAB && r[2] == 0xAB && r[3] == 0xAB);
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (gpu == IntPtr.Zero) return false;
        // a full-screen game is in front: NVAPI I2C traffic is a known cause of stutter, so the card keeps its colour
        // until the game is closed or minimised (the newest colour goes out then)
        if (GameMode.Active && !first && !force) return false;
        long now = Environment.TickCount64;
        if (now < nextSend) return false;
        // A write takes ~0.5 ms and the chip took 62 a second without a failure (measured 23 Dec 2026). Must stay below
        // one 60 FPS frame: a longer wait drops whole frames (80 ms made 30 FPS Screen Ambience update at 10).
        nextSend = now + 12;
        bool changed = first;
        for (int z = 0; z < Zones; z++) changed |= colors[z] != last[z];
        if (!changed) return false;
        first = false;
        force = false;
        Array.Copy(colors, last, Zones);

        // static mode once, then only the colour: both exactly 4 bytes (see the note at the top)
        bool ok = true;
        if (needMode) ok = NvApi.Write(gpu, Addr, new byte[] { 0x88, 0x01, 0x05, 0x63 });
        if (ok) needMode = false;
        ok = ok && NvApi.Write(gpu, Addr, new byte[] { 0x40, R(last[0]), G(last[0]), B(last[0]) });
        if (!ok)
        {
            DevLog.Write("GPU: a colour write failed");
            first = true;   // resend these colours next time instead of treating them as already shown
            needMode = true;
            throw new IOException("GPU didn't accept the data");
        }
        return true;
    }

    // waits for a transfer in progress, so the chip is never left halfway through a command
    public void Close() { lock (NvApi.IoLock) gpu = IntPtr.Zero; }
}

static class NvApi
{
    [StructLayout(LayoutKind.Sequential)]
    struct I2cInfoV3
    {
        public uint version, displayMask;
        public byte isDdcPort, devAddress;
        public IntPtr regAddress;
        public uint regAddrSize;
        public IntPtr data;
        public uint size, speed;
        public int speedKhz;
        public byte portId;
        public uint isPortIdSet;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr QueryFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PciFn(IntPtr gpu, out uint dev, out uint sub, out uint rev, out uint ext);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int I2cFn(IntPtr gpu, ref I2cInfoV3 info, ref uint unknown);

    static InitFn init;
    static EnumFn enumGpus;
    static PciFn pci;
    static I2cFn i2cWrite, i2cRead;
    static readonly object io = new();
    public static object IoLock => io;

    public static bool Load()
    {
        if (init != null) return true;
        try
        {
            if (!NativeLibrary.TryLoad("nvapi64.dll", out IntPtr lib)) return false;
            if (!NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out IntPtr qp)) return false;
            var q = Marshal.GetDelegateForFunctionPointer<QueryFn>(qp);
            T Get<T>(uint id) where T : Delegate
            {
                IntPtr p = q(id);
                return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
            }
            init = Get<InitFn>(0x0150E828);
            enumGpus = Get<EnumFn>(0xE5AC921F);
            pci = Get<PciFn>(0x2DDFB66E);
            i2cWrite = Get<I2cFn>(0x283AC65A);
            i2cRead = Get<I2cFn>(0x4D7B0709);
            return init != null && enumGpus != null && pci != null && i2cWrite != null && i2cRead != null;
        }
        catch { return false; }
    }

    public static int Initialize() => init();
    public static int EnumPhysicalGPUs(IntPtr[] h, out int n) => enumGpus(h, out n);
    public static int GetPCIIdentifiers(IntPtr g, out uint d, out uint s, out uint r, out uint e) => pci(g, out d, out s, out r, out e);

    public static bool Write(IntPtr gpu, byte addr, byte[] data) => Xfer(i2cWrite, gpu, addr, data, false) == 0;
    public static bool Read(IntPtr gpu, byte addr, byte[] data) => Xfer(i2cRead, gpu, addr, data, true) == 0;
    public static int WriteStatus(IntPtr gpu, byte addr, byte[] data) => Xfer(i2cWrite, gpu, addr, data, false);
    public static int ReadStatus(IntPtr gpu, byte addr, byte[] data) => Xfer(i2cRead, gpu, addr, data, true);

    static int Xfer(I2cFn fn, IntPtr gpu, byte addr, byte[] data, bool read) => Xfer(fn, gpu, addr, data, read, Port);

    // I2C port the RGB chip sits on (OpenRGB uses 1); set by the driver if probing finds it elsewhere
    public static byte Port = 1;

    public static int TestRead(IntPtr gpu, byte addr, byte[] data, byte port, bool portSet = true, bool ddc = false) =>
        Xfer(i2cRead, gpu, addr, data, true, port, portSet, ddc);
    public static int TestWrite(IntPtr gpu, byte addr, byte[] data, byte port) => Xfer(i2cWrite, gpu, addr, data, false, port);

    static int Xfer(I2cFn fn, IntPtr gpu, byte addr, byte[] data, bool read, byte port, bool portSet = true, bool ddc = false)
    {
        lock (io)
        {
            IntPtr buf = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, buf, data.Length);
                var info = new I2cInfoV3
                {
                    version = (uint)((3 << 16) | Marshal.SizeOf<I2cInfoV3>()),
                    isDdcPort = (byte)(ddc ? 1 : 0),
                    devAddress = (byte)(addr << 1),
                    data = buf,
                    size = (uint)data.Length,
                    speed = 0xFFFF,
                    portId = port,
                    isPortIdSet = portSet ? 1u : 0u,
                };
                uint unknown = 0;
                int st = fn(gpu, ref info, ref unknown);
                if (st == 0 && read) Marshal.Copy(buf, data, 0, data.Length);
                return st;
            }
            catch { return int.MinValue; }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}
