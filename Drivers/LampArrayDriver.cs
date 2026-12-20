using GlowForge.Engine;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using static GlowForge.Drivers.DriverHelp;

namespace GlowForge.Drivers;

// Windows Dynamic Lighting (HID LampArray) devices, e.g. the Logitech Lightspeed receiver.
// Windows only lets the app in front (or the one picked in Settings > Dynamic Lighting) drive these.
public sealed class LampArrayDriver : IRgbDriver
{
    public string Name => "Windows Dynamic Lighting";
    readonly List<LampArray> arrays = new();

    sealed class Tagged { public LampArray Array; public int[] Indexes; public Windows.UI.Color[] Colors; }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var found = new List<RgbDevice>();
        try
        {
            var infos = DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector()).AsTask().GetAwaiter().GetResult();
            int n = 0;
            foreach (var info in infos)
            {
                // the motherboard and keyboard have their own drivers here
                if (info.Id.Contains("VID_048D", StringComparison.OrdinalIgnoreCase) || info.Id.Contains("VID_1B1C", StringComparison.OrdinalIgnoreCase)) continue;
                LampArray la;
                try { la = LampArray.FromIdAsync(info.Id).AsTask().GetAwaiter().GetResult(); } catch { continue; }
                if (la == null || la.LampCount == 0) continue;
                arrays.Add(la);

                var box = la.BoundingBox;
                var d = new RgbDevice
                {
                    Type = la.LampArrayKind switch
                    {
                        LampArrayKind.Keyboard => 5, LampArrayKind.Mouse => 6,
                        LampArrayKind.Chassis => 15, LampArrayKind.GameController => 10, _ => 11,
                    },
                    Name = string.IsNullOrWhiteSpace(info.Name) ? "Dynamic Lighting device" : info.Name,
                    Vendor = "Dynamic Lighting",
                    Location = "lamparray:" + info.Id,
                    Driver = this,
                };
                int count = la.LampCount;
                d.Zones.Add(new Zone { Name = "Lamps", Count = count });
                var pos = new PointF[count];
                for (int i = 0; i < count; i++)
                {
                    var li = la.GetLampInfo(i);
                    d.LedNames.Add("Lamp " + (i + 1));
                    float x = box.X > 0 ? li.Position.X / box.X : (i + 0.5f) / count;
                    float y = box.Y > 0 ? li.Position.Y / box.Y : 0.5f;
                    pos[i] = new PointF(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
                }
                d.CustomPos = pos;
                d.Tag = new Tagged { Array = la, Indexes = Enumerable.Range(0, count).ToArray(), Colors = new Windows.UI.Color[count] };
                d.Finish();
                found.Add(d);
                n++;
            }
        }
        catch { }
        return found;
    }

    // Windows owns these devices and hands them between apps, so errors here are expected and not counted as failures.
    public bool Send(RgbDevice d, uint[] colors)
    {
        if (d.Tag is not Tagged t) return false;
        try
        {
            if (!t.Array.IsEnabled) return false;
            for (int i = 0; i < t.Colors.Length; i++)
            {
                uint c = colors[i];
                t.Colors[i] = Windows.UI.Color.FromArgb(255, R(c), G(c), B(c));
            }
            t.Array.SetColorsForIndices(t.Colors, t.Indexes);
            return true;
        }
        catch { return false; }
    }

    public void Close() => arrays.Clear();
}
