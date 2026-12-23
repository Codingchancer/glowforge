using System.Diagnostics;
using System.Drawing.Imaging;
using GlowForge.OpenRgb;

namespace GlowForge.Engine;

public sealed class LightEngine : IDisposable
{
    public const int CW = 160, CH = 100;

    public readonly object Sync = new();
    public readonly AppConfig Config;
    public Profile Active;
    public readonly List<RgbDevice> Devices = new();
    public readonly OrgbClient Client = new();
    public volatile string Status = "Starting…";
    public volatile bool Paused;
    public volatile float BrightnessOverride = float.NaN;   // an automation rule's brightness (0 = off), NaN = the user's
    // true between Windows going to sleep and waking up: nothing is sent and no rescan starts
    public volatile bool Suspended;
    public float Fps;
    public bool NeedsKeys { get; private set; }
    public event Action DevicesChanged;
    // goes up whenever the preview or an LED colour changes, so the window only repaints when there's something new
    public volatile int FrameVersion;
    // set by the window: while paused, frames are only rendered if someone can see the preview
    public volatile bool PreviewVisible;
    // true while nothing on the canvas is moving and the engine has slowed down to IdleMs
    public volatile bool Idle;
    const int IdleMs = 250;
    const int StillFrames = 10;   // full-rate frames after the last movement, so throttled devices get the final colour

    readonly FrameClock clock = new();
    volatile bool touched = true;
    uint[] lastOut = Array.Empty<uint>();

    // Something the user sees was changed (a setting, layout, profile, key press): render it now, even when idle.
    public void Touch() { touched = true; clock.Wake(); }

    readonly Canvas result = new(CW, CH), scratch = new(CW, CH);
    readonly Rgba[] preview = new Rgba[CW * CH];
    readonly Ctx ctx = new();
    const double ClockSpan = 6 * 3600, FadeTime = 1.5;   // seconds
    double effectsFrom, fadeUntil;   // when the effects' clock last started over; the end of the fade after it
    Rgba[] fadeFrom;                 // the picture before the jump, while it fades out
    readonly AudioInput audio = new();
    readonly ScreenInput screen = new();
    readonly SensorInput sensors = new();
    Thread thread;
    volatile bool running;
    volatile bool reconnectNow;
    Task connectTask;

    public LightEngine(AppConfig config)
    {
        Config = config;
        Active = config.Profiles.FirstOrDefault(p => p.Name == config.ActiveProfile) ?? config.Profiles[0];
        UseDemo();
    }

    public void Start()
    {
        KeyHook.KeyDown += Touch;
        running = true;
        thread = new Thread(Loop) { IsBackground = true, Name = "GlowForge engine", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public void Reconnect() { reconnectNow = true; clock.Wake(); }

    void UseDemo()
    {
        lock (Sync)
        {
            Devices.Clear();
            Devices.AddRange(RgbDevice.Demo());
            EnsureLayouts();
        }
    }

    public void EnsureLayouts()
    {
        float bottom = 0;
        foreach (var d in Devices)
            if (Config.Layouts.TryGetValue(d.Key, out var l)) bottom = Math.Max(bottom, l.Y + l.H);
        // 8 canvas units between rows leave room for the device names drawn above each one
        float x = 4, y = bottom > 0 ? bottom + 8 : 8, rowH = 0;
        foreach (var d in Devices)
        {
            if (!Config.Layouts.TryGetValue(d.Key, out var l))
            {
                var s = d.DefaultSize();
                if (d.Name.Contains("Fan", StringComparison.OrdinalIgnoreCase) && d.Zones.All(z => z.Matrix == null))
                    s = new SizeF(18, 18);
                if (x + s.Width > CW - 2) { x = 4; y += rowH + 8; rowH = 0; }
                l = new DeviceLayout { X = x, Y = Math.Min(y, CH - s.Height), W = s.Width, H = s.Height };
                if (s.Width == s.Height && d.LedCount > 4 && d.CustomPos == null && d.Zones.All(z => z.Matrix == null)) l.Shape = "Ring";
                Config.Layouts[d.Key] = l;
                x += s.Width + 4;
                rowH = Math.Max(rowH, s.Height);
            }
            d.Layout = l;
        }
    }

    public void ArrangeAll()
    {
        lock (Sync)
        {
            foreach (var d in Devices) Config.Layouts.Remove(d.Key);
            EnsureLayouts();
        }
        Touch();
    }

    readonly List<Drivers.IRgbDriver> drivers = new();

    // Finds devices: built-in drivers first, then OpenRGB if turned on. Runs on a background task.
    void Connect()
    {
        Status = "Looking for devices…";
        // apps that hold the same devices are closed before the scan, so GlowForge can open them
        string closeNote = Config.AutoCloseConflicts ? Conflicts.CloseAll(Config) : null;
        if (closeNote != null) Thread.Sleep(1000);   // let Windows release the devices they had open
        StopWorkers();
        var old = drivers.ToList();
        drivers.Clear();
        foreach (var d in old) { try { d.Close(); } catch { } }
        Client.Close();

        var list = new List<RgbDevice>();
        var names = new List<string>();
        foreach (var drv in new Drivers.IRgbDriver[]
                 { new Drivers.GigabyteFusion2Driver(), new Drivers.CorsairK70Driver(), new Drivers.GigabyteGpuDriver(), new Drivers.LampArrayDriver(), new Drivers.WledDriver(), new Drivers.E131Driver(), new Drivers.HueDriver(), new Drivers.RazerHidDriver(), new Drivers.ChromaDriver(), new Drivers.SteelSeriesApexDriver(), new Drivers.SteelSeriesDriver(),
                   new Drivers.GoveeDriver(), new Drivers.LifxDriver(), new Drivers.NanoleafDriver(),
                   new Drivers.CorsairSdkDriver(), new Drivers.MysticLightDriver(), new Drivers.AuraDriver(), new Drivers.LogitechSdkDriver(),
                   new Drivers.PluginDriver(), new Drivers.FuryRamDriver() })
        {
            try
            {
                var found = drv.Detect(Config);
                if (found.Count > 0) { drivers.Add(drv); list.AddRange(found); names.Add(drv.Name); }
                else drv.Close();
            }
            catch (Exception ex) { DevLog.Write($"{drv.Name}: scan failed: {ex.Message}"); try { drv.Close(); } catch { } }
        }
        DevLog.Write($"scan: {list.Count} device(s): {string.Join(", ", list.Select(d => d.Name))}");
        // Lian Li controllers have no lighting driver here yet: name them in the log so a missing one can be added
        try
        {
            foreach (var h in Drivers.HidDevice.Enumerate(0x0CF2).GroupBy(h => h.Pid).Select(g => g.First()))
                DevLog.Write($"Lian Li USB device {h.Vid:X4}:{h.Pid:X4} \"{h.Product}\": no lighting driver for it yet" +
                             (Config.FanHubs ? "" : " (its fan speeds: Settings › Add devices › Fan hubs and AIO coolers)"));
        }
        catch { }

        string orgb = "";
        if (Config.UseOpenRgb)
        {
            try
            {
                Client.Connect(Config.Host, Config.Port, "GlowForge");
                int n = Client.ControllerCount();
                for (int i = 0; i < n; i++)
                {
                    var d = Client.Controller(i);
                    Client.SetCustom(d.Index);
                    list.Add(d);
                }
                orgb = $" · OpenRGB: {n} device{(n == 1 ? "" : "s")}";
            }
            catch { Client.Close(); orgb = $" · OpenRGB not found on {Config.Host}:{Config.Port}"; }
        }

        lock (Sync)
        {
            Devices.Clear();
            if (list.Count == 0) Devices.AddRange(RgbDevice.Demo());
            else Devices.AddRange(list);
            EnsureLayouts();
        }
        StartWorkers();

        string conflict = ConflictingApps();
        string note = failNote;
        failNote = null;
        Status = (list.Count == 0 ? "No devices found — demo devices shown" : $"{list.Count} device{(list.Count == 1 ? "" : "s")} ({string.Join(", ", names)})")
                 + orgb + (note != null ? " · " + note : "") + (closeNote != null ? " · " + closeNote : "") + (conflict != null ? $" · ⚠ close {conflict}, it fights over the lights" : "");
        Touch();
        DevicesChanged?.Invoke();
    }

    string ConflictingApps()
    {
        var hits = new List<string>();
        foreach (var (proc, name) in new[] { ("SignalRgb", "SignalRGB"), ("SignalRgbService", "the SignalRGB service"), ("VortxEngine", "SignalRGB"), ("RGBFusion", "RGB Fusion"), ("GigabyteControlCenter", "Gigabyte Control Center"), ("OpenRGB", "OpenRGB") })
        {
            try { if (Process.GetProcessesByName(proc).Length > 0) hits.Add(name); } catch { }
        }
        // iCUE only fights GlowForge when GlowForge isn't going through it
        try { if (!Config.Icue && Process.GetProcessesByName("iCUE").Length > 0) hits.Add("iCUE"); } catch { }
        return hits.Count == 0 ? null : string.Join(" and ", hits.Distinct());
    }

    volatile int fpsCap;   // every layer's effect can't use more than this (e.g. Screen Ambience: 30), 0 = no cap
    long nextGpuTry, nextConflictCheck;
    Task conflictTask;
    Task gpuTry;

    readonly Stopwatch time = new();   // the frames' clock; goes on when Frames starts again after an error

    // An error while drawing or sending costs that frame, not the program: the lights keep their colours for a moment.
    void Loop()
    {
        time.Start();
        reconnectNow = true;
        Survive.Run("lighting", () => running, Frames, () => touched = true);   // the lost frame may have been the last change
    }

    void Frames()
    {
        var sw = time;
        double last = sw.Elapsed.TotalSeconds, fpsT = last;
        int frames = 0, still = 0;
        bool missed = false;   // something changed while no frame was rendered: the next rendered one counts as changed
        long nextPoll = 0;
        while (running)
        {
            double frameStart = sw.Elapsed.TotalSeconds;
            long now = Environment.TickCount64;
            GameMode.Update(Config);

            bool busy = connectTask != null && !connectTask.IsCompleted;
            if (!busy && reconnectNow && !Suspended)
            {
                reconnectNow = false;
                connectTask = Task.Run(Connect);
                busy = true;
            }
            if (!busy && !Suspended && Client.Connected && now >= nextPoll)
            {
                nextPoll = now + 2000;
                try { Client.Poll(); } catch { Client.Close(); }
                if (Client.DeviceListChanged) { Client.DeviceListChanged = false; connectTask = Task.Run(Connect); }
            }

            audio.StopIfUnused();

            // something that fights over the devices started again (SignalRGB at logon, for example): close it, rescan
            if (!busy && !Suspended && Config.AutoCloseConflicts && now >= nextConflictCheck && (conflictTask == null || conflictTask.IsCompleted))
            {
                nextConflictCheck = now + 15000;
                conflictTask = Task.Run(() => { if (Conflicts.CloseAll(Config, services: false)?.StartsWith("Closed") == true) Reconnect(); });
            }

            // the GPU's RGB chip didn't answer at the last scan: ask it again every 30 s, and rescan once it does
            if (!busy && !Suspended && Drivers.GigabyteGpuDriver.Missing && now >= nextGpuTry && (gpuTry == null || gpuTry.IsCompleted))
            {
                nextGpuTry = now + 30000;
                gpuTry = Task.Run(() =>
                {
                    var g = new Drivers.GigabyteGpuDriver();
                    bool back;
                    try { back = g.Detect(Config).Count > 0; } catch { back = false; }
                    finally { try { g.Close(); } catch { } }
                    if (back) { DevLog.Write("GPU: RGB chip answers again, rescanning"); Reconnect(); }
                });
            }

            float dt = (float)Math.Min(0.1, frameStart - last);
            last = frameStart;
            // asleep, or paused with no window open: nobody would see the frame
            bool render = !Suspended && (!Paused || PreviewVisible);
            bool moving = false, poked = touched;
            // Render() is what clears `touched`; without a frame it stayed set, and a paused engine never went idle
            if (!render && poked) { touched = false; missed = true; }
            else if (render && missed) { missed = false; touched = true; }
            if (render) lock (Sync) moving = Render(frameStart, dt);
            if (!Suspended) Send();   // while paused this sends black (once: unchanged frames aren't sent again)

            frames++;
            if (frameStart - fpsT >= 1) { Fps = (float)(frames / (frameStart - fpsT)); frames = 0; fpsT = frameStart; }

            int fps = fpsCap > 0 ? Math.Min(Config.Fps, fpsCap) : Config.Fps;
            double target = 1.0 / Math.Clamp(fps, 10, 120);
            still = moving || poked || touched || busy ? 0 : still + 1;
            Idle = still > StillFrames;
            // full speed only while colours change; standing still, this thread may sleep on an efficiency core
            Qos.Set(Idle || Paused ? Qos.Level.Eco : Qos.Level.High);
            if (!Idle) { clock.Frame(target); continue; }
            clock.Idle(IdleMs);
            if (touched) still = 0;
            last = sw.Elapsed.TotalSeconds - target;   // the idle time isn't animation time: ripples must start at their beginning
        }
    }

    // Returns false when the next frame would come out the same.
    bool Render(double t, float dt)
    {
        bool dirty = touched;
        touched = false;
        // Effects work with 32-bit times, which get too coarse after days (a week: ~16 steps a second instead of 60). So
        // their clock starts over every few hours, and the picture fades across the jump.
        if (t - effectsFrom > ClockSpan)
        {
            effectsFrom = t;
            fadeFrom = (Rgba[])preview.Clone();
            fadeUntil = t + FadeTime;
        }
        ctx.T = t - effectsFrom;
        ctx.Dt = dt;
        bool needAudio = false, needScreen = false, needKeys = false, needSensors = false, needGame = false;
        int cap = 0;
        bool allCapped = true;
        foreach (var l in Active.Layers)
        {
            if (!l.Enabled) continue;
            if (l.Effect.MaxFps > 0) cap = Math.Max(cap, l.Effect.MaxFps); else allCapped = false;
            needAudio |= l.Effect.UsesAudio;
            needScreen |= l.Effect.UsesScreen;
            needKeys |= l.Effect.UsesKeys;
            needSensors |= l.Effect.UsesSensors;
            needGame |= l.Effect.UsesGame;
        }
        if (needGame) { GameInput.Shared.Want(); GameInput.Shared.Snapshot(ctx.Game); }
        if (needAudio) audio.Snapshot(ctx.Audio, dt);
        if (needScreen) { screen.Want(); screen.Snapshot(ctx.Screen); }
        if (needSensors) { sensors.Want(); sensors.Snapshot(ctx.Sys); }
        NeedsKeys = needKeys;
        fpsCap = allCapped ? cap : 0;

        foreach (var d in Devices) d.UpdateCanvasPositions();

        ctx.Keys.Clear();
        while (KeyHook.Pressed.TryDequeue(out int vk)) ctx.Keys.Add(KeyPosition(vk));

        result.Fill(Rgba.Black);
        foreach (var l in Active.Layers)
        {
            if (!l.Enabled || l.Opacity <= 0) continue;
            scratch.Fill(Rgba.Black);
            try { l.Effect.Render(scratch, ctx); } catch { continue; }
            Composite(result, scratch, l.Opacity, l.Blend);
        }
        if (fadeFrom != null && t < fadeUntil)
        {
            float old = Math.Min(1, (float)((fadeUntil - t) / FadeTime));
            for (int i = 0; i < fadeFrom.Length; i++) result.Px[i] = Rgba.Lerp(result.Px[i], fadeFrom[i], old);
        }
        else fadeFrom = null;
        if (dirty || !Bytes(result.Px).SequenceEqual(Bytes(preview)))
        {
            dirty = true;
            Array.Copy(result.Px, preview, preview.Length);
        }

        float gb = float.IsNaN(BrightnessOverride) ? Config.Brightness : BrightnessOverride;
        // Identify: the chosen LEDs breathe white for a few seconds while everything else dims
        if (identifyReq != null) { identifying = identifyReq; identifyUntil = t + 3.2; identifyReq = null; }
        if (identifying != null && t > identifyUntil) { identifying = null; dirty = true; }
        float pulse = identifying == null ? 0 : 0.25f + 0.75f * (0.5f + 0.5f * MathF.Cos((float)(identifyUntil - t) * MathF.PI * 2.5f));
        bool anyExternal = false;
        foreach (var d in Devices)
        {
            float b = gb * d.Layout.Brightness * (d.Layout.Enabled ? 1 : 0);
            Rgba? fixedCol = ParseColor(d.Layout.Color);
            HashSet<int> idSet = null;
            bool idAll = false, idHere = identifying != null && identifying.TryGetValue(d, out idSet);
            if (idHere) idAll = idSet == null;
            for (int i = 0; i < d.LedCount; i++)
            {
                var p = d.CanvasPos[i];
                var c = fixedCol ?? result.Sample(p.X, p.Y);
                float k = b;
                if (identifying != null)
                {
                    if (idAll || idHere && idSet.Contains(i)) { c = new Rgba(1, 1, 1); k = pulse; }
                    else k *= 0.12f;
                }
                int r = Rgba.Byte(c.R * k), g = Rgba.Byte(c.G * k), bl = Rgba.Byte(c.B * k);
                d.Shown[i] = Color.FromArgb(r, g, bl);
                d.Out[i] = (uint)(r | (g << 8) | (bl << 16));
            }
            if (identifying == null) ApplyZones(d, b);
            if (d.External is { } ext && identifying == null)
            {
                anyExternal = true;
                for (int i = 0; i < d.LedCount && i < ext.Length; i++)
                {
                    uint e = ext[i];
                    int r = Rgba.Byte((e & 0xFF) / 255f * b), g = Rgba.Byte(((e >> 8) & 0xFF) / 255f * b), bl = Rgba.Byte(((e >> 16) & 0xFF) / 255f * b);
                    d.Shown[i] = Color.FromArgb(r, g, bl);
                    d.Out[i] = (uint)(r | (g << 8) | (bl << 16));
                }
            }
        }
        if (TestHeaders) RenderHeaderTest(t);
        if (CountHeader >= 0) RenderCount();

        // brightness, the header test and layouts change LEDs without changing the canvas
        int total = 0;
        foreach (var d in Devices) total += d.LedCount;
        if (lastOut.Length != total) { lastOut = new uint[total]; dirty = true; }
        int at = 0;
        foreach (var d in Devices)
        {
            var part = lastOut.AsSpan(at, d.LedCount);
            var now = d.Out.AsSpan(0, d.LedCount);
            if (!now.SequenceEqual(part)) { now.CopyTo(part); dirty = true; }
            at += d.LedCount;
        }
        if (dirty) FrameVersion++;

        if (TestHeaders || CountHeader >= 0 || identifying != null || anyExternal || fadeFrom != null) return true;
        foreach (var l in Active.Layers)
            if (l.Enabled && l.Opacity > 0 && !l.Effect.Still) return true;
        return false;
    }

    // ---- per-device fixed colour and Identify ----

    volatile Dictionary<RgbDevice, HashSet<int>> identifyReq;   // a null set means the whole device
    Dictionary<RgbDevice, HashSet<int>> identifying;
    double identifyUntil;

    // Makes one device pulse white for about 3 seconds and dims the rest, so the user can see which one it is.
    public void Identify(RgbDevice d) => Identify(new Dictionary<RgbDevice, HashSet<int>> { [d] = null });

    // The same for any LEDs (a box selection or a zone).
    public void Identify(Dictionary<RgbDevice, HashSet<int>> leds) { identifyReq = leds; Touch(); }

    // Zones paint over the effect and the device colour: their own colour, or dark when the zone is off.
    void ApplyZones(RgbDevice d, float b)
    {
        foreach (var z in Config.Zones)
        {
            if (!z.Leds.TryGetValue(d.Key, out var idx)) continue;
            Rgba? col = z.Enabled ? ParseColor(z.Color) : new Rgba(0, 0, 0);
            if (col is not Rgba c) continue;
            int r = Rgba.Byte(c.R * b), g = Rgba.Byte(c.G * b), bl = Rgba.Byte(c.B * b);
            foreach (int i in idx)
            {
                if (i < 0 || i >= d.LedCount) continue;
                d.Shown[i] = Color.FromArgb(r, g, bl);
                d.Out[i] = (uint)(r | (g << 8) | (bl << 16));
            }
        }
    }

    readonly Dictionary<string, Rgba?> parsedColors = new();
    Rgba? ParseColor(string hex)
    {
        if (string.IsNullOrEmpty(hex)) return null;
        if (parsedColors.TryGetValue(hex, out var c)) return c;
        try { c = Rgba.From(ColorTranslator.FromHtml(hex)); } catch { c = null; }
        return parsedColors[hex] = c;
    }

    static ReadOnlySpan<byte> Bytes(Rgba[] px) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(px.AsSpan());

    // ---- LED counter: the first CountLeds LEDs of one header lit green, the last of them white, the rest off ----

    public volatile int CountHeader = -1, CountLeds;

    void RenderCount()
    {
        int h = CountHeader, n = CountLeds;
        foreach (var d in Devices)
        {
            if (d.Zones.Count == 0 || HeaderOf(d.Zones[0].Name) != h) continue;
            for (int i = 0; i < d.LedCount; i++)
            {
                uint c = i == n - 1 ? 0xFFFFFFu : i < n ? 0x00B000u : 0;   // Out is 0xBBGGRR
                d.Out[i] = c;
                d.Shown[i] = Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
            }
        }
    }

    // 0 = D_LED1, 1 = D_LED2, 2 = D_LED3 (IT5711 boards), -1 = not an ARGB header
    public static int HeaderOf(string zone) => zone switch { "D_LED1" => 0, "D_LED2" => 1, "D_LED3" => 2, _ => -1 };

    // ---- ARGB header test: D_LED1 red, D_LED2 blue, D_LED3 green, with a white dot walking along each ----

    public volatile bool TestHeaders;
    public string TestInfo = "";

    void RenderHeaderTest(double t)
    {
        var info = new List<string>();
        foreach (var d in Devices)
        {
            string zone = d.Zones.Count > 0 ? d.Zones[0].Name : "";
            int header = HeaderOf(zone);
            int n = d.LedCount;
            int dot = n == 0 ? -1 : (int)(t * 4) % n;   // 4 LEDs a second, easy to follow
            uint baseCol = header switch { 0 => 0x000060u, 1 => 0x600000u, 2 => 0x006000u, _ => 0 };   // dim red / blue / green (Out is 0xBBGGRR)
            for (int i = 0; i < n; i++)
            {
                uint c = header < 0 ? 0 : i == dot ? 0xFFFFFFu : baseCol;
                d.Out[i] = c;
                d.Shown[i] = Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
            }
            if (header >= 0) info.Add($"D_LED{header + 1} {header switch { 0 => "red", 1 => "blue", _ => "green" }}: {n} LEDs, white dot at {dot + 1}");
        }
        TestInfo = info.Count == 0 ? "LED test: no ARGB headers found" : "LED test · " + string.Join(" · ", info);
    }

    PointF KeyPosition(int vk)
    {
        var name = KeyHook.OpenRgbName(vk);
        RgbDevice kb = null;
        foreach (var d in Devices)
        {
            if (!d.Layout.Enabled) continue;
            int i = d.FindKey(name);
            if (i >= 0) return d.CanvasPos[i];
            if (kb == null && d.IsKeyboard && d.LedCount > 0) kb = d;
        }
        if (kb != null) return kb.CanvasPos[ctx.Rnd.Next(kb.LedCount)];
        return new PointF((float)ctx.Rnd.NextDouble() * CW, (float)ctx.Rnd.NextDouble() * CH);
    }

    static void Composite(Canvas dst, Canvas src, float opacity, string blend)
    {
        var d = dst.Px; var s = src.Px;
        for (int i = 0; i < d.Length; i++)
        {
            var sc = s[i];
            float a = sc.A * opacity;
            if (a <= 0) continue;
            var dc = d[i];
            Rgba target = blend switch
            {
                "Add" => new Rgba(MathF.Min(1, dc.R + sc.R), MathF.Min(1, dc.G + sc.G), MathF.Min(1, dc.B + sc.B)),
                "Screen" => new Rgba(1 - (1 - dc.R) * (1 - sc.R), 1 - (1 - dc.G) * (1 - sc.G), 1 - (1 - dc.B) * (1 - sc.B)),
                "Multiply" => new Rgba(dc.R * sc.R, dc.G * sc.G, dc.B * sc.B),
                "Lighten" => new Rgba(MathF.Max(dc.R, sc.R), MathF.Max(dc.G, sc.G), MathF.Max(dc.B, sc.B)),
                _ => sc,
            };
            d[i] = Rgba.Lerp(dc, target, MathF.Min(1, a)).WithA(1);
        }
    }

    // ---- one sender thread per driver: a slow device never holds up rendering or other devices ----

    sealed class Worker
    {
        const int FailLimit = 30;   // this many failed frames in a row = the device has stopped responding

        public Drivers.IRgbDriver Driver;
        public List<RgbDevice> Devices;
        public LightEngine Eng;
        public readonly AutoResetEvent Wake = new(false);
        public volatile bool Run = true;
        // Rate = frames that really reached the device per second; Ms = average time one of those frames took
        public volatile float Rate, Ms;
        public Thread Thread;

        public void Loop()
        {
            // last = what the device shows; spare = the next frame. Swapped after a send, so steady frames allocate
            // nothing. Drivers must not keep the array they get (they copy what they need).
            var last = new Dictionary<RgbDevice, uint[]>();
            var spare = new Dictionary<RgbDevice, uint[]>();
            int sends = 0, fails = 0;
            double busyMs = 0;
            long t0 = Environment.TickCount64;
            var sw = new Stopwatch();
            while (Run)
            {
                Wake.WaitOne(250);
                if (!Run) break;
                // the 250 ms timeout must not sneak frames out while Windows sleeps
                if (Eng.Suspended) { last.Clear(); continue; }
                bool dark = Eng.Paused;   // paused = lights off: black frames, sent once (or as keep-alive where a driver needs it)
                Qos.Set(Eng.Idle || dark ? Qos.Level.Eco : Qos.Level.High);
                bool wrote = false, failed = false;
                sw.Restart();
                foreach (var d in Devices)
                {
                    uint[] snap;
                    lock (Eng.Sync)
                    {
                        if (d.LedCount == 0) continue;
                        if (!spare.TryGetValue(d, out snap) || snap.Length != d.Out.Length) spare[d] = snap = new uint[d.Out.Length];
                        // a device that's turned off is sent black: skipped, it would stay lit on its last colours
                        if (dark || !d.Layout.Enabled) Array.Clear(snap);
                        else Array.Copy(d.Out, snap, snap.Length);
                    }
                    last.TryGetValue(d, out var prev);
                    if (!Driver.AlwaysSend && prev != null && prev.AsSpan().SequenceEqual(snap)) continue;
                    try
                    {
                        // a driver that isn't called every frame says false when the device didn't take the colours (Windows
                        // hasn't handed it over yet): not shown, so they're offered again
                        bool took = Driver.Send(d, snap);
                        if (!took && !Driver.AlwaysSend) continue;
                        wrote |= took;
                        last[d] = snap;
                        if (prev != null && prev.Length == snap.Length) spare[d] = prev;
                        else spare.Remove(d);
                    }
                    catch { failed = true; last.Remove(d); }
                }
                if (wrote)
                {
                    try { Driver.Flush(); }
                    catch { failed = true; last.Clear(); }
                }
                if (wrote && !failed) { sends++; busyMs += sw.Elapsed.TotalMilliseconds; }

                if (!failed) fails = 0;
                else if (++fails >= FailLimit) { fails = 0; Eng.DeviceFailed(Driver.Name); }

                long now = Environment.TickCount64;
                if (now - t0 >= 1000)
                {
                    Rate = sends * 1000f / (now - t0);
                    Ms = sends > 0 ? (float)(busyMs / sends) : 0;
                    sends = 0; busyMs = 0; t0 = now;
                }
            }
        }
    }

    readonly List<Worker> workers = new();
    readonly object workersLock = new();
    // read-only copy for the render thread and the status bar, so they never wait on a worker being stopped
    volatile Worker[] activeWorkers = Array.Empty<Worker>();

    void StartWorkers()
    {
        lock (workersLock)
        {
            if (Suspended) return;   // Windows went to sleep while devices were being found
            foreach (var drv in drivers)
            {
                List<RgbDevice> devs;
                lock (Sync) devs = Devices.Where(d => d.Driver == drv).ToList();
                if (devs.Count == 0) continue;
                var w = new Worker { Driver = drv, Devices = devs, Eng = this };
                w.Thread = new Thread(() => Survive.Run(drv.Name, () => w.Run, w.Loop)) { IsBackground = true, Name = "GlowForge " + drv.Name, Priority = ThreadPriority.AboveNormal };
                workers.Add(w);
                w.Thread.Start();
            }
            activeWorkers = workers.ToArray();
        }
    }

    void StopWorkers()
    {
        lock (workersLock)
        {
            activeWorkers = Array.Empty<Worker>();
            foreach (var w in workers) { w.Run = false; w.Wake.Set(); }
            foreach (var w in workers) w.Thread.Join(2000);
            workers.Clear();
        }
    }

    // A driver kept failing: say so and rescan (at most every 15 s, so an unplugged device doesn't cause a rescan loop).
    long nextAutoReconnect;
    volatile string failNote;

    void DeviceFailed(string driverName)
    {
        long now = Environment.TickCount64;
        if (now < Interlocked.Read(ref nextAutoReconnect)) return;
        Interlocked.Exchange(ref nextAutoReconnect, now + 15000);
        DevLog.Write($"{driverName} stopped responding: rescanning");
        failNote = $"⚠ {driverName} stopped responding, rescanned";
        Status = $"⚠ {driverName} stopped responding — rescanning devices…";
        Reconnect();
    }

    public string LedReport =>
        string.Join(" · ", activeWorkers.Select(w => $"{w.Driver.Name} {w.Rate:0}/s ({w.Ms:0.0} ms)"));

    void Send()
    {
        if (connectTask != null && !connectTask.IsCompleted) return;
        foreach (var w in activeWorkers) w.Wake.Set();
        if (!Client.Connected) return;
        RgbDevice[] devs;
        lock (Sync) devs = Devices.Where(d => d.Driver == null && !d.IsDemo).ToArray();
        foreach (var d in devs)
        {
            if (d.LedCount == 0) continue;
            var frame = Paused || !d.Layout.Enabled ? new uint[d.Out.Length] : d.Out;   // paused or turned off = dark
            if (d.LastSent != null && d.LastSent.AsSpan().SequenceEqual(frame)) continue;
            try { Client.UpdateLeds(d.Index, frame); }
            catch { Client.Close(); Status = "Lost connection to OpenRGB — use Settings > Rescan devices"; return; }
            d.LastSent = (uint[])frame.Clone();
        }
    }

    // average color of the current frame (before brightness), e.g. "#FF4300": for the local API's state
    public string PreviewAverageHex()
    {
        float r = 0, g = 0, b = 0;
        lock (Sync) foreach (var p in preview) { r += p.R; g += p.G; b += p.B; }
        int n = preview.Length;
        return $"#{Rgba.Byte(r / n):X2}{Rgba.Byte(g / n):X2}{Rgba.Byte(b / n):X2}";
    }

    readonly int[] previewPixels = new int[CW * CH];

    public void CopyPreview(Bitmap bmp)
    {
        // Wait for the lock BEFORE locking the bitmap: on the UI thread a lock wait pumps window messages,
        // and a paint arriving then drew the locked bitmap ("Bitmap region is already locked").
        lock (Sync)
        {
            for (int i = 0; i < previewPixels.Length; i++)
            {
                var p = preview[i];
                previewPixels[i] = unchecked((int)(0xFF000000u | (uint)Rgba.Byte(p.R) << 16 | (uint)Rgba.Byte(p.G) << 8 | (uint)Rgba.Byte(p.B)));
            }
        }
        var data = bmp.LockBits(new Rectangle(0, 0, CW, CH), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < CH; y++)
                System.Runtime.InteropServices.Marshal.Copy(previewPixels, y * CW, data.Scan0 + y * data.Stride, CW);
        }
        finally { bmp.UnlockBits(data); }
    }

    // Windows is going to sleep: turn the lights off and stop talking to the devices.
    public void Sleep()
    {
        Suspended = true;
        // a rescan that's halfway through would start new senders after the blackout: let it finish first
        try { connectTask?.Wait(3000); } catch { }
        Blackout();
    }

    // Windows woke up: controllers may have reset to their own effects (or lost their LED counts),
    // so find and set up every device again instead of carrying on with old handles.
    public void Wake()
    {
        Suspended = false;
        Reconnect();
        Touch();
    }

    // Turn devices off before quitting so they don't freeze on the last frame.
    public void Blackout()
    {
        StopWorkers();
        lock (Sync)
        {
            foreach (var d in Devices)
            {
                if (d.IsDemo || d.LedCount == 0) continue;
                try
                {
                    var off = new uint[d.LedCount];
                    d.Driver?.ResetThrottle();
                    if (d.Driver != null)
                    {
                        // Chroma takes ~30 updates a second for all devices together: its next device waits a moment
                        if (!d.Driver.Send(d, off) && d.Driver is Drivers.ChromaDriver) { Thread.Sleep(40); d.Driver.Send(d, off); }
                        d.Driver.Flush();
                    }
                    else if (Client.Connected) Client.UpdateLeds(d.Index, off);
                }
                catch { }
            }
            // drivers that send in the background (Hue) still have lights waiting: wait for the last "off"
            foreach (var drv in Devices.Select(d => d.Driver).Where(d => d != null).Distinct().ToList())
                try { drv.Drain(3000); } catch { }
        }
    }

    public void Dispose()
    {
        running = false;
        clock.Wake();
        thread?.Join(1000);
        // a scan that's still running would start new senders after the blackout: Suspended stops that, then let it finish
        Suspended = true;
        try { connectTask?.Wait(3000); } catch { }
        Blackout();
        foreach (var d in drivers) { try { d.Close(); } catch { } }
        KeyHook.KeyDown -= Touch;
        clock.Dispose();
        audio.Dispose();
        screen.Dispose();
        sensors.Dispose();
        Client.Dispose();
    }
}
