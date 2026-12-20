using GlowForge.Engine;
using Xunit;

// Regression tests for logic that's easy to break and hard to see on screen.
public class CurveTests
{
    static float? Speed(FanCurve c, float temp, params FanCurve[] more) =>
        new CurveSolver(new[] { c }.Concat(more), new Dictionary<string, float> { ["t"] = temp }, _ => null, Environment.TickCount64).Speed(c.Id);

    [Fact]
    public void Linear_interpolates()
    {
        var c = new FanCurve { Kind = "Linear", Sensor = "t", MinTemp = 40, MaxTemp = 80, MinSpeed = 30, MaxSpeed = 100, Response = 0, HystDown = 0 };
        Assert.Equal(65, Speed(c, 60)!.Value, 1);
        Assert.Equal(30, Speed(c, 20)!.Value, 1);
        Assert.Equal(100, Speed(c, 95)!.Value, 1);
    }

    [Fact]
    public void Hysteresis_holds_small_drops()
    {
        var c = new FanCurve { Kind = "Graph", Sensor = "t", Points = "40:30, 80:100", Response = 0, HystUp = 0, HystDown = 3, IgnoreHystAtEnds = false };
        Assert.Equal(65, Speed(c, 60)!.Value, 1);
        Assert.Equal(65, Speed(c, 58)!.Value, 1);      // 2 °C down: held
        Assert.True(Speed(c, 56) < 65);                 // 4 °C down: follows
    }

    [Fact]
    public void Mix_takes_the_max_and_refuses_loops()
    {
        var a = new FanCurve { Kind = "Flat", Value = 40 };
        var b = new FanCurve { Kind = "Flat", Value = 70 };
        var mix = new FanCurve { Kind = "Mix", Fn = "Max", Inputs = { a.Id, b.Id } };
        Assert.Equal(70, Speed(mix, 50, a, b)!.Value, 1);
        var loop = new FanCurve { Kind = "Mix", Fn = "Max" };
        loop.Inputs.Add(loop.Id);
        Assert.Null(Speed(loop, 50));
    }

    [Fact]
    public void Missing_sensor_gives_no_answer()
    {
        var c = new FanCurve { Kind = "Graph", Sensor = "gone", Response = 0 };
        Assert.Null(Speed(c, 50));
    }
}

public class AutomationTests
{
    static AutoRule Night(string days = "") => new() { Trigger = "Time", From = "22:00", To = "07:00", Days = days };

    [Theory]
    [InlineData(23, 0, true)]
    [InlineData(6, 59, true)]
    [InlineData(7, 0, false)]
    [InlineData(12, 0, false)]
    public void Time_range_wraps_past_midnight(int h, int m, bool on) =>
        Assert.Equal(on, Automation.InTime(Night(), new DateTime(2026, 12, 21, h, m, 0)));

    [Fact]
    public void After_midnight_counts_as_the_day_it_started()
    {
        // Tue 22 Dec 01:00 belongs to Monday night
        Assert.True(Automation.InTime(Night("Mon"), new DateTime(2026, 12, 22, 1, 0, 0)));
        Assert.False(Automation.InTime(Night("Tue"), new DateTime(2026, 12, 22, 1, 0, 0)));
    }
}

public class OutputTests
{
    [Theory]
    [InlineData("192.168.1.60:1:300", true)]
    [InlineData("wled.local:7:170", true)]
    [InlineData("192.168.1.60:0:300", false)]
    [InlineData("192.168.1.60:1", false)]
    [InlineData("x:1:0", false)]
    public void E131_entries_parse(string entry, bool ok) =>
        Assert.Equal(ok, GlowForge.Drivers.E131Driver.TryParse(entry, out _, out _, out _));
}

public class ProfileFileTests
{
    [Fact]
    public void Round_trip_keeps_settings_and_drops_unknown_effects()
    {
        var p = new Profile { Name = "Test", Layers = { Layer.Make("rainbow"), Layer.Make("ripple") } };
        foreach (var l in p.Layers) l.Bind();
        var f = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + Profile.FileExt);
        try
        {
            p.Export(f);
            var back = Profile.Import(f, out var note);
            Assert.NotNull(back);
            Assert.Null(note);
            Assert.Equal(new[] { "rainbow", "ripple" }, back.Layers.Select(l => l.EffectId));

            File.WriteAllText(f, File.ReadAllText(f).Replace("\"ripple\"", "\"nope\""));
            back = Profile.Import(f, out note);
            Assert.Single(back.Layers);
            Assert.Contains("nope", note);

            File.WriteAllText(f, "not json");
            Assert.Null(Profile.Import(f, out _));
        }
        finally { File.Delete(f); }
    }
}
