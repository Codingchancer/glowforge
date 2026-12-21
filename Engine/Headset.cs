using GlowForge.Drivers;

namespace GlowForge.Engine;

// Logitech PRO X 2 LIGHTSPEED (046D:0AF7) over its vendor HID interface (usage page FFA0): battery, sidetone and
// auto-off. Frames are 64-byte output reports: 51 <len> 00 <payload>. The headset's own features sit behind a
// "bridge" feature on the receiver; their indices are looked up by feature ID at connect, never hard-coded.
// G HUB may run at the same time: every open handle gets its own copy of the replies, and the headset announces
// changes, so both stay in sync.
public sealed class HeadsetState
{
    public bool Found;          // receiver plugged in
    public bool Online;         // headset on and answering
    public int Battery = -1;    // 0..100
    public bool Charging;
    public int Sidetone = -1;   // 0..100
    public int AutoOffMin = -1; // 0 = never
    public string Name = "PRO X 2 LIGHTSPEED";
}

public sealed class Headset : IDisposable
{
    const ushort Vid = 0x046D, Pid = 0x0AF7;
    const int RatedHours = 50;   // Logitech's rated battery life
    public static int HoursLeft(int battery) => battery * RatedHours / 100;

    readonly Thread thread;
    volatile bool stop;
    readonly object gate = new();
    readonly Queue<Action> todo = new();
    readonly AutoResetEvent wake = new(false);
    HidDevice dev;
    byte bridge, subBattery, subSleep, subSidetone;
    long nextPoll;
    public HeadsetState State { get; private set; } = new();
    public event Action Changed;   // from the headset thread

    public Headset()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Headset" };
        thread.Start();
    }

    public void SetSidetone(int pct) => Do(() => { if (Write(subSidetone, 0x10, 0x01, (byte)Math.Clamp(pct, 0, 100))) Update(s => s.Sidetone = Math.Clamp(pct, 0, 100)); });
    public void SetAutoOff(int minutes) => Do(() => { if (Write(subSleep, 0x10, (byte)Math.Clamp(minutes, 0, 255))) Update(s => s.AutoOffMin = minutes); });
    public void Refresh() => Do(() => nextPoll = 0);

    void Do(Action a) { lock (gate) todo.Enqueue(a); wake.Set(); }

    void Update(Action<HeadsetState> change)
    {
        var s = new HeadsetState { Found = State.Found, Online = State.Online, Battery = State.Battery, Charging = State.Charging, Sidetone = State.Sidetone, AutoOffMin = State.AutoOffMin };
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
                if (dev == null && !Connect()) { if (State.Found || State.Online) Update(s => { s.Found = false; s.Online = false; }); wake.WaitOne(10000); continue; }
                Action a = null;
                lock (gate) if (todo.Count > 0) a = todo.Dequeue();
                if (a != null) { if (State.Online) a(); continue; }
                if (Environment.TickCount64 >= nextPoll) Poll();
                // between polls: pick up what the headset announces (battery steps, G HUB changing a setting, power off)
                var r = new byte[64];
                int n = dev?.Read(r, 250) ?? -1;
                if (n < 0) throw new IOException("headset read failed");   // receiver unplugged: fails at once, so drop it and wait
                if (n > 0) Handle(r);
            }
            catch { Drop(); wake.WaitOne(3000); }
        }
    }

    bool Connect()
    {
        var d = HidDevice.Enumerate(Vid).FirstOrDefault(x => x.Pid == Pid && x.UsagePage == 0xFFA0);
        if (d == null || !d.Open()) return false;
        dev = d;
        // root (index 0) getFeature(0x0003 bridge): reply data[0] at byte 5
        var r = Ask(new byte[] { 0x00, 0x01, 0x00, 0x03 }, x => x[3] == 0x00 && x[4] == 0x01);
        if (r == null || r[5] == 0) { Drop(); return false; }
        bridge = r[5];
        Update(s => s.Found = true);
        nextPoll = 0;
        return true;
    }

    // the headset's feature indices, asked through the bridge; 0 = headset off or doesn't have it
    bool FindFeatures()
    {
        subBattery = SubIndex(0x0104); if (subBattery == 0) return false;
        subSleep = SubIndex(0x0108);
        subSidetone = SubIndex(0x0604);
        return true;
    }

    byte SubIndex(ushort id)
    {
        var r = Sub(0x00, 0x00, (byte)(id >> 8), (byte)id);
        return r == null || r.Length < 11 ? (byte)0 : r[10];
    }

    void Poll()
    {
        nextPoll = Environment.TickCount64 + (State.Online ? 30000 : 8000);
        if (!State.Online && !FindFeatures()) return;   // headset off or out of range: try again soon
        var b = Sub(subBattery, 0x00);
        if (b == null) { if (State.Online) Update(s => s.Online = false); return; }
        int sidetone = State.Sidetone, sleep = State.AutoOffMin;
        if (subSidetone != 0 && Sub(subSidetone, 0x00) is { } st) sidetone = st[12];
        if (subSleep != 0 && Sub(subSleep, 0x00) is { } sl) sleep = sl[10];
        Update(s => { s.Online = true; s.Battery = Math.Min(100, (int)b[10]); s.Charging = b[12] is 1 or 2; s.Sidetone = sidetone; s.AutoOffMin = sleep; });
    }

    // unasked messages from the headset (sw id 0) and other apps' replies: keep the state current
    void Handle(byte[] r)
    {
        if (r[0] != 0x51 || r[3] != bridge || r[4] >> 4 != 1 || r[8] == 0xFF || r[8] == 0) return;
        byte sub = r[8];
        if (sub == subBattery && (r[9] & 0xF0) == 0) Update(s => { s.Online = true; s.Battery = Math.Min(100, (int)r[10]); s.Charging = r[12] is 1 or 2; });
        else if (sub == subSidetone && (r[9] & 0xF0) == 0) Update(s => s.Sidetone = r[12]);
        else if (sub == subSleep && (r[9] & 0xF0) == 0) Update(s => s.AutoOffMin = r[10]);
    }

    bool Write(byte sub, byte fn, params byte[] prm) => sub != 0 && Sub(sub, fn, prm) != null;

    // a headset feature call through the bridge: reply is the bridge message with the same sub index and function
    byte[] Sub(byte sub, byte fn, params byte[] prm)
    {
        var msg = new byte[] { 0x00, sub, (byte)(fn | 1) }.Concat(prm).ToArray();
        var payload = new byte[] { bridge, 0x11, 0x00, (byte)msg.Length }.Concat(msg).ToArray();
        var r = Ask(payload, x => x[3] == bridge && x[4] >> 4 == 1 && (x[8] == sub && x[9] == (fn | 1) || x[8] == 0xFF));
        return r == null || r[8] == 0xFF ? null : r;
    }

    byte[] Ask(byte[] payload, Func<byte[], bool> match)
    {
        var f = new byte[64];
        f[0] = 0x51; f[1] = (byte)(payload.Length + 1);
        payload.CopyTo(f, 3);
        if (!dev.Write(f)) throw new IOException("headset write failed");
        long until = Environment.TickCount64 + 600;
        while (Environment.TickCount64 < until)
        {
            var r = new byte[64];
            int n = dev.Read(r, 200);
            if (n < 0) throw new IOException("headset read failed");
            if (n == 0) continue;
            if (r[0] == 0x51 && r[1] > 3 && match(r)) return r;
            Handle(r);
        }
        return null;
    }

    void Drop() { dev?.Dispose(); dev = null; }

    public void Dispose() { stop = true; wake.Set(); thread.Join(1500); Drop(); }
}
