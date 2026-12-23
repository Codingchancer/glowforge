using GlowForge.Engine;
using Xunit;

public class FanAutoTests
{
    static FanSpot S(FanAuto a, long sec, bool game = false, bool open = true, bool beside = false, double idle = 0) => a.Step(game, open, beside, idle, 5, sec * 1000);

    [Fact]
    public void Game_then_desktop_then_away_then_back()
    {
        var a = new FanAuto();
        Assert.Equal(FanSpot.Normal, S(a, 100, open: false));
        Assert.Equal(FanSpot.Game, S(a, 101, game: true));
        Assert.Equal(FanSpot.Normal, S(a, 102, open: false));           // closed: at once
        Assert.Equal(FanSpot.Normal, S(a, 103, open: false, idle: 299));
        Assert.Equal(FanSpot.Away, S(a, 104, open: false, idle: 300));
        Assert.Equal(FanSpot.Normal, S(a, 105, open: false, idle: 0));   // the mouse moved: at once
    }

    [Fact]
    public void Quick_alt_tab_keeps_the_game_curve_but_leaving_does_not()
    {
        var a = new FanAuto();
        S(a, 100, game: true);
        Assert.Equal(FanSpot.Game, S(a, 110));
        Assert.Equal(FanSpot.Game, S(a, 111, game: true));
        Assert.Equal(FanSpot.Game, S(a, 125));
        Assert.Equal(FanSpot.Normal, S(a, 126));
    }

    [Fact]
    public void Game_on_the_other_monitor_and_gamepad_play_stay_game()
    {
        var a = new FanAuto();
        S(a, 100, game: true);
        Assert.Equal(FanSpot.Game, S(a, 500, beside: true));
        Assert.Equal(FanSpot.Game, S(a, 9000, game: true, idle: 8000));
    }

    [Theory]
    [InlineData("PathOfExile2", @"C:\Steam\steamapps\common\Path of Exile 2\PathOfExile2.exe", "", false, true)]
    [InlineData("RobloxPlayerBeta", @"C:\Users\x\AppData\Local\Roblox\Versions\v\RobloxPlayerBeta.exe", "", false, true)]
    [InlineData("javaw", @"C:\jdk\bin\javaw.exe", "GLFW30", false, true)]
    [InlineData("javaw", @"C:\jdk\bin\javaw.exe", "SunAwtFrame", false, false)]
    [InlineData("somegame", @"D:\Stuff\somegame.exe", "", true, true)]
    [InlineData("chrome", @"C:\Chrome\chrome.exe", "", true, false)]       // full-screen video
    [InlineData("wallpaper64", @"C:\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe", "", true, false)]
    [InlineData("notepad", @"C:\Windows\notepad.exe", "", false, false)]
    [InlineData("emulator", @"D:\emulator.exe", "", false, true)]          // the user's own list
    public void Tells_games_from_other_programs(string exe, string path, string cls, bool full, bool game) =>
        Assert.Equal(game, FanAuto.IsGame(exe, path, cls, "emulator.exe, other", () => full));

    [Fact]
    public void Turning_on_uses_existing_curves_and_adds_missing_ones()
    {
        var curves = new List<FanCurve> { new() { Name = "Silent" }, new() { Name = "performance" }, new() { Name = "Mine" } };
        var s = new FanAutoSetting();
        s.FillIn(curves);
        Assert.Equal(curves[0].Id, s.Away);
        Assert.Equal(curves[1].Id, s.Game);
        Assert.Equal(4, curves.Count);
        Assert.Equal("Balanced", curves.Single(c => c.Id == s.Normal).Name);
        s.Game = curves[2].Id;
        s.FillIn(curves);
        Assert.Equal(curves[2].Id, s.Game);   // the user's pick stays
        Assert.Equal(4, curves.Count);
        foreach (var c in curves.Where(c => c.Name is "Balanced")) Assert.Equal(100, FanService.Curve(c.Points, 90));
    }

    [Fact]
    public void Curves_that_follow_a_fan_are_refused()
    {
        var sync = new FanCurve { Kind = "Sync" };
        var mix = new FanCurve { Kind = "Mix", Inputs = { sync.Id } };
        var ok = new FanCurve();
        var all = new List<FanCurve> { sync, mix, ok };
        Assert.False(FanAutoSetting.Usable(sync.Id, all));
        Assert.False(FanAutoSetting.Usable(mix.Id, all));
        Assert.False(FanAutoSetting.Usable("gone", all));
        Assert.True(FanAutoSetting.Usable(ok.Id, all));
    }
}
