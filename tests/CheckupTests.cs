using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json.Nodes;
using GlowForge.Drivers;
using GlowForge.Engine;
using NAudio.CoreAudioApi;
using RAMSPDToolkit.I2CSMBus;
using RAMSPDToolkit.I2CSMBus.Interop;
using Xunit;

// Bugs found in the code check of 23 Dec 2026. No real lights: local sockets, a fake driver, a fake memory bus.
public class CheckupTests
{
    const BindingFlags BF = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Get(object t, string f) => t.GetType().GetField(f, BF)!.GetValue(t);
    static void Set(object t, string f, object v) => t.GetType().GetField(f, BF)!.SetValue(t, v);

    static RgbDevice Device(IRgbDriver drv, int leds)
    {
        var d = new RgbDevice { Name = "test", Location = "test", Driver = drv, Layout = new DeviceLayout() };
        d.Zones.Add(new Zone { Name = "z", Count = leds });
        for (int i = 0; i < leds; i++) d.LedNames.Add("LED " + i);
        d.Finish();
        return d;
    }

    static AppConfig Cfg(string effect = "solid") => new() { AutoCloseConflicts = false, Profiles = { new Profile { Name = "P", Layers = { Layer.Make(effect) } } } };

    [Theory]
    [InlineData(typeof(LifxDriver), "bulbs", "Bulb")]
    [InlineData(typeof(GoveeDriver), "lights", "Light")]
    [InlineData(typeof(NanoleafDriver), "devs", "Panels")]
    public void LightsOffIsSentRightAfterAnotherColour(Type type, string dict, string nested)
    {
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var drv = (IRgbDriver)Activator.CreateInstance(type)!;
        try
        {
            var d = Device(drv, 1);
            var light = Activator.CreateInstance(type.GetNestedType(nested, BindingFlags.NonPublic)!, true)!;
            Set(light, "Ep", rx.Client.LocalEndPoint);
            light.GetType().GetField("Ids")?.SetValue(light, new ushort[] { 1 });
            ((IDictionary)Get(drv, dict)).Add(d, light);
            Assert.True(drv.Send(d, new uint[] { 0x0000FF }));
            Assert.False(drv.Send(d, new uint[] { 0x00FF00 }));   // normal frames stay paced
            drv.ResetThrottle();                                  // what exit and sleep do before the black frame
            Assert.True(drv.Send(d, new uint[] { 0 }));
        }
        finally { drv.Close(); }
    }

    sealed class LateDriver : IRgbDriver
    {
        public volatile bool Ready;
        public volatile int Taken;
        public string Name => "late";
        public List<RgbDevice> Detect(AppConfig c) => new();
        public bool Send(RgbDevice d, uint[] c) { if (!Ready) return false; Taken++; return true; }
        public void Close() { }
    }

    [Fact]
    public void AStillColourIsOfferedAgainUntilTheDeviceTakesIt()
    {
        var eng = new LightEngine(Cfg());
        var drv = new LateDriver();
        var d = Device(drv, 1);
        d.Out[0] = 0xFF;
        var type = typeof(LightEngine).GetNestedType("Worker", BindingFlags.NonPublic)!;
        var w = Activator.CreateInstance(type, true)!;
        Set(w, "Driver", drv); Set(w, "Devices", new List<RgbDevice> { d }); Set(w, "Eng", eng);
        var th = new Thread(() => type.GetMethod("Loop")!.Invoke(w, null)) { IsBackground = true };
        th.Start();
        Thread.Sleep(600);
        drv.Ready = true;
        Thread.Sleep(900);
        Set(w, "Run", false);
        th.Join(1000);
        Assert.Equal(1, drv.Taken);   // sent once it could be, and only once
    }

    sealed class FakeBus : SMBusInterface
    {
        public bool FailApply;
        public string Shown = "";
        readonly byte[] reg = new byte[256];
        protected override int I2CSMBusXfer(byte addr, byte rw, byte cmd, int size, SMBusData data)
        {
            if (cmd != 0x08) { reg[cmd] = data.ByteData; return 0; }
            if (data.ByteData != 0x44) return 0;
            if (FailApply) return -1;
            Shown = reg[0x50] > 0 ? "red" : reg[0x52] > 0 ? "blue" : "black";
            return 0;
        }
        protected override int I2CXfer(byte a, byte b, int? c, byte[] d) => -1;
    }

    [Fact]
    public void RamColoursAreSentAgainAfterAFailedWrite()
    {
        var bus = new FakeBus();
        var drv = new FuryRamDriver();
        var d = Device(drv, 12);
        Set(drv, "bus", bus); Set(drv, "dev", d);
        ((List<int>)Get(drv, "slots")).Add(1);
        uint[] red = Enumerable.Repeat(0x0000FFu, 12).ToArray(), blue = Enumerable.Repeat(0xFF0000u, 12).ToArray();
        drv.Send(d, red);
        Assert.Equal("red", bus.Shown);
        Thread.Sleep(30);
        bus.FailApply = true;
        Assert.Throws<IOException>(() => drv.Send(d, blue));
        bus.FailApply = false;
        Thread.Sleep(30);
        Assert.True(drv.Send(d, blue));
        Assert.Equal("blue", bus.Shown);
        Thread.Sleep(30);
        Assert.False(drv.Send(d, blue));   // shown now: no more bus traffic
    }

    [Fact]
    public void AnimationsStaySmoothAfterTwoWeeksAndDontJump()
    {
        var eng = new LightEngine(Cfg("rainbow"));
        var render = typeof(LightEngine).GetMethod("Render", BF)!;
        var preview = (Rgba[])Get(eng, "preview");
        const double day = 86400;
        // the clock starts over on the first frame here, the fade is over after 1.5 s
        render.Invoke(eng, new object[] { 14 * day, 0.016f });
        render.Invoke(eng, new object[] { 14 * day + 2, 0.016f });
        int moved = 0;
        for (int i = 1; i <= 60; i++)
        {
            long before = eng.FrameVersion;
            render.Invoke(eng, new object[] { 14 * day + 2 + i / 60.0, 0.016f });
            if (eng.FrameVersion != before) moved++;
        }
        Assert.InRange(moved, 55, 60);

        // across the next jump two pictures in a row stay close
        double t = 14 * day + 6 * 3600 - 0.1;
        render.Invoke(eng, new object[] { t, 0.016f });
        double worst = 0;
        bool startedOver = false;
        for (int i = 1; i < 120; i++)
        {
            var was = (Rgba[])preview.Clone();
            double from = (double)Get(eng, "effectsFrom");
            render.Invoke(eng, new object[] { t + i / 60.0, 0.016f });
            startedOver |= (double)Get(eng, "effectsFrom") != from;
            worst = Math.Max(worst, was.Zip(preview, (a, b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B)).Average());
        }
        Assert.True(startedOver);
        Assert.InRange(worst, 0, 0.1);
    }

    [Fact]
    public void SoundCaptureStopsWhenUnusedAndStartsAgain()
    {
        using var a = new AudioInput();
        var st = new AudioState();
        a.Snapshot(st, 0.02f);
        if (Get(a, "cap") == null) return;   // no sound output on this PC
        a.StopIfUnused();
        Thread.Sleep(300);
        Assert.NotNull(Get(a, "cap"));       // just used: goes on
        Set(a, "lastUse", Environment.TickCount64 - 60000);
        a.StopIfUnused();
        var sw = Stopwatch.StartNew();
        while (Get(a, "cap") != null && sw.ElapsedMilliseconds < 3000) Thread.Sleep(20);
        Assert.Null(Get(a, "cap"));
        a.Snapshot(st, 0.02f);
        sw.Restart();
        while ((Get(a, "cap") as WasapiCapture)?.CaptureState != CaptureState.Capturing && sw.ElapsedMilliseconds < 3000) Thread.Sleep(20);
        Assert.Equal(CaptureState.Capturing, (Get(a, "cap") as WasapiCapture)?.CaptureState);
    }

    sealed class QuietStream : MemoryStream
    {
        public QuietStream() : base(new byte[] { 1, 2, 3 }) { }
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken c = default)
        {
            if (Position < Length) return Read(b.Span);
            await Task.Delay(Timeout.Infinite, c);
            return 0;
        }
    }

    [Fact]
    public async Task AStalledUpdateDownloadGivesUp()
    {
        var got = new MemoryStream();
        await Assert.ThrowsAsync<IOException>(() => Updater.Copy(new QuietStream(), got, TimeSpan.FromMilliseconds(300)));
        Assert.Equal(3, got.Length);
        var all = new MemoryStream();
        var data = new byte[300_000];
        new Random(1).NextBytes(data);
        await Updater.Copy(new MemoryStream(data), all, TimeSpan.FromSeconds(5));
        Assert.Equal(data, all.ToArray());
    }

    // a full config, saved, then with every single null-able value in it set to null, one at a time
    [Fact]
    public void ASettingsFileWithNullsStillStarts()
    {
        var cfg = Cfg();
        cfg.Zones.Add(new LedZone { Name = "Z", Leds = { ["dev"] = new List<int> { 1 } } });
        cfg.Rules.Add(new AutoRule());
        cfg.Curves.Add(new FanCurve());
        cfg.Fans["fan"] = new FanSetting { Cal = new FanCalibration() };
        cfg.Layouts["dev"] = new DeviceLayout();
        cfg.Playlist.Profiles.Add("P");
        cfg.Wled.Add("10.0.0.1");
        try
        {
            cfg.Save();
            string good = File.ReadAllText(AppConfig.FilePath);
            var paths = new List<string>();
            void Walk(JsonNode n)
            {
                if (n is JsonObject o) foreach (var (_, v) in o) { if (v is JsonObject or JsonArray || v?.GetValueKind() == System.Text.Json.JsonValueKind.String) paths.Add(v.GetPath()); Walk(v); }
                else if (n is JsonArray a) foreach (var v in a) { if (v != null) paths.Add(v.GetPath()); Walk(v); }
            }
            Walk(JsonNode.Parse(good));
            Assert.True(paths.Count > 60);
            foreach (var path in paths)
            {
                var root = JsonNode.Parse(good)!;
                bool done = false;
                void Null(JsonNode n)
                {
                    if (n is JsonObject o) foreach (var k in o.Select(x => x.Key).ToList()) { if (done) return; if (o[k]?.GetPath() == path) { o[k] = null; done = true; return; } Null(o[k]); }
                    else if (n is JsonArray a) for (int i = 0; i < a.Count; i++) { if (done) return; if (a[i]?.GetPath() == path) { a[i] = null; done = true; return; } Null(a[i]); }
                }
                Null(root);
                Assert.True(done, path);
                File.WriteAllText(AppConfig.FilePath, root.ToJsonString());
                try
                {
                    var c = AppConfig.Load();
                    var eng = new LightEngine(c);
                    typeof(LightEngine).GetMethod("Render", BF)!.Invoke(eng, new object[] { 1.0, 0.016f });
                    _ = c.Rules.Select(r => r.Apps.Length + r.Days.Length + r.From.Length).Sum() + c.Curves.Sum(x => x.Inputs.Count + x.Points.Length) + c.Fans.Values.Sum(f => f.Label.Length) + c.Playlist.Profiles.Count;
                    c.Save();
                }
                catch (Exception e) { Assert.Fail(path + " = null: " + (e.InnerException ?? e)); }
            }
        }
        finally { File.Delete(AppConfig.FilePath); }
    }

    [Fact]
    public void SavingWaitsForTheFanThread()
    {
        var cfg = Cfg();
        for (int i = 0; i < 30; i++) cfg.Fans["f" + i] = new FanSetting();
        bool stop = false;
        var th = new Thread(() => { for (int k = 0; !Volatile.Read(ref stop); k++) { lock (cfg) { cfg.Fans["n"] = new FanSetting(); cfg.Fans.Remove("n"); } if (k % 50 == 0) Thread.Yield(); } });
        th.Start();
        try { for (int i = 0; i < 40; i++) cfg.Save(); }
        finally { Volatile.Write(ref stop, true); th.Join(); File.Delete(AppConfig.FilePath); }
    }

    [Theory]
    [InlineData("127.0.0.1", 6742, true)]
    [InlineData("LocalHost", 6742, true)]
    [InlineData("127.0.0.1", 6743, false)]
    [InlineData("192.168.1.9", 6742, false)]
    public void GlowForgeKnowsItsOwnOpenRgbPort(string host, int port, bool us) =>
        Assert.Equal(us, new AppConfig { Host = host, Port = port, OrgbServerPort = 6742 }.OpenRgbIsUs);

    // an error outside an effect (here: a device without its LED positions) used to end the whole program
    [Fact]
    public void AnErrorWhileDrawingDoesntStopTheLights()
    {
        var eng = new LightEngine(Cfg("rainbow"));
        Set(eng, "running", true);
        Set(eng, "connectTask", new TaskCompletionSource().Task);   // no scan of the real hardware
        var th = new Thread(() => typeof(LightEngine).GetMethod("Loop", BF)!.Invoke(eng, null)) { IsBackground = true };
        eng.PreviewVisible = true;
        th.Start();
        try
        {
            Thread.Sleep(400);
            long before = eng.FrameVersion;
            Assert.True(before > 0);
            lock (eng.Sync) eng.Devices.Add(null);
            Thread.Sleep(600);
            Assert.True(th.IsAlive);
            lock (eng.Sync) eng.Devices.Remove(null);
            Thread.Sleep(1200);
            long back = eng.FrameVersion;
            Thread.Sleep(500);
            Assert.True(eng.FrameVersion > back + 5, "the lights go on moving");
        }
        finally { Set(eng, "running", false); th.Join(2000); }
        Assert.False(th.IsAlive);
        string log = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"));
        Assert.Equal(1, log.Split("(lighting: skipped").Length - 1);   // written down once, not for every frame
        File.Delete(Path.Combine(AppContext.BaseDirectory, "crash.log"));
    }

    [Fact]
    public void OnlyPawnIosOwnSignatureIsAccepted()
    {
        var check = typeof(LightEngine).Assembly.GetType("GlowForge.UI.Installer")!.GetMethod("SignedByPawnIo", BF | BindingFlags.Static)!;
        bool Ok(string f) => (bool)check.Invoke(null, new object[] { f })!;
        Assert.False(Ok(typeof(CheckupTests).Assembly.Location));                                    // not signed
        Assert.False(Ok(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "coreclr.dll")));   // validly signed, by Microsoft
        string real = @"C:\Program Files\PawnIO\PawnIOUtil.exe";
        if (!File.Exists(real)) return;
        Assert.True(Ok(real));
        string changed = Path.Combine(Path.GetTempPath(), "gf-pawnio-changed.exe");
        var b = File.ReadAllBytes(real);
        b[b.Length / 3] ^= 1;
        File.WriteAllBytes(changed, b);
        try { Assert.False(Ok(changed)); } finally { File.Delete(changed); }
    }

    static readonly Updater.Release Rel = new(new Version(9, 9), "v9.9", "x.exe", "u", 1, "", "");
    static Exception Http(int code) => new HttpRequestException("x", null, (HttpStatusCode)code);

    [Fact]
    public void AFailedDownloadIsTriedAgainForTenMinutes()
    {
        var r = new Updater.Retry();
        long now = 1000;
        var waits = new List<long>();
        while (r.Failed(Rel, Http(504), now))
        {
            long start = now;
            Assert.False(r.Due(now));
            while (!r.Due(now)) now += 1000;
            waits.Add((now - start) / 1000);
            Assert.True(waits.Count < 10);
        }
        Assert.Equal(new long[] { 30, 120, 420 }, waits);
        Assert.Null(r.Release);                          // gave up: the user is told
        Assert.False(r.Due(now + 1_000_000));
        Assert.True(r.Failed(Rel, Http(504), now));      // the next update starts fresh
        r.Clear();
        Assert.False(r.Failed(Rel, Http(404), now));     // gone: no point
        Assert.Null(r.Release);
    }

    [Fact]
    public void OnlyPassingErrorsAreRetriedAndTheMessageIsReadable()
    {
        foreach (var e in new[] { Http(500), Http(502), Http(504), Http(429), Http(408), new HttpRequestException("no such host"), new TaskCanceledException(), new IOException("The download stopped") })
            Assert.True(Updater.IsTemporary(e), e.Message);
        foreach (var e in new[] { Http(404), Http(403), new InvalidOperationException(), new UnauthorizedAccessException(), new DirectoryNotFoundException() })
            Assert.False(Updater.IsTemporary(e), e.GetType().Name);
        Assert.Equal("GitHub is busy right now.", Updater.Explain(Http(504)));
    }
}
