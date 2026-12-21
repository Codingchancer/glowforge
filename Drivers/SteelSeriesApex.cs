using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// SteelSeries Apex Pro TKL (first model, 1038:1614) straight over USB HID, without SteelSeries GG.
// GG's GameSense bitmap events are capped at ~20-30 updates a second; the keyboard itself takes a whole frame
// in one feature report, so this driver runs at the engine's full frame rate (60 FPS).
//
// Protocol facts (public, from the community's reverse engineering; no code copied): the direct-colour report is a
// feature report of 643 bytes on interface 1: byte 0 = report id 0, byte 1 = 0x3A, byte 2 = how many keys follow,
// then 4 bytes per key: the key's USB HID usage code, red, green, blue. Writing 0x3B as a 65-byte output report
// hands the lights back to the keyboard's own profile. The first-generation Apex keyboards need no init packet.
public sealed class SteelSeriesApexDriver : IRgbDriver
{
    public string Name => "SteelSeries Apex (USB)";
    const ushort Vid = 0x1038;
    const byte Direct = 0x3A, Onboard = 0x3B;
    const int ReportLen = 643;

    // product ids that use the first-generation direct packet above
    static readonly (ushort Pid, string Name)[] Models =
    {
        (0x1614, "SteelSeries Apex Pro TKL"),
    };

    // true while this driver has the keyboard, so the GG driver leaves it alone
    public static volatile bool Active;

    // TKL keys: USB HID usage, name (same names as the key-press effects use), x in key units, row
    static readonly (byte Code, string Name, float X, float Y)[] Keys =
    {
        (0x29,"Escape",0,0),(0x3A,"F1",2,0),(0x3B,"F2",3,0),(0x3C,"F3",4,0),(0x3D,"F4",5,0),(0x3E,"F5",6.5f,0),(0x3F,"F6",7.5f,0),
        (0x40,"F7",8.5f,0),(0x41,"F8",9.5f,0),(0x42,"F9",11,0),(0x43,"F10",12,0),(0x44,"F11",13,0),(0x45,"F12",14,0),
        (0x46,"Print Screen",15.25f,0),(0x47,"Scroll Lock",16.25f,0),(0x48,"Pause/Break",17.25f,0),

        (0x35,"`",0,1.25f),(0x1E,"1",1,1.25f),(0x1F,"2",2,1.25f),(0x20,"3",3,1.25f),(0x21,"4",4,1.25f),(0x22,"5",5,1.25f),(0x23,"6",6,1.25f),
        (0x24,"7",7,1.25f),(0x25,"8",8,1.25f),(0x26,"9",9,1.25f),(0x27,"0",10,1.25f),(0x2D,"-",11,1.25f),(0x2E,"=",12,1.25f),(0x2A,"Backspace",13.5f,1.25f),
        (0x49,"Insert",15.25f,1.25f),(0x4A,"Home",16.25f,1.25f),(0x4B,"Page Up",17.25f,1.25f),

        (0x2B,"Tab",0.25f,2.25f),(0x14,"Q",1.5f,2.25f),(0x1A,"W",2.5f,2.25f),(0x08,"E",3.5f,2.25f),(0x15,"R",4.5f,2.25f),(0x17,"T",5.5f,2.25f),
        (0x1C,"Y",6.5f,2.25f),(0x18,"U",7.5f,2.25f),(0x0C,"I",8.5f,2.25f),(0x12,"O",9.5f,2.25f),(0x13,"P",10.5f,2.25f),(0x2F,"[",11.5f,2.25f),
        (0x30,"]",12.5f,2.25f),(0x31,"\\",13.75f,2.25f),(0x4C,"Delete",15.25f,2.25f),(0x4D,"End",16.25f,2.25f),(0x4E,"Page Down",17.25f,2.25f),

        (0x39,"Caps Lock",0.4f,3.25f),(0x04,"A",1.75f,3.25f),(0x16,"S",2.75f,3.25f),(0x07,"D",3.75f,3.25f),(0x09,"F",4.75f,3.25f),(0x0A,"G",5.75f,3.25f),
        (0x0B,"H",6.75f,3.25f),(0x0D,"J",7.75f,3.25f),(0x0E,"K",8.75f,3.25f),(0x0F,"L",9.75f,3.25f),(0x33,";",10.75f,3.25f),(0x34,"'",11.75f,3.25f),
        (0x32,"# (ISO)",12.75f,3.25f),(0x28,"Enter",13.4f,3.25f),

        (0xE1,"Left Shift",0.6f,4.25f),(0x64,"\\ (ISO)",1.25f,4.25f),(0x1D,"Z",2.25f,4.25f),(0x1B,"X",3.25f,4.25f),(0x06,"C",4.25f,4.25f),(0x19,"V",5.25f,4.25f),
        (0x05,"B",6.25f,4.25f),(0x11,"N",7.25f,4.25f),(0x10,"M",8.25f,4.25f),(0x36,",",9.25f,4.25f),(0x37,".",10.25f,4.25f),(0x38,"/",11.25f,4.25f),
        (0xE5,"Right Shift",13.2f,4.25f),(0x52,"Up Arrow",16.25f,4.25f),

        (0xE0,"Left Control",0.25f,5.25f),(0xE3,"Left Windows",1.5f,5.25f),(0xE2,"Left Alt",2.75f,5.25f),(0x2C,"Space",6.5f,5.25f),
        (0xE6,"Right Alt",10.25f,5.25f),(0xF0,"Fn",11.5f,5.25f),(0xE7,"Right Windows",12.75f,5.25f),(0xE4,"Right Control",14,5.25f),
        (0x50,"Left Arrow",15.25f,5.25f),(0x51,"Down Arrow",16.25f,5.25f),(0x4F,"Right Arrow",17.25f,5.25f),
    };

    HidDevice hid;
    RgbDevice dev;
    byte[] report;

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        Active = false;
        // the user picked "through SteelSeries GG" in Settings: two drivers would fight over the keyboard
        if (!cfg.SteelSeriesUsb || cfg.SteelSeries) return list;
        List<HidDevice> all;
        try { all = HidDevice.Enumerate(Vid); } catch { return list; }
        foreach (var (pid, name) in Models)
        {
            // the lighting collection: the one that takes the 643-byte feature report (interface 1)
            var h = all.Where(d => d.Pid == pid && d.FeatLen >= ReportLen)
                       .OrderByDescending(d => d.Path.Contains("mi_01", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (h == null) continue;
            if (!h.Open()) { DevLog.Write($"SteelSeries: {name} found but couldn't be opened"); continue; }
            hid = h;
            report = new byte[h.FeatLen];
            var d = new RgbDevice { Type = 5, Name = name, ShortName = name, Vendor = "SteelSeries", Location = $"steelseries:{pid:x4}", Port = "USB", Driver = this };
            d.Zones.Add(new Zone { Name = "Keyboard", Count = Keys.Length });
            var pos = new PointF[Keys.Length];
            for (int i = 0; i < Keys.Length; i++)
            {
                d.LedNames.Add("Key: " + Keys[i].Name);
                pos[i] = new PointF((Keys[i].X + 0.5f) / 18.25f, (Keys[i].Y + 0.5f) / 6.25f);
            }
            d.CustomPos = pos;
            d.PreferredSize = new SizeF(80, 28);
            d.Finish();
            dev = d;
            list.Add(d);
            Active = true;
            DevLog.Write($"SteelSeries: {name} driven over USB (direct, no GG needed)");
            break;
        }
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (hid == null || d != dev) return false;
        Array.Clear(report);
        report[0] = 0;
        report[1] = Direct;
        int n = Math.Min(Keys.Length, (report.Length - 3) / 4);
        report[2] = (byte)n;
        for (int i = 0; i < n; i++)
        {
            uint c = i < colors.Length ? colors[i] : 0;
            int at = 3 + 4 * i;
            report[at] = Keys[i].Code;
            report[at + 1] = R(c); report[at + 2] = G(c); report[at + 3] = B(c);
        }
        if (!hid.SetFeature(report) && !hid.SetFeature(report)) throw new IOException("SteelSeries keyboard didn't accept the colours");
        return true;
    }

    public void Close()
    {
        if (hid != null)
        {
            // back to the keyboard's own lighting (and GG's)
            try { var b = new byte[Math.Max(65, hid.OutLen)]; b[1] = Onboard; hid.Write(b); } catch { }
            hid.Dispose();
        }
        hid = null;
        dev = null;
        Active = false;
    }
}
