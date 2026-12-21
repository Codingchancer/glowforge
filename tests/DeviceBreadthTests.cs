using System.Reflection;
using GlowForge.Drivers;
using GlowForge.Engine;
using Xunit;

// Device breadth and game-mode additions of 21 Dec 2026: protocol maths and plugin parsing, no hardware.
public class DeviceBreadthTests
{
    static readonly Assembly App = typeof(LightEngine).Assembly;

    [Fact]
    public void LianLiSpeedBytesFollowTheDocumentedFormulas()
    {
        var t = App.GetType("GlowForge.Engine.LianLiUni")!;
        var hub = Activator.CreateInstance(t, true)!;
        var kind = t.GetField("kind", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var speed = t.GetMethod("SpeedByte", BindingFlags.Instance | BindingFlags.NonPublic)!;
        byte At(string k, float pct) { kind.SetValue(hub, Enum.Parse(kind.FieldType, k)); return (byte)speed.Invoke(hub, new object[] { pct })!; }
        Assert.Equal(0x51, At("SLV2", 80));          // the worked example in liquidctl's protocol notes
        Assert.Equal(0x07, At("SLV2", 0));
        Assert.Equal(0x28, At("SL", 0));
        Assert.Equal((800 + 11 * 50) / 19, At("SL", 50));
        Assert.Equal((int)((250 + 17.5 * 40) / 20), At("SLI", 40));
    }

    [Fact]
    public void LifxColoursBecomeHueSaturationBrightness()
    {
        Assert.Equal(new ushort[] { 0, 65535, 65535, 3500 }, LifxDriver.HsbkOf(0x0000FF));          // red (0xBBGGRR)
        var green = LifxDriver.HsbkOf(0x00FF00);
        Assert.InRange(green[0], 21844, 21846);                                                   // a third of the way round
        Assert.Equal(new ushort[] { 0, 0, 0, 3500 }, LifxDriver.HsbkOf(0));                        // black = brightness 0
        Assert.Equal(0, LifxDriver.HsbkOf(0xFFFFFF)[1]);                                           // white = no saturation
    }

    [Fact]
    public void NanoleafEntriesNeedHostAndToken()
    {
        var list = NanoleafDriver.Parse(new[] { "192.168.1.5|abc", "bad", "|x", " 10.0.0.2 | tok " }).ToList();
        Assert.Equal(new[] { ("192.168.1.5", "abc"), ("10.0.0.2", "tok") }, list);
    }

    [Fact]
    public void PluginInfoIsReadWithoutTouchingTheDevice()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gf-plugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var ok = Path.Combine(dir, "ok.js");
            File.WriteAllText(ok, "export const Name = 'Strip'; export const VendorId = 0x16C0; export const ProductIds = [0x05DF, 2];" +
                                  "export const UsagePage = 0xFF00; export const LedCount = 3; device.write([1]);" +
                                  "export function Render(c) {}");
            var info = PluginDevice.ReadInfo(ok);
            Assert.Equal("Strip", info.Name);
            Assert.Equal(0x16C0, info.Vid);
            Assert.Equal(new ushort[] { 0x05DF, 2 }, info.Pids.OrderByDescending(p => p).ToArray());
            Assert.Equal((ushort)0xFF00, info.UsagePage);

            var bad = Path.Combine(dir, "bad.js");
            File.WriteAllText(bad, "export const Name = 'No ids'; export function Render(c) {}");
            Assert.ThrowsAny<Exception>(() => PluginDevice.ReadInfo(bad));

            var loop = Path.Combine(dir, "loop.js");
            File.WriteAllText(loop, "while (true) {} export const VendorId = 1;");
            Assert.ThrowsAny<Exception>(() => PluginDevice.ReadInfo(loop));   // stopped by the statement/time cap
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ThreadQosCanBeSwitchedBackAndForth()
    {
        Qos.Set(Qos.Level.Eco);
        Qos.Set(Qos.Level.High);
        Qos.Set(Qos.Level.Default);
    }

    [Fact]
    public void OnlyFuryRgbSticksAreLit()
    {
        Assert.True(FuryRamDriver.IsFuryRgb(0x01, 0x10));    // Beast RGB
        Assert.True(FuryRamDriver.IsFuryRgb(0x00, 0x11));    // Renegade RGB
        Assert.True(FuryRamDriver.IsFuryRgb(0x03, 0x12));    // Beast RGB white
        Assert.False(FuryRamDriver.IsFuryRgb(0x01, 0x14));   // limited edition: other registers
        Assert.False(FuryRamDriver.IsFuryRgb(0x01, 0x00));   // no lights
        Assert.False(FuryRamDriver.IsFuryRgb(0x07, 0x10));
    }
}
