namespace GlowForge.Engine;

public sealed class Zone
{
    public string Name;
    public int Type, Count, Start, MatrixW, MatrixH;
    public uint[] Matrix;
}

public sealed class DeviceLayout
{
    public float X, Y, W, H;
    public int Rotation;
    public bool Enabled = true;
    public float Brightness = 1;
    public string Shape = "Auto";
    public string Label = "";       // the user's own name for the device
    public string Color = "";       // "#RRGGBB" = one fixed colour on this device instead of the effect; "" = follow the effect
}

public sealed class RgbDevice
{
    public static readonly string[] TypeNames =
    {
        "Motherboard", "RAM", "GPU", "Cooler", "LED Strip", "Keyboard", "Mouse", "Mousemat", "Headset",
        "Headset Stand", "Gamepad", "Light", "Speaker", "Virtual", "Storage", "Case", "Microphone",
        "Accessory", "Keypad", "Unknown",
    };

    public int Index, Type;
    public string Name = "", Vendor = "", Description = "", Serial = "", Location = "";
    public string ShortName;            // what the device is called in lists; Name stays the full product name
    public string Port;                 // where it is plugged in, e.g. "D_LED1 header"
    public bool IsDemo;
    public volatile uint[] External;    // colours set by another app through the OpenRGB SDK server (held while it's connected)
    public readonly List<Zone> Zones = new();
    public readonly List<string> LedNames = new();

    // key name (lowercase, "Key: " removed) -> LED index
    public readonly Dictionary<string, int> KeyIndex = new();

    public Drivers.IRgbDriver Driver;   // null = OpenRGB device
    public object Tag;
    public PointF[] CustomPos;          // driver-supplied LED positions (0..1)
    public SizeF? PreferredSize;

    public DeviceLayout Layout;
    public PointF[] CanvasPos = Array.Empty<PointF>();
    public Color[] Shown = Array.Empty<Color>();
    public uint[] Out = Array.Empty<uint>();
    public uint[] LastSent;

    string cachedShape;
    PointF[] cachedLocal;

    public int LedCount => LedNames.Count;
    public string DisplayName => !string.IsNullOrWhiteSpace(Layout?.Label) ? Layout.Label : ShortName ?? Name;
    // "48 LEDs · D_LED1 header"
    public string Summary => $"{LedCount} LED{(LedCount == 1 ? "" : "s")}{(Port != null ? " · " + Port : IsDemo ? " · demo" : "")}";
    public string Key => Name + "|" + Location;
    public string TypeName => Type >= 0 && Type < TypeNames.Length ? TypeNames[Type] : "Device";
    public bool IsKeyboard => Type == 5 || Type == 18;

    public void Finish()
    {
        for (int i = 0; i < LedNames.Count; i++)
        {
            var n = LedNames[i];
            if (n.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase)) n = n[5..];
            KeyIndex.TryAdd(n.ToLowerInvariant(), i);
        }
        CanvasPos = new PointF[LedCount];
        Shown = new Color[LedCount];
        Out = new uint[LedCount];
    }

    public int FindKey(string name)
    {
        if (name == null) return -1;
        var k = name.ToLowerInvariant();
        if (KeyIndex.TryGetValue(k, out int i)) return i;
        foreach (var kv in KeyIndex)
            if (kv.Key.StartsWith(k + " ")) return kv.Value;
        return -1;
    }

    public PointF[] LocalPositions(string shape)
    {
        if (cachedLocal != null && cachedShape == shape) return cachedLocal;
        int n = LedCount;
        var pos = new PointF[n];
        if (shape == "Ring")
        {
            for (int i = 0; i < n; i++)
            {
                double a = 2 * Math.PI * i / Math.Max(1, n) - Math.PI / 2;
                pos[i] = new PointF(0.5f + 0.45f * (float)Math.Cos(a), 0.5f + 0.45f * (float)Math.Sin(a));
            }
        }
        else if (shape == "Line")
        {
            for (int i = 0; i < n; i++) pos[i] = new PointF((i + 0.5f) / n, 0.5f);
        }
        else if (CustomPos != null && CustomPos.Length == n)
        {
            Array.Copy(CustomPos, pos, n);
        }
        else
        {
            int rows = 0;
            foreach (var z in Zones) if (z.Count > 0) rows += z.Matrix != null ? z.MatrixH : 1;
            rows = Math.Max(1, rows);
            int y = 0;
            foreach (var z in Zones)
            {
                if (z.Count <= 0) continue;
                if (z.Matrix != null)
                {
                    for (int r = 0; r < z.MatrixH; r++)
                        for (int c = 0; c < z.MatrixW; c++)
                        {
                            uint idx = z.Matrix[r * z.MatrixW + c];
                            if (idx == 0xFFFFFFFF || idx >= z.Count) continue;
                            int g = z.Start + (int)idx;
                            if (g < n) pos[g] = new PointF((c + 0.5f) / z.MatrixW, (y + r + 0.5f) / rows);
                        }
                    y += z.MatrixH;
                }
                else
                {
                    for (int i = 0; i < z.Count; i++)
                    {
                        int g = z.Start + i;
                        if (g < n) pos[g] = new PointF((i + 0.5f) / z.Count, (y + 0.5f) / rows);
                    }
                    y++;
                }
            }
        }
        cachedShape = shape;
        cachedLocal = pos;
        return pos;
    }

    public void UpdateCanvasPositions()
    {
        var l = Layout;
        var local = LocalPositions(l.Shape);
        for (int i = 0; i < local.Length; i++)
        {
            float x = local[i].X - 0.5f, y = local[i].Y - 0.5f, rx = x, ry = y;
            switch (l.Rotation)
            {
                case 90: rx = -y; ry = x; break;
                case 180: rx = -x; ry = -y; break;
                case 270: rx = y; ry = -x; break;
            }
            CanvasPos[i] = new PointF(l.X + (rx + 0.5f) * l.W, l.Y + (ry + 0.5f) * l.H);
        }
    }

    public SizeF DefaultSize()
    {
        if (PreferredSize is SizeF ps) return ps;
        int maxW = 0, rows = 0;
        foreach (var z in Zones)
        {
            if (z.Count <= 0) continue;
            if (z.Matrix != null) { maxW = Math.Max(maxW, z.MatrixW); rows += z.MatrixH; }
            else rows++;
        }
        if (maxW > 0) return new SizeF(Math.Clamp(maxW * 4, 20, 150), Math.Clamp(rows * 4, 6, 90));
        if (LedCount <= 1) return new SizeF(8, 8);
        return new SizeF(Math.Clamp(LedCount * 2, 12, 150), 6);
    }

    // ---- demo devices so the editor works without OpenRGB ----

    static readonly string[][] DemoKeys =
    {
        new[] { "Escape", "", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Print Screen", "Scroll Lock", "Pause/Break", "", "", "", "" },
        new[] { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "Backspace", "Insert", "Home", "Page Up", "Num Lock", "Number Pad /", "Number Pad *", "Number Pad -" },
        new[] { "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\", "Delete", "End", "Page Down", "Number Pad 7", "Number Pad 8", "Number Pad 9", "Number Pad +" },
        new[] { "Caps Lock", "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'", "Enter", "", "", "", "", "Number Pad 4", "Number Pad 5", "Number Pad 6", "" },
        new[] { "Left Shift", "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/", "Right Shift", "", "", "", "Up Arrow", "", "Number Pad 1", "Number Pad 2", "Number Pad 3", "Number Pad Enter" },
        new[] { "Left Control", "Left Windows", "Left Alt", "Space", "Right Alt", "Right Windows", "Menu", "Right Control", "", "", "", "", "", "", "Left Arrow", "Down Arrow", "Right Arrow", "Number Pad 0", "", "Number Pad .", "" },
    };

    public static List<RgbDevice> Demo()
    {
        var kb = new RgbDevice { Index = -1, Type = 5, Name = "Demo Keyboard", Location = "demo", IsDemo = true };
        int w = DemoKeys[0].Length, h = DemoKeys.Length;
        var zone = new Zone { Name = "Keys", MatrixW = w, MatrixH = h, Matrix = new uint[w * h] };
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                var name = DemoKeys[r][c];
                if (name == "") { zone.Matrix[r * w + c] = 0xFFFFFFFF; continue; }
                zone.Matrix[r * w + c] = (uint)kb.LedNames.Count;
                kb.LedNames.Add("Key: " + name);
            }
        zone.Count = kb.LedNames.Count;
        kb.Zones.Add(zone);
        kb.Finish();

        var strip = Linear("Demo LED Strip", 4, 40);
        var fan1 = Linear("Demo Fan 1", 3, 16);
        var fan2 = Linear("Demo Fan 2", 3, 16);
        var mouse = Linear("Demo Mouse", 6, 3);
        return new List<RgbDevice> { kb, strip, fan1, fan2, mouse };
    }

    static RgbDevice Linear(string name, int type, int count)
    {
        var d = new RgbDevice { Index = -1, Type = type, Name = name, Location = "demo", IsDemo = true };
        d.Zones.Add(new Zone { Name = "LEDs", Count = count });
        for (int i = 0; i < count; i++) d.LedNames.Add("LED " + (i + 1));
        d.Finish();
        return d;
    }
}
