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
// for synced effects. The controller wants about 10 ms after each register write.
public sealed class FuryRamDriver : IRgbDriver
{
    public string Name => "Kingston FURY RAM";
    public bool AlwaysSend => false;

    const byte Base = 0x60, RegApply = 0x08, Begin = 0x53, End = 0x44, RegMode = 0x09, RegIndex = 0x0B,
               RegBright = 0x20, RegSlots = 0x27, RegRed = 0x50, ModeDirect = 0x10;
    const int LedsPerStick = 12;

    SMBusInterface bus;
    readonly List<int> slots = new();
    readonly Dictionary<(int, byte), byte> cache = new();   // what each stick's registers hold, so only changes are written
    RgbDevice dev;
    long nextSend;
    bool sentOnce;

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        slots.Clear(); cache.Clear(); dev = null; bus = null; sentOnce = false;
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

    // one register on every stick, only where it changes; 10 ms for the controller afterwards
    void Set(byte reg, Func<int, byte> value)
    {
        bool wrote = false;
        for (int s = 0; s < slots.Count; s++)
        {
            byte v = value(s);
            if (cache.TryGetValue((s, reg), out byte had) && had == v) continue;
            if (!Write(bus, (byte)(Base + slots[s]), reg, v)) throw new IOException($"RAM slot {slots[s] + 1} stopped answering");
            cache[(s, reg)] = v;
            wrote = true;
        }
        if (wrote) Thread.Sleep(10);
    }

    void All(byte reg, byte val)
    {
        foreach (int slot in slots)
            if (!Write(bus, (byte)(Base + slot), reg, val)) throw new IOException($"RAM slot {slot + 1} stopped answering");
        Thread.Sleep(10);
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (d != dev || bus == null) return false;
        if (sentOnce && GameMode.Active) return false;          // no SMBus traffic while a game is in front
        long now = Environment.TickCount64;
        if (now < nextSend) return false;
        nextSend = now + 100;
        if (!sentOnce)
        {
            // index 0 on every stick: each one shows its own colours, no synced hardware effect
            All(RegApply, Begin);
            foreach (int slot in slots) Write(bus, (byte)(Base + slot), RegIndex, 0);
            Thread.Sleep(10);
            All(RegApply, End);
        }
        All(RegApply, Begin);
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
        sentOnce = true;
        return true;
    }

    public void Close()
    {
        bus = null;
        dev = null;
    }
}
