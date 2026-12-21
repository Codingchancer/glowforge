using GlowForge.Drivers;
using LibreHardwareMonitor.Hardware;

namespace GlowForge.Engine;

// One controllable fan or pump output: a motherboard header (through LibreHardwareMonitor) or a channel of a USB
// fan hub / AIO cooler. The fan service treats them all the same: curves, floors, ramps, spin test, BIOS hand-back.
public interface IFanPort
{
    float? Rpm { get; }
    float? Percent { get; }
    bool InSoftware { get; }   // GlowForge's speed is in force (false: the board, the hub or the cooler decides)
    bool Guarded => false;     // the fan guard process can hand it back if GlowForge is killed
    bool IsPump => false;      // pumps never go below MinPercent and are never calibrated (a stopped pump overheats)
    float MinPercent => FanService.HardMin;
    void SetSoftware(float pct);
    void SetDefault();         // back to the board / hub / cooler's own control
}

sealed class LhmFanPort : IFanPort
{
    readonly ISensor control, fan;
    readonly bool guarded;
    public LhmFanPort(ISensor control, ISensor fan, bool guarded = true) { this.control = control; this.fan = fan; this.guarded = guarded; }
    public float? Rpm => fan?.Value;
    public float? Percent => control.Value;
    public bool InSoftware => control.Control.ControlMode == ControlMode.Software;
    public bool Guarded => guarded;   // false when the fan guard can't read this chip's saved BIOS values
    public void SetSoftware(float pct) => control.Control.SetSoftware(pct);
    public void SetDefault() => control.Control.SetDefault();
    public string RpmName => fan?.Name;
}

// A USB fan hub or AIO. Poll() reads speeds and temperatures once a second on the fan thread.
abstract class FanHub : IDisposable
{
    public string Name = "", Key = "";
    public readonly List<(string Id, string Name, IFanPort Port)> Ports = new();
    public readonly List<(string Id, string Name, float? Value)> Temps = new();
    protected HidDevice Hid;
    public abstract void Poll();
    public virtual void Dispose() { foreach (var p in Ports) try { if (p.Port.InSoftware) p.Port.SetDefault(); } catch { } Hid?.Dispose(); }

    // Finds the supported hubs and coolers (Settings › Fan hubs and AIO coolers). Protocol facts are from liquidctl's
    // documentation and NZXT/Lian Li device behaviour; no code is copied.
    public static List<FanHub> Discover()
    {
        var list = new List<FanHub>();
        try { list.AddRange(LianLiUni.Find()); } catch (Exception ex) { FanService.Log("Lian Li hub scan: " + ex.Message); }
        try { list.AddRange(NzxtKraken.Find()); } catch (Exception ex) { FanService.Log("NZXT Kraken scan: " + ex.Message); }
        return list;
    }
}

// Lian Li UNI FAN hubs (SL, AL, SL-Infinity, SL V2, AL V2): 4 fan groups. Speeds are HID output reports with id 0xE0;
// RPMs come from input report 0xE0. "PWM sync" hands a group back to the motherboard's fan header.
sealed class LianLiUni : FanHub
{
    enum Kind { SL, AL, SLI, SLV2, ALV2 }
    static readonly (ushort Pid, Kind Kind, string Name)[] Models =
    {
        (0x7750, Kind.SL, "Lian Li UNI SL"), (0xA100, Kind.SL, "Lian Li UNI SL"), (0xA101, Kind.AL, "Lian Li UNI AL"),
        (0xA102, Kind.SLI, "Lian Li UNI SL-Infinity"), (0xA103, Kind.SLV2, "Lian Li UNI SL V2"),
        (0xA104, Kind.ALV2, "Lian Li UNI AL V2"), (0xA105, Kind.SLV2, "Lian Li UNI SL V2"),
    };

    Kind kind;
    readonly float?[] rpm = new float?[4];

    public static IEnumerable<FanHub> Find()
    {
        foreach (var h in HidDevice.Enumerate(0x0CF2))
        {
            var m = Models.FirstOrDefault(x => x.Pid == h.Pid);
            if (m.Name == null || h.OutLen < 4 || !h.Open()) continue;
            var hub = new LianLiUni { kind = m.Kind, Hid = h, Name = m.Name, Key = $"lianli:{h.Pid:X4}" };
            for (int i = 0; i < 4; i++) hub.Ports.Add(($"{hub.Key}:fan{i + 1}", $"{m.Name} fan group {i + 1}", new Port(hub, i)));
            yield return hub;
        }
    }

    byte SyncPrefix => kind switch { Kind.SL => 0x31, Kind.AL => 0x42, _ => 0x62 };

    byte SpeedByte(float pct)
    {
        int p = (int)Math.Round(Math.Clamp(pct, 0, 100));
        return kind switch
        {
            Kind.SL or Kind.AL => (byte)(p == 0 ? 0x28 : (800 + 11 * p) / 19),
            Kind.SLI => (byte)(p == 0 ? 0x0A : (int)((250 + 17.5 * p) / 20)),
            _ => (byte)(p == 0 ? 0x07 : (200 + 19 * p) / 21),
        };
    }

    void Out(params byte[] data)
    {
        var b = new byte[Hid.OutLen];
        Array.Copy(data, b, Math.Min(data.Length, b.Length));
        if (!Hid.Write(b)) throw new IOException($"{Name} didn't accept a command");
    }

    public override void Poll()
    {
        var b = new byte[Math.Max(65, (int)Hid.InLen)];
        b[0] = 0xE0;
        if (!Hid.GetInputReport(b)) { Array.Fill(rpm, null); return; }
        int off = kind is Kind.SLV2 or Kind.ALV2 ? 2 : 1;
        for (int i = 0; i < 4; i++) rpm[i] = b[off + i * 2] << 8 | b[off + i * 2 + 1];
    }

    sealed class Port : IFanPort
    {
        readonly LianLiUni hub; readonly int ch;
        float? pct; bool soft;
        public Port(LianLiUni hub, int ch) { this.hub = hub; this.ch = ch; }
        public float? Rpm => hub.rpm[ch];
        public float? Percent => soft ? pct : null;
        public bool InSoftware => soft;
        public void SetSoftware(float p)
        {
            if (!soft) hub.Out(0xE0, 0x10, hub.SyncPrefix, (byte)(0x10 << ch));   // motherboard sync off for this group
            hub.Out(0xE0, (byte)(0x20 + ch), 0x00, hub.SpeedByte(p));
            soft = true; pct = p;
        }
        public void SetDefault()
        {
            hub.Out(0xE0, 0x10, hub.SyncPrefix, (byte)(0x11 << ch));                // motherboard sync on again
            soft = false; pct = null;
        }
    }
}

// NZXT Kraken X53/X63/X73 (pump) and Z53/Z63/Z73, Kraken 2023/2024 (pump and radiator fans).
// A speed is a 40-point duty curve for liquid temperatures 20–59 °C (report 0x72); GlowForge sends a flat one.
// Back to default = the cooler's own liquid-temperature curve (written by GlowForge: pump 60→100 %, fans 30→100 %).
sealed class NzxtKraken : FanHub
{
    static readonly (ushort Pid, string Name, bool HasFan, bool Polled, bool Gen2023)[] Models =
    {
        (0x2007, "NZXT Kraken X", false, false, false), (0x2014, "NZXT Kraken X", false, false, false),
        (0x3008, "NZXT Kraken Z", true, true, false), (0x300E, "NZXT Kraken 2023", true, true, true),
        (0x3012, "NZXT Kraken 2024 Elite RGB", true, true, true), (0x3014, "NZXT Kraken 2024 Plus", true, true, true),
    };

    bool polled, gen2023;
    float? liquid, pumpRpm, pumpDuty, fanRpm, fanDuty;

    public static IEnumerable<FanHub> Find()
    {
        foreach (var h in HidDevice.Enumerate(0x1E71))
        {
            var m = Models.FirstOrDefault(x => x.Pid == h.Pid);
            if (m.Name == null || h.OutLen < 44 || !h.Open()) continue;
            var k = new NzxtKraken { Hid = h, Name = m.Name, Key = $"kraken:{h.Pid:X4}", polled = m.Polled, gen2023 = m.Gen2023 };
            k.Ports.Add(($"{k.Key}:pump", $"{m.Name} pump", new Port(k, pump: true)));
            if (m.HasFan) k.Ports.Add(($"{k.Key}:fan", $"{m.Name} fans", new Port(k, pump: false)));
            yield return k;
        }
    }

    byte[] Channel(bool pump) => pump ? new byte[] { 0x01, (byte)(gen2023 ? 0x01 : 0x00), 0x00 }
                                      : new byte[] { 0x02, (byte)(gen2023 ? 0x01 : 0x00), (byte)(gen2023 ? 0x01 : 0x00) };

    // duty for each liquid temperature from 20 to 59 °C
    void Curve(bool pump, Func<int, float> duty)
    {
        var b = new byte[Hid.OutLen];
        b[0] = 0x72;
        Channel(pump).CopyTo(b, 1);
        for (int i = 0; i < 40; i++) b[4 + i] = (byte)Math.Clamp((int)Math.Round(duty(20 + i)), pump ? 20 : 0, 100);
        if (!Hid.Write(b)) throw new IOException($"{Name} didn't accept a speed");
    }

    public override void Poll()
    {
        var b = new byte[Math.Max(64, (int)Hid.InLen)];
        if (polled)
        {
            var q = new byte[Hid.OutLen];
            q[0] = 0x74; q[1] = 0x01;
            if (!Hid.Write(q)) { liquid = null; return; }
        }
        // status reports start with 0x75; other reports (firmware, lighting) are skipped
        for (int i = 0; i < 4; i++)
        {
            int n = Hid.Read(b, 150);
            if (n <= 0) break;
            if (b[0] != 0x75) continue;
            liquid = b[15] == 0xFF && b[16] == 0xFF ? null : b[15] + b[16] / 10f;
            pumpRpm = b[18] << 8 | b[17];
            pumpDuty = b[19];
            if (polled) { fanRpm = b[24] << 8 | b[23]; fanDuty = b[25]; }
            Temps.Clear();
            Temps.Add(($"{Key}:liquid", $"{Name}: liquid", liquid));
            return;
        }
    }

    public override void Dispose()
    {
        foreach (var p in Ports) try { if (p.Port.InSoftware) p.Port.SetDefault(); } catch { }
        Hid?.Dispose();
    }

    sealed class Port : IFanPort
    {
        readonly NzxtKraken k; readonly bool pump;
        bool soft;
        public Port(NzxtKraken k, bool pump) { this.k = k; this.pump = pump; }
        public float? Rpm => pump ? k.pumpRpm : k.fanRpm;
        public float? Percent => pump ? k.pumpDuty : k.fanDuty;
        public bool InSoftware => soft;
        public bool IsPump => pump;
        public float MinPercent => pump ? 60 : FanService.HardMin;
        public void SetSoftware(float p) { k.Curve(pump, _ => p); soft = true; }
        public void SetDefault()
        {
            // the cooler follows its liquid temperature by itself, also if GlowForge isn't running
            if (pump) k.Curve(true, t => 60 + (t - 20) * 40f / 30f);   // 60 % at 20 °C … 100 % at 50 °C
            else k.Curve(false, t => 30 + (t - 20) * 70f / 25f);       // 30 % at 20 °C … 100 % at 45 °C
            soft = false;
        }
    }
}
