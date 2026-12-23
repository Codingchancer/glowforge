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

    // feeds one load for some seconds, one reading a second; returns whether it counts as heavy at the end
    static bool Load(FanAuto a, ref long t, int seconds, float? load, float limit = 50)
    {
        bool on = false;
        for (int i = 0; i < seconds; i++) on = a.StepLoad(load, limit, (t += 1000));
        return on;
    }

    [Fact]
    public void Only_real_load_counts_as_heavy()
    {
        var a = new FanAuto();
        long t = 1000000;
        Assert.False(Load(a, ref t, 600, 21));
        Assert.False(Load(a, ref t, 3, 95));        // a short spike
        Assert.False(Load(a, ref t, 60, 21));
        Assert.True(Load(a, ref t, 15, 95));        // a heavy game
        Assert.True(Load(a, ref t, 45, 10));        // its loading screen
        Assert.True(Load(a, ref t, 20, 95));
        Assert.False(Load(a, ref t, 120, 10));      // sits in a menu, or a light game now
    }

    [Fact]
    public void Load_around_the_limit_does_not_flap()
    {
        var a = new FanAuto();
        long t = 1000000;
        Load(a, ref t, 60, 60);
        for (int i = 0; i < 300; i++) Assert.True(Load(a, ref t, 5, i % 2 == 0 ? 42 : 58));
    }

    [Fact]
    public void No_limit_or_no_reading_means_every_game_counts()
    {
        long t = 1000000;
        Assert.True(Load(new FanAuto(), ref t, 1, 1, limit: 0));
        Assert.True(Load(new FanAuto(), ref t, 1, null));
    }

    [Fact]
    public void The_away_curve_waits_until_no_game_is_running()
    {
        Assert.Equal(FanSpot.Game, FanAuto.Decide(FanSpot.Game, true, true));
        Assert.Equal(FanSpot.Normal, FanAuto.Decide(FanSpot.Game, false, true));     // light, also when nobody is there
        Assert.Equal(FanSpot.Normal, FanAuto.Decide(FanSpot.Away, false, true));     // away, the game behind another window
        Assert.Equal(FanSpot.Away, FanAuto.Decide(FanSpot.Away, true, false));      // no game
        Assert.Equal(FanSpot.Normal, FanAuto.Decide(FanSpot.Normal, true, false));
    }

    static FanSetting Measured(float min, float stop) => new() { Mode = "Shared", Min = min, Cal = new FanCalibration { StopPct = stop, StartPct = stop } };

    // At idle Silent and Balanced both ended up at about 30 %: Silent asked for less, the fans' own limit lifted it.
    [Fact]
    public void SilentIsClearlyQuieterAtIdleAfterTheUpgrade()
    {
        var cfg = new AppConfig { Version = 2 };
        cfg.Curves.Add(new FanCurve { Name = "Silent", Points = "50:25, 65:35, 75:50, 82:75, 88:100" });
        cfg.Curves.Add(new FanCurve { Name = "Balanced", Points = "45:30, 60:45, 70:60, 80:85, 85:100" });
        cfg.Curves.Add(new FanCurve { Name = "Mine", Points = "50:25, 60:90" });
        cfg.Fans["ok"] = Measured(30, 5);
        cfg.Fans["stalls"] = Measured(30, 20);
        cfg.Fans["own limit"] = Measured(40, 5);
        cfg.Fans["not measured"] = new FanSetting();
        try
        {
            cfg.Save();
            var c = AppConfig.Load();
            Assert.Equal(AppConfig.CurrentVersion, c.Version);
            Assert.Equal(new float[] { 20, 30, 40, 30 }, new[] { "ok", "stalls", "own limit", "not measured" }.Select(k => c.Fans[k].Min));
            Assert.Equal("50:25, 60:90", c.Curves[2].Points);
            float At(int i, float t) => Math.Max(c.Fans["ok"].Min, FanService.Curve(c.Curves[i].Points, t));
            foreach (var t in new float[] { 45, 50, 55 }) Assert.True(At(1, t) - At(0, t) >= 10, $"{t} C: {At(0, t)} and {At(1, t)}");
            // hot is as before
            foreach (var t in new float[] { 65, 70, 80, 88 }) Assert.Equal(FanService.Curve("50:25, 65:35, 75:50, 82:75, 88:100", t), At(0, t), 2);
            // changed once: a limit set back to 30 afterwards stays
            c.Fans["ok"].Min = 30;
            c.Save();
            Assert.Equal(30, AppConfig.Load().Fans["ok"].Min);
        }
        finally { File.Delete(AppConfig.FilePath); foreach (var b in AppConfig.Backups()) if (b.Contains("v2-before")) File.Delete(b); }
    }
}
