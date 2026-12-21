namespace GlowForge.Engine;

public sealed class AudioState
{
    public readonly float[] Bands = new float[32];
    public float Bass, Mid, High, Level;
    public float Beat;          // 1 on a beat, fading to 0 over ~200 ms
    public int Beats;           // counts up on every beat (effects compare it to the last one they saw)
    public float Bpm;           // tempo estimate, 0 = not sure yet
}

public sealed class ScreenState
{
    public int W, H;
    public Rgba[] Px = Array.Empty<Rgba>();
    public Rgba Avg;
    public long Frame;   // changes when a new screen frame was captured
}

public sealed class SensorState
{
    public float Cpu, GpuLoad, GpuTemp;
}

public sealed class Ctx
{
    public double T;
    public float Dt;
    public readonly Random Rnd = new();
    public readonly AudioState Audio = new();
    public readonly ScreenState Screen = new();
    public readonly SensorState Sys = new();
    public readonly List<PointF> Keys = new();
    public readonly GameState Game = new();
}

public abstract class Effect
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual string Category => "Ambient";
    public virtual bool UsesAudio => false;
    public virtual bool UsesScreen => false;
    // the highest frame rate this effect can use (0 = any); when every layer has one, the engine runs no faster
    public virtual int MaxFps => 0;
    public virtual bool UsesKeys => false;
    public virtual bool UsesSensors => false;
    public virtual bool UsesGame => false;
    // true while the next frame would look the same as this one (unless a setting, key or sensor changes)
    public virtual bool Still => false;
    // draws only parts of the canvas (key presses, beats, a moving bar): meant to go on top of another effect
    public virtual bool Overlay => Category == "Reactive";
    public readonly List<Param> Params = new();

    protected FloatParam F(string key, string label, float min, float max, float val)
    { var p = new FloatParam { Key = key, Label = label, Min = min, Max = max, Value = val }; Params.Add(p); return p; }
    protected ColorParam C(string key, string label, Color c)
    { var p = new ColorParam { Key = key, Label = label, Value = c }; Params.Add(p); return p; }
    protected BoolParam B(string key, string label, bool v)
    { var p = new BoolParam { Key = key, Label = label, Value = v }; Params.Add(p); return p; }
    protected ChoiceParam Ch(string key, string label, int idx, params string[] opts)
    { var p = new ChoiceParam { Key = key, Label = label, Index = idx, Options = opts }; Params.Add(p); return p; }

    public abstract void Render(Canvas c, Ctx k);
}

public static class Effects
{
    static readonly Func<Effect>[] Makers =
    {
        () => new SolidFx(), () => new RainbowWaveFx(), () => new SpiralFx(), () => new GradientFx(),
        () => new BreathingFx(), () => new ColorCycleFx(), () => new PlasmaFx(), () => new AuroraFx(),
        () => new FireFx(), () => new RainFx(), () => new TwinkleFx(), () => new SweepFx(),
        () => new NeonShiftFx(), () => new SideToSideFx(), () => new StarfieldFx(), () => new MeteorFx(),
        () => new LavaLampFx(), () => new HeartbeatFx(), () => new RippleRainFx(), () => new BreathingGradientFx(),
        () => new FlowFx(), () => new RadarFx(), () => new CottonCandyFx(), () => new OceanFx(),
        () => new FireworksFx(), () => new NebulaFx(),
        () => new CandleFx(), () => new GalaxyFx(), () => new KaleidoscopeFx(), () => new SynthwaveFx(),
        () => new StormFx(), () => new SilkFx(), () => new PlasmaBallFx(), () => new InterferenceFx(), () => new ColorWavesFx(),
        () => new SparkleFx(), () => new LightningFx(), () => new ShootingStarsFx(), () => new SnowFx(),
        () => new BubblesFx(), () => new FirefliesFx(),
        () => new SpectrumFx(), () => new PulseFx(), () => new AudioRainbowFx(),
        () => new ScreenFx(),
        () => new RippleFx(), () => new KeyGlowFx(),
        () => new SystemFx(), () => new GameFx(),
    };

    public static readonly List<Effect> Catalog = Makers.Select(m => m()).ToList();

    public static Effect Create(string id)
    {
        int i = Catalog.FindIndex(e => e.Id == id);
        return i >= 0 ? Makers[i]() : null;
    }
}

// ---------------- Ambient ----------------

sealed class SolidFx : Effect
{
    public override string Id => "solid";
    public override string Name => "Solid Color";
    public override bool Still => true;
    readonly ColorParam col;
    public SolidFx() { col = C("color", "Color", Color.FromArgb(120, 60, 255)); }
    public override void Render(Canvas c, Ctx k) => c.Fill(Rgba.From(col.Value));
}

sealed class RainbowWaveFx : Effect
{
    public override string Id => "rainbow";
    public override string Name => "Rainbow Wave";
    public override bool Still => speed.Value == 0;
    readonly FloatParam speed, size, angle, sat;
    public RainbowWaveFx()
    {
        speed = F("speed", "Speed", -2, 2, 0.3f);
        size = F("size", "Size", 0.1f, 4, 1);
        angle = F("angle", "Angle", 0, 360, 0);
        sat = F("sat", "Saturation", 0, 1, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float a = angle.Value * MathF.PI / 180, ca = MathF.Cos(a), sa = MathF.Sin(a);
        float off = (float)(k.T * speed.Value), inv = 1f / (c.W * size.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                c.Px[y * c.W + x] = Rgba.Hsv((x * ca + y * sa) * inv - off, sat.Value, 1);
    }
}

sealed class SpiralFx : Effect
{
    public override string Id => "spiral";
    public override string Name => "Spiral Rainbow";
    public override bool Still => speed.Value == 0;
    readonly FloatParam speed, twist, cx, cy;
    public SpiralFx()
    {
        speed = F("speed", "Speed", -2, 2, 0.3f);
        twist = F("twist", "Twist", -5, 5, 1.5f);
        cx = F("cx", "Center X", 0, 1, 0.5f);
        cy = F("cy", "Center Y", 0, 1, 0.5f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float ox = cx.Value * c.W, oy = cy.Value * c.H, off = (float)(k.T * speed.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float dx = x - ox, dy = y - oy;
                float ang = MathF.Atan2(dy, dx) / (2 * MathF.PI);
                float r = MathF.Sqrt(dx * dx + dy * dy) / c.W;
                c.Px[y * c.W + x] = Rgba.Hsv(ang + r * twist.Value - off, 1, 1);
            }
    }
}

sealed class GradientFx : Effect
{
    public override string Id => "gradient";
    public override string Name => "Gradient";
    public override bool Still => speed.Value == 0;
    readonly ColorParam a, b;
    readonly FloatParam angle, speed, size;
    public GradientFx()
    {
        a = C("a", "Color A", Color.FromArgb(255, 0, 140));
        b = C("b", "Color B", Color.FromArgb(0, 160, 255));
        angle = F("angle", "Angle", 0, 360, 0);
        speed = F("speed", "Scroll speed", -1, 1, 0.1f);
        size = F("size", "Size", 0.2f, 4, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        var ca = Rgba.From(a.Value); var cb = Rgba.From(b.Value);
        float r = angle.Value * MathF.PI / 180, cs = MathF.Cos(r), sn = MathF.Sin(r);
        float off = (float)(k.T * speed.Value), inv = 1f / (c.W * size.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float d = (x * cs + y * sn) * inv - off;
                d -= MathF.Floor(d);
                float t = d < 0.5f ? d * 2 : 2 - d * 2;
                c.Px[y * c.W + x] = Rgba.Lerp(ca, cb, t);
            }
    }
}

sealed class BreathingFx : Effect
{
    public override string Id => "breathing";
    public override string Name => "Breathing";
    readonly ColorParam col;
    readonly FloatParam speed, low;
    readonly BoolParam random;
    float hue; int lastCycle = -1;
    public BreathingFx()
    {
        col = C("color", "Color", Color.FromArgb(0, 180, 255));
        speed = F("speed", "Breaths per second", 0.05f, 2, 0.3f);
        low = F("low", "Lowest brightness", 0, 1, 0.05f);
        random = B("random", "New random color each breath", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        double ph = k.T * speed.Value;
        int cycle = (int)Math.Floor(ph);
        if (cycle != lastCycle) { lastCycle = cycle; hue = (float)k.Rnd.NextDouble(); }
        float v = low.Value + (1 - low.Value) * (0.5f - 0.5f * MathF.Cos((float)(ph - cycle) * 2 * MathF.PI));
        var baseC = random.Value ? Rgba.Hsv(hue, 1, 1) : Rgba.From(col.Value);
        c.Fill(baseC.Scale(v));
    }
}

sealed class ColorCycleFx : Effect
{
    public override string Id => "cycle";
    public override string Name => "Color Cycle";
    readonly FloatParam speed, sat;
    public ColorCycleFx()
    {
        speed = F("speed", "Speed", 0.01f, 1, 0.08f);
        sat = F("sat", "Saturation", 0, 1, 1);
    }
    public override void Render(Canvas c, Ctx k) => c.Fill(Rgba.Hsv((float)(k.T * speed.Value), sat.Value, 1));
}

sealed class PlasmaFx : Effect
{
    public override string Id => "plasma";
    public override string Name => "Plasma";
    public override bool Still => speed.Value == 0;
    readonly FloatParam speed, scale, hueShift;
    public PlasmaFx()
    {
        speed = F("speed", "Speed", 0, 3, 0.8f);
        scale = F("scale", "Scale", 0.2f, 3, 1);
        hueShift = F("hue", "Hue shift", 0, 1, 0);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)(k.T * speed.Value), s = 0.06f / scale.Value;
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float fx = x * s, fy = y * s;
                float v = MathF.Sin(fx + t) + MathF.Sin((fy + t) * 0.5f) + MathF.Sin((fx + fy + t) * 0.5f)
                        + MathF.Sin(MathF.Sqrt(fx * fx + fy * fy + 1) + t);
                c.Px[y * c.W + x] = Rgba.Hsv(v / 8f + hueShift.Value + t * 0.02f, 1, 1);
            }
    }
}

sealed class AuroraFx : Effect
{
    public override string Id => "aurora";
    public override string Name => "Aurora";
    public override bool Still => speed.Value == 0;
    readonly FloatParam speed, hueShift, glow;
    public AuroraFx()
    {
        speed = F("speed", "Speed", 0, 3, 0.6f);
        hueShift = F("hue", "Hue shift", -0.5f, 0.5f, 0);
        glow = F("glow", "Background glow", 0, 0.5f, 0.08f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)(k.T * speed.Value);
        var sky = new Rgba(0.02f, 0.03f, 0.12f).Scale(glow.Value / 0.08f);
        for (int x = 0; x < c.W; x++)
        {
            float fx = (float)x / c.W;
            float w1 = MathF.Sin(fx * 6 + t * 0.6f + MathF.Sin(fx * 3 - t * 0.4f) * 1.5f);
            float w2 = MathF.Sin(fx * 11 - t * 0.5f + 1.3f);
            float center = 0.5f + 0.18f * w1 + 0.07f * w2;
            float hue = 0.36f + 0.16f * MathF.Sin(fx * 4 + t * 0.3f) + hueShift.Value;
            float flick = 0.75f + 0.25f * MathF.Sin(fx * 23 + t * 2.1f);
            for (int y = 0; y < c.H; y++)
            {
                float d = (float)y / c.H - center;
                float i = MathF.Exp(-d * d * 30) * flick;
                var col = Rgba.Hsv(hue + d * 0.4f, 0.85f, 1).Scale(i);
                c.Px[y * c.W + x] = new Rgba(MathF.Min(1, col.R + sky.R), MathF.Min(1, col.G + sky.G), MathF.Min(1, col.B + sky.B));
            }
        }
    }
}

sealed class FireFx : Effect
{
    public override string Id => "fire";
    public override string Name => "Fire";
    readonly FloatParam height, speed;
    readonly ChoiceParam palette;
    float[] heat; float acc;
    public FireFx()
    {
        height = F("height", "Flame height", 0.1f, 1, 0.5f);
        speed = F("speed", "Speed", 0.2f, 3, 1);
        palette = Ch("palette", "Colors", 0, "Classic", "Blue", "Green", "Purple");
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (heat == null || heat.Length != c.W * c.H) heat = new float[c.W * c.H];
        acc += k.Dt * 60 * speed.Value;
        float cool = 1f / (c.H * height.Value * 0.9f + 1);
        while (acc >= 1)
        {
            acc -= 1;
            for (int x = 0; x < c.W; x++) heat[(c.H - 1) * c.W + x] = 0.75f + (float)k.Rnd.NextDouble() * 0.25f;
            for (int y = 0; y < c.H - 1; y++)
                for (int x = 0; x < c.W; x++)
                {
                    int sx = Math.Clamp(x + k.Rnd.Next(-1, 2), 0, c.W - 1);
                    float v = heat[(y + 1) * c.W + sx] - (float)k.Rnd.NextDouble() * cool * 2;
                    heat[y * c.W + x] = MathF.Max(0, v);
                }
        }
        for (int i = 0; i < heat.Length; i++)
        {
            float h = heat[i];
            float r = Math.Clamp(h * 3, 0, 1), g = Math.Clamp(h * 3 - 1, 0, 1), b = Math.Clamp(h * 3 - 2, 0, 1);
            c.Px[i] = palette.Index switch
            {
                1 => new Rgba(b, g, r),
                2 => new Rgba(g * 0.6f, r, b),
                3 => new Rgba(r * 0.8f, b, r),
                _ => new Rgba(r, g, b),
            };
        }
    }
}

sealed class RainFx : Effect
{
    public override string Id => "rain";
    public override string Name => "Digital Rain";
    readonly ColorParam col;
    readonly FloatParam speed, density, trail;
    float[] buf; float[] heads, speeds;
    public RainFx()
    {
        col = C("color", "Color", Color.FromArgb(0, 255, 70));
        speed = F("speed", "Speed", 0.1f, 3, 1);
        density = F("density", "Density", 0.05f, 1, 0.4f);
        trail = F("trail", "Trail length", 0.1f, 2, 0.6f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        int cols = c.W / 3;
        if (buf == null || buf.Length != c.W * c.H)
        {
            buf = new float[c.W * c.H];
            heads = new float[cols]; speeds = new float[cols];
            for (int i = 0; i < cols; i++) { heads[i] = -(float)k.Rnd.NextDouble() * c.H * 3; speeds[i] = 0.5f + (float)k.Rnd.NextDouble(); }
        }
        float decay = MathF.Exp(-k.Dt / (0.25f * trail.Value));
        for (int i = 0; i < buf.Length; i++) buf[i] *= decay;
        for (int ci = 0; ci < cols; ci++)
        {
            float old = heads[ci];
            heads[ci] += speeds[ci] * speed.Value * k.Dt * c.H * 0.8f;
            for (int y = Math.Max(0, (int)old); y <= Math.Min(c.H - 1, (int)heads[ci]); y++)
                for (int dx = 0; dx < 3; dx++) buf[y * c.W + ci * 3 + dx] = 1;
            if (heads[ci] > c.H + 10)
            {
                heads[ci] = k.Rnd.NextDouble() < density.Value ? -(float)k.Rnd.NextDouble() * 20 : -c.H * (1 + (float)k.Rnd.NextDouble() * 3);
                speeds[ci] = 0.5f + (float)k.Rnd.NextDouble();
            }
        }
        var cc = Rgba.From(col.Value);
        for (int i = 0; i < buf.Length; i++)
        {
            float v = buf[i];
            c.Px[i] = v > 0.97f ? Rgba.Lerp(cc, new Rgba(1, 1, 1), 0.6f) : cc.Scale(v);
        }
    }
}

sealed class TwinkleFx : Effect
{
    public override string Id => "twinkle";
    public override string Name => "Twinkle Stars";
    readonly ColorParam col, bg;
    readonly FloatParam density, life;
    readonly BoolParam random;
    readonly List<(float x, float y, float age, float life, float hue)> stars = new();
    float spawn;
    public TwinkleFx()
    {
        col = C("color", "Star color", Color.White);
        bg = C("bg", "Background", Color.FromArgb(5, 0, 25));
        density = F("density", "Density", 0.1f, 5, 1.5f);
        life = F("life", "Twinkle time (s)", 0.2f, 4, 1.2f);
        random = B("random", "Random colors", true);
    }
    public override void Render(Canvas c, Ctx k)
    {
        c.Fill(Rgba.From(bg.Value));
        spawn += k.Dt * density.Value * 12;
        while (spawn >= 1 && stars.Count < 200)
        {
            spawn -= 1;
            stars.Add(((float)k.Rnd.NextDouble() * c.W, (float)k.Rnd.NextDouble() * c.H, 0,
                life.Value * (0.6f + (float)k.Rnd.NextDouble() * 0.8f), (float)k.Rnd.NextDouble()));
        }
        var sc = Rgba.From(col.Value);
        for (int s = stars.Count - 1; s >= 0; s--)
        {
            var st = stars[s];
            st.age += k.Dt;
            if (st.age >= st.life) { stars.RemoveAt(s); continue; }
            stars[s] = st;
            float b = MathF.Sin(MathF.PI * st.age / st.life);
            var color = random.Value ? Rgba.Hsv(st.hue, 0.8f, 1) : sc;
            Blob(c, st.x, st.y, 4, color, b);
        }
    }
    internal static void Blob(Canvas c, float cx, float cy, float r, Rgba color, float b)
    {
        int x0 = Math.Max(0, (int)(cx - r)), x1 = Math.Min(c.W - 1, (int)(cx + r));
        int y0 = Math.Max(0, (int)(cy - r)), y1 = Math.Min(c.H - 1, (int)(cy + r));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                float f = 1 - MathF.Sqrt(dx * dx + dy * dy) / r;
                if (f <= 0) continue;
                ref var p = ref c.Px[y * c.W + x];
                float w = f * b;
                p = new Rgba(MathF.Min(1, p.R + color.R * w), MathF.Min(1, p.G + color.G * w), MathF.Min(1, p.B + color.B * w), MathF.Max(p.A, w));
            }
    }
}

sealed class SweepFx : Effect
{
    public override string Id => "sweep";
    public override string Name => "Sweep";
    public override bool Overlay => true;
    readonly ColorParam col;
    readonly FloatParam speed, width;
    readonly ChoiceParam dir;
    readonly BoolParam rainbow;
    public SweepFx()
    {
        col = C("color", "Color", Color.White);
        speed = F("speed", "Speed", 0.05f, 3, 0.6f);
        width = F("width", "Width", 2, 60, 14);
        dir = Ch("dir", "Direction", 0, "Left to right", "Right to left", "Top to bottom", "Bottom to top", "Bounce");
        rainbow = B("rainbow", "Rainbow color", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        bool vert = dir.Index == 2 || dir.Index == 3;
        float len = vert ? c.H : c.W, span = len + width.Value * 2;
        float ph = (float)(k.T * speed.Value);
        float pos = dir.Index == 4 ? (1 - MathF.Abs(ph % 2 - 1)) * span : (ph - MathF.Floor(ph)) * span;
        pos -= width.Value;
        if (dir.Index == 1 || dir.Index == 3) pos = len - pos;
        var cc = rainbow.Value ? Rgba.Hsv(ph * 0.3f, 1, 1) : Rgba.From(col.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float d = MathF.Abs((vert ? y : x) - pos) / (width.Value * 0.5f);
                float a = MathF.Max(0, 1 - d * d);
                c.Px[y * c.W + x] = cc.WithA(a);
            }
    }
}

// ---------------- Audio ----------------

sealed class SpectrumFx : Effect
{
    public override string Id => "spectrum";
    public override string Name => "Audio Spectrum";
    public override bool Overlay => true;
    public override string Category => "Audio";
    public override bool UsesAudio => true;
    readonly ColorParam low, high;
    readonly FloatParam sens;
    readonly BoolParam mirror;
    readonly ChoiceParam style;
    public SpectrumFx()
    {
        low = C("low", "Bottom color", Color.FromArgb(0, 200, 255));
        high = C("high", "Top color", Color.FromArgb(255, 0, 120));
        sens = F("sens", "Sensitivity", 0.3f, 3, 1.2f);
        mirror = B("mirror", "Mirror from center", true);
        style = Ch("style", "Style", 0, "Bars", "Glow");
    }
    public override void Render(Canvas c, Ctx k)
    {
        var lo = Rgba.From(low.Value); var hi = Rgba.From(high.Value);
        var bands = k.Audio.Bands;
        for (int x = 0; x < c.W; x++)
        {
            float fx = (x + 0.5f) / c.W;
            if (mirror.Value) fx = MathF.Abs(fx - 0.5f) * 2;
            float bf = fx * (bands.Length - 1);
            int b0 = (int)bf, b1 = Math.Min(b0 + 1, bands.Length - 1);
            float raw = bands[b0] + (bands[b1] - bands[b0]) * (bf - b0);
            float lvl = Math.Clamp((raw - 0.12f) / 0.88f * sens.Value, 0, 1);
            for (int y = 0; y < c.H; y++)
            {
                float hy = 1 - (y + 0.5f) / c.H;
                if (style.Index == 0)
                    c.Px[y * c.W + x] = hy <= lvl ? Rgba.Lerp(lo, hi, hy) : Rgba.Clear;
                else
                    c.Px[y * c.W + x] = Rgba.Lerp(lo, hi, fx).WithA(lvl);
            }
        }
    }
}

sealed class PulseFx : Effect
{
    public override string Id => "pulse";
    public override string Name => "Audio Pulse";
    public override bool Overlay => true;
    public override string Category => "Audio";
    public override bool UsesAudio => true;
    readonly ColorParam col;
    readonly FloatParam sens;
    readonly ChoiceParam band, mode;
    readonly BoolParam rainbow;
    float hue;
    int seenBeats;
    public PulseFx()
    {
        col = C("color", "Color", Color.FromArgb(255, 30, 60));
        sens = F("sens", "Sensitivity", 0.3f, 3, 1.3f);
        band = Ch("band", "React to", 0, "Bass", "Mids", "Highs", "Everything");
        mode = Ch("mode", "Mode", 0, "Flash", "Ring from center", "Flash on beats");
        rainbow = B("rainbow", "Shift color on beats", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        var a = k.Audio;
        float raw = band.Index switch { 0 => a.Bass, 1 => a.Mid, 2 => a.High, _ => a.Level };
        float lvl = MathF.Pow(Math.Clamp((raw - 0.25f) / 0.6f * sens.Value, 0, 1), 1.5f);
        if (mode.Index == 2)
        {
            // a real beat (bass onset), not loudness: a sharp flash that fades, the colour moves on each beat
            if (a.Beats != seenBeats) { seenBeats = a.Beats; hue += 0.13f; }
            float f = MathF.Pow(a.Beat, 1.4f) * Math.Clamp(sens.Value / 1.3f, 0.3f, 1.5f);
            c.Fill((rainbow.Value ? Rgba.Hsv(hue, 1, 1) : Rgba.From(col.Value)).WithA(Math.Clamp(f, 0, 1)));
            return;
        }
        hue += lvl * k.Dt * 0.6f;
        var cc = rainbow.Value ? Rgba.Hsv(hue, 1, 1) : Rgba.From(col.Value);
        if (mode.Index == 0) { c.Fill(cc.WithA(lvl)); return; }
        float maxR = MathF.Sqrt(c.W * c.W + c.H * c.H) / 2, r = lvl * maxR;
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float d = MathF.Sqrt((x - c.W / 2f) * (x - c.W / 2f) + (y - c.H / 2f) * (y - c.H / 2f));
                float f = d < r ? 0.35f + 0.65f * (d / MathF.Max(1, r)) : MathF.Max(0, 1 - (d - r) / 6);
                c.Px[y * c.W + x] = cc.WithA(f * MathF.Min(1, lvl * 2));
            }
    }
}

sealed class AudioRainbowFx : Effect
{
    public override string Id => "audiorainbow";
    public override string Name => "Music Rainbow";
    public override string Category => "Audio";
    public override bool UsesAudio => true;
    readonly FloatParam speed, boost, minB;
    double phase;
    public AudioRainbowFx()
    {
        speed = F("speed", "Base speed", 0, 1, 0.1f);
        boost = F("boost", "Bass boost", 0, 4, 1.5f);
        minB = F("min", "Brightness when quiet", 0, 1, 0.2f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        phase += k.Dt * (speed.Value + k.Audio.Bass * boost.Value);
        float v = minB.Value + (1 - minB.Value) * Math.Clamp(k.Audio.Level * 1.6f, 0, 1);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                c.Px[y * c.W + x] = Rgba.Hsv((float)x / c.W - (float)phase, 1, v);
    }
}

// ---------------- Screen ----------------

sealed class ScreenFx : Effect
{
    public override string Id => "screen";
    public override string Name => "Screen Ambience";
    public override string Category => "Screen";
    public override bool UsesScreen => true;
    public override int MaxFps => 30;   // the screen is captured ~30 times a second: more frames only repeat it
    readonly ChoiceParam mode;
    readonly FloatParam sat, smooth, gain;
    readonly BoolParam match;
    readonly FloatParam wbG, wbB;
    readonly ChoiceParam monitor;
    readonly FloatParam gamma;
    readonly ChoiceParam area;
    // target = the graded screen as LED values, shown = after smoothing, cur = the same as colours. LED values are
    // already linear light (an LED at half value gives half the light), so they're blended as they are.
    float[] target = Array.Empty<float>(), shown = Array.Empty<float>(), lin = Array.Empty<float>(), tmp = Array.Empty<float>();
    Rgba[] cur = Array.Empty<Rgba>();
    bool fresh = true;
    Point crop;                       // letterbox: columns (X) and rows (Y) cut off each side
    (int, int) pendingBars;
    int barFrames;
    long gradedFrame = -1;
    (float sat, float gain, bool match, int mode, float wbG, float wbB, float gamma, int area) gradedWith;
    readonly float[] binW = new float[Bins], binR = new float[Bins], binG = new float[Bins], binB = new float[Bins];
    const int Bins = 24;
    public ScreenFx()
    {
        // Mirror screen first and the default: each LED shows its own part of the screen (the user wants this).
        // Saved under "area", so profiles that were switched to Main color for a while go back to mirroring.
        mode = Ch("area", "Show", 0, "Mirror screen", "Main color", "Average color");
        // new keys (were "sat" 1.3 / "gain" 1.2): profiles saved with the old boosted defaults start from true colors
        sat = F("saturation", "Saturation", 0, 2, 1);
        gain = F("brightness", "Brightness", 0.5f, 3, 1);
        match = B("match", "Match the screen's colors on LEDs", true);
        // the LEDs' white balance (with matching on): lower green or blue if white looks green- or blue-tinted
        wbG = F("wbgreen", "LED green balance", 0.4f, 1, 0.75f);
        wbB = F("wbblue", "LED blue balance", 0.4f, 1, 0.85f);
        // ~150 ms to settle like Hyperion's default; scene cuts skip it (see Render)
        smooth = F("smoothing", "Smoothing", 0, 0.95f, 0.7f);   // new key: old profiles had 0.5 (too jumpy)
        // LED gamma 1 = the old look (screen values straight to the LEDs); 2.2 = light exactly as the screen shows it
        gamma = F("ledgamma", "LED contrast", 1, 2.6f, 1.6f);
        area = Ch("zone", "Area per LED", 1, "Small (sharp)", "Medium", "Large (calm)");
        monitor = Ch("monitor", "Monitor", 0, "Main monitor", "Monitor 2", "Monitor 3");
    }

    static float Linear(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);

    // LEDs mix light, a monitor dims mid-tones (sRGB gamma): screen values sent as they are make mixed colors
    // (skin, teal, pastel) look washed out towards white. Take the hue and saturation from linear light, where
    // the LED mix matches the screen, but keep the brightness as the screen shows it, so dim scenes stay visible.
    Rgba Match(Rgba col)
    {
        float v = MathF.Max(col.R, MathF.Max(col.G, col.B));
        if (v <= 0) return Rgba.Black;
        float r = Linear(col.R), g = Linear(col.G), b = Linear(col.B), m = MathF.Max(r, MathF.Max(g, b));
        if (m <= 0) return Rgba.Black;
        // A clearly colored pixel's leftover white (its smallest channel) is what turns a red pink on LEDs: take it
        // out for vivid colors; greys, whites and pastels (low saturation) keep it. This is done before the white
        // balance below: balancing first left more blue than green in every red, and reds came out pink.
        // How vivid the color is, judged as the screen shows it: linear light makes every warm tone look vivid
        // (skin measured ~0.73 there), and taking its white out turned faces and sand orange.
        float mnS = MathF.Min(col.R, MathF.Min(col.G, col.B));
        float t = Fx.Smooth(0.55f, 0.85f, 1 - mnS / v);
        float mn = MathF.Min(r, MathF.Min(g, b));
        float w = mn * t, span = m - w;
        float qr = (r - w) / span, qg = (g - w) / span, qb = (b - w) / span;
        // In a vivid color a faint third channel (crimson's bit of blue, a red's bit of green) is almost invisible
        // on a monitor next to the main one, but an LED shows even a few percent of blue clearly: let the faintest
        // tints go, without touching real mixes such as orange or purple.
        float d = 0.07f * t;
        qr = MathF.Max(0, (qr - d) / (1 - d)); qg = MathF.Max(0, (qg - d) / (1 - d)); qb = MathF.Max(0, (qb - d) / (1 - d));
        // LED white balance: green and blue LEDs look brighter than red at the same value (Settings in the effect)
        qg *= wbG.Value; qb *= wbB.Value;
        float q = MathF.Max(qr, MathF.Max(qg, qb));
        if (q <= 0) return Rgba.Black;
        return new Rgba(qr / q * v, qg / q * v, qb / q * v);
    }

    // The screen's dominant color: the hue with the most vivid area wins (a plain average of a game scene is
    // grey-brown), averaged within that hue; the brightness follows the whole screen, so a dark scene is dim.
    Rgba MainColor(ScreenState s)
    {
        Array.Clear(binW); Array.Clear(binR); Array.Clear(binG); Array.Clear(binB);
        float total = 0, vsum = 0;
        int counted = 0;
        for (int idx = 0; idx < s.Px.Length; idx++)
        {
            var p = s.Px[idx];
            p.ToHsv(out float h, out float sa, out float v);
            // letterbox bars (rows black from edge to edge) don't make the scene darker
            if (v < 0.03f && s.W > 0 && RowIsBar(s, idx / s.W)) continue;
            counted++;
            vsum += v;
            float w = sa * sa * v;
            total += w;
            int bi = Math.Min(Bins - 1, (int)(h * Bins));
            binW[bi] += w; binR[bi] += p.R * w; binG[bi] += p.G * w; binB[bi] += p.B * w;
        }
        if (counted == 0) return Rgba.Black;
        float avgV = vsum / counted;
        // hardly any color on screen (text, grey menus): the average is the honest answer. Kept low, so a colorful
        // video in a window on a dark desktop still wins over the desktop's grey-brown average.
        if (total < 0.002f * counted) return s.Avg;
        int best = 0; float bestW = -1;
        for (int i = 0; i < Bins; i++)
        {
            float w = binW[i] + 0.5f * (binW[(i + 1) % Bins] + binW[(i + Bins - 1) % Bins]);   // neighbors count a bit
            if (w > bestW) { bestW = w; best = i; }
        }
        float W = 0, R = 0, G = 0, B = 0;
        for (int d = -1; d <= 1; d++) { int i = (best + d + Bins) % Bins; W += binW[i]; R += binR[i]; G += binG[i]; B += binB[i]; }
        var col = new Rgba(R / W, G / W, B / W);
        col.ToHsv(out float hh, out float ss, out float vv);
        // as bright as the screen looks overall, but never darker than the color itself would be in a dim scene
        return Rgba.Hsv(hh, ss, Math.Clamp(MathF.Max(avgV * 1.6f, vv * avgV * 2), 0, vv));
    }

    static bool RowIsBar(ScreenState s, int y)
    {
        for (int x = 0; x < s.W; x++) { var p = s.Px[y * s.W + x]; if (MathF.Max(p.R, MathF.Max(p.G, p.B)) >= 0.03f) return false; }
        return true;
    }

    public override void Render(Canvas c, Ctx k)
    {
        ScreenInput.Monitor = monitor.Index;
        var s = k.Screen;
        bool mirror = mode.Index == 0 && s.Px.Length > 0 && s.W > 0;
        int w = mirror ? s.W : 1, h = mirror ? s.H : 1;

        // 1. New screen frame or a changed setting: crop letterbox bars, give every LED the average light of an area
        //    of the screen, then grade that once (saturation, LED matching, brightness, LED gamma).
        var with = (sat.Value, gain.Value, match.Value, mode.Index, wbG.Value, wbB.Value, gamma.Value, area.Index);
        if (s.Frame != gradedFrame || with != gradedWith || cur.Length != w * h)
        {
            bool newFrame = s.Frame != gradedFrame;
            gradedFrame = s.Frame; gradedWith = with;
            if (cur.Length != w * h) { target = new float[w * h * 3]; shown = new float[w * h * 3]; cur = new Rgba[w * h]; fresh = true; }
            if (mirror)
            {
                if (newFrame) Bars(s);
                Mirror(s);
            }
            else
            {
                var g = Grade(s.Px.Length == 0 ? Rgba.Black : mode.Index == 1 ? MainColor(s) : s.Avg);
                target[0] = g.R; target[1] = g.G; target[2] = g.B;
            }
        }

        // 2. Smoothing, in the light the LEDs give. Small changes (noise, a cursor, text) are held
        //    back; big ones (a scene cut, a menu opening) go through at once, so the light never lags a cut.
        float dt = Math.Clamp(k.Dt, 0.001f, 0.1f);
        float keepBase = MathF.Pow(smooth.Value, dt * 60);
        for (int i = 0; i < cur.Length; i++)
        {
            int o = i * 3;
            float tr = target[o], tg = target[o + 1], tb = target[o + 2];
            if (fresh) { shown[o] = tr; shown[o + 1] = tg; shown[o + 2] = tb; }
            else
            {
                // the change since the last frame, largest channel
                float d = MathF.Max(MathF.Abs(tr - shown[o]), MathF.Max(MathF.Abs(tg - shown[o + 1]), MathF.Abs(tb - shown[o + 2])));
                float keep = keepBase * (1 - Fx.Smooth(0.18f, 0.45f, d));
                shown[o] = tr + (shown[o] - tr) * keep;
                shown[o + 1] = tg + (shown[o + 1] - tg) * keep;
                shown[o + 2] = tb + (shown[o + 2] - tb) * keep;
            }
            cur[i] = new Rgba(shown[o], shown[o + 1], shown[o + 2]);
        }
        fresh = false;

        // 3. The canvas: each pixel reads the (already area-averaged) screen where it sits
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                c.Px[y * c.W + x] = (mirror ? Canvas.SampleArray(cur, w, h, (x + 0.5f) / c.W * w, (y + 0.5f) / c.H * h) : cur[0]).WithA(1);
    }

    // Letterbox and pillarbox bars (rows or columns black from edge to edge, a film in 21:9 or 4:3) are cut off, so
    // the LEDs at the top and bottom show the picture instead of going dark. Bars must stay ~1 s before they're cut
    // (a dark scene isn't a bar), and the cut is undone at once when picture appears in it.
    void Bars(ScreenState s)
    {
        const float Black = 0.05f;   // 5% like Hyperion's default threshold
        bool RowDark(int y) { for (int x = 0; x < s.W; x++) { var p = s.Px[y * s.W + x]; if (MathF.Max(p.R, MathF.Max(p.G, p.B)) >= Black) return false; } return true; }
        bool ColDark(int x) { for (int y = 0; y < s.H; y++) { var p = s.Px[y * s.W + x]; if (MathF.Max(p.R, MathF.Max(p.G, p.B)) >= Black) return false; } return true; }
        int maxY = s.H * 30 / 100, maxX = s.W * 30 / 100;
        int t = 0, b = 0, l = 0, r = 0;
        while (t < maxY && RowDark(t)) t++;
        while (b < maxY && RowDark(s.H - 1 - b)) b++;
        while (l < maxX && ColDark(l)) l++;
        while (r < maxX && ColDark(s.W - 1 - r)) r++;
        // the whole screen dark: nothing to learn about bars from it
        if (t >= maxY && b >= maxY) return;
        var seen = (Math.Min(t, b), Math.Min(l, r));   // bars are symmetric; the smaller side is the safe one
        var now = (crop.Y, crop.X);
        if (seen.Item1 < now.Item1 || seen.Item2 < now.Item2)
        {
            // picture where the bar was: show it right away
            crop = new Point(Math.Min(seen.Item2, now.Item2), Math.Min(seen.Item1, now.Item1));
            barFrames = 0;
            return;
        }
        if (seen == now) { barFrames = 0; return; }
        if (seen == pendingBars) barFrames++; else { pendingBars = seen; barFrames = 1; }
        if (barFrames >= 45) { crop = new Point(seen.Item2, seen.Item1); barFrames = 0; }
    }

    // The cropped screen, each point averaged with its neighbourhood in linear light, then graded: an LED sees an
    // area of the screen like Hyperion's LED zones, so small details (text, a cursor) don't make it flicker.
    // Averaged BEFORE grading: grading isn't linear, so doing it per pixel first made detailed areas (foliage, text,
    // a red logo on white) brighter and paler than a plain area that gives off the same light.
    void Mirror(ScreenState s)
    {
        int w = s.W, h = s.H;
        if (lin.Length != w * h * 3) { lin = new float[w * h * 3]; tmp = new float[w * h * 3]; }
        for (int i = 0; i < w * h; i++)
        {
            var p = s.Px[i];
            tmp[i * 3] = Srgb.Linear(p.R); tmp[i * 3 + 1] = Srgb.Linear(p.G); tmp[i * 3 + 2] = Srgb.Linear(p.B);
        }
        if (crop.X == 0 && crop.Y == 0) Array.Copy(tmp, lin, lin.Length);
        else Stretch(tmp, lin, w, h, crop.X, crop.Y);
        // separable box average; radius as a share of the screen (Small / Medium / Large)
        float frac = area.Index switch { 0 => 0.01f, 1 => 0.025f, _ => 0.05f };
        int rx = Math.Max(0, (int)MathF.Round(frac * w)), ry = Math.Max(0, (int)MathF.Round(frac * h * 16 / 9));
        Box(lin, tmp, w, h, rx, true);
        Box(tmp, target, w, h, ry, false);
        for (int o = 0; o < target.Length; o += 3)
        {
            var g = Grade(new Rgba(Srgb.Enc(target[o]), Srgb.Enc(target[o + 1]), Srgb.Enc(target[o + 2])));
            target[o] = g.R; target[o + 1] = g.G; target[o + 2] = g.B;
        }
    }

    // the picture inside the letterbox bars, stretched over the whole grid (bilinear, linear light)
    static void Stretch(float[] src, float[] dst, int w, int h, int cx, int cy)
    {
        float cw = w - 2 * cx, ch = h - 2 * cy;
        for (int y = 0; y < h; y++)
        {
            float fy = Math.Clamp((y + 0.5f) / h * ch - 0.5f, 0, ch - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, (int)ch - 1);
            fy -= y0;
            for (int x = 0; x < w; x++)
            {
                float fx = Math.Clamp((x + 0.5f) / w * cw - 0.5f, 0, cw - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, (int)cw - 1);
                fx -= x0;
                int a = ((cy + y0) * w + cx + x0) * 3, b = ((cy + y0) * w + cx + x1) * 3;
                int e = ((cy + y1) * w + cx + x0) * 3, f = ((cy + y1) * w + cx + x1) * 3, o = (y * w + x) * 3;
                for (int k = 0; k < 3; k++)
                {
                    float top = src[a + k] + (src[b + k] - src[a + k]) * fx, bot = src[e + k] + (src[f + k] - src[e + k]) * fx;
                    dst[o + k] = top + (bot - top) * fy;
                }
            }
        }
    }

    static void Box(float[] src, float[] dst, int w, int h, int r, bool horizontal)
    {
        int len = horizontal ? w : h, lines = horizontal ? h : w;
        for (int line = 0; line < lines; line++)
            for (int i = 0; i < len; i++)
            {
                float sr = 0, sg = 0, sb = 0; int n = 0;
                for (int j = Math.Max(0, i - r); j <= Math.Min(len - 1, i + r); j++, n++)
                {
                    int o = (horizontal ? line * w + j : j * w + line) * 3;
                    sr += src[o]; sg += src[o + 1]; sb += src[o + 2];
                }
                int d = (horizontal ? line * w + i : i * w + line) * 3;
                dst[d] = sr / n; dst[d + 1] = sg / n; dst[d + 2] = sb / n;
            }
    }

    Rgba Grade(Rgba col)
    {
        if (sat.Value != 1)
        {
            col.ToHsv(out float h, out float sa, out float v);
            col = Rgba.Hsv(h, MathF.Min(1, sa * sat.Value), v);
        }
        if (match.Value) col = Match(col);
        float g = gain.Value;
        float m = MathF.Max(col.R, MathF.Max(col.G, col.B));
        if (g != 1 && m > 0)
        {
            // Scale all three together: clipping each one on its own turned bright colours paler and shifted their hue
            // (orange towards yellow, sky blue towards white). Above 1 the boost eases off towards full brightness
            // instead of stopping dead: at 3 a hard stop made everything over a third of full equally bright, which
            // flattened the picture. Dark parts still get the whole boost, and white stays white.
            float kk = g < 1 ? g : g / (1 + (g - 1) * m);
            col = new Rgba(col.R * kk, col.G * kk, col.B * kk);
            m *= kk;
        }
        // LED gamma: LEDs give light in proportion to the value they get, a monitor doesn't (sRGB). Without this a
        // mid-grey scene lights the room like a bright one and dark scenes look washed out. Brightness only: the
        // colour mix stays as matched above. A dim but real colour keeps a faint glow instead of rounding to off.
        if (gamma.Value != 1 && m > 0)
        {
            float mOut = MathF.Pow(m, gamma.Value);
            if (m > 0.06f) mOut = MathF.Max(mOut, 3 / 255f);
            float kk = mOut / m;
            col = new Rgba(col.R * kk, col.G * kk, col.B * kk);
        }
        return col;
    }
}

// ---------------- Reactive ----------------

sealed class RippleFx : Effect
{
    public override string Id => "ripple";
    public override string Name => "Key Ripple";
    public override bool Still => rings.Count == 0;
    public override string Category => "Reactive";
    public override bool UsesKeys => true;
    readonly ColorParam col;
    readonly BoolParam random;
    readonly FloatParam speed, width, life;
    readonly List<(float x, float y, float age, Rgba c)> rings = new();
    public RippleFx()
    {
        col = C("color", "Color", Color.White);
        random = B("random", "Random color per key", true);
        speed = F("speed", "Speed", 10, 200, 70);
        width = F("width", "Ring width", 1, 20, 5);
        life = F("life", "Fade time (s)", 0.2f, 3, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        foreach (var p in k.Keys)
            if (rings.Count < 40)
                rings.Add((p.X, p.Y, 0, random.Value ? Rgba.Hsv((float)k.Rnd.NextDouble(), 1, 1) : Rgba.From(col.Value)));
        for (int i = rings.Count - 1; i >= 0; i--)
        {
            var r = rings[i]; r.age += k.Dt;
            if (r.age >= life.Value) rings.RemoveAt(i); else rings[i] = r;
        }
        c.Fill(Rgba.Clear);
        if (rings.Count == 0) return;
        float w = width.Value;
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float sr = 0, sg = 0, sb = 0, sa = 0;
                foreach (var r in rings)
                {
                    float dx = x - r.x, dy = y - r.y;
                    float d = MathF.Sqrt(dx * dx + dy * dy) - r.age * speed.Value;
                    float f = MathF.Exp(-(d * d) / (w * w)) * (1 - r.age / life.Value);
                    if (f < 0.01f) continue;
                    sr += r.c.R * f; sg += r.c.G * f; sb += r.c.B * f; sa += f;
                }
                if (sa <= 0) continue;
                float a = MathF.Min(1, sa);
                c.Px[y * c.W + x] = new Rgba(sr / sa, sg / sa, sb / sa, a);
            }
    }
}

sealed class KeyGlowFx : Effect
{
    public override string Id => "keyglow";
    public override string Name => "Key Glow";
    public override bool Still => spots.Count == 0;
    public override string Category => "Reactive";
    public override bool UsesKeys => true;
    readonly ColorParam col;
    readonly BoolParam random;
    readonly FloatParam fade, size;
    readonly List<(float x, float y, float age, Rgba c)> spots = new();
    public KeyGlowFx()
    {
        col = C("color", "Color", Color.FromArgb(255, 160, 0));
        random = B("random", "Random color per key", false);
        fade = F("fade", "Fade time (s)", 0.1f, 4, 0.8f);
        size = F("size", "Glow size", 1, 15, 3.5f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        foreach (var p in k.Keys)
            spots.Add((p.X, p.Y, 0, random.Value ? Rgba.Hsv((float)k.Rnd.NextDouble(), 1, 1) : Rgba.From(col.Value)));
        c.Fill(Rgba.Clear);
        for (int i = spots.Count - 1; i >= 0; i--)
        {
            var s = spots[i]; s.age += k.Dt;
            if (s.age >= fade.Value) { spots.RemoveAt(i); continue; }
            spots[i] = s;
            TwinkleFx.Blob(c, s.x, s.y, size.Value, s.c, 1 - s.age / fade.Value);
        }
        for (int i = 0; i < c.Px.Length; i++)
            if (c.Px[i].A > 0)
            {
                var p = c.Px[i];
                float m = MathF.Max(p.R, MathF.Max(p.G, p.B));
                if (m > 0) c.Px[i] = new Rgba(p.R / m, p.G / m, p.B / m, MathF.Min(1, m));
            }
    }
}

// ---------------- System ----------------

sealed class SystemFx : Effect
{
    public override string Id => "system";
    public override string Name => "System Monitor";
    public override bool Still => MathF.Abs(target - shown) < 0.002f;   // sensors are read once a second
    public override string Category => "System";
    public override bool UsesSensors => true;
    readonly ChoiceParam source, style;
    readonly ColorParam low, high;
    readonly FloatParam tmin, tmax;
    float shown, target;
    public SystemFx()
    {
        source = Ch("source", "Show", 0, "CPU load", "GPU load", "GPU temperature");
        style = Ch("style", "Style", 0, "Color", "Bar");
        low = C("low", "Low color", Color.FromArgb(0, 255, 80));
        high = C("high", "High color", Color.FromArgb(255, 0, 0));
        tmin = F("tmin", "Cool temp (°C)", 20, 70, 40);
        tmax = F("tmax", "Hot temp (°C)", 50, 100, 80);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float v = source.Index switch
        {
            0 => k.Sys.Cpu,
            1 => k.Sys.GpuLoad,
            _ => (k.Sys.GpuTemp - tmin.Value) / MathF.Max(1, tmax.Value - tmin.Value),
        };
        target = v = Math.Clamp(v, 0, 1);
        shown += (v - shown) * MathF.Min(1, k.Dt * 3);
        var col = Rgba.Lerp(Rgba.From(low.Value), Rgba.From(high.Value), shown);
        if (style.Index == 0) { c.Fill(col); return; }
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                c.Px[y * c.W + x] = (x + 0.5f) / c.W <= shown ? col : Rgba.Black;
    }
}

// ---------------- Game ----------------

// Reacts to what CS2 or League of Legends report through their official local APIs: team colour, health,
// flashbangs, fire, the bomb's fuse, kills and death. Shows the idle colour when no game is sending.
sealed class GameFx : Effect
{
    public override string Id => "game";
    public override string Name => "Game Events";
    public override string Category => "Game";
    public override bool UsesGame => true;
    readonly ChoiceParam health;
    readonly ColorParam idle, team1, team2;
    readonly BoolParam flash, bomb, kills;
    float shownHp = 1;
    public GameFx()
    {
        health = Ch("health", "Health", 0, "Bar from left", "Turns red when low", "Don't show");
        idle = C("idle", "No game running", Color.FromArgb(40, 50, 120));
        team1 = C("team1", "CT / blue / Radiant", Color.FromArgb(40, 110, 255));
        team2 = C("team2", "T / red / Dire", Color.FromArgb(255, 120, 0));
        flash = B("flash", "Flash white when blinded", true);
        bomb = B("bomb", "Bomb fuse (CS2)", true);
        kills = B("kills", "Flash on kills", true);
    }
    public override void Render(Canvas c, Ctx k)
    {
        var g = k.Game;
        if (g.Game.Length == 0) { c.Fill(Rgba.From(idle.Value)); return; }
        long now = Environment.TickCount64;
        bool side1 = g.Team is "CT" or "ORDER" or "radiant";
        var baseCol = Rgba.From(side1 ? team1.Value : team2.Value);
        shownHp += (g.Health - shownHp) * MathF.Min(1, k.Dt * 6);

        if (!g.Alive) { c.Fill(Rgba.Lerp(Rgba.Black, baseCol, 0.12f)); return; }
        var red = new Rgba(1, 0, 0, 1);
        if (health.Index == 1 && shownHp < 0.5f)
        {
            // below half health the colour moves to red, and under 25% it throbs
            float t = (0.5f - shownHp) / 0.5f;
            if (shownHp < 0.25f) t *= 0.75f + 0.25f * MathF.Sin((float)k.T * 8);
            baseCol = Rgba.Lerp(baseCol, red, Math.Clamp(t, 0, 1));
        }
        if (health.Index == 0)
            for (int y = 0; y < c.H; y++)
                for (int x = 0; x < c.W; x++)
                    c.Px[y * c.W + x] = (x + 0.5f) / c.W <= shownHp ? baseCol : Rgba.Lerp(Rgba.Black, red, 0.15f);
        else c.Fill(baseCol);

        if (g.Burning > 0)
        {
            for (int i = 0; i < c.Px.Length; i++)
            {
                float f = g.Burning * (0.6f + 0.4f * (float)k.Rnd.NextDouble());
                c.Px[i] = Rgba.Lerp(c.Px[i], new Rgba(1, 0.35f, 0, 1), f);
            }
        }
        if (bomb.Value && g.Bomb == "planted" && g.BombPlantedAt > 0)
        {
            // the CS2 fuse is 40 s: beeps speed up from 1 per second to ~6 per second at the end
            float since = (now - g.BombPlantedAt) / 1000f;
            float rate = 1 + 5 * MathF.Pow(Math.Clamp(since / 40, 0, 1), 2);
            float beep = MathF.Pow(MathF.Max(0, MathF.Sin(since * rate * MathF.PI * 2)), 6);
            for (int i = 0; i < c.Px.Length; i++) c.Px[i] = Rgba.Lerp(c.Px[i], red, beep * 0.85f);
        }
        if (kills.Value && g.KillAt > 0 && now - g.KillAt < 400)
        {
            float f = 1 - (now - g.KillAt) / 400f;
            for (int i = 0; i < c.Px.Length; i++) c.Px[i] = Rgba.Lerp(c.Px[i], new Rgba(1, 1, 1, 1), f * 0.8f);
        }
        if (flash.Value && g.Flash > 0)
            for (int i = 0; i < c.Px.Length; i++) c.Px[i] = Rgba.Lerp(c.Px[i], new Rgba(1, 1, 1, 1), g.Flash);
    }
}
