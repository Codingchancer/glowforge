using GlowForge.Drivers;

namespace GlowForge.Engine;

// A wireless Razer mouse (the brother's Viper V3 Pro) for the Wireless page: battery, charging and DPI. Read only;
// the mouse's settings stay with Razer Synapse.
//
// Protocol facts (public, from the openrazer device notes; no code copied): a command is a 90-byte feature report
// (91 with the report id in front) on the mouse's first interface:
//   [0] status (0 = new, 2 = done, 1 busy, 3 failed, 4 timeout, 5 not supported), [1] transaction id,
//   [2..3] remaining packets, [4] protocol 0, [5] data size, [6] command class, [7] command id, [8..87] arguments,
//   [88] XOR of bytes 2..87, [89] 0.
// The answer is read back as the same feature report a moment later (wireless mice need up to ~60 ms).
//   class 07 id 80 = battery level, arg[1] 0..255;  class 07 id 84 = charging, arg[1] 0/1;
//   class 04 id 85 = DPI, arg[1..2] x and arg[3..4] y, big-endian.
public sealed class RazerMouse : IDisposable
{
    const ushort Vid = 0x1532;
    const int ReportLen = 91;

    // product id, name, transaction id, Razer's rated battery hours
    static readonly (ushort Pid, string Name, byte Tx, int Hours)[] Models =
    {
        (0x00C1, "Razer Viper V3 Pro", 0x1F, 95),     // HyperPolling / HyperSpeed dongle
        (0x00C0, "Razer Viper V3 Pro", 0x1F, 95),     // on its cable (charging)
        (0x00DF, "Razer Viper V3 Pro SE", 0x1F, 95),
        (0x00DE, "Razer Viper V3 Pro SE", 0x1F, 95),
    };

    readonly Thread thread;
    volatile bool stop;
    readonly AutoResetEvent wake = new(false);
    HidDevice dev;
    (ushort Pid, string Name, byte Tx, int Hours) model;
    long nextPoll;
    public MouseState State { get; private set; } = new() { Name = "Razer mouse" };
    public event Action Changed;

    public RazerMouse()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Razer mouse" };
        thread.Start();
    }

    public void Refresh() { nextPoll = 0; wake.Set(); }

    // the Wireless page is open: read every 2 s, so a DPI button press shows at once (the mouse doesn't announce it)
    public volatile bool Watching;
    int PollMs => Watching ? 2000 : State.Online ? 60000 : 15000;

    void Update(Action<MouseState> change)
    {
        var s = new MouseState { Found = State.Found, Online = State.Online, Name = State.Name, Battery = State.Battery, Charging = State.Charging, Dpi = State.Dpi, RatedHours = State.RatedHours, App = "Razer Synapse" };
        change(s);
        State = s;
        Changed?.Invoke();
    }

    void Run()
    {
        while (!stop)
        {
            try
            {
                if (dev == null && !Open()) { if (State.Found) Update(s => { s.Found = false; s.Online = false; }); wake.WaitOne(15000); continue; }
                if (Environment.TickCount64 >= nextPoll) Poll();
                wake.WaitOne(1000);
            }
            catch { Drop(); wake.WaitOne(5000); }
        }
    }

    bool Open()
    {
        List<HidDevice> all;
        try { all = HidDevice.Enumerate(Vid); } catch { return false; }
        foreach (var m in Models)
        {
            // the collection that takes the 90-byte reports, the first interface first
            var cands = all.Where(d => d.Pid == m.Pid && d.FeatLen >= ReportLen)
                           .OrderByDescending(d => d.Path.Contains("mi_00", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var h in cands)
            {
                // a mouse collection belongs to Windows: a no-access handle still sends and reads feature reports
                if (!h.OpenForFeatures()) continue;
                model = m;
                dev = h;
                if (Ask(0x07, 0x80, 0x02) != null || Ask(0x07, 0x84, 0x02) != null)
                {
                    Update(s => { s.Found = true; s.Name = m.Name; s.RatedHours = m.Hours; });
                    nextPoll = 0;
                    DevLog.Write($"Razer mouse: {m.Name} ({m.Pid:X4}) found for the Wireless page");
                    return true;
                }
                // the dongle is there but the mouse is asleep: keep the handle, it shows up when it wakes
                Update(s => { s.Found = true; s.Online = false; s.Name = m.Name; s.RatedHours = m.Hours; });
                nextPoll = Environment.TickCount64 + 15000;
                return true;
            }
        }
        return false;
    }

    void Poll()
    {
        nextPoll = Environment.TickCount64 + PollMs;
        var b = Ask(0x07, 0x80, 0x02);
        if (b == null) { if (State.Online) Update(s => s.Online = false); return; }
        int battery = (int)Math.Round(b[1] * 100 / 255.0);
        bool charging = Ask(0x07, 0x84, 0x02) is { } c && c[1] != 0;
        int dpi = State.Dpi;
        if (Ask(0x04, 0x85, 0x07, 0x01) is { } d && (d[1] << 8 | d[2]) > 0) dpi = d[1] << 8 | d[2];
        charging |= model.Pid is 0x00C0 or 0x00DE;
        var st = State;
        if (st.Online && st.Battery == battery && st.Charging == charging && st.Dpi == dpi) return;   // nothing new: no repaint
        Update(s => { s.Online = true; s.Battery = battery; s.Charging = charging; s.Dpi = dpi; });
    }

    // sends one command and returns its argument bytes, or null when the mouse didn't answer it (asleep, busy)
    byte[] Ask(byte cls, byte id, byte size, params byte[] args)
    {
        var q = new byte[ReportLen];
        q[2] = model.Tx;
        q[6] = size;
        q[7] = cls;
        q[8] = id;
        args.CopyTo(q, 9);
        byte crc = 0;
        for (int i = 3; i < 89; i++) crc ^= q[i];
        q[89] = crc;
        if (!dev.SetFeature(q)) { if (!dev.SetFeature(q)) throw new IOException("Razer mouse: command refused"); }
        for (int t = 0; t < 4; t++)
        {
            Thread.Sleep(t == 0 ? 60 : 40);
            var r = new byte[ReportLen];
            if (!dev.GetFeature(r)) continue;
            // Synapse talks to the same mouse: only our own command's answer counts
            if (r[7] != cls || r[8] != id) continue;
            if (r[1] == 0x01 || r[1] == 0x00) continue;   // busy, or not answered yet
            if (r[1] != 0x02) return null;                // failed, timed out (asleep), not supported
            return r.AsSpan(9, 80).ToArray();
        }
        return null;
    }

    void Drop() { dev?.Dispose(); dev = null; }

    public void Dispose() { stop = true; wake.Set(); thread.Join(1500); Drop(); }
}

// The Wireless page's mouse: whichever of the Logitech and the Razer mouse is there (awake first).
public sealed class Mice : IDisposable
{
    readonly LogiMouse logi = new();
    readonly RazerMouse razer = new();
    public event Action Changed;

    public Mice()
    {
        logi.Changed += () => Changed?.Invoke();
        razer.Changed += () => Changed?.Invoke();
    }

    public MouseState State
    {
        get
        {
            var l = logi.State; var r = razer.State;
            if (r.Online && !l.Online) return r;
            if (l.Online) return l;
            if (r.Found && !l.Found) return r;
            return l;
        }
    }

    public void Refresh() { logi.Refresh(); razer.Refresh(); }
    public bool Watching { set { logi.Watching = value; razer.Watching = value; if (value) Refresh(); } }
    public void Dispose() { logi.Dispose(); razer.Dispose(); }
}
