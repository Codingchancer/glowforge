using GlowForge.Engine;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Corsair K70 RGB MK.2 family (NXP "peripheral" protocol): 65-byte output reports on interface 1 (usage page 0xFFC2).
public sealed class CorsairK70Driver : IRgbDriver
{
    public string Name => "Corsair K70 MK.2";
    HidDevice hid;

    static readonly ushort[] Pids = { 0x1B49, 0x1B6B, 0x1B55, 0x1B38, 0x1B48 };

    // LED index -> (hardware id, key name, x, y) — x in key units (0..23), y in rows (0..7)
    static readonly (byte hw, string name, float x, float y)[] Keys =
    {
        (0x00,"Escape",0,1),(0x01,"`",0,2),(0x02,"Tab",0.25f,3),(0x03,"Caps Lock",0.4f,4),(0x04,"Left Shift",0.6f,5),
        (0x05,"Left Control",0.25f,6),(0x06,"F12",14,1),(0x07,"=",12,2),(0x08,"Windows Lock",2.5f,0),(0x09,"Number Pad 7",19,3),
        (0x0C,"F1",2,1),(0x0D,"1",1,2),(0x0E,"Q",1.5f,3),(0x0F,"A",1.75f,4),(0x11,"Left Windows",1.5f,6),
        (0x12,"Print Screen",15.5f,1),(0x14,"Media Mute",18,0),(0x15,"Number Pad 8",20,3),(0x18,"F2",3,1),(0x19,"2",2,2),
        (0x1A,"W",2.5f,3),(0x1B,"S",2.75f,4),(0x1C,"Z",2.25f,5),(0x1D,"Left Alt",2.75f,6),(0x1E,"Scroll Lock",16.5f,1),
        (0x1F,"Backspace",13.5f,2),(0x20,"Media Stop",19,0),(0x21,"Number Pad 9",21,3),(0x24,"F3",4,1),(0x25,"3",3,2),
        (0x26,"E",3.5f,3),(0x27,"D",3.75f,4),(0x28,"X",3.25f,5),(0x2A,"Pause/Break",17.5f,1),(0x2B,"Delete",15.5f,3),
        (0x2C,"Media Previous",20,0),(0x30,"F4",5,1),(0x31,"4",4,2),(0x32,"R",4.5f,3),(0x33,"F",4.75f,4),
        (0x34,"C",4.25f,5),(0x35,"Space",6.5f,6),(0x36,"Insert",15.5f,2),(0x37,"End",16.5f,3),(0x38,"Media Play/Pause",21,0),
        (0x39,"Number Pad 4",19,4),(0x3C,"F5",6.5f,1),(0x3D,"5",5,2),(0x3E,"T",5.5f,3),(0x3F,"G",5.75f,4),
        (0x40,"V",5.25f,5),(0x42,"Home",16.5f,2),(0x43,"Page Down",17.5f,3),(0x44,"Media Next",22,0),(0x45,"Number Pad 5",20,4),
        (0x48,"F6",7.5f,1),(0x49,"6",6,2),(0x4A,"Y",6.5f,3),(0x4B,"H",6.75f,4),(0x4C,"B",6.25f,5),
        (0x4E,"Page Up",17.5f,2),(0x4F,"Right Shift",13.2f,5),(0x50,"Num Lock",19,2),(0x51,"Number Pad 6",21,4),(0x54,"F7",8.5f,1),
        (0x55,"7",7,2),(0x56,"U",7.5f,3),(0x57,"J",7.75f,4),(0x58,"N",7.25f,5),(0x59,"Right Alt",10.25f,6),
        (0x5A,"]",12.5f,3),(0x5B,"Right Control",14,6),(0x5C,"Number Pad /",20,2),(0x5D,"Number Pad 1",19,5),(0x60,"F8",9.5f,1),
        (0x61,"8",8,2),(0x62,"I",8.5f,3),(0x63,"K",8.75f,4),(0x64,"M",8.25f,5),(0x65,"Right Windows",11.5f,6),
        (0x66,"\\ (ANSI)",13.75f,3),(0x67,"Up Arrow",16.5f,5),(0x68,"Number Pad *",21,2),(0x69,"Number Pad 2",20,5),(0x6C,"F9",11,1),
        (0x6D,"9",9,2),(0x6E,"O",9.5f,3),(0x6F,"L",9.75f,4),(0x70,",",9.25f,5),(0x71,"Menu",12.75f,6),
        (0x73,"Left Arrow",15.5f,6),(0x74,"Number Pad -",22,2),(0x75,"Number Pad 3",21,5),(0x78,"F10",12,1),(0x79,"0",10,2),
        (0x7A,"P",10.5f,3),(0x7B,";",10.75f,4),(0x7C,".",10.25f,5),(0x7E,"Enter",13.6f,4),(0x7F,"Down Arrow",16.5f,6),
        (0x80,"Number Pad +",22,3.5f),(0x81,"Number Pad 0",19.5f,6),(0x84,"F11",13,1),(0x85,"-",11,2),(0x86,"[",11.5f,3),
        (0x87,"'",11.75f,4),(0x88,"/",11.25f,5),(0x89,"Brightness",1.5f,0),(0x8B,"Right Arrow",17.5f,6),(0x8C,"Number Pad Enter",22,5.5f),
        (0x8D,"Number Pad .",21,6),(0x10,"\\ (ISO)",1.25f,5),(0x72,"# (ISO)",12.75f,4),(0x2F,"Logo Left",10.5f,0),(0x3B,"Logo Right",12.5f,0),
        (0x7D,"Profile",0.5f,0),
    };

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var found = new List<RgbDevice>();
        if (cfg.Icue) return found;   // iCUE drives Corsair devices then (Settings › iCUE): two drivers would fight
        var dev = HidDevice.Enumerate(0x1B1C).FirstOrDefault(d => Pids.Contains(d.Pid) && d.UsagePage == 0xFFC2 && d.OutLen >= 65);
        if (dev == null || !dev.Open()) return found;
        hid = dev;

        bool iso = ReadLayoutIsIso();
        Out(0x07, 0x04, 0x02);                 // software lighting control
        Out(0x07, 0x05, 0x02, 0x00, 0x03);     // lighting control: keyboard
        Out(0x07, 0x05, 0x08, 0x00, 0x01);
        SendKeyMap(iso);

        var d = new RgbDevice { Type = 5, Name = string.IsNullOrWhiteSpace(dev.Product) ? "Corsair K70 RGB MK.2" : dev.Product.Trim(), Vendor = "Corsair", ShortName = "Corsair K70 RGB MK.2", Port = "USB", Location = "corsair:k70", Driver = this };
        d.Zones.Add(new Zone { Name = "Keyboard", Count = Keys.Length });
        var pos = new PointF[Keys.Length];
        for (int i = 0; i < Keys.Length; i++)
        {
            d.LedNames.Add("Key: " + Keys[i].name);
            pos[i] = new PointF((Keys[i].x + 0.5f) / 23f, (Keys[i].y + 0.5f) / 7f);
        }
        d.CustomPos = pos;
        d.PreferredSize = new SizeF(92, 28);
        d.Finish();
        found.Add(d);
        return found;
    }

    bool ReadLayoutIsIso()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Out(0x0E, 0x01);
            var r = new byte[Math.Max(65, hid.InLen)];
            int n = hid.Read(r, 1000);
            // raw reads include the report id byte, so protocol offsets are +1
            if (n >= 0x19 && r[0x15] == 0xC0) return r[0x18] == 1;
        }
        return true;
    }

    void SendKeyMap(bool iso)
    {
        int[] skip = iso
            ? new[] { 0x3F, 0x41, 0x42, 0x50, 0x53, 0x55, 0x6F, 0x78, 0x79, 0x7A, 0x7B, 0x7C, 0x7D, 0x7E, 0x7F, 0x80, 0x81 }
            : new[] { 0x31, 0x3F, 0x41, 0x42, 0x51, 0x53, 0x55, 0x6F, 0x7E, 0x7F, 0x80, 0x81 };
        int id = 0, si = 0;
        for (int pkt = 0; pkt < 4; pkt++)
        {
            var b = new byte[65];
            b[1] = 0x07; b[2] = 0x40; b[3] = 0x1E;
            for (int j = 0; j < 30; j++)
            {
                if (si < skip.Length && id == skip[si]) { id++; si++; }
                b[5 + 2 * j] = (byte)id;
                b[6 + 2 * j] = 0xC0;
                id++;
            }
            hid.Write(b);
        }
    }

    bool Out(params byte[] cmd)
    {
        var b = new byte[65];
        Array.Copy(cmd, 0, b, 1, cmd.Length);
        return hid.Write(b);
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (hid == null) return false;
        var planes = new byte[3][] { new byte[144], new byte[144], new byte[144] };
        for (int i = 0; i < Keys.Length && i < colors.Length; i++)
        {
            uint c = colors[i];
            int hw = Keys[i].hw;
            planes[0][hw] = R(c); planes[1][hw] = G(c); planes[2][hw] = B(c);
        }
        for (int ch = 0; ch < 3; ch++)
        {
            Stream(planes[ch], 1, 0, 60);
            Stream(planes[ch], 2, 60, 60);
            Stream(planes[ch], 3, 120, 24);
            if (!Out(0x07, 0x28, (byte)(ch + 1), 0x03, (byte)(ch == 2 ? 2 : 1))) throw new IOException("Keyboard didn't accept the data");
        }
        return true;
    }

    void Stream(byte[] plane, byte id, int from, int count)
    {
        var b = new byte[65];
        b[1] = 0x7F; b[2] = id; b[3] = (byte)count; b[4] = 0;
        Array.Copy(plane, from, b, 5, count);
        if (!hid.Write(b)) throw new IOException("Keyboard didn't accept the data");
    }

    public void Close()
    {
        if (hid == null) return;
        try { Out(0x07, 0x04, 0x01); } catch { }   // hand lighting back to the keyboard
        hid.Dispose();
        hid = null;
    }
}
