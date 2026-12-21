using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GlowForge.Drivers;

// Small Windows HID wrapper (no driver install needed: HID devices are open to normal apps).
public sealed class HidDevice : IDisposable
{
    public string Path;
    public ushort Vid, Pid, UsagePage, Usage;
    public int InLen, OutLen, FeatLen;
    public string Product = "";
    SafeFileHandle h;

    public static List<HidDevice> Enumerate(ushort vid)
    {
        var list = new List<HidDevice>();
        HidD_GetHidGuid(out Guid guid);
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return list;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, size, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(buf + 4);
                    if (path == null || !path.Contains($"vid_{vid:x4}", StringComparison.OrdinalIgnoreCase)) continue;
                    var d = Query(path);
                    if (d != null && d.Vid == vid) list.Add(d);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    static HidDevice Query(string path)
    {
        using var q = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (q.IsInvalid) return null;
        var d = new HidDevice { Path = path };
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(q, ref attr)) return null;
        d.Vid = attr.VendorID; d.Pid = attr.ProductID;
        if (HidD_GetPreparsedData(q, out IntPtr pp))
        {
            if (HidP_GetCaps(pp, out HIDP_CAPS caps) == 0x00110000)
            {
                d.UsagePage = caps.UsagePage; d.Usage = caps.Usage;
                d.InLen = caps.InputReportByteLength; d.OutLen = caps.OutputReportByteLength; d.FeatLen = caps.FeatureReportByteLength;
            }
            HidD_FreePreparsedData(pp);
        }
        var sb = new byte[256];
        if (HidD_GetProductString(q, sb, sb.Length)) d.Product = Encoding.Unicode.GetString(sb).TrimEnd('\0');
        return d;
    }

    public bool Open()
    {
        h = CreateFile(Path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        return !h.IsInvalid;
    }

    // Feature reports only. Windows keeps mouse and keyboard collections for itself, so opening them for reading
    // or writing fails; a handle with no access rights still sends and reads feature reports (what hidapi does too).
    public bool OpenForFeatures()
    {
        h = CreateFile(Path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (!h.IsInvalid) return true;
        h.Dispose();
        h = CreateFile(Path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        return !h.IsInvalid;
    }

    public bool SetFeature(byte[] b) => h != null && HidD_SetFeature(h, b, b.Length);
    public bool GetFeature(byte[] b) => h != null && HidD_GetFeature(h, b, b.Length);
    // b[0] = report id; the device answers with its current input report of that id
    public bool GetInputReport(byte[] b) => h != null && HidD_GetInputReport(h, b, b.Length);

    // Queues several feature reports at once (overlapped IOCTL_HID_SET_FEATURE) instead of
    // waiting for each round trip; the USB stack still delivers them in order.
    public unsafe bool SetFeatures(IReadOnlyList<byte[]> pkts)
    {
        if (h == null || h.IsInvalid) return false;
        int n = pkts.Count;
        var evs = new IntPtr[n];
        var ovs = new IntPtr[n];
        var pins = new GCHandle[n];
        var pending = new bool[n];
        bool ok = true;
        try
        {
            for (int i = 0; i < n; i++)
            {
                evs[i] = CreateEvent(IntPtr.Zero, true, false, null);
                ovs[i] = Marshal.AllocHGlobal(sizeof(NativeOverlapped));
                var ov = (NativeOverlapped*)ovs[i];
                *ov = default;
                ov->EventHandle = evs[i];
                pins[i] = GCHandle.Alloc(pkts[i], GCHandleType.Pinned);
                bool done = DeviceIoControl(h, 0x000B0191, pins[i].AddrOfPinnedObject(), pkts[i].Length, IntPtr.Zero, 0, IntPtr.Zero, ov);
                if (done) continue;
                if (Marshal.GetLastWin32Error() == 997) pending[i] = true;
                else { ok = false; break; }
            }
            // a controller that stops answering must not hang the sender thread: give each report a second, then cancel it
            long until = Environment.TickCount64 + 1000 + 50L * n;
            for (int i = 0; i < n; i++)
            {
                if (!pending[i]) continue;
                uint wait = (uint)Math.Max(0, until - Environment.TickCount64);
                if (WaitForSingleObject(evs[i], wait) != 0)
                {
                    CancelIoEx(h, (NativeOverlapped*)ovs[i]);
                    GetOverlappedResult(h, (NativeOverlapped*)ovs[i], out _, true);   // returns at once after the cancel
                    ok = false;
                }
                else if (!GetOverlappedResult(h, (NativeOverlapped*)ovs[i], out _, false)) ok = false;
            }
        }
        finally
        {
            for (int i = 0; i < n; i++)
            {
                if (pins[i].IsAllocated) pins[i].Free();
                if (ovs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ovs[i]);
                if (evs[i] != IntPtr.Zero) CloseHandle(evs[i]);
            }
        }
        return ok;
    }

    public bool Write(byte[] b) => Io(true, b, 1000) == b.Length;
    public int Read(byte[] b, int timeoutMs) => Io(false, b, timeoutMs);

    unsafe int Io(bool write, byte[] buf, int timeout)
    {
        if (h == null || h.IsInvalid) return -1;
        IntPtr ev = CreateEvent(IntPtr.Zero, true, false, null);
        var ov = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped));
        *ov = default;
        ov->EventHandle = ev;
        var pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            IntPtr p = pin.AddrOfPinnedObject();
            bool ok = write ? WriteFile(h, p, buf.Length, IntPtr.Zero, ov) : ReadFile(h, p, buf.Length, IntPtr.Zero, ov);
            if (!ok && Marshal.GetLastWin32Error() != 997) return -1;
            if (WaitForSingleObject(ev, (uint)timeout) != 0)
            {
                CancelIoEx(h, ov);
                GetOverlappedResult(h, ov, out _, true);
                return 0;
            }
            return GetOverlappedResult(h, ov, out int n, false) ? n : -1;
        }
        finally
        {
            pin.Free();
            Marshal.FreeHGlobal((IntPtr)ov);
            CloseHandle(ev);
        }
    }

    public void Dispose() { h?.Dispose(); h = null; }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        public fixed ushort Reserved[17];
        public fixed ushort Counts[10];
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS caps);
    [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] b, int len);
    [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool WriteFile(SafeFileHandle h, IntPtr b, int n, IntPtr written, NativeOverlapped* ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool ReadFile(SafeFileHandle h, IntPtr b, int n, IntPtr read, NativeOverlapped* ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inLen, IntPtr outBuf, int outLen, IntPtr ret, NativeOverlapped* ov);
    [DllImport("kernel32.dll")] static extern unsafe bool GetOverlappedResult(SafeFileHandle h, NativeOverlapped* ov, out int n, bool wait);
    [DllImport("kernel32.dll")] static extern unsafe bool CancelIoEx(SafeFileHandle h, NativeOverlapped* ov);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateEvent(IntPtr sec, bool manual, bool initial, string name);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
