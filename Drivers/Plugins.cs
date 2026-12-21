using System.Runtime.CompilerServices;
using GlowForge.Engine;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;
using JsEngine = Jint.Engine;

namespace GlowForge.Drivers;

// Device plugins: one JavaScript file per product in the "plugins" folder next to GlowForge.exe, so anyone can add
// a USB HID device without changing GlowForge. The format is GlowForge's own (see docs/Plugins.md); the device
// calls are named like SignalRGB's (device.write, device.send_report…) so authors of those plugins feel at home.
//
// Each plugin runs in its own small JavaScript engine (Jint) with no file, network or .NET access: it can only talk
// to the HID device it was matched to. Memory, run time and recursion are capped. A plugin that keeps throwing is
// switched off. Nothing here is loaded (not even the JavaScript engine) unless a plugin file exists.
//
// Because GlowForge runs as administrator, plugins run with its rights too: the folder must only be writable by
// administrators, which it is when GlowForge is installed in Program Files.
public sealed class PluginDriver : IRgbDriver
{
    public string Name => "Plugins";
    public bool AlwaysSend => true;
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "plugins");

    readonly Dictionary<RgbDevice, PluginDevice> devs = new();

    public static string[] Files()
    {
        try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.js") : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var files = Files();
        return files.Length == 0 ? new List<RgbDevice>() : DetectWith(files);
    }

    // kept apart so the JavaScript engine's assembly is only loaded when there is a plugin
    [MethodImpl(MethodImplOptions.NoInlining)]
    List<RgbDevice> DetectWith(string[] files)
    {
        var list = new List<RgbDevice>();
        var taken = new HashSet<string>();   // one plugin per HID interface
        foreach (var file in files)
        {
            PluginInfo info;
            try { info = PluginDevice.ReadInfo(file); }
            catch (Exception ex) { DevLog.Write($"plugin {Path.GetFileName(file)}: can't be read: {Short(ex)}"); continue; }
            List<HidDevice> hids;
            try { hids = HidDevice.Enumerate(info.Vid); } catch { continue; }
            foreach (var h in hids)
            {
                if (!info.Pids.Contains(h.Pid) || taken.Contains(h.Path)) continue;
                if (info.UsagePage != null && h.UsagePage != info.UsagePage) continue;
                if (info.Usage != null && h.Usage != info.Usage) continue;
                if (!h.Open()) continue;
                try
                {
                    var p = new PluginDevice(file, info, h);
                    var d = p.Start(this);
                    taken.Add(h.Path);
                    lock (devs) devs[d] = p;
                    list.Add(d);
                    DevLog.Write($"plugin {Path.GetFileName(file)}: {d.Name}, {d.LedCount} LEDs");
                }
                catch (Exception ex) { DevLog.Write($"plugin {Path.GetFileName(file)}: start failed: {Short(ex)}"); h.Dispose(); }
            }
        }
        return list;
    }

    internal static string Short(Exception ex) => ex.InnerException?.Message ?? ex.Message;

    public bool Send(RgbDevice d, uint[] colors)
    {
        PluginDevice p;
        lock (devs) if (!devs.TryGetValue(d, out p)) return false;
        return p.Render(colors);
    }

    public void ResetThrottle() { lock (devs) foreach (var p in devs.Values) p.ResetThrottle(); }

    public void Close()
    {
        lock (devs)
        {
            foreach (var p in devs.Values) p.Stop();
            devs.Clear();
        }
    }
}

public sealed class PluginInfo
{
    public string Name = "Plugin device", Type = "Unknown";
    public ushort Vid;
    public HashSet<ushort> Pids = new();
    public ushort? UsagePage, Usage;
}

public sealed class PluginDevice
{
    const int MaxFps = 60, ErrorLimit = 10;
    readonly string file;
    readonly PluginInfo info;
    readonly HidDevice hid;
    JsEngine js;
    JsValue render, shutdown;
    JsArray colorArray;
    int gapMs = 33, errors;
    double nextAt;
    uint[] last;
    bool dead;

    public PluginDevice(string file, PluginInfo info, HidDevice hid) { this.file = file; this.info = info; this.hid = hid; }

    static JsEngine NewEngine() => new(o => o.Strict().LimitMemory(32_000_000).TimeoutInterval(TimeSpan.FromSeconds(3)).LimitRecursion(256).MaxStatements(5_000_000));

    // the exports that say which device a plugin is for, read without touching any hardware
    public static PluginInfo ReadInfo(string file)
    {
        var e = NewEngine();
        // module-level code may call the device, but reading the info must not touch any hardware:
        // a stand-in with the same functions, all doing nothing
        var stub = new JsObject(e);
        foreach (var f in new[] { "write", "send_report", "get_report", "read", "pause", "log" })
            stub.Set(f, new ClrFunction(e, f, (_, _) => JsValue.Undefined));
        stub.Set("vendorId", 0); stub.Set("productId", 0);
        e.SetValue("device", stub);
        e.Modules.Add("p", File.ReadAllText(file));
        var ns = e.Modules.Import("p");
        var info = new PluginInfo
        {
            Name = Str(ns.Get("Name")) ?? Path.GetFileNameWithoutExtension(file),
            Type = Str(ns.Get("Type")) ?? "Unknown",
            Vid = (ushort)Num(ns.Get("VendorId")),
        };
        var pids = ns.Get("ProductIds");
        if (pids is JsArray a) for (uint i = 0; i < a.Length; i++) info.Pids.Add((ushort)Num(a[i]));
        else if (!pids.IsUndefined()) info.Pids.Add((ushort)Num(pids));
        if (ns.Get("UsagePage") is JsNumber up) info.UsagePage = (ushort)up.AsNumber();
        if (ns.Get("Usage") is JsNumber us) info.Usage = (ushort)us.AsNumber();
        if (info.Vid == 0 || info.Pids.Count == 0) throw new InvalidDataException("VendorId and ProductIds are needed");
        return info;
    }

    public RgbDevice Start(PluginDriver driver)
    {
        js = NewEngine();
        js.SetValue("device", DeviceApi());
        js.Modules.Add("p", File.ReadAllText(file));
        var ns = js.Modules.Import("p");
        render = ns.Get("Render");
        shutdown = ns.Get("Shutdown");
        if (render is not Jint.Native.Function.Function) throw new InvalidDataException("Render(colors) is missing");
        if (ns.Get("FrameRate") is JsNumber fr) gapMs = 1000 / Math.Clamp((int)fr.AsNumber(), 1, MaxFps);

        // LEDs: names (Leds) or a count (LedCount); positions optional, in any units (Positions: [[x, y], …])
        var names = new List<string>();
        if (ns.Get("Leds") is JsArray ln) for (uint i = 0; i < ln.Length; i++) names.Add(Str(ln[i]) ?? $"LED {i + 1}");
        else for (int i = 0, n = Math.Clamp((int)Num(ns.Get("LedCount")), 0, 2048); i < n; i++) names.Add($"LED {i + 1}");
        if (names.Count == 0) throw new InvalidDataException("Leds or LedCount is needed");

        int type = System.Array.FindIndex(RgbDevice.TypeNames, t => t.Equals(info.Type, StringComparison.OrdinalIgnoreCase));
        var d = new RgbDevice
        {
            Type = type < 0 ? RgbDevice.TypeNames.Length - 1 : type, Name = info.Name, Vendor = "Plugin",
            Location = $"plugin:{Path.GetFileNameWithoutExtension(file)}:{hid.Path}", Port = "USB · " + Path.GetFileName(file), Driver = driver,
        };
        d.Zones.Add(new Zone { Name = "LEDs", Count = names.Count });
        d.LedNames.AddRange(names);
        if (ns.Get("Positions") is JsArray pa && pa.Length == names.Count)
        {
            var pts = new PointF[names.Count];
            for (uint i = 0; i < pa.Length; i++)
                pts[i] = pa[i] is JsArray xy && xy.Length >= 2 ? new PointF((float)Num(xy[0]), (float)Num(xy[1])) : default;
            float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            float w = Math.Max(1, maxX - minX), h = Math.Max(1, maxY - minY);
            d.CustomPos = pts.Select(p => new PointF(0.03f + 0.94f * (p.X - minX) / w, 0.05f + 0.9f * (p.Y - minY) / h)).ToArray();
            d.PreferredSize = new SizeF(Math.Clamp(w * 4, 8, 150), Math.Clamp(h * 4, 4, 90));
        }
        d.Finish();

        var zeros = new JsValue[names.Count * 3];
        System.Array.Fill(zeros, (JsValue)JsNumber.Create(0));
        colorArray = new JsArray(js, zeros);
        if (ns.Get("Initialize") is Jint.Native.Function.Function init) js.Invoke(init);
        return d;
    }

    // what a plugin can do: talk to its own HID interface, wait a little, write to devices.log
    JsObject DeviceApi()
    {
        var o = new JsObject(js);
        void Fn(string name, Func<JsValue, JsValue[], JsValue> f) => o.Set(name, new ClrFunction(js, name, f));
        Fn("write", (_, a) => (hid.Write(Bytes(a, 0, hid.OutLen)) ? JsBoolean.True : JsBoolean.False));
        Fn("send_report", (_, a) => (hid.SetFeature(Bytes(a, 0, hid.FeatLen)) ? JsBoolean.True : JsBoolean.False));
        Fn("get_report", (_, a) =>
        {
            var b = Bytes(a, 0, hid.FeatLen);
            return hid.GetFeature(b) ? ToJs(b) : new JsArray(js);
        });
        Fn("read", (_, a) =>
        {
            var b = new byte[Math.Max(1, (int)hid.InLen)];
            int n = hid.Read(b, Math.Clamp(a.Length > 1 ? (int)Num(a[1]) : 50, 0, 500));
            return n > 0 ? ToJs(b.AsSpan(0, n).ToArray()) : new JsArray(js);
        });
        Fn("pause", (_, a) => { Thread.Sleep(Math.Clamp(a.Length > 0 ? (int)Num(a[0]) : 1, 0, 100)); return JsValue.Undefined; });
        Fn("log", (_, a) => { DevLog.Write($"plugin {Path.GetFileName(file)}: {(a.Length > 0 ? a[0].ToString() : "")}"); return JsValue.Undefined; });
        o.Set("productId", (int)hid.Pid);
        o.Set("vendorId", (int)hid.Vid);
        return o;
    }

    JsArray ToJs(byte[] b)
    {
        var v = new JsValue[b.Length];
        for (int i = 0; i < b.Length; i++) v[i] = JsNumber.Create(b[i]);
        return new JsArray(js, v);
    }

    // a JS array of numbers -> exactly `len` bytes (padded with zeros), as HID reports must be
    static byte[] Bytes(JsValue[] args, int index, int len)
    {
        var b = new byte[Math.Max(1, len)];
        if (args.Length > index && args[index] is JsArray a)
            for (uint i = 0; i < a.Length && i < b.Length; i++) b[i] = (byte)Num(a[i]);
        return b;
    }

    public bool Render(uint[] colors)
    {
        if (dead) return false;
        // a high-resolution clock: TickCount64 moves in ~15.6 ms steps on Windows, which held a 60 FPS plugin to ~30.
        // The gate is a little shorter than the gap, so a frame that wakes a moment early isn't dropped.
        double now = DriverHelp.NowMs();
        if (now < nextAt || (last != null && colors.AsSpan().SequenceEqual(last))) return false;
        nextAt = now + gapMs * 0.8;
        for (int i = 0; i < colors.Length && i * 3 + 2 < colorArray.Length; i++)
        {
            uint c = colors[i];
            colorArray[(uint)(i * 3)] = JsNumber.Create((int)(c & 0xFF));
            colorArray[(uint)(i * 3 + 1)] = JsNumber.Create((int)((c >> 8) & 0xFF));
            colorArray[(uint)(i * 3 + 2)] = JsNumber.Create((int)((c >> 16) & 0xFF));
        }
        try
        {
            js.Invoke(render, colorArray);
            // only a frame the plugin took counts as shown: after an error the same colours are tried again
            last = (uint[])colors.Clone();
            errors = 0;
            return true;
        }
        catch (Exception ex)
        {
            DevLog.Write($"plugin {Path.GetFileName(file)}: Render failed: {PluginDriver.Short(ex)}");
            if (++errors >= ErrorLimit) { dead = true; DevLog.Write($"plugin {Path.GetFileName(file)}: switched off after {ErrorLimit} errors in a row"); }
            return false;
        }
    }

    // the black frame at exit goes out even if a frame went out a moment ago
    public void ResetThrottle() => nextAt = 0;

    public void Stop()
    {
        try { if (!dead && shutdown is Jint.Native.Function.Function f) js.Invoke(f); } catch { }
        hid.Dispose();
    }

    static string Str(JsValue v) => v is JsString s ? s.ToString() : null;
    static double Num(JsValue v) => v is JsNumber n ? n.AsNumber() : 0;
}
