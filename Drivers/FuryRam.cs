using GlowForge.Engine;
using RAMSPDToolkit.I2CSMBus;
using RAMSPDToolkit.SPD;
using RAMSPDToolkit.SPD.Interop.Shared;
using RAMSPDToolkit.Windows.Driver;

namespace GlowForge.Drivers;

// Kingston FURY Beast / Renegade RGB DDR5 sticks, over the board's SMBus through PawnIO (needs admin).
// The SMBus comes from RAMSPDToolkit (MPL-2.0, already shipped with LibreHardwareMonitor) with
// LibreHardwareMonitor's own signed PawnIO SMBus modules, the same way LHM reads DIMM temperatures.
//
// Safety: nothing is written anywhere until a stick's SPD (read-only) says it is a Kingston FURY RGB DDR5
// module. Only then its light controller (SMBus address 0x60 + slot) is written. Non-RGB sticks, other brands
// and every other SMBus address are never written. Protocol facts from public documentation of the
// controller's registers: a transaction is opened with 0x08 = 0x53 and applied with 0x08 = 0x44; register
// 0x09 is the mode (0x10 = direct colours); LED n's red, green and blue are registers 0x50 + 3n, 0x51 + 3n,
// 0x52 + 3n; 0x20 is brightness (0..100); 0x27 the number of sticks (at most 4); 0x0B the stick's index
// for synced effects. The controller wants about 10 ms after a transaction is applied; the writes in between
// are paced by how fast it accepts them (see Put).
public sealed class FuryRamDriver : IRgbDriver
{
    public string Name => "Kingston FURY RAM";
    // called every frame: Send skips unchanged frames itself (the register cache), and a frame held back by the
    // pacing is still sent later instead of being taken as already shown
    public bool AlwaysSend => true;

    const byte Base = 0x60, RegApply = 0x08, Begin = 0x53, End = 0x44, RegMode = 0x09, RegIndex = 0x0B,
               RegBright = 0x20, RegSlots = 0x27, RegRed = 0x50, ModeDirect = 0x10;
    const int LedsPerStick = 12;

    SMBusInterface bus;
    readonly List<int> slots = new();
    readonly Dictionary<(int, byte), byte> cache = new();   // what each stick's registers hold, so only changes are written
    RgbDevice dev;
    bool sentOnce;

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        slots.Clear(); cache.Clear(); dev = null; bus = null; sentOnce = false; gap = 0; cleanFrames = 0; applyDone = nextSend = 0;
        if (!cfg.Ram || !OperatingSystem.IsWindows() || !FanService.IsAdmin) return list;
        try { Find(); }
        catch (Exception ex) { DevLog.Write("RAM: SMBus not available: " + ex.Message); slots.Clear(); }
        if (slots.Count == 0) return list;

        var d = new RgbDevice
        {
            Type = 1, Name = "Kingston FURY RGB RAM", ShortName = "RAM", Vendor = "Kingston",
            Location = "smbus:fury", Port = $"{slots.Count} stick{(slots.Count == 1 ? "" : "s")}", Driver = this,
        };
        // sticks side by side, LED 1 at the bottom
        var pos = new PointF[slots.Count * LedsPerStick];
        for (int s = 0; s < slots.Count; s++)
        {
            d.Zones.Add(new Zone { Name = $"Stick in slot {slots[s] + 1}", Count = LedsPerStick, Start = s * LedsPerStick });
            for (int i = 0; i < LedsPerStick; i++)
            {
                d.LedNames.Add($"Slot {slots[s] + 1} LED {i + 1}");
                pos[s * LedsPerStick + i] = new PointF(slots.Count == 1 ? 0.5f : s / (float)(slots.Count - 1), 1 - i / (float)(LedsPerStick - 1));
            }
        }
        d.CustomPos = pos;
        d.PreferredSize = new SizeF(6 + 6 * slots.Count, 30);
        d.Finish();
        dev = d;
        list.Add(d);
        return list;
    }

    void Find()
    {
        if (DriverManager.Driver == null || !DriverManager.Driver.IsOpen)
        {
            // LibreHardwareMonitor's PawnIO driver for RAMSPDToolkit (internal there, so made by name)
            var t = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly.GetType("LibreHardwareMonitor.RAMSPDToolkitDriver");
            if (t == null) { DevLog.Write("RAM: this LibreHardwareMonitor has no SMBus driver"); return; }
            DriverManager.Driver = (RAMSPDToolkit.Windows.Driver.Interfaces.IDriver)Activator.CreateInstance(t, true);
            SMBusManager.UseWMI = false;
        }
        if (!DriverManager.LoadDriver()) { DevLog.Write("RAM: PawnIO SMBus driver didn't load"); return; }
        if (SMBusManager.RegisteredSMBuses.Count == 0) SMBusManager.DetectSMBuses();

        foreach (var b in SMBusManager.RegisteredSMBuses)
        {
            for (byte a = 0x50; a <= 0x57; a++)
            {
                var spd = new SPDDetector(b, a, SPDMemoryType.SPD_DDR5_SDRAM);   // DDR5 only: no DDR4 page-select probing
                if (!spd.IsValid || spd.SPDMemoryType != SPDMemoryType.SPD_DDR5_SDRAM || spd.Accessor is not { } acc) continue;
                int slot = a - 0x50;
                byte maker = acc.ModuleManufacturerIDCode(), bank = acc.ModuleManufacturerContinuationCode();
                byte variant = acc.ManufacturerSpecificData(0x18), model = acc.ManufacturerSpecificData(0x19);
                string part = acc.ModulePartNumber()?.Trim();
                if (maker != 0x98 || bank != 1) { DevLog.Write($"RAM slot {slot + 1}: {part} is not Kingston, left alone"); continue; }
                if (!IsFuryRgb(variant, model)) { DevLog.Write($"RAM slot {slot + 1}: {part} has no FURY RGB lights (SPD {variant:X2}/{model:X2}), left alone"); continue; }
                // the light controller must answer an empty transaction before it is used
                if (!Write(b, (byte)(Base + slot), RegApply, Begin)) { DevLog.Write($"RAM slot {slot + 1}: {part} light controller doesn't answer"); continue; }
                Thread.Sleep(10);
                Write(b, (byte)(Base + slot), RegApply, End);
                Thread.Sleep(10);
                bus = b;
                slots.Add(slot);
                DevLog.Write($"RAM slot {slot + 1}: {part}, Kingston FURY RGB");
            }
            if (slots.Count > 0) return;   // all sticks are on one bus
        }
        if (slots.Count == 0) DevLog.Write("RAM: no Kingston FURY RGB DDR5 sticks found");
    }

    // SPD variant (0 Renegade, 1 Beast, 2/3 white) and model bytes of the RGB families with the direct-colour registers
    public static bool IsFuryRgb(byte variant, byte model) => variant switch
    {
        0x00 => model is 0x11 or 0x13 or 0x15,
        0x01 => model is 0x10 or 0x13 or 0x15,
        0x02 or 0x03 => model is 0x12 or 0x13 or 0x15,
        _ => false,
    };

    static bool Write(SMBusInterface b, byte addr, byte reg, byte val)
    {
        for (int i = 0; i < 5; i++)
            if (b.i2c_smbus_write_byte_data(addr, reg, val) >= 0) return true;
        return false;
    }

    // Pause between register writes inside a transaction, in milliseconds. It starts at none. A write the
    // controller doesn't take (NACK) is retried every 0.5 ms for up to ~12 ms: right after the opening 0x53 the
    // controller is busy for a moment (OpenRGB waits a flat 10 ms there), and polling gets going as soon as it's
    // ready. Only misses in the middle of a transaction grow the gap (0.25 ms steps, at most 2 ms); clean frames
    // shrink it again. All pauses are exact waits (DriverHelp.Wait); Thread.Sleep(1) lasts ~15.6 ms on Windows.
    // (21 Dec: with a 5 ms gap after every miss the brother's stick managed only ~10 frames/s.)
    double gap;
    int cleanFrames, frameMisses, statMisses;
    bool opening;       // the next write is the first one after the opening 0x53: busy answers are expected there
    double applyDone;   // the controller wants a moment after the closing write before the next transaction
    // OpenRGB waits 10 ms. With ~7.7 ms of writes that caps a frame at ~49/s (measured 21 Dec), so 8 ms are kept: a
    // controller that is still busy answers the next opening write with a NACK, which Put polls through.
    const double ApplyMs = 8;
    double nextSend;
    bool force;

    // exit or sleep: the black frame must not be held back by the pacing (the last frame went out moments ago) or
    // by game mode, or the sticks stay lit after GlowForge has closed. Send waits out the apply pause itself.
    public void ResetThrottle()
    {
        nextSend = 0;
        force = true;
    }

    void Put(int slot, byte reg, byte val)
    {
        bool first = opening;
        opening = false;
        if (gap > 0 && !first) DriverHelp.Wait(gap);
        byte addr = (byte)(Base + slot);
        if (bus.i2c_smbus_write_byte_data(addr, reg, val) >= 0) return;
        for (int i = 0; i < 24; i++)
        {
            DriverHelp.Wait(0.5);
            if (bus.i2c_smbus_write_byte_data(addr, reg, val) >= 0)
            {
                if (!first) frameMisses++;
                return;
            }
        }
        throw new IOException($"RAM slot {slot + 1} stopped answering");
    }

    // one register on every stick, only where it changes
    void Set(byte reg, Func<int, byte> value)
    {
        for (int s = 0; s < slots.Count; s++)
        {
            byte v = value(s);
            if (cache.TryGetValue((s, reg), out byte had) && had == v) continue;
            Put(slots[s], reg, v);
            cache[(s, reg)] = v;
        }
    }

    void All(byte reg, byte val)
    {
        foreach (int slot in slots) Put(slot, reg, val);
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        try { return SendFrame(d, colors); }
        catch
        {
            // the sticks show a frame only once its transaction is applied: after a failed write the cache can't say
            // what they show, and keeping it would count these colours as shown and never send them again
            cache.Clear();
            throw;
        }
    }

    bool SendFrame(RgbDevice d, uint[] colors)
    {
        if (d != dev || bus == null) return false;
        if (sentOnce && GameMode.Active && !force) return false;   // no SMBus traffic while a game is in front
        double now = DriverHelp.NowMs();
        if (now < nextSend) return false;                       // at most ~60 frames a second
        // the last transaction is still being applied: wait the rest of its ~10 ms here (at most 10 ms, on this
        // driver's own thread) instead of dropping the frame, so frames come out evenly
        if (now < applyDone) { DriverHelp.Wait(applyDone - now); now = DriverHelp.NowMs(); }
        // nothing changed since the last frame: no SMBus traffic at all
        bool any = !sentOnce;
        for (int s = 0; s < slots.Count && !any; s++)
            for (int i = 0; i < LedsPerStick && !any; i++)
            {
                int at = s * LedsPerStick + i;
                uint c = at < colors.Length ? colors[at] : 0;
                any = !cache.TryGetValue((s, (byte)(RegRed + 3 * i)), out byte r) || r != DriverHelp.R(c)
                   || !cache.TryGetValue((s, (byte)(RegRed + 3 * i + 1)), out byte g) || g != DriverHelp.G(c)
                   || !cache.TryGetValue((s, (byte)(RegRed + 3 * i + 2)), out byte b) || b != DriverHelp.B(c);
            }
        if (!any) return false;
        // the engine already paces frames at its frame rate; this only stops bursts. A 15.5 ms gate here dropped every
        // frame whose wake-up came a little early (scheduling jitter), ~20% of them: 49 instead of 60 frames/s.
        nextSend = now + 10;
        if (!sentOnce)
        {
            // index 0 on every stick: each one shows its own colours, no synced hardware effect
            All(RegApply, Begin);
            Thread.Sleep(10);
            foreach (int slot in slots) Put(slot, RegIndex, 0);
            Thread.Sleep(10);
            All(RegApply, End);
            Thread.Sleep(10);
        }
        double t0 = DriverHelp.NowMs();
        frameMisses = 0;
        opening = true;
        All(RegApply, Begin);
        opening = true;
        Set(RegMode, _ => ModeDirect);
        for (int i = 0; i < LedsPerStick; i++)
        {
            int led = i;
            uint C(int s) => s * LedsPerStick + led < colors.Length ? colors[s * LedsPerStick + led] : 0;
            Set((byte)(RegRed + 3 * i), s => DriverHelp.R(C(s)));
            Set((byte)(RegRed + 3 * i + 2), s => DriverHelp.B(C(s)));
            Set((byte)(RegRed + 3 * i + 1), s => DriverHelp.G(C(s)));
        }
        Set(RegBright, _ => 100);
        Set(RegSlots, _ => (byte)Math.Min(slots.Count, 4));
        All(RegApply, End);
        applyDone = DriverHelp.NowMs() + ApplyMs;
        Measure(applyDone - ApplyMs - t0);
        sentOnce = true;
        force = false;
        statMisses += frameMisses;
        if (frameMisses > 2) { gap = Math.Min(gap + 0.25, 2); cleanFrames = 0; }
        else if (gap > 0 && ++cleanFrames >= 30) { gap = Math.Max(0, gap - 0.25); cleanFrames = 0; }
        return true;
    }

    // for the first minute: how fast the SMBus really is on this PC, in devices.log (every 10 s)
    double statFrom, statMs;
    int statFrames, statLogs;
    void Measure(double ms)
    {
        double now = DriverHelp.NowMs();
        if (statLogs >= 6) return;
        if (statFrom == 0) statFrom = now;
        statFrames++; statMs += ms;
        if (now - statFrom < 10000) return;
        DevLog.Write($"RAM: {statFrames * 1000 / (now - statFrom):0.#} frames/s, {statMs / statFrames:0.0} ms of SMBus writes per frame + {ApplyMs} ms apply, write gap {gap:0.##} ms, {statMisses} missed writes");
        statFrom = now; statFrames = 0; statMs = 0; statMisses = 0; statLogs++;
    }

    public void Close()
    {
        bus = null;
        dev = null;
    }
}
