using System.Runtime.InteropServices;
using System.Text;
using GlowForge.Engine;
using Microsoft.Win32;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Bridges to the makers' own lighting SDKs. Each needs the maker's app installed and running, and each is off until
// the user turns it on (Settings › Add devices). GlowForge ships none of their files: it loads the copy that the
// maker's app installed, or that the user put next to GlowForge.exe.

// Corsair iCUE SDK v4: every device iCUE drives, with real LED positions. iCUE must be running, with "Enable SDK"
// on in its settings. The SDK runtime (iCUESDK.x64_2019.dll) comes with Corsair's free iCUE SDK download: put it next
// to GlowForge.exe. GlowForge asks iCUE for exclusive lighting control while it runs and gives it back on exit.
public sealed class CorsairSdkDriver : IRgbDriver
{
    public string Name => "Corsair iCUE";
    public bool AlwaysSend => false;
    public const string Dll = "iCUESDK.x64_2019.dll";

    [StructLayout(LayoutKind.Sequential)] struct Version3 { public int Major, Minor, Patch; }
    [StructLayout(LayoutKind.Sequential)] struct SessionChanged { public int State; public Version3 Client, Server, Host; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DeviceInfo
    {
        public int Type;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Serial;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Model;
        public int LedCount, ChannelCount;
    }
    [StructLayout(LayoutKind.Sequential)] struct LedPosition { public uint Id; public double X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct LedColor { public uint Id; public byte R, G, B, A; }
    [StructLayout(LayoutKind.Sequential)] struct Filter { public uint Mask; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void StateHandler(IntPtr ctx, ref SessionChanged e);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ConnectFn(StateHandler h, IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DisconnectFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetDevicesFn(ref Filter f, int max, [Out] DeviceInfo[] devs, out int n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] delegate int GetPositionsFn(string id, int max, [Out] LedPosition[] pos, out int n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] delegate int SetColorsFn(string id, int n, [In] LedColor[] colors);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] delegate int ControlFn(string id, int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] delegate int ReleaseFn(string id);

    // the library stays loaded for the life of the process: iCUE's client keeps threads that call back into it
    static IntPtr lib;
    static ConnectFn connect; static DisconnectFn disconnect; static GetDevicesFn getDevices; static GetPositionsFn getPositions;
    static SetColorsFn setColors; static ControlFn requestControl; static ReleaseFn releaseControl;
    static StateHandler handler;
    static volatile int state;

    static readonly int[] TypeMap = { 19, 5, 6, 7, 8, 9, 3, 4, 1, 3, 0, 2, 17, 10 };   // iCUE type bit -> GlowForge type

    readonly Dictionary<RgbDevice, (string Id, LedColor[] Buf)> devs = new();

    static bool Load()
    {
        if (lib != IntPtr.Zero) return true;
        var path = Path.Combine(AppContext.BaseDirectory, Dll);
        if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out lib)) { lib = IntPtr.Zero; return false; }
        T F<T>(string name) where T : Delegate => NativeLibrary.TryGetExport(lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
        connect = F<ConnectFn>("CorsairConnect"); disconnect = F<DisconnectFn>("CorsairDisconnect");
        getDevices = F<GetDevicesFn>("CorsairGetDevices"); getPositions = F<GetPositionsFn>("CorsairGetLedPositions");
        setColors = F<SetColorsFn>("CorsairSetLedColors"); requestControl = F<ControlFn>("CorsairRequestControl");
        releaseControl = F<ReleaseFn>("CorsairReleaseControl");
        return connect != null && getDevices != null && getPositions != null && setColors != null;
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (!cfg.Icue) return list;
        if (!Load()) { DevLog.Write($"iCUE: {Dll} not found next to GlowForge.exe (it comes with Corsair's iCUE SDK)"); return list; }
        if (state != 6)
        {
            handler ??= (IntPtr _, ref SessionChanged e) => state = e.State;
            connect(handler, IntPtr.Zero);
            for (int i = 0; i < 30 && state != 6; i++) Thread.Sleep(100);   // connected = 6
            if (state != 6) { DevLog.Write($"iCUE: no connection (state {state}); is iCUE running with its SDK turned on?"); return list; }
        }
        var infos = new DeviceInfo[64];
        var filter = new Filter { Mask = 0xFFFFFFFF };
        if (getDevices(ref filter, infos.Length, infos, out int n) != 0) return list;
        for (int i = 0; i < n; i++)
        {
            var info = infos[i];
            if (info.LedCount <= 0) continue;
            var pos = new LedPosition[Math.Min(512, info.LedCount)];
            if (getPositions(info.Id, pos.Length, pos, out int pn) != 0 || pn <= 0) continue;
            requestControl?.Invoke(info.Id, 1);   // exclusive lighting: iCUE's own effects pause
            int type = 19;
            for (int b = 0; b < 14; b++) if ((info.Type & (1 << b)) != 0) { type = TypeMap[b + 1 < TypeMap.Length ? b + 1 : 0]; break; }
            var d = new RgbDevice { Type = type, Name = "Corsair " + info.Model.Trim(), ShortName = info.Model.Trim(), Vendor = "Corsair", Serial = info.Serial, Location = "icue:" + info.Id, Port = "iCUE", Driver = this };
            d.Zones.Add(new Zone { Name = "LEDs", Count = pn });
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            for (int k = 0; k < pn; k++) { minX = Math.Min(minX, pos[k].X); maxX = Math.Max(maxX, pos[k].X); minY = Math.Min(minY, pos[k].Y); maxY = Math.Max(maxY, pos[k].Y); }
            double w = Math.Max(1, maxX - minX), h = Math.Max(1, maxY - minY);
            var custom = new PointF[pn];
            var buf = new LedColor[pn];
            for (int k = 0; k < pn; k++)
            {
                d.LedNames.Add($"LED {k + 1}");
                custom[k] = new PointF((float)(0.03 + 0.94 * (pos[k].X - minX) / w), (float)(0.05 + 0.9 * (pos[k].Y - minY) / h));
                buf[k] = new LedColor { Id = pos[k].Id, A = 255 };
            }
            d.CustomPos = custom;
            // millimetres (keyboards, mice) keep their shape; 4 canvas units per 25 mm, like a key
            if (type is 5 or 6 or 7 or 1) d.PreferredSize = new SizeF((float)Math.Clamp(w / 6, 8, 150), (float)Math.Clamp(h / 6, 4, 90));
            d.Finish();
            lock (devs) devs[d] = (info.Id, buf);
            list.Add(d);
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        (string Id, LedColor[] Buf) s;
        lock (devs) if (!devs.TryGetValue(d, out s)) return false;
        for (int i = 0; i < s.Buf.Length && i < colors.Length; i++) { s.Buf[i].R = R(colors[i]); s.Buf[i].G = G(colors[i]); s.Buf[i].B = B(colors[i]); }
        int err = setColors(s.Id, s.Buf.Length, s.Buf);
        if (err == 1) throw new IOException("iCUE isn't connected");   // engine rescans
        return err == 0;
    }

    public void Close()
    {
        lock (devs)
        {
            foreach (var (id, _) in devs.Values) try { releaseControl?.Invoke(id); } catch { }
            devs.Clear();
        }
    }
}

// MSI Mystic Light SDK: MSI boards, graphics cards and other MSI lighting through MSI Center (needs admin, which
// GlowForge has). Each lighting area is one LED. The SDK file (MysticLight_SDK_x64.dll) is looked for next to
// GlowForge.exe, then in MSI Center's folders.
public sealed class MysticLightDriver : IRgbDriver
{
    public string Name => "MSI Mystic Light";
    public bool AlwaysSend => false;
    public const string Dll = "MysticLight_SDK_x64.dll";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InfoFn([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] types, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] counts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ColorFn([MarshalAs(UnmanagedType.BStr)] string type, uint index, uint r, uint g, uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int StyleFn([MarshalAs(UnmanagedType.BStr)] string type, uint index, [MarshalAs(UnmanagedType.BStr)] string style);

    static IntPtr lib;
    static InitFn init, release; static InfoFn info; static ColorFn setColor; static StyleFn setStyle;
    readonly Dictionary<RgbDevice, (string Type, uint[] Last)> devs = new();

    static bool Load()
    {
        if (lib != IntPtr.Zero) return true;
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, Dll),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "MSI", "MSI Center", "Mystic Light", Dll),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MSI", "MSI Center", "Mystic Light", Dll),
        };
        foreach (var c in candidates)
            if (File.Exists(c) && NativeLibrary.TryLoad(c, out lib)) break;
        if (lib == IntPtr.Zero) return false;
        T F<T>(string name) where T : Delegate => NativeLibrary.TryGetExport(lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
        init = F<InitFn>("MLAPI_Initialize"); release = F<InitFn>("MLAPI_Release"); info = F<InfoFn>("MLAPI_GetDeviceInfo");
        setColor = F<ColorFn>("MLAPI_SetLedColor"); setStyle = F<StyleFn>("MLAPI_SetLedStyle");
        return init != null && info != null && setColor != null;
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (!cfg.MysticLight) return list;
        if (!Load()) { DevLog.Write($"Mystic Light: {Dll} not found (install MSI Center, or put the SDK file next to GlowForge.exe)"); return list; }
        int r = init();
        if (r != 0) { DevLog.Write($"Mystic Light: initialize failed ({r}); is MSI Center running?"); return list; }
        if (info(out var types, out var counts) != 0 || types == null) return list;
        for (int i = 0; i < types.Length; i++)
        {
            if (!int.TryParse(counts?[i], out int n) || n <= 0) continue;
            string t = types[i];
            for (uint k = 0; k < n; k++) setStyle?.Invoke(t, k, "Steady");   // colours only show in the steady style
            var d = new RgbDevice { Type = t.Contains("VGA") ? 2 : t.Contains("MB") ? 0 : 19, Name = "MSI " + t.Replace("MSI_", "").Replace('_', ' '), Vendor = "MSI", Location = "mysticlight:" + t, Port = "MSI Center", Driver = this };
            d.Zones.Add(new Zone { Name = "Areas", Count = n });
            for (int k = 0; k < n; k++) d.LedNames.Add($"Area {k + 1}");
            d.Finish();
            lock (devs) devs[d] = (t, null);
            list.Add(d);
        }
        return list;
    }

    // each call takes a few ms inside MSI's service: only the areas that changed are sent
    public bool Send(RgbDevice d, uint[] colors)
    {
        (string Type, uint[] Last) s;
        lock (devs) if (!devs.TryGetValue(d, out s)) return false;
        for (int i = 0; i < colors.Length; i++)
        {
            if (s.Last != null && s.Last[i] == colors[i]) continue;
            int r = setColor(s.Type, (uint)i, R(colors[i]), G(colors[i]), B(colors[i]));
            if (r != 0) throw new IOException($"Mystic Light refused a colour ({r})");
        }
        lock (devs) devs[d] = (s.Type, (uint[])colors.Clone());
        return true;   // every area shows its colour now (false would mean: not shown, send it again)
    }

    public void Close() { lock (devs) devs.Clear(); }
}

// ASUS Aura (Armoury Crate's LightingService) through its COM SDK, "aura.sdk.1". Each device's lights are LEDs.
public sealed class AuraDriver : IRgbDriver
{
    public string Name => "ASUS Aura";
    public bool AlwaysSend => false;
    dynamic sdk;
    readonly Dictionary<RgbDevice, (dynamic Dev, int Count)> devs = new();

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (!cfg.Aura) return list;
        try
        {
            var t = Type.GetTypeFromProgID("aura.sdk.1");
            if (t == null) { DevLog.Write("Aura: SDK not registered (install Armoury Crate)"); return list; }
            sdk = Activator.CreateInstance(t);
            sdk.SwitchMode();   // software control: Armoury Crate's own effects pause
            dynamic all = sdk.Enumerate(0);
            int i = 0;
            foreach (dynamic dev in all)
            {
                int n = (int)dev.Lights.Count;
                if (n <= 0) continue;
                string name = (string)dev.Name;
                var d = new RgbDevice { Type = 0, Name = "ASUS " + name, ShortName = name, Vendor = "ASUS", Location = $"aura:{i++}:{name}", Port = "Armoury Crate", Driver = this };
                d.Zones.Add(new Zone { Name = "LEDs", Count = n });
                for (int k = 0; k < n; k++) d.LedNames.Add($"LED {k + 1}");
                d.Finish();
                devs[d] = (dev, n);
                list.Add(d);
            }
        }
        catch (Exception ex) { DevLog.Write("Aura: " + ex.Message); }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (!devs.TryGetValue(d, out var s)) return false;
        try
        {
            for (int i = 0; i < s.Count && i < colors.Length; i++) s.Dev.Lights[i].Color = colors[i] & 0xFFFFFF;   // 0x00BBGGRR, same as GlowForge
            s.Dev.Apply();
            return true;
        }
        catch (COMException ex) { throw new IOException("Aura: " + ex.Message); }
    }

    public void Close()
    {
        devs.Clear();
        try { if (sdk != null) sdk.ReleaseControl(0); } catch { }
        sdk = null;
    }
}

// Logitech G HUB through the Logitech LED SDK: one colour for every LIGHTSYNC device G HUB manages (mice, headsets,
// speakers). G HUB registers its SDK library under a fixed class id; GlowForge loads that library.
// Windows Dynamic Lighting (the LampArray driver) is better where a device supports it: per-LED and no G HUB.
public sealed class LogitechSdkDriver : IRgbDriver
{
    public string Name => "Logitech G HUB";
    public bool AlwaysSend => false;
    const string ClsidKey = @"SOFTWARE\Classes\CLSID\{a6519e67-7632-4375-afdf-caa889744403}\ServerBinary";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool InitFn([MarshalAs(UnmanagedType.LPStr)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool TargetFn(int target);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool LightFn(int r, int g, int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ShutdownFn();

    static IntPtr lib;
    static InitFn init; static TargetFn target; static LightFn light; static ShutdownFn shutdown;
    bool open;

    static string ServerPath()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var k = root.OpenSubKey(ClsidKey);
                if (k?.GetValue("") is string p && File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        if (!cfg.LogitechSdk) return list;
        if (lib == IntPtr.Zero)
        {
            var p = ServerPath();
            if (p == null || !NativeLibrary.TryLoad(p, out lib)) { DevLog.Write("Logitech: G HUB's LED SDK wasn't found (is G HUB installed?)"); lib = IntPtr.Zero; return list; }
            T F<T>(string name) where T : Delegate => NativeLibrary.TryGetExport(lib, name, out var x) ? Marshal.GetDelegateForFunctionPointer<T>(x) : null;
            init = F<InitFn>("LogiLedInitWithName"); target = F<TargetFn>("LogiLedSetTargetDevice");
            light = F<LightFn>("LogiLedSetLighting"); shutdown = F<ShutdownFn>("LogiLedShutdown");
        }
        if (init == null || light == null) { DevLog.Write("Logitech: G HUB's LED library has no LogiLed functions"); return list; }
        if (!init("GlowForge")) { DevLog.Write("Logitech: G HUB didn't accept GlowForge (is G HUB running?)"); return list; }
        open = true;
        target?.Invoke(0x7);   // monochrome, RGB and per-key devices
        var d = new RgbDevice { Type = 6, Name = "Logitech G devices (G HUB)", ShortName = "Logitech G", Vendor = "Logitech", Location = "logitech:ghub", Port = "G HUB", Driver = this };
        d.Zones.Add(new Zone { Name = "All", Count = 1 });
        d.LedNames.Add("All devices");
        d.PreferredSize = new SizeF(10, 10);
        d.Finish();
        list.Add(d);
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (!open || colors.Length == 0) return false;
        uint c = colors[0];
        // the SDK takes percentages
        return light(R(c) * 100 / 255, G(c) * 100 / 255, B(c) * 100 / 255);
    }

    public void Close()
    {
        if (open) try { shutdown?.Invoke(); } catch { }
        open = false;
    }
}
