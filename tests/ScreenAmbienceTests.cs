using GlowForge.Engine;
using Xunit;

// Screen Ambience on synthetic screens: what an LED gets must follow the light on its part of the screen.
public class ScreenAmbienceTests
{
    const int W = 128, H = 72;

    static Effect Make(params (string Key, string Value)[] set)
    {
        var fx = Effects.Create("screen");
        foreach (var (key, value) in set) fx.Params.First(p => p.Key == key).Load(value);
        return fx;
    }

    static Canvas Run(Effect fx, Func<int, int, Rgba> screen, int frames = 1)
    {
        var k = new Ctx { Dt = 1 / 30f };
        k.Screen.W = W; k.Screen.H = H; k.Screen.Px = new Rgba[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) k.Screen.Px[y * W + x] = screen(x, y);
        var c = new Canvas(160, 100);
        for (int i = 0; i < frames; i++) { k.Screen.Frame++; fx.Render(c, k); }
        return c;
    }

    static Rgba Mid(Canvas c) => c.Sample(80, 50);
    static string Show(Rgba c) => $"{c.R * 255:0},{c.G * 255:0},{c.B * 255:0}";

    static void Near(Rgba want, Rgba got, float tolerance = 0.012f)
    {
        bool ok = MathF.Abs(want.R - got.R) <= tolerance && MathF.Abs(want.G - got.G) <= tolerance && MathF.Abs(want.B - got.B) <= tolerance;
        Assert.True(ok, $"expected {Show(want)}, got {Show(got)}");
    }

    // Fine detail (foliage, text) must light an LED like a plain area that gives off the same light.
    [Theory]
    [InlineData(1, 1, 1, 0, 0, 0)]
    [InlineData(1, 0, 0, 1, 1, 1)]
    [InlineData(1, 0, 0, 0, 0, 1)]
    [InlineData(1, .5f, .1f, .05f, .3f, .1f)]
    public void Detail_lights_like_a_plain_area(float r1, float g1, float b1, float r2, float g2, float b2)
    {
        float Mix(float p, float q) => Enc((Lin(p) + Lin(q)) / 2);
        var flat = new Rgba(Mix(r1, r2), Mix(g1, g2), Mix(b1, b2));
        var fx = new[] { ("zone", "Large (calm)") };
        Near(Mid(Run(Make(fx), (_, _) => flat)), Mid(Run(Make(fx), (x, y) => ((x + y) & 1) == 0 ? new Rgba(r1, g1, b1) : new Rgba(r2, g2, b2))));
    }

    // At the highest brightness, bright and brightest areas must still look different.
    [Theory]
    [InlineData("0.5")]
    [InlineData("1")]
    [InlineData("3")]
    public void Brightness_keeps_the_shading(string gain)
    {
        float last = 0;
        foreach (float v in new[] { .1f, .2f, .35f, .5f, .75f, 1f })
        {
            float now = Mid(Run(Make(("brightness", gain)), (_, _) => new Rgba(v, v, v))).R;
            Assert.True(now > last + 0.005f, $"{v} at brightness {gain}: {now} after {last}");
            last = now;
        }
        if (gain != "0.5") Assert.Equal(1, last, 2);
    }

    [Fact]
    public void Reds_stay_red_and_skin_stays_soft()
    {
        foreach (var red in new[] { new Rgba(.8f, .1f, .13f), new Rgba(1, 0, 0), new Rgba(.45f, .04f, .05f) })
        {
            var c = Mid(Run(Make(), (_, _) => red));
            Assert.True(c.R > 0.1f && c.G < c.R * 0.03f && c.B < c.R * 0.03f, Show(c));
        }
        var skin = Mid(Run(Make(), (_, _) => new Rgba(.88f, .67f, .55f)));
        Assert.True(skin.R > skin.G && skin.G > skin.B && skin.B > skin.R * 0.15f, Show(skin));
    }

    [Fact]
    public void Small_area_keeps_edges_sharp()
    {
        var c = Run(Make(("zone", "Small (sharp)")), (x, _) => x < W / 2 ? new Rgba(1, 0, 0) : new Rgba(0, 0, 1));
        Near(new Rgba(1, 0, 0), c.Sample(80 - 3.6f, 50));   // half a keyboard key (7.3 wide) from the edge: no mix left
        Near(new Rgba(0, 0, 1), c.Sample(80 + 3.6f, 50));
    }

    [Fact]
    public void Film_bars_are_cut_off_without_a_dark_rim()
    {
        var fx = Make();
        Rgba Film(int x, int y) => y < 9 || y >= H - 9 ? Rgba.Black : new Rgba(0, 1, 0);
        Assert.True(Run(fx, Film).Sample(80, 0.5f).G < 0.05f);   // not cut at once: it could be a dark scene
        var c = Run(fx, Film, 60);
        Near(new Rgba(0, 1, 0), c.Sample(80, 0.5f));
        Near(new Rgba(0, 1, 0), c.Sample(80, 99.5f));
    }

    [Fact]
    public void Scene_cuts_are_instant_and_small_changes_glide()
    {
        var fx = Make();
        Run(fx, (_, _) => new Rgba(1, 0, 0), 5);
        Near(new Rgba(0, 0, 1), Mid(Run(fx, (_, _) => new Rgba(0, 0, 1))));

        fx = Make();
        float from = Mid(Run(fx, (_, _) => new Rgba(.5f, .5f, .5f), 5)).R, to = Mid(Run(Make(), (_, _) => new Rgba(.55f, .55f, .55f))).R;
        float first = Mid(Run(fx, (_, _) => new Rgba(.55f, .55f, .55f))).R;
        Assert.InRange(first, from + 0.001f, to - 0.001f);
        Assert.Equal(to, Mid(Run(fx, (_, _) => new Rgba(.55f, .55f, .55f), 30)).R, 2);
    }

    static float Lin(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    static float Enc(float l) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f;
}
