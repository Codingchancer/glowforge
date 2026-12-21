namespace GlowForge.Engine;

// Six more effects, our own takes on looks people love in other RGB apps (a three-color sunrise flow, a radar,
// cotton candy, ocean waves, fireworks and a palette nebula). What makes them look good on LEDs:
// motion by time (not by frame), soft edges and trails instead of hard steps, slow noise movement, a dark base
// so the colors read as light, curated palettes, and colors blended in linear light (no muddy mid-tones).

// A palette as a 256-step table, blended in linear light once when built; looking it up costs nothing.
sealed class PaletteLut
{
    readonly Rgba[] lut = new Rgba[256];
    readonly bool cyclic;
    public PaletteLut(bool cyclic, params Rgba[] stops)
    {
        this.cyclic = cyclic;
        int n = stops.Length, seg = cyclic ? n : n - 1;
        for (int i = 0; i < 256; i++)
        {
            float t = i / (cyclic ? 256f : 255f) * seg;
            int a = Math.Min((int)t, seg - 1);
            float f = t - a;
            f = f * f * (3 - 2 * f);                      // ease between stops: no visible corners in the gradient
            lut[i] = Pal.Mix(stops[a % n], stops[(a + 1) % n], f);
        }
    }
    public Rgba Get(float t)
    {
        float x = cyclic ? Fx.Frac(t) * 256 : Math.Clamp(t, 0, 1) * 255;
        int i = (int)x;
        float f = x - i;
        int i0 = cyclic ? i & 255 : Math.Min(i, 255), i1 = cyclic ? (i + 1) & 255 : Math.Min(i + 1, 255);
        return Rgba.Lerp(lut[i0], lut[i1], f);
    }
}

static class Pal
{
    // blend in linear light, like light mixes: red to green passes through yellow, not brown
    public static Rgba Mix(Rgba a, Rgba b, float t) => new(
        Srgb.Enc(Srgb.Linear(a.R) + (Srgb.Linear(b.R) - Srgb.Linear(a.R)) * t),
        Srgb.Enc(Srgb.Linear(a.G) + (Srgb.Linear(b.G) - Srgb.Linear(a.G)) * t),
        Srgb.Enc(Srgb.Linear(a.B) + (Srgb.Linear(b.B) - Srgb.Linear(a.B)) * t));

    public static Rgba Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f);

    public static readonly string[] Names = { "Nebula", "Sunset", "Ocean", "Forest", "Lava", "Synthwave", "Cotton Candy", "Ice" };
    public static PaletteLut Make(int i) => i switch
    {
        1 => new(true, Rgb(30, 0, 50), Rgb(200, 20, 90), Rgb(255, 110, 20), Rgb(255, 190, 60), Rgb(160, 20, 110)),
        2 => new(true, Rgb(0, 6, 40), Rgb(0, 50, 140), Rgb(0, 140, 160), Rgb(60, 210, 200), Rgb(0, 30, 110)),
        3 => new(true, Rgb(0, 25, 8), Rgb(20, 130, 30), Rgb(140, 210, 30), Rgb(0, 100, 60), Rgb(0, 50, 20)),
        4 => new(true, Rgb(25, 0, 0), Rgb(170, 10, 0), Rgb(255, 80, 0), Rgb(255, 180, 30), Rgb(120, 5, 0)),
        5 => new(true, Rgb(20, 0, 60), Rgb(255, 0, 140), Rgb(120, 0, 255), Rgb(0, 210, 255), Rgb(60, 0, 160)),
        6 => new(true, Rgb(255, 140, 200), Rgb(190, 150, 255), Rgb(120, 200, 255), Rgb(255, 170, 230), Rgb(150, 220, 255)),
        7 => new(true, Rgb(0, 10, 40), Rgb(40, 120, 255), Rgb(180, 230, 255), Rgb(90, 180, 255), Rgb(10, 40, 120)),
        _ => new(true, Rgb(10, 0, 35), Rgb(150, 0, 160), Rgb(40, 50, 230), Rgb(0, 190, 255), Rgb(90, 0, 140)),
    };
}

// Smooth gradient noise (about 0..1) for slow, organic motion. Gradient rather than value noise: value noise
// lines its blobs up with the grid and they read as rectangles.
static class Noise
{
    static uint Hash(int x, int y, int z)
    {
        uint h = (uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu;
        h = (h ^ (h >> 13)) * 0x85ebca6bu;
        return h ^ (h >> 16);
    }
    // the 12 edge directions of a cube, picked by the hash
    static float Grad(int x, int y, int z, float dx, float dy, float dz) => (Hash(x, y, z) % 12) switch
    {
        0 => dx + dy, 1 => -dx + dy, 2 => dx - dy, 3 => -dx - dy,
        4 => dx + dz, 5 => -dx + dz, 6 => dx - dz, 7 => -dx - dz,
        8 => dy + dz, 9 => -dy + dz, 10 => dy - dz, _ => -dy - dz,
    };
    public static float Get(float x, float y, float z)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float fx = x - xi, fy = y - yi, fz = z - zi;
        float u = fx * fx * fx * (fx * (fx * 6 - 15) + 10);    // quintic fade: no creases
        float v = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
        float w = fz * fz * fz * (fz * (fz * 6 - 15) + 10);
        static float L(float a, float b, float t) => a + (b - a) * t;
        float x00 = L(Grad(xi, yi, zi, fx, fy, fz), Grad(xi + 1, yi, zi, fx - 1, fy, fz), u);
        float x10 = L(Grad(xi, yi + 1, zi, fx, fy - 1, fz), Grad(xi + 1, yi + 1, zi, fx - 1, fy - 1, fz), u);
        float x01 = L(Grad(xi, yi, zi + 1, fx, fy, fz - 1), Grad(xi + 1, yi, zi + 1, fx - 1, fy, fz - 1), u);
        float x11 = L(Grad(xi, yi + 1, zi + 1, fx, fy - 1, fz - 1), Grad(xi + 1, yi + 1, zi + 1, fx - 1, fy - 1, fz - 1), u);
        return Math.Clamp(0.5f + 0.6f * L(L(x00, x10, v), L(x01, x11, v), w), 0, 1);
    }
    // two octaves, the second turned ~37 degrees so no direction lines up
    public static float Fbm(float x, float y, float z) => Get(x, y, z) * 0.65f + Get(x * 1.6f - y * 1.2f + 17.1f, x * 1.2f + y * 1.6f + 9.3f, z * 1.7f) * 0.35f;

    // Noise fields are smooth, so they're worked out on a quarter-size grid and blown up (16x less work, same look).
    public static void Field(Canvas c, Rgba[] small, int sw, int sh, Func<float, float, Rgba> at)
    {
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < sw; x++)
                small[y * sw + x] = at((x + 0.5f) / sw * c.W, (y + 0.5f) / sh * c.H);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                c.Px[y * c.W + x] = Canvas.SampleArray(small, sw, sh, (x + 0.5f) / c.W * sw, (y + 0.5f) / c.H * sh);
    }
}

// Three colors of your choice flowing across in soft waves (a sunrise by default).
sealed class FlowFx : Effect
{
    public override string Id => "flow";
    public override string Name => "Color Flow";
    public override bool Still => speed.Value == 0;
    readonly ColorParam c1, c2, c3;
    readonly FloatParam speed, scale, angle, wobble;
    PaletteLut lut; (Color, Color, Color) built;
    public FlowFx()
    {
        c1 = C("color1", "Color 1", Color.FromArgb(255, 40, 90));
        c2 = C("color2", "Color 2", Color.FromArgb(255, 140, 0));
        c3 = C("color3", "Color 3", Color.FromArgb(150, 0, 255));
        speed = F("speed", "Speed", -2, 2, 0.35f);
        scale = F("scale", "Size", 0.3f, 3, 1);
        angle = F("angle", "Direction", 0, 360, 20);
        wobble = F("wobble", "Waviness", 0, 1, 0.5f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        var want = (c1.Value, c2.Value, c3.Value);
        if (lut == null || want != built) { built = want; lut = new PaletteLut(true, Rgba.From(c1.Value), Rgba.From(c2.Value), Rgba.From(c3.Value)); }
        float t = (float)k.T * speed.Value, a = angle.Value * MathF.PI / 180;
        float ca = MathF.Cos(a), sa = MathF.Sin(a), inv = 1f / (c.W * 1.6f * scale.Value), ns = 0.018f / scale.Value;
        float wob = wobble.Value * 0.45f, tz = (float)k.T * 0.15f * MathF.Max(0.2f, MathF.Abs(speed.Value));
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float u = (x * ca + y * sa) * inv;
                float w = wob == 0 ? 0 : (Noise.Get(x * ns, y * ns, tz) - 0.5f) * wob;
                c.Px[y * c.W + x] = lut.Get(u - t * 0.2f + w);
            }
    }
}

// A radar beam turning round the middle, its glow fading behind it; blips light up as the beam passes.
sealed class RadarFx : Effect
{
    public override string Id => "radar";
    public override string Name => "Radar";
    readonly ColorParam col, bg;
    readonly FloatParam speed, tail;
    readonly BoolParam blips, rainbow;
    readonly List<(float x, float y, float glow, float life)> dots = new();
    float lastAng;
    public RadarFx()
    {
        col = C("color", "Beam color", Color.FromArgb(0, 255, 120));
        bg = C("bg", "Background", Color.FromArgb(0, 8, 4));
        speed = F("speed", "Turns per second", 0.05f, 2, 0.35f);
        tail = F("tail", "Tail length", 0.05f, 1, 0.45f);
        blips = B("blips", "Blips", true);
        rainbow = B("rainbow", "Rainbow beam", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        const float Tau = MathF.PI * 2;
        float turn = (float)(k.T * speed.Value);
        float ang = Fx.Frac(turn) * Tau;
        float cx = c.W / 2f, cy = c.H / 2f, tau = tail.Value * 0.35f;
        var bc = Rgba.From(col.Value);
        var b0 = Rgba.From(bg.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                float behind = Fx.Frac((ang - MathF.Atan2(dy, dx)) / Tau);   // 0 at the beam, growing behind it
                float glow = MathF.Max(MathF.Exp(-behind / tau), Fx.Smooth(0.985f, 1, behind));   // soft front edge
                var bcol = rainbow.Value ? Rgba.Hsv(turn * 0.2f + behind * 0.25f, 1, 1) : bc;
                c.Px[y * c.W + x] = Pal.Mix(b0, bcol, glow * glow);
            }
        if (!blips.Value) { dots.Clear(); lastAng = ang; return; }
        while (dots.Count < 5) dots.Add(((float)k.Rnd.NextDouble() * c.W, (float)k.Rnd.NextDouble() * c.H, 0, 2 + (float)k.Rnd.NextDouble() * 4));
        float swept = Fx.Frac((ang - lastAng) / Tau) * Tau;
        for (int i = dots.Count - 1; i >= 0; i--)
        {
            var d = dots[i];
            float da = Fx.Frac((ang - MathF.Atan2(d.y + 0.5f - cy, d.x + 0.5f - cx)) / Tau) * Tau;
            if (da <= swept + 0.001f) d.glow = 1;                          // the beam just went over it
            d.glow *= MathF.Exp(-k.Dt / 1.2f);
            d.life -= k.Dt;
            if (d.life <= 0 && d.glow < 0.05f) { dots.RemoveAt(i); continue; }
            dots[i] = d;
            if (d.glow > 0.01f) TwinkleFx.Blob(c, d.x, d.y, 5, new Rgba(0.85f, 1, 0.9f), d.glow);
        }
        lastAng = ang;
    }
}

// Pastel pinks, lavenders and baby blues drifting into each other.
sealed class CottonCandyFx : Effect
{
    public override string Id => "cottoncandy";
    public override string Name => "Cotton Candy";
    public override bool Still => speed.Value == 0;
    readonly FloatParam speed, scale, pastel, bright;
    readonly Rgba[] small = new Rgba[40 * 25];
    PaletteLut lut; float builtPastel = -1;
    public CottonCandyFx()
    {
        speed = F("speed", "Speed", 0, 2, 0.35f);
        scale = F("scale", "Size", 0.3f, 3, 1);
        pastel = F("pastel", "Softness", 0, 1, 0.35f);
        bright = F("brightness", "Brightness", 0.2f, 1, 1);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || builtPastel != pastel.Value)
        {
            builtPastel = pastel.Value;
            var white = new Rgba(1, 1, 1);
            Rgba P(int r, int g, int b) => Pal.Mix(Pal.Rgb(r, g, b), white, pastel.Value * 0.5f);
            lut = new PaletteLut(true, P(255, 60, 170), P(170, 90, 255), P(60, 170, 255), P(140, 120, 255));
        }
        float t = (float)k.T * speed.Value * 0.25f, s = 0.022f / scale.Value, v = bright.Value;
        Noise.Field(c, small, 40, 25, (x, y) =>
        {
            float n = Noise.Fbm(x * s, y * s * 1.3f, t);
            float m = Noise.Get(x * s * 0.5f + 40, y * s * 0.5f, t * 0.6f);
            return lut.Get(n * 1.6f + m * 0.8f + t * 0.15f).Scale(v);
        });
    }
}

// Layered ocean waves in deep blues and teals, with foam where the waves meet.
sealed class OceanFx : Effect
{
    public override string Id => "ocean";
    public override string Name => "Ocean";
    public override bool Still => speed.Value == 0;
    readonly FloatParam speed, scale, foam;
    readonly PaletteLut lut = new(false, Pal.Rgb(0, 3, 22), Pal.Rgb(0, 25, 95), Pal.Rgb(0, 90, 150), Pal.Rgb(0, 170, 170), Pal.Rgb(70, 220, 210));
    public OceanFx()
    {
        speed = F("speed", "Speed", 0, 2, 0.6f);
        scale = F("scale", "Wave size", 0.3f, 3, 1);
        foam = F("foam", "Foam", 0, 1, 0.5f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)k.T * speed.Value, s = 1 / scale.Value, f = foam.Value;
        var foamCol = new Rgba(0.75f, 1, 0.95f);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float X = x * s, Y = y * s;
                float n1 = Noise.Get(X * 0.025f, Y * 0.04f, t * 0.12f), n2 = Noise.Get(X * 0.05f + 10, Y * 0.03f, t * 0.2f);
                float w1 = 0.5f + 0.5f * MathF.Sin(X * 0.055f + Y * 0.02f - t * 1.1f + n1 * 5);
                float w2 = 0.5f + 0.5f * MathF.Sin(X * 0.03f - Y * 0.05f + t * 0.7f + n2 * 6);
                float w3 = 0.5f + 0.5f * MathF.Sin(X * 0.09f + Y * 0.07f - t * 1.7f + n1 * 3);
                float h = w1 * 0.45f + w2 * 0.35f + w3 * 0.2f;
                var col = lut.Get(h * 0.85f + n2 * 0.25f - 0.05f);
                if (f > 0) col = Fx.Add(col, foamCol, Fx.Smooth(0.8f, 0.97f, h) * f);
                c.Px[y * c.W + x] = col;
            }
    }
}

// Rockets rise from the bottom and burst into showers of sparks that fall, slow down and fade.
sealed class FireworksFx : Effect
{
    public override string Id => "fireworks";
    public override string Name => "Fireworks";
    readonly ColorParam col, bg;
    readonly FloatParam rate, size, trail;
    readonly ChoiceParam colors;
    struct Spark { public float X, Y, Vx, Vy, Age, Life; public Rgba C; public bool Rocket; }
    readonly List<Spark> sparks = new();
    float[] buf; float next;
    const float G = 38;   // canvas pixels per second², the canvas being 100 px tall
    public FireworksFx()
    {
        rate = F("rate", "Bursts per second", 0.2f, 4, 0.9f);
        size = F("size", "Burst size", 0.3f, 2, 1);
        trail = F("trail", "Trails", 0, 2, 0.6f);
        colors = Ch("colors", "Colors", 0, "Rainbow", "Two-tone", "One color");
        col = C("color", "Color", Color.FromArgb(255, 180, 60));
        bg = C("bg", "Background", Color.FromArgb(1, 0, 8));
    }
    Rgba Pick(Random r, float hue) => colors.Index switch
    {
        2 => Rgba.From(col.Value),
        _ => Rgba.Hsv(hue, 0.85f + 0.15f * (float)r.NextDouble(), 1),
    };
    public override void Render(Canvas c, Ctx k)
    {
        int n = c.W * c.H;
        if (buf == null || buf.Length != n * 3) buf = new float[n * 3];
        float dt = Math.Clamp(k.Dt, 0, 0.1f);
        var r = k.Rnd;
        // launch
        next -= dt;
        if (next <= 0)
        {
            next = (0.4f + (float)r.NextDouble() * 1.2f) / rate.Value;
            float top = c.H * (0.12f + 0.38f * (float)r.NextDouble());
            sparks.Add(new Spark { X = c.W * (0.1f + 0.8f * (float)r.NextDouble()), Y = c.H, Vx = ((float)r.NextDouble() - 0.5f) * 10,
                Vy = -MathF.Sqrt(2 * G * (c.H - top)), Life = 9, C = new Rgba(1, 0.85f, 0.6f), Rocket = true });
        }
        // trails fade (in linear light, so they die away like real embers)
        float keep = trail.Value <= 0 ? 0 : MathF.Exp(-dt / (0.12f * trail.Value));
        for (int i = 0; i < buf.Length; i++) buf[i] *= keep;
        float drag = MathF.Pow(0.3f, dt);
        for (int i = sparks.Count - 1; i >= 0; i--)
        {
            var s = sparks[i];
            s.Age += dt;
            if (s.Rocket)
            {
                s.Vy += G * dt; s.X += s.Vx * dt; s.Y += s.Vy * dt;
                if (s.Vy >= -4)
                {
                    // burst at the top of the climb
                    sparks.RemoveAt(i);
                    float hue = (float)r.NextDouble(), hue2 = hue + 0.33f + 0.33f * (float)r.NextDouble();
                    int count = (int)(36 * size.Value + 12);
                    float sp = 55 * size.Value;
                    for (int j = 0; j < count; j++)
                    {
                        float a = (j + (float)r.NextDouble() * 0.6f) / count * MathF.PI * 2;
                        float v = sp * (0.55f + 0.45f * MathF.Sqrt((float)r.NextDouble()));
                        var cc = colors.Index == 1 && (j & 1) == 1 ? Rgba.Hsv(hue2, 0.9f, 1) : Pick(r, hue);
                        sparks.Add(new Spark { X = s.X, Y = s.Y, Vx = MathF.Cos(a) * v, Vy = MathF.Sin(a) * v * 0.85f, Life = 1.1f + 0.8f * (float)r.NextDouble(), C = cc });
                    }
                    // a bright flash at the burst
                    Dot(c, s.X, s.Y, 14 * size.Value, new Rgba(1, 0.95f, 0.85f), 1);
                    continue;
                }
            }
            else
            {
                s.Vx *= drag; s.Vy = s.Vy * drag + G * 0.45f * dt;
                s.X += s.Vx * dt; s.Y += s.Vy * dt;
                if (s.Age >= s.Life || s.Y > c.H + 4) { sparks.RemoveAt(i); continue; }
            }
            sparks[i] = s;
            float life = s.Rocket ? 1 : 1 - s.Age / s.Life;
            float b = s.Rocket ? 0.9f : life * life * (life < 0.3f ? 0.6f + 0.4f * MathF.Sin(s.Age * 40 + i) : 1);   // embers flicker out
            Dot(c, s.X, s.Y, s.Rocket ? 2.4f : 3.2f, s.C, b);
        }
        var b0 = Rgba.From(bg.Value);
        float br = Srgb.Linear(b0.R), bgc = Srgb.Linear(b0.G), bb = Srgb.Linear(b0.B);
        for (int i = 0; i < n; i++)
            c.Px[i] = new Rgba(Srgb.Enc(MathF.Min(1, br + buf[i * 3])), Srgb.Enc(MathF.Min(1, bgc + buf[i * 3 + 1])), Srgb.Enc(MathF.Min(1, bb + buf[i * 3 + 2])));
    }
    // a soft round spark, added as light
    void Dot(Canvas c, float cx, float cy, float rad, Rgba col, float b)
    {
        float lr = Srgb.Linear(col.R) * b, lg = Srgb.Linear(col.G) * b, lb = Srgb.Linear(col.B) * b;
        int x0 = Math.Max(0, (int)(cx - rad)), x1 = Math.Min(c.W - 1, (int)(cx + rad));
        int y0 = Math.Max(0, (int)(cy - rad)), y1 = Math.Min(c.H - 1, (int)(cy + rad));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float dx = x + 0.5f - cx, dy = y + 0.5f - cy, d = 1 - (dx * dx + dy * dy) / (rad * rad);
                if (d <= 0) continue;
                int o = (y * c.W + x) * 3;
                float w = d * d;
                buf[o] = MathF.Max(buf[o], lr * w); buf[o + 1] = MathF.Max(buf[o + 1], lg * w); buf[o + 2] = MathF.Max(buf[o + 2], lb * w);
            }
    }
}

// Slow, swirling clouds of color from a palette you pick (nebula, sunset, ocean, forest, lava, synthwave...).
sealed class NebulaFx : Effect
{
    public override string Id => "nebula";
    public override string Name => "Nebula";
    public override bool Still => speed.Value == 0;
    readonly ChoiceParam palette;
    readonly FloatParam speed, scale, contrast;
    readonly Rgba[] small = new Rgba[40 * 25];
    PaletteLut lut; int built = -1;
    public NebulaFx()
    {
        palette = Ch("palette", "Palette", 0, Pal.Names);
        speed = F("speed", "Speed", 0, 2, 0.4f);
        scale = F("scale", "Size", 0.3f, 3, 1);
        contrast = F("contrast", "Depth", 0, 1, 0.5f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (lut == null || built != palette.Index) { built = palette.Index; lut = Pal.Make(palette.Index); }
        float t = (float)k.T * speed.Value * 0.15f, s = 0.011f / scale.Value, dk = contrast.Value;
        Noise.Field(c, small, 40, 25, (x, y) =>
        {
            float px = x * s, py = y * s;
            // domain warp: the noise is looked up where other noise points, which gives the swirls
            float qx = Noise.Fbm(px, py, t), qy = Noise.Fbm(px + 5.2f, py + 1.3f, t);
            float v = Noise.Fbm(px + 2.2f * qx, py + 2.2f * qy, t * 1.3f);
            float shade = 1 - dk * Fx.Smooth(0.5f, 0.15f, v) * 0.85f;       // dark gaps between the clouds
            return lut.Get(v * 1.9f + qx * 0.7f + t * 0.3f).Scale(shade);
        });
    }
}
