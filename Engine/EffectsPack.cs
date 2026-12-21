namespace GlowForge.Engine;

// A bigger set of effects: nine that play on their own and six "on top" ones that add something (sparkles,
// lightning, snow...) over whatever plays below. Same rules as EffectsNew.cs: motion by time, soft edges,
// light added up in linear light, dark bases, curated palettes. Our own code.

// Light added up in linear light. Fade() makes trails; Show() draws it over a background, Overlay() writes it
// as an "on top" layer: where nothing glows the layer is see-through.
sealed class Glow
{
    public float[] L = Array.Empty<float>();
    int w, h;
    public void Fit(Canvas c) { if (w != c.W || h != c.H) { w = c.W; h = c.H; L = new float[w * h * 3]; } }
    public void Fade(float keep) { if (keep <= 0) Array.Clear(L); else for (int i = 0; i < L.Length; i++) L[i] *= keep; }

    // a soft round dot; "max" so overlapping dots don't burn out into white blocks
    public void Dot(float cx, float cy, float rad, Rgba col, float b)
    {
        if (b <= 0 || rad <= 0) return;
        float lr = Srgb.Linear(col.R) * b, lg = Srgb.Linear(col.G) * b, lb = Srgb.Linear(col.B) * b;
        int x0 = Math.Max(0, (int)(cx - rad)), x1 = Math.Min(w - 1, (int)(cx + rad));
        int y0 = Math.Max(0, (int)(cy - rad)), y1 = Math.Min(h - 1, (int)(cy + rad));
        float inv = 1 / (rad * rad);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float dx = x + 0.5f - cx, dy = y + 0.5f - cy, d = 1 - (dx * dx + dy * dy) * inv;
                if (d <= 0) continue;
                float f = d * d;
                int o = (y * w + x) * 3;
                L[o] = MathF.Max(L[o], lr * f); L[o + 1] = MathF.Max(L[o + 1], lg * f); L[o + 2] = MathF.Max(L[o + 2], lb * f);
            }
    }

    // a soft line made of dots, so fast things leave no gaps between frames
    public void Line(float x0, float y0, float x1, float y1, float rad, Rgba col, float b)
    {
        float len = MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        int n = Math.Max(1, (int)(len / MathF.Max(0.5f, rad * 0.5f)));
        for (int i = 0; i <= n; i++) { float t = i / (float)n; Dot(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, rad, col, b); }
    }

    public void Show(Canvas c, Rgba bg)
    {
        float br = Srgb.Linear(bg.R), bgc = Srgb.Linear(bg.G), bb = Srgb.Linear(bg.B);
        for (int i = 0; i < w * h; i++)
            c.Px[i] = new Rgba(Srgb.Enc(MathF.Min(1, br + L[i * 3])), Srgb.Enc(MathF.Min(1, bgc + L[i * 3 + 1])), Srgb.Enc(MathF.Min(1, bb + L[i * 3 + 2])));
    }

    public void Overlay(Canvas c)
    {
        for (int i = 0; i < w * h; i++)
        {
            float r = Srgb.Enc(MathF.Min(1, L[i * 3])), g = Srgb.Enc(MathF.Min(1, L[i * 3 + 1])), b = Srgb.Enc(MathF.Min(1, L[i * 3 + 2]));
            float a = MathF.Max(r, MathF.Max(g, b));
            c.Px[i] = a < 0.004f ? Rgba.Clear : new Rgba(r / a, g / a, b / a, a);
        }
    }
}

static class R
{
    public static float F(Random r) => (float)r.NextDouble();
    public static float F(Random r, float a, float b) => a + (b - a) * (float)r.NextDouble();
}

// ================= Play on their own =================

// Warm candlelight: flickers gently, deepening to red when it dips.
sealed class CandleFx : Effect
{
    public override string Id => "candle";
    public override string Name => "Candlelight";
    readonly ColorParam col;
    readonly FloatParam flicker, speed;
    PaletteLut lut; Color built;
    public CandleFx()
    {
        col = C("color", "Flame color", Color.FromArgb(255, 130, 30));
        flicker = F("flicker", "Flicker", 0, 1, 0.5f);
        speed = F("speed", "Speed", 0.2f, 3, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != col.Value)
        {
            built = col.Value;
            var f = Rgba.From(col.Value);
            // embers, the flame, then its hot white-yellow heart
            lut = new PaletteLut(false, Pal.Rgb(40, 3, 0), Pal.Mix(Pal.Rgb(200, 20, 0), f, 0.4f), f, Pal.Mix(f, Pal.Rgb(255, 230, 160), 0.6f));
        }
        float t = (float)k.T * speed.Value, fl = flicker.Value;
        // the whole flame breathes a little, and now and then gutters
        float gust = Noise.Get(t * 0.9f, 3.3f, 0.5f), dip = Fx.Smooth(0.62f, 0.85f, Noise.Get(t * 0.35f, 7.1f, 2.2f)) * fl;
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float n = Noise.Fbm(x * 0.02f, y * 0.025f + t * 0.9f, t * 1.4f);   // rising, wavering light
                float v = 0.55f + (n - 0.5f) * 1.6f * fl + (gust - 0.5f) * 0.5f * fl - dip * 0.45f - (1 - (y + 0.5f) / c.H) * 0.12f;   // a bit dimmer up top
                c.Px[y * c.W + x] = lut.Get(v);
            }
    }
}

// A spiral galaxy turning slowly, a bright core and twinkling stars around it.
sealed class GalaxyFx : Effect
{
    public override string Id => "galaxy";
    public override string Name => "Galaxy";
    readonly FloatParam speed, arms, twist;
    readonly ChoiceParam palette;
    PaletteLut lut; int built = -1;
    public GalaxyFx()
    {
        palette = Ch("palette", "Palette", 0, Pal.Names);
        speed = F("speed", "Speed", -1, 1, 0.12f);
        arms = F("arms", "Arms", 2, 6, 3);
        twist = F("twist", "Twist", 0.5f, 4, 2);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != palette.Index) { built = palette.Index; lut = Pal.Make(palette.Index); }
        float t = (float)k.T, rot = t * speed.Value * MathF.PI * 2;
        float cx = c.W / 2f, cy = c.H / 2f, sc = 1f / (c.H * 0.5f);
        int na = (int)MathF.Round(arms.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float dx = (x + 0.5f - cx) * sc, dy = (y + 0.5f - cy) * sc * 1.25f;
                float r = MathF.Sqrt(dx * dx + dy * dy), a = MathF.Atan2(dy, dx);
                float arm = 0.5f + 0.5f * MathF.Cos(na * (a - rot - twist.Value * MathF.Log(r + 0.08f)));
                float dust = Noise.Get(dx * 3, dy * 3, t * 0.05f);
                float b = MathF.Pow(arm, 3) * MathF.Exp(-r * 1.1f) * (0.6f + 0.8f * dust);
                float core = MathF.Exp(-r * r * 30);
                var col = lut.Get(0.15f + r * 0.5f + dust * 0.2f).Scale(MathF.Min(1, b * 1.4f));
                col = Fx.Add(col, new Rgba(1, 0.9f, 0.75f), core);
                // stars: a few fixed points that twinkle
                uint hsh = (uint)(x * 73856093 ^ y * 19349663) * 2654435761u;
                if ((hsh >> 24) < 3) col = Fx.Add(col, new Rgba(0.9f, 0.95f, 1), 0.35f + 0.35f * MathF.Sin(t * 2 + (hsh & 255)));
                c.Px[y * c.W + x] = col;
            }
    }
}

// Colors folded into mirrored slices that turn, like looking through a kaleidoscope.
sealed class KaleidoscopeFx : Effect
{
    public override string Id => "kaleido";
    public override string Name => "Kaleidoscope";
    public override bool Still => speed.Value == 0;
    readonly ChoiceParam palette;
    readonly FloatParam speed, slices, scale;
    readonly Rgba[] small = new Rgba[80 * 50];
    PaletteLut lut; int built = -1;
    public KaleidoscopeFx()
    {
        palette = Ch("palette", "Palette", 5, Pal.Names);
        speed = F("speed", "Speed", 0, 2, 0.4f);
        slices = F("slices", "Slices", 3, 12, 6);
        scale = F("scale", "Size", 0.3f, 3, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != palette.Index) { built = palette.Index; lut = Pal.Make(palette.Index); }
        float t = (float)k.T * speed.Value, seg = MathF.PI / MathF.Round(slices.Value), cx = c.W / 2f, cy = c.H / 2f, s = 0.035f / scale.Value;
        Noise.Field(c, small, 80, 50, (x, y) =>
        {
            float dx = x - cx, dy = y - cy, r = MathF.Sqrt(dx * dx + dy * dy), a = MathF.Atan2(dy, dx) + t * 0.25f;
            a = MathF.Abs(a - seg * 2 * MathF.Floor(a / (seg * 2)) - seg);             // fold into one mirrored slice
            float px = MathF.Cos(a) * r * s, py = MathF.Sin(a) * r * s;
            float v = Noise.Fbm(px, py - t * 0.4f, t * 0.3f);
            float glow = Fx.Smooth(0.25f, 0.7f, v);
            return lut.Get(v * 1.8f + r * 0.004f - t * 0.1f).Scale(0.25f + 0.75f * glow);
        });
    }
}

// An 80s sunset: a striped sun sinking into a neon grid that rolls towards you.
sealed class SynthwaveFx : Effect
{
    public override string Id => "synthwave";
    public override string Name => "Retro Sunset";
    readonly FloatParam speed, horizon;
    readonly PaletteLut sky = new(false, Pal.Rgb(10, 0, 40), Pal.Rgb(70, 0, 110), Pal.Rgb(220, 30, 120), Pal.Rgb(255, 120, 60));
    readonly PaletteLut sun = new(false, Pal.Rgb(255, 220, 60), Pal.Rgb(255, 120, 40), Pal.Rgb(255, 20, 140));
    public SynthwaveFx()
    {
        speed = F("speed", "Speed", 0, 2, 0.5f);
        horizon = F("horizon", "Horizon", 0.3f, 0.8f, 0.58f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)k.T * speed.Value, hy = c.H * horizon.Value, cx = c.W / 2f, sr = c.H * 0.3f;
        var grid = Pal.Rgb(255, 40, 200); var ground = Pal.Rgb(15, 0, 35); var cyan = Pal.Rgb(0, 220, 255);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float fx = x + 0.5f, fy = y + 0.5f;
                Rgba col;
                if (fy < hy)
                {
                    col = sky.Get(fy / hy);
                    float dx = fx - cx, dy = fy - (hy - sr * 0.15f), d = MathF.Sqrt(dx * dx + dy * dy);
                    float inSun = Fx.Smooth(sr + 1.2f, sr - 1.2f, d);
                    if (inSun > 0)
                    {
                        float v = (fy - (hy - sr * 1.15f)) / (sr * 1.15f);           // 0 at the top of the sun
                        // the classic slats, wider towards the bottom, drifting down
                        float slat = v < 0.45f ? 1 : Fx.Smooth(0.0f, 0.12f, MathF.Abs(Fx.Frac(v * 6 - t * 0.3f) - 0.5f) - (v - 0.45f) * 0.6f);
                        col = Rgba.Lerp(col, sun.Get(v), inSun * slat);
                    }
                    col = Fx.Add(col, grid, Fx.Smooth(hy - 6, hy, fy) * 0.35f);       // glow along the horizon
                }
                else
                {
                    float z = (fy - hy) / (c.H - hy);                                     // 0 at the horizon, 1 at the bottom
                    float depth = 1 / MathF.Max(0.02f, z);
                    // grid in ground units: rows every 1/0.6 deep, columns spread out with distance like real perspective
                    float gz = Fx.Frac(depth * 0.6f + t * 1.5f), gx = Fx.Frac((fx - cx) * depth * 0.05f + 0.5f);
                    // anti-aliased: a line never gets thinner than the pixel it falls in, and dims as it widens, so
                    // far lines turn into an even glow instead of crawling dots
                    float fz = 0.6f / (MathF.Max(0.02f, z * z) * (c.H - hy)), fxp = depth * 0.05f;   // grid units per pixel
                    float wz = MathF.Max(0.09f, fz), wx = MathF.Max(0.07f, fxp);
                    float line = MathF.Max(Fx.Smooth(wz, 0, MathF.Min(gz, 1 - gz)) * MathF.Min(1, 0.09f / wz),
                                           Fx.Smooth(wx, 0, MathF.Min(gx, 1 - gx)) * MathF.Min(1, 0.07f / wx));
                    col = Rgba.Lerp(ground, Pal.Mix(grid, cyan, 1 - z), line);   // far lines fade into the haze (above), so they don't shimmer
                    col = Fx.Add(col, grid, MathF.Exp(-z * 8) * 0.4f);
                }
                c.Px[y * c.W + x] = col;
            }
    }
}

// Dark storm clouds rolling by, lit from inside by lightning.
sealed class StormFx : Effect
{
    public override string Id => "storm";
    public override string Name => "Thunderstorm";
    readonly FloatParam speed, rate;
    readonly ColorParam col;
    float flash, flashX, flashY, next = 1, second;
    public StormFx()
    {
        col = C("color", "Cloud color", Color.FromArgb(30, 40, 90));
        speed = F("speed", "Cloud speed", 0, 2, 0.5f);
        rate = F("rate", "Lightning", 0, 1, 0.4f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)k.T * speed.Value, dt = Math.Clamp(k.Dt, 0, 0.1f);
        next -= dt;
        if (rate.Value > 0 && next <= 0)
        {
            flash = 1; flashX = R.F(k.Rnd, 0.1f, 0.9f) * c.W; flashY = R.F(k.Rnd, 0.1f, 0.6f) * c.H;
            second = R.F(k.Rnd) < 0.6f ? R.F(k.Rnd, 0.08f, 0.2f) : 0;                // often a second strike right after
            next = R.F(k.Rnd, 1.5f, 7) / (0.2f + rate.Value * 1.6f);
        }
        if (second > 0) { second -= dt; if (second <= 0) flash = MathF.Max(flash, 0.85f); }
        flash *= MathF.Exp(-dt / 0.09f);
        var cc = Rgba.From(col.Value); var lit = new Rgba(0.75f, 0.82f, 1);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float n = Noise.Fbm(x * 0.018f + t * 0.25f, y * 0.03f, t * 0.08f);
                float cloud = Fx.Smooth(0.3f, 0.75f, n);
                var p = Rgba.Lerp(new Rgba(0.005f, 0.008f, 0.03f), cc, cloud);
                if (flash > 0.01f)
                {
                    float dx = (x - flashX) / c.W, dy = (y - flashY) / c.H;
                    float near = MathF.Exp(-(dx * dx + dy * dy) * 6);
                    p = Fx.Add(p, lit, flash * (0.15f + near * (0.4f + cloud * 0.9f)));
                }
                c.Px[y * c.W + x] = p;
            }
    }
}

// Silky ribbons of color folding over each other.
sealed class SilkFx : Effect
{
    public override string Id => "silk";
    public override string Name => "Silk";
    public override bool Still => speed.Value == 0;
    readonly ChoiceParam palette;
    readonly FloatParam speed, scale;
    readonly Rgba[] small = new Rgba[80 * 50];
    PaletteLut lut; int built = -1;
    public SilkFx()
    {
        palette = Ch("palette", "Palette", 1, Pal.Names);
        speed = F("speed", "Speed", 0, 2, 0.4f);
        scale = F("scale", "Size", 0.3f, 3, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != palette.Index) { built = palette.Index; lut = Pal.Make(palette.Index); }
        float t = (float)k.T * speed.Value, s = 0.03f / scale.Value;
        Noise.Field(c, small, 80, 50, (x, y) =>
        {
            float px = x * s, py = y * s;
            // sines bent by each other: smooth folds with bright crests
            float a = MathF.Sin(px * 1.3f + MathF.Sin(py * 1.7f + t * 0.7f) * 1.4f + t * 0.5f);
            float b = MathF.Sin(py * 1.1f + MathF.Sin(px * 0.9f - t * 0.6f) * 1.6f - t * 0.4f);
            float v = (a + b) * 0.25f + 0.5f;
            float sheen = MathF.Pow(1 - MathF.Abs(a - b) * 0.5f, 6);
            return Fx.Add(lut.Get(v * 1.2f + t * 0.05f).Scale(0.35f + 0.65f * v), new Rgba(1, 0.95f, 0.9f), sheen * 0.35f);
        });
    }
}

// A plasma globe: glowing tendrils wander from the core to the glass.
sealed class PlasmaBallFx : Effect
{
    public override string Id => "plasmaball";
    public override string Name => "Plasma Globe";
    readonly ColorParam col;
    readonly FloatParam speed, count;
    readonly Glow glow = new();
    public PlasmaBallFx()
    {
        col = C("color", "Color", Color.FromArgb(200, 80, 255));
        speed = F("speed", "Speed", 0.1f, 3, 1);
        count = F("count", "Tendrils", 2, 10, 6);
    }
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c);
        glow.Fade(MathF.Exp(-k.Dt / 0.05f));
        float t = (float)k.T * speed.Value, cx = c.W / 2f, cy = c.H / 2f, R0 = MathF.Min(c.W, c.H) * 0.62f;
        var cc = Rgba.From(col.Value);
        var hot = Pal.Mix(cc, new Rgba(1, 1, 1), 0.6f);
        int n = (int)count.Value;
        for (int i = 0; i < n; i++)
        {
            // each tendril heads for a point on the glass that drifts round
            float baseA = i * MathF.PI * 2 / n + (Noise.Get(i * 3.1f, t * 0.25f, 0) - 0.5f) * 3;
            float px = cx, py = cy;
            const int Steps = 14;
            for (int sIdx = 1; sIdx <= Steps; sIdx++)
            {
                float f = sIdx / (float)Steps;
                float wob = (Noise.Get(i * 5.7f + f * 3, t * 1.5f, 1) - 0.5f) * 1.4f * f;
                float a = baseA + wob, r = R0 * f;
                float nx = cx + MathF.Cos(a) * r * 1.4f, ny = cy + MathF.Sin(a) * r;
                glow.Line(px, py, nx, ny, 2.2f - f, cc, 0.55f + 0.2f * MathF.Sin(t * 7 + i));
                px = nx; py = ny;
            }
            glow.Dot(px, py, 6, hot, 0.8f);                 // where it touches the glass
        }
        glow.Dot(cx, cy, 11, hot, 1);                        // the core
        glow.Show(c, Pal.Mix(Pal.Rgb(4, 0, 14), cc, 0.06f));
    }
}

// Waves from a few moving points crossing each other, making shifting patterns.
sealed class InterferenceFx : Effect
{
    public override string Id => "interference";
    public override string Name => "Interference";
    public override bool Still => speed.Value == 0;
    readonly ChoiceParam palette;
    readonly FloatParam speed, waves;
    PaletteLut lut; int built = -1;
    public InterferenceFx()
    {
        palette = Ch("palette", "Palette", 7, Pal.Names);
        speed = F("speed", "Speed", 0, 2, 0.5f);
        waves = F("size", "Wave size", 0.3f, 3, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != palette.Index) { built = palette.Index; lut = Pal.Make(palette.Index); }
        float t = (float)k.T * speed.Value, kf = 0.18f / waves.Value;
        Span<float> sx = stackalloc float[3], sy = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            sx[i] = c.W * (0.5f + 0.42f * MathF.Sin(t * (0.21f + i * 0.07f) + i * 2.1f));
            sy[i] = c.H * (0.5f + 0.42f * MathF.Cos(t * (0.17f + i * 0.05f) + i * 1.3f));
        }
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float v = 0;
                for (int i = 0; i < 3; i++)
                {
                    float dx = x - sx[i], dy = y - sy[i];
                    v += MathF.Sin(MathF.Sqrt(dx * dx + dy * dy) * kf - t * 3);
                }
                v = v / 6 + 0.5f;
                c.Px[y * c.W + x] = lut.Get(v * 0.9f + t * 0.03f).Scale(0.2f + 0.8f * v * v);
            }
    }
}

// Waves of palette colors rolling across, each a little wider or narrower, brighter or dimmer.
sealed class ColorWavesFx : Effect
{
    public override string Id => "colorwaves";
    public override string Name => "Color Waves";
    public override bool Still => speed.Value == 0;
    readonly ChoiceParam palette;
    readonly FloatParam speed, angle;
    PaletteLut lut; int built = -1;
    public ColorWavesFx()
    {
        palette = Ch("palette", "Palette", 2, Pal.Names);
        speed = F("speed", "Speed", -2, 2, 0.5f);
        angle = F("angle", "Direction", 0, 360, 0);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != palette.Index) { built = palette.Index; lut = Pal.Make(palette.Index); }
        float t = (float)k.T * speed.Value, a = angle.Value * MathF.PI / 180, ca = MathF.Cos(a), sa = MathF.Sin(a);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float u = (x * ca + y * sa) / c.W;
                // the band width and brightness breathe along the strip, so it never looks like a plain scroll
                float stretch = 1.4f + 0.6f * MathF.Sin(u * 2.3f + t * 0.31f);
                float hue = u * stretch - t * 0.22f;
                float bri = 0.55f + 0.45f * MathF.Sin(u * 9 - t * 1.7f + MathF.Sin(t * 0.4f) * 2);
                c.Px[y * c.W + x] = lut.Get(hue).Scale(0.25f + 0.75f * bri * bri);
            }
    }
}

// ================= On top: add these over another effect =================

abstract class OnTopFx : Effect
{
    public override bool Overlay => true;
    protected readonly Glow glow = new();
}

// Glitter: tiny sparks flash up and fade all over.
sealed class SparkleFx : OnTopFx
{
    public override string Id => "sparkle";
    public override string Name => "Sparkle";
    readonly ColorParam col;
    readonly FloatParam density, fade;
    readonly BoolParam rainbow;
    public SparkleFx()
    {
        col = C("color", "Color", Color.White);
        density = F("density", "Sparks per second", 2, 120, 30);
        fade = F("fade", "Fade", 0.05f, 1.5f, 0.35f);
        rainbow = B("rainbow", "Rainbow sparks", false);
    }
    float carry;
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c);
        glow.Fade(MathF.Exp(-k.Dt / (fade.Value * 0.45f)));
        carry += density.Value * Math.Clamp(k.Dt, 0, 0.1f);
        var cc = Rgba.From(col.Value);
        while (carry >= 1)
        {
            carry--;
            glow.Dot(R.F(k.Rnd) * c.W, R.F(k.Rnd) * c.H, R.F(k.Rnd, 2.5f, 5), rainbow.Value ? Rgba.Hsv(R.F(k.Rnd), 0.8f, 1) : cc, 1);
        }
        glow.Overlay(c);
    }
}

// Lightning bolts that fork down from the top, with a flash.
sealed class LightningFx : OnTopFx
{
    public override string Id => "lightning";
    public override string Name => "Lightning";
    readonly ColorParam col;
    readonly FloatParam rate;
    float next = 0.5f, second, flash;
    public LightningFx()
    {
        col = C("color", "Color", Color.FromArgb(190, 210, 255));
        rate = F("rate", "Strikes", 0.05f, 1, 0.35f);
    }
    void Bolt(Canvas c, Random r, Rgba cc)
    {
        float x = R.F(r, 0.15f, 0.85f) * c.W, y = 0, target = R.F(r, 0.7f, 1.05f) * c.H;
        while (y < target)
        {
            float nx = x + R.F(r, -7, 7), ny = y + R.F(r, 4, 9);
            glow.Line(x, y, nx, ny, 3.6f, cc, 1);
            if (R.F(r) < 0.12f)                                   // a fork that dies out
            {
                float fx = nx, fy = ny, dir = R.F(r) < 0.5f ? -1 : 1;
                for (int j = 0; j < 4; j++) { float gx = fx + dir * R.F(r, 2, 7), gy = fy + R.F(r, 3, 7); glow.Line(fx, fy, gx, gy, 2.4f, cc, 0.7f - j * 0.12f); fx = gx; fy = gy; }
            }
            x = nx; y = ny;
        }
    }
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c);
        float dt = Math.Clamp(k.Dt, 0, 0.1f);
        glow.Fade(MathF.Exp(-dt / 0.14f));
        var cc = Rgba.From(col.Value);
        next -= dt;
        if (next <= 0)
        {
            Bolt(c, k.Rnd, cc); flash = 1;
            second = R.F(k.Rnd) < 0.5f ? R.F(k.Rnd, 0.07f, 0.16f) : 0;
            next = R.F(k.Rnd, 0.6f, 2.5f) / rate.Value;
        }
        if (second > 0) { second -= dt; if (second <= 0) { Bolt(c, k.Rnd, cc); flash = 0.8f; } }
        flash *= MathF.Exp(-dt / 0.06f);
        glow.Overlay(c);
        if (flash > 0.02f)
            for (int i = 0; i < c.Px.Length; i++)
            {
                var p = c.Px[i]; float a = MathF.Max(p.A, flash * 0.5f);
                c.Px[i] = p.A >= a ? p : new Rgba(cc.R, cc.G, cc.B, a);
            }
    }
}

// Shooting stars streaking across now and then, with a long fading tail.
sealed class ShootingStarsFx : OnTopFx
{
    public override string Id => "shootingstars";
    public override string Name => "Shooting Stars";
    readonly ColorParam col;
    readonly FloatParam rate, speed, tail;
    readonly List<(float x, float y, float vx, float vy, float life)> stars = new();
    float next;
    public ShootingStarsFx()
    {
        col = C("color", "Color", Color.FromArgb(220, 235, 255));
        rate = F("rate", "Stars per second", 0.1f, 5, 0.8f);
        speed = F("speed", "Speed", 0.3f, 3, 1);
        tail = F("tail", "Tail", 0.1f, 2, 0.7f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c);
        float dt = Math.Clamp(k.Dt, 0, 0.1f);
        glow.Fade(MathF.Exp(-dt / (0.12f * tail.Value)));
        next -= dt;
        if (next <= 0)
        {
            next = R.F(k.Rnd, 0.3f, 1.7f) / rate.Value;
            bool left = R.F(k.Rnd) < 0.5f;
            float v = R.F(k.Rnd, 120, 200) * speed.Value, a = R.F(k.Rnd, 0.25f, 0.6f);
            stars.Add((left ? R.F(k.Rnd, -10, c.W * 0.6f) : R.F(k.Rnd, c.W * 0.4f, c.W + 10), R.F(k.Rnd, -5, c.H * 0.4f),
                (left ? 1 : -1) * MathF.Cos(a) * v, MathF.Sin(a) * v, R.F(k.Rnd, 0.5f, 1.1f)));
        }
        var cc = Rgba.From(col.Value);
        for (int i = stars.Count - 1; i >= 0; i--)
        {
            var s = stars[i];
            float nx = s.x + s.vx * dt, ny = s.y + s.vy * dt;
            s.life -= dt;
            glow.Line(s.x, s.y, nx, ny, 2.6f, cc, Math.Clamp(s.life * 3, 0, 1));
            s.x = nx; s.y = ny;
            if (s.life <= 0 || nx < -20 || nx > c.W + 20 || ny > c.H + 20) stars.RemoveAt(i); else stars[i] = s;
        }
        glow.Overlay(c);
    }
}

// Snowflakes drifting down, swaying in the wind; near ones big and quick, far ones small and slow.
sealed class SnowFx : OnTopFx
{
    public override string Id => "snow";
    public override string Name => "Snowfall";
    readonly ColorParam col;
    readonly FloatParam count, speed, wind;
    readonly List<(float x, float y, float z, float ph)> flakes = new();
    public SnowFx()
    {
        col = C("color", "Color", Color.White);
        count = F("count", "Flakes", 10, 150, 60);
        speed = F("speed", "Speed", 0.2f, 3, 1);
        wind = F("wind", "Wind", -1, 1, 0.2f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c); glow.Fade(0);
        float dt = Math.Clamp(k.Dt, 0, 0.1f), t = (float)k.T;
        int n = (int)count.Value;
        while (flakes.Count < n) flakes.Add((R.F(k.Rnd) * c.W, R.F(k.Rnd) * c.H, R.F(k.Rnd, 0.3f, 1), R.F(k.Rnd) * 6.28f));
        if (flakes.Count > n) flakes.RemoveRange(n, flakes.Count - n);
        var cc = Rgba.From(col.Value);
        for (int i = 0; i < flakes.Count; i++)
        {
            var f = flakes[i];
            f.y += (6 + 16 * f.z) * speed.Value * dt;
            f.x += (wind.Value * 18 * f.z + MathF.Sin(t * 1.3f + f.ph) * 4 * f.z) * dt;
            if (f.y > c.H + 4) { f.y = -4; f.x = R.F(k.Rnd) * c.W; }
            if (f.x < -4) f.x += c.W + 8; else if (f.x > c.W + 4) f.x -= c.W + 8;
            flakes[i] = f;
            glow.Dot(f.x, f.y, 1.5f + 2.5f * f.z, cc, 0.35f + 0.65f * f.z);
        }
        glow.Overlay(c);
    }
}

// Bubbles rising and wobbling, then popping near the top.
sealed class BubblesFx : OnTopFx
{
    public override string Id => "bubbles";
    public override string Name => "Bubbles";
    readonly ColorParam col;
    readonly FloatParam count, size, speed;
    readonly BoolParam rainbow;
    readonly List<(float x, float y, float r, float ph, float hue, float top)> bubbles = new();
    public BubblesFx()
    {
        col = C("color", "Color", Color.FromArgb(120, 220, 255));
        count = F("count", "Bubbles", 2, 40, 12);
        size = F("size", "Size", 0.3f, 2, 1);
        speed = F("speed", "Speed", 0.2f, 3, 1);
        rainbow = B("rainbow", "Rainbow bubbles", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c); glow.Fade(0);
        float dt = Math.Clamp(k.Dt, 0, 0.1f), t = (float)k.T;
        int n = (int)count.Value;
        while (bubbles.Count < n) bubbles.Add((R.F(k.Rnd) * c.W, c.H + R.F(k.Rnd) * c.H, R.F(k.Rnd, 3, 8), R.F(k.Rnd) * 6.28f, R.F(k.Rnd), R.F(k.Rnd, -0.1f, 0.35f) * c.H));
        if (bubbles.Count > n) bubbles.RemoveRange(n, bubbles.Count - n);
        var cc = Rgba.From(col.Value);
        for (int i = 0; i < bubbles.Count; i++)
        {
            var b = bubbles[i];
            float r = b.r * size.Value;
            b.y -= (10 + r * 2) * speed.Value * dt;
            float x = b.x + MathF.Sin(t * 2 + b.ph) * r * 0.5f;
            if (b.y < b.top) { b = (R.F(k.Rnd) * c.W, c.H + r + R.F(k.Rnd) * 20, R.F(k.Rnd, 3, 8), b.ph, R.F(k.Rnd), R.F(k.Rnd, -0.1f, 0.35f) * c.H); bubbles[i] = b; continue; }
            bubbles[i] = b;
            var bc = rainbow.Value ? Rgba.Hsv(b.hue, 0.6f, 1) : cc;
            // a thin bright rim, a faint body and a highlight up and to the left
            int steps = Math.Max(16, (int)(r * 7));
            for (int s = 0; s < steps; s++) { float a = s * MathF.PI * 2 / steps; glow.Dot(x + MathF.Cos(a) * r, b.y + MathF.Sin(a) * r, 1.4f, bc, 0.6f); }
            glow.Dot(x, b.y, r, bc, 0.12f);
            glow.Dot(x - r * 0.4f, b.y - r * 0.4f, MathF.Max(1.2f, r * 0.3f), new Rgba(1, 1, 1), 0.7f);
        }
        glow.Overlay(c);
    }
}

// Fireflies wandering slowly, glowing up and dimming.
sealed class FirefliesFx : OnTopFx
{
    public override string Id => "fireflies";
    public override string Name => "Fireflies";
    readonly ColorParam col;
    readonly FloatParam count, speed;
    public FirefliesFx()
    {
        col = C("color", "Color", Color.FromArgb(200, 255, 80));
        count = F("count", "Fireflies", 2, 40, 14);
        speed = F("speed", "Speed", 0.1f, 3, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        glow.Fit(c);
        glow.Fade(MathF.Exp(-k.Dt / 0.06f));
        float t = (float)k.T * speed.Value;
        var cc = Rgba.From(col.Value);
        int n = (int)count.Value;
        for (int i = 0; i < n; i++)
        {
            // each one follows its own slow noise path; position is a pure function of time, so no state to keep
            float x = (Noise.Get(i * 7.3f, t * 0.05f, 0) - 0.5f) * 2.2f * c.W + c.W / 2f;
            float y = (Noise.Get(i * 7.3f, t * 0.05f, 9) - 0.5f) * 2.2f * c.H + c.H / 2f;
            float pulse = Fx.Smooth(0.45f, 0.75f, Noise.Get(i * 3.7f, t * 0.6f, 4));
            glow.Dot(x, y, 4.5f, cc, pulse);
        }
        glow.Overlay(c);
    }
}
