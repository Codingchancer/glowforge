using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using GlowForge.Drivers;
using GlowForge.Engine;
using LibreHardwareMonitor.Hardware;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]   // some measure CPU time and timing

// Bugs found in the code check of 21 Dec 2026. No real hardware: fake drivers, a fake Hue bridge, a fake fan.
public class RegressionTests
{
    const BindingFlags BF = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Call(object t, string m, params object[] a)
    {
        try { return t.GetType().GetMethod(m, BF)!.Invoke(t, a); }
        catch (TargetInvocationException e) { throw e.InnerException!; }
    }
    static object Get(object t, string f) => t.GetType().GetField(f, BF)!.GetValue(t);
    static void Set(object t, string f, object v) => t.GetType().GetField(f, BF)!.SetValue(t, v);

    sealed class FakeDriver : IRgbDriver
    {
        public string Name => "fake";
        public volatile uint Last = 0xDEAD;
        public List<RgbDevice> Detect(AppConfig c) => new();
        public bool Send(RgbDevice d, uint[] c) { Last = c[0]; return true; }
        public void Close() { }
    }

    static AppConfig Cfg() => new() { AutoCloseConflicts = false, Profiles = { new Profile { Name = "P", Layers = { Layer.Make("solid", ("color", "#FF0000")) } } } };

    static RgbDevice Device(IRgbDriver drv, string loc)
    {
        var d = new RgbDevice { Type = 4, Name = loc, Location = loc, Driver = drv };
        d.Zones.Add(new Zone { Name = "z", Count = 1 });
        d.LedNames.Add("LED");
        d.Finish();
        return d;
    }

    static LightEngine Engine(IRgbDriver drv, params RgbDevice[] ds)
    {
        var e = new LightEngine(Cfg());
        lock (e.Sync) { e.Devices.Clear(); e.Devices.AddRange(ds); e.EnsureLayouts(); }
        ((List<IRgbDriver>)Get(e, "drivers")).Add(drv);
        return e;
    }

    [Fact]
    public void A_device_turned_off_goes_dark()
    {
        var f = new FakeDriver();
        var d = Device(f, "a");
        var e = Engine(f, d);
        Call(e, "Render", 1.0, 0.016f);
        Call(e, "StartWorkers");
        Thread.Sleep(600);
        Assert.Equal(0x0000FFu, f.Last);
        lock (e.Sync) d.Layout.Enabled = false;
        Thread.Sleep(700);
        Assert.Equal(0u, f.Last);
        lock (e.Sync) d.Layout.Enabled = true;
        Thread.Sleep(700);
        Assert.Equal(0x0000FFu, f.Last);   // and comes back
        e.Blackout();
        Assert.Equal(0u, f.Last);
    }

    [Fact]
    public void Paused_with_no_window_goes_idle_and_comes_back()
    {
        var f = new FakeDriver();
        var e = Engine(f, Device(f, "a"));
        e.Suspended = true;
        e.PreviewVisible = false;
        e.Paused = true;
        e.Start();
        Thread.Sleep(300);
        Set(e, "reconnectNow", false);   // no device scan in a test
        e.Suspended = false;
        e.Touch();
        Thread.Sleep(2000);
        Assert.True(e.Idle);
        int before = e.FrameVersion;
        e.Paused = false;
        e.Touch();
        Thread.Sleep(500);
        Assert.NotEqual(before, e.FrameVersion);
        Set(e, "running", false);
        Thread.Sleep(400);
        e.Blackout();
    }

    [Theory]
    [InlineData("{\"GlowForgeProfile\":1,\"Name\":\"x\",\"Layers\":[null]}", false)]
    [InlineData("{\"GlowForgeProfile\":1,\"Name\":\"x\",\"Layers\":[{\"EffectId\":\"solid\",\"Values\":null}]}", true)]
    [InlineData("{\"GlowForgeProfile\":1,\"Name\":\"x\",\"Layers\":[{\"EffectId\":\"solid\",\"Values\":{\"color\":null},\"Blend\":null}]}", true)]
    public void Damaged_profile_files_dont_throw(string json, bool usable)
    {
        var p = Path.GetTempFileName();
        try
        {
            File.WriteAllText(p, json);
            Assert.Equal(usable, Profile.Import(p, out var note) != null);
            Assert.Equal(usable, note == null);
        }
        finally { File.Delete(p); }
    }

    [Fact]
    public void Renaming_a_profile_takes_rules_and_playlist_along()
    {
        var c = new AppConfig { Rules = { new AutoRule { Profile = "Old" }, new AutoRule { Profile = "Other" } } };
        c.Playlist.Profiles = new() { "Other", "Old" };
        c.ProfileRenamed("Old", "New");
        Assert.Equal(new[] { "New", "Other" }, c.Rules.Select(r => r.Profile));
        Assert.Equal(new[] { "Other", "New" }, c.Playlist.Profiles);
        c.ProfileRenamed("New", null);
        Assert.Equal(new[] { "Other" }, c.Playlist.Profiles);
    }

    [Fact]
    public void Every_hue_lamp_goes_off_at_exit()
    {
        var l = new HttpListener();
        l.Prefixes.Add("http://127.0.0.1:47991/");
        l.Start();
        var state = new ConcurrentDictionary<string, string>();
        new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var c = l.GetContext();
                    string body = new StreamReader(c.Request.InputStream).ReadToEnd();
                    if (c.Request.HttpMethod == "PUT") state[c.Request.Url!.AbsolutePath.Split('/')[4]] = body;
                    string answer = c.Request.HttpMethod == "PUT" ? "[]" : "{" + string.Join(",", Enumerable.Range(1, 3).Select(i => $"\"{i}\":{{\"name\":\"L{i}\",\"state\":{{\"xy\":[0,0]}}}}")) + "}";
                    c.Response.OutputStream.Write(System.Text.Encoding.UTF8.GetBytes(answer));
                    c.Response.Close();
                }
            }
            catch { }
        }) { IsBackground = true }.Start();
        var cfg = Cfg();
        cfg.HueBridge = "127.0.0.1:47991";
        cfg.HueUser = "u";
        var h = new HueDriver();
        var ds = h.Detect(cfg);
        Assert.Equal(3, ds.Count);
        var e = Engine(h, ds.ToArray());
        Call(e, "Render", 1.0, 0.016f);
        Call(e, "StartWorkers");
        Thread.Sleep(2500);
        Assert.Equal(3, state.Values.Count(s => s.Contains("\"on\":true")));
        e.Blackout();
        h.Close();
        l.Stop();
        Assert.Equal(3, state.Values.Count(s => s.Contains("\"on\":false")));
    }

    [Fact]
    public void An_unplugged_headset_receiver_doesnt_spin()
    {
        var h = (Headset)RuntimeHelpers.GetUninitializedObject(typeof(Headset));
        Set(h, "gate", new object());
        Set(h, "todo", new Queue<Action>());
        Set(h, "wake", new AutoResetEvent(false));
        Set(h, "<State>k__BackingField", new HeadsetState { Found = true, Online = true });
        Set(h, "nextPoll", Environment.TickCount64 + 30000);
        Set(h, "dev", new HidDevice());   // never opened: Read fails at once, as after unplugging
        using var p = Process.GetCurrentProcess();
        var c0 = p.TotalProcessorTime;
        var th = new Thread(() => Call(h, "Run")) { IsBackground = true };
        th.Start();
        Thread.Sleep(1500);
        p.Refresh();
        double cpu = (p.TotalProcessorTime - c0).TotalMilliseconds / 1500;
        Set(h, "stop", true);
        ((AutoResetEvent)Get(h, "wake")).Set();
        th.Join(3000);
        Assert.True(cpu < 0.4, $"used {cpu:0.00} of a core");
    }

    // ---- fans ----

    public class FakeFan : DispatchProxy
    {
        public Func<MethodInfo, object[], object> Answer;
        protected override object Invoke(MethodInfo m, object[] a) => Answer(m, a);
        public static T Make<T>(Func<MethodInfo, object[], object> answer) where T : class
        {
            var p = Create<T, FakeFan>();
            ((FakeFan)(object)p).Answer = answer;
            return p;
        }
    }

    [Fact]
    public void Fan_control_stops_after_an_error_and_during_sleep()
    {
        int writes = 0, restores = 0;
        bool broken = false;
        var mode = ControlMode.Default;
        var ctl = FakeFan.Make<IControl>((m, _) =>
        {
            if (m.Name == "SetSoftware") { writes++; if (broken) throw new IOException("chip busy"); mode = ControlMode.Software; }
            if (m.Name == "SetDefault") { restores++; mode = ControlMode.Default; }
            return m.Name == "get_ControlMode" ? mode : null;
        });
        var sensor = FakeFan.Make<ISensor>((m, _) => m.Name switch { "get_Control" => ctl, "get_Value" => (float?)40f, _ => null });
        var cfg = Cfg();
        cfg.Fans["fan"] = new FanSetting { Mode = "Fixed", Fixed = 50 };
        var header = new FanHeader { Id = "fan", Name = "Fan" };
        var port = typeof(FanService).Assembly.GetType("GlowForge.Engine.LhmFanPort")!.GetConstructors()[0].Invoke(new object?[] { sensor, null, true });
        Set(header, "Port", port);
        var fans = new FanService(cfg) { Headers = new[] { header } };
        if (FanService.ConflictingFanApp() != null) return;   // FanControl & co. running on this PC: nothing would be taken
        void Tick() { Set(fans, "nextApply", 0L); try { Call(fans, "Tick"); } catch (Exception ex) { Call(fans, "Failed", ex); } }

        Tick();
        Assert.Equal((1, true), (writes, fans.Ready));
        fans.Sleep();
        Assert.Equal((1, ControlMode.Default), (restores, mode));
        Call(fans, "Control", new List<TempReading>());   // a tick that was already past its first check
        Assert.Equal(ControlMode.Default, mode);
        Tick();
        Assert.Equal(1, writes);
        fans.Wake();
        Tick();
        Assert.Equal((2, ControlMode.Software), (writes, mode));

        broken = true;
        Set(header, "LastPct", -1f);
        Tick();
        Assert.Equal((3, ControlMode.Default, false), (writes, mode, fans.Ready));
        broken = false;
        Tick(); Tick();
        Assert.Equal(3, writes);                          // still stopped
        fans.Nudge();                                     // the user changed a setting
        Tick();
        Assert.Equal((4, true), (writes, fans.Ready));
        fans.EmergencyStop();
        Tick();
        Assert.Equal((4, ControlMode.Default), (writes, mode));
    }
}
