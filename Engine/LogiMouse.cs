using System.Text;
using GlowForge.Drivers;

namespace GlowForge.Engine;

// A Logitech LIGHTSPEED mouse behind its USB receiver (046D:C547), over HID++ 2.0 long reports (usage page FF00,
// usage 2, 20 bytes): 11 <device> <feature index> <function<<4 | sw id> <params>. Read only: battery (0x1004
// unified battery) and the DPI in use (0x2202). The mouse keeps its DPI steps and buttons in onboard profiles
// that G HUB writes, so GlowForge doesn't change them.
public sealed class MouseState
{
    public bool Found;          // receiver plugged in
    public bool Online;         // mouse awake and answering
    public string Name = "Logitech mouse";
    public int Battery = -1;
    public bool Charging;
    public int Dpi = -1;
    public int RatedHours = LogiMouse.RatedHours;   // the maker's battery life figure, for "hours left"
    public string App = "G HUB";                   // where the mouse's own settings are made
    public int HoursLeft => Math.Max(0, Battery) * RatedHours / 100;
}

public sealed class LogiMouse : IDisposable
{
    const ushort Vid = 0x046D;
    static readonly ushort[] Receivers = { 0xC547, 0xC539, 0xC53A, 0xC53F, 0xC541, 0xC545 };   // LIGHTSPEED receivers
    const byte Sw = 0x0A;
    public const int RatedHours = 130;   // G502 X LIGHTSPEED, Logitech's figure
    public static int HoursLeft(int battery) => battery * RatedHours / 100;

    readonly Thread thread;
    volatile bool stop;
    readonly AutoResetEvent wake = new(false);
    HidDevice dev;
    byte di, fBattery, fDpi;
    long nextPoll;
    public MouseState State { get; private set; } = new();
    public event Action Changed;

    public LogiMouse()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Mouse" };
        thread.Start();
    }

    public void Refresh() { nextPoll = 0; wake.Set(); }

    // the Wireless page is open: read every 2 s, so a DPI button press shows at once (the mouse doesn't announce it)
    public volatile bool Watching;
    int PollMs => Watching ? 2000 : State.Online ? 60000 : 15000;

    void Update(Action<MouseState> change)
    {
        var s = new MouseState { Found = State.Found, Online = State.Online, Name = State.Name, Battery = State.Battery, Charging = State.Charging, Dpi = State.Dpi, RatedHours = State.RatedHours, App = State.App };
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
                if (dev == null && !Open()) { if (State.Found) Update(s => { s.Found = false; s.Online = false; }); wake.WaitOne(10000); continue; }
                if (Environment.TickCount64 >= nextPoll) Poll();
                var r = new byte[20];
                int n = dev.Read(r, 300);
                if (n < 0) throw new IOException("mouse read failed");
                if (n > 0) Handle(r);
            }
            catch { Drop(); wake.WaitOne(3000); }
        }
    }

    bool Open()
    {
        var d = HidDevice.Enumerate(Vid).FirstOrDefault(x => Receivers.Contains(x.Pid) && x.UsagePage == 0xFF00 && x.Usage == 0x0002);
        if (d == null || !d.Open()) return false;
        dev = d;
        di = 0;
        Update(s => s.Found = true);
        nextPoll = 0;
        return true;
    }

    // first device on the receiver that reports a battery; its name and feature indices
    bool Find()
    {
        for (byte i = 1; i <= 6; i++)
        {
            if (Ask(i, 0x00, 0x10) == null) continue;   // nothing paired there, or asleep
            byte bat = Index(i, 0x1004);
            if (bat == 0) continue;
            di = i; fBattery = bat; fDpi = Index(i, 0x2202);
            string name = Name(i);
            if (name.Length > 0) Update(s => s.Name = name);
            return true;
        }
        return false;
    }

    byte Index(byte dev, ushort id) => Ask(dev, 0x00, 0x00, (byte)(id >> 8), (byte)id) is { } r ? r[4] : (byte)0;

    string Name(byte dev)
    {
        byte f = Index(dev, 0x0005);
        if (f == 0 || Ask(dev, f, 0x00) is not { } l) return "";
        int len = l[4];
        var sb = new StringBuilder();
        for (int o = 0; o < len; o += 16)
        {
            if (Ask(dev, f, 0x10, (byte)o) is not { } r) return "";
            sb.Append(Encoding.ASCII.GetString(r, 4, Math.Min(16, len - o)));
        }
        return sb.ToString().Trim('\0', ' ');
    }

    void Poll()
    {
        nextPoll = Environment.TickCount64 + PollMs;
        if (di == 0 && !Find()) { if (State.Online) Update(s => s.Online = false); return; }
        var b = Ask(di, fBattery, 0x10);
        if (b == null) { di = 0; if (State.Online) Update(s => s.Online = false); return; }
        int dpi = State.Dpi;
        if (fDpi != 0 && Ask(di, fDpi, 0x50, 0) is { } d) dpi = d[5] << 8 | d[6];
        int bat = Math.Min(100, (int)b[4]); bool chg = b[6] is 1 or 2 or 3;
        var st = State;
        if (st.Online && st.Battery == bat && st.Charging == chg && st.Dpi == dpi) return;   // nothing new: no repaint
        Update(s => { s.Online = true; s.Battery = bat; s.Charging = chg; s.Dpi = dpi; });
    }

    // what the mouse and receiver announce on their own: battery steps, the mouse waking or sleeping
    void Handle(byte[] r)
    {
        // receiver: device connection (HID++ 1.0 notification 0x41); bit 6 of byte 4 set = link lost
        if (r[0] is 0x10 or 0x11 && r[2] == 0x41)
        {
            bool lost = (r[4] & 0x40) != 0;
            if (lost) { if (State.Online) Update(s => s.Online = false); }
            else { di = 0; nextPoll = 0; }
            return;
        }
        if (r[0] == 0x11 && di != 0 && r[1] == di && r[2] == fBattery && (r[3] & 0xF0) == 0 && (r[3] & 0x0F) == 0)
            Update(s => { s.Online = true; s.Battery = Math.Min(100, (int)r[4]); s.Charging = r[6] is 1 or 2 or 3; });
    }

    byte[] Ask(byte dev, byte feat, byte fn, params byte[] p)
    {
        var f = new byte[20];
        f[0] = 0x11; f[1] = dev; f[2] = feat; f[3] = (byte)(fn | Sw);
        p.CopyTo(f, 4);
        if (!this.dev.Write(f)) throw new IOException("mouse write failed");
        long until = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < until)
        {
            var r = new byte[20];
            int n = this.dev.Read(r, 200);
            if (n < 0) throw new IOException("mouse read failed");
            if (n == 0) continue;
            if (r[1] == dev && r[0] == 0x10 && r[2] == 0x8F) return null;   // HID++ 1.0 error: no such device / asleep
            if (r[1] == dev && r[2] == 0xFF && r[3] == feat) return null;   // HID++ 2.0 error
            if (r[1] == dev && r[2] == feat && r[3] == (fn | Sw)) return r;
            Handle(r);
        }
        return null;
    }

    void Drop() { dev?.Dispose(); dev = null; di = 0; }

    public void Dispose() { stop = true; wake.Set(); thread.Join(1500); Drop(); }
}
