namespace GlowForge.Engine;

// Eight more ambient effects, our own versions of looks that are popular in other RGB apps.

static class Fx
{
    public static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }
    public static float Frac(float x) => x - MathF.Floor(x);
    public static Rgba Add(Rgba a, Rgba b, float w) => new(MathF.Min(1, a.R + b.R * w), MathF.Min(1, a.G + b.G * w), MathF.Min(1, a.B + b.B * w));
}

// Neon bands sliding diagonally, their colors drifting round the color wheel.
sealed class NeonShiftFx : Effect
{
    public override string Id => "neon";
    public override string Name => "Neon Shift";
    readonly FloatParam speed, size, spread, drift, hue;
    public NeonShiftFx()
    {
        hue = F("hue", "Colors", 0, 1, 0.5f);
        speed = F("speed", "Speed", -2, 2, 0.35f);
        size = F("size", "Band size", 0.2f, 3, 1);
        spread = F("spread", "Color spread", 0.05f, 0.5f, 0.17f);
        drift = F("drift", "Color drift", 0, 0.2f, 0.01f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)k.T, off = t * speed.Value, baseHue = hue.Value + t * drift.Value;
        float inv = 3f / (c.W * size.Value);
        var cols = new[] { Rgba.Hsv(baseHue, 1, 1), Rgba.Hsv(baseHue + spread.Value, 1, 1), Rgba.Hsv(baseHue + 2 * spread.Value, 1, 1) };
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float d = (x + y * 0.6f) * inv - off;
                float f = Fx.Frac(d / 3) * 3;               // 0..3 across the three bands
                int i = (int)f % 3;
                float edge = Fx.Smooth(0.75f, 1f, f - MathF.Floor(f));   // a short soft edge into the next band
                c.Px[y * c.W + x] = Rgba.Lerp(cols[i], cols[(i + 1) % 3], edge);
            }
    }
}

// A glowing bar gliding side to side, slowing at each end, with a fading trail.
sealed class SideToSideFx : Effect
{
    public override string Id => "sidetoside";
    public override string Name => "Side To Side";
    readonly ColorParam col, bg;
    readonly FloatParam speed, width, trail;
    readonly BoolParam rainbow, vertical;
    float[] glow;
    public SideToSideFx()
    {
        col = C("color", "Color", Color.FromArgb(0, 200, 255));
        bg = C("bg", "Background", Color.FromArgb(4, 0, 20));
        speed = F("speed", "Speed", 0.05f, 2, 0.35f);
        width = F("width", "Width", 2, 60, 16);
        trail = F("trail", "Trail", 0, 2, 0.5f);
        rainbow = B("rainbow", "Rainbow color", true);
        vertical = B("vertical", "Up and down", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        int len = vertical.Value ? c.H : c.W;
        if (glow == null || glow.Length != len) glow = new float[len];
        float ph = (float)(k.T * speed.Value);
        float pos = (0.5f - 0.5f * MathF.Cos(ph * MathF.PI)) * (len - 1);   // eases in and out at both ends
        float decay = trail.Value <= 0 ? 0 : MathF.Exp(-k.Dt / (0.15f * trail.Value));
        for (int i = 0; i < len; i++)
        {
            float d = MathF.Abs(i - pos) / (width.Value * 0.5f);
            glow[i] = MathF.Max(glow[i] * decay, MathF.Max(0, 1 - d * d));
        }
        var cc = rainbow.Value ? Rgba.Hsv(ph * 0.12f, 1, 1) : Rgba.From(col.Value);
        var b = Rgba.From(bg.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                c.Px[y * c.W + x] = Rgba.Lerp(b, cc, glow[vertical.Value ? y : x]);
    }
}

// Stars flying towards you from the middle.
sealed class StarfieldFx : Effect
{
    public override string Id => "starfield";
    public override string Name => "Starfield";
    readonly ColorParam col, bg;
    readonly FloatParam speed, count;
    readonly BoolParam tint;
    readonly List<(float x, float y, float z, float hue)> stars = new();
    public StarfieldFx()
    {
        col = C("color", "Star color", Color.White);
        bg = C("bg", "Background", Color.FromArgb(0, 0, 12));
        speed = F("speed", "Speed", 0.05f, 3, 0.6f);
        count = F("count", "Stars", 10, 200, 70);
        tint = B("tint", "Colored stars", false);
    }
    (float, float, float, float) NewStar(Random r, float z) => ((float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1, z, (float)r.NextDouble());
    public override void Render(Canvas c, Ctx k)
    {
        c.Fill(Rgba.From(bg.Value));
        int n = (int)count.Value;
        while (stars.Count < n) stars.Add(NewStar(k.Rnd, 0.1f + (float)k.Rnd.NextDouble() * 0.9f));
        if (stars.Count > n) stars.RemoveRange(n, stars.Count - n);
        float cx = c.W / 2f, cy = c.H / 2f, scale = c.W * 0.5f;
        var sc = Rgba.From(col.Value);
        for (int i = 0; i < stars.Count; i++)
        {
            var s = stars[i];
            s.z -= k.Dt * speed.Value * 0.5f;
            float px = cx + s.x / s.z * scale * 0.4f, py = cy + s.y / s.z * scale * 0.4f;
            if (s.z <= 0.02f || px < -4 || px > c.W + 4 || py < -4 || py > c.H + 4) { stars[i] = NewStar(k.Rnd, 1); continue; }
            stars[i] = s;
            float near = 1 - s.z;                          // closer = bigger and brighter
            var color = tint.Value ? Rgba.Hsv(s.hue, 0.6f, 1) : sc;
            TwinkleFx.Blob(c, px, py, 1.2f + near * 3.5f, color, 0.25f + near * 0.75f);
        }
    }
}

// Comets falling at an angle, each with a long fading tail.
sealed class MeteorFx : Effect
{
    public override string Id => "meteor";
    public override string Name => "Meteors";
    readonly ColorParam col, bg;
    readonly FloatParam rate, speed, trail, angle;
    readonly BoolParam rainbow;
    readonly List<(float x, float y, float v, float hue)> rocks = new();
    Rgba[] buf; float spawn;
    public MeteorFx()
    {
        col = C("color", "Color", Color.FromArgb(255, 160, 40));
        bg = C("bg", "Background", Color.FromArgb(2, 0, 10));
        rate = F("rate", "Meteors per second", 0.2f, 10, 4);
        speed = F("speed", "Speed", 0.2f, 3, 1);
        trail = F("trail", "Tail length", 0.1f, 2, 1);
        angle = F("angle", "Angle", 0, 80, 35);
        rainbow = B("rainbow", "Rainbow colors", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        if (buf == null || buf.Length != c.W * c.H) buf = new Rgba[c.W * c.H];
        float decay = MathF.Exp(-k.Dt / (0.2f * trail.Value));
        for (int i = 0; i < buf.Length; i++) buf[i] = buf[i].Scale(decay);
        spawn += k.Dt * rate.Value;
        while (spawn >= 1 && rocks.Count < 40)
        {
            spawn -= 1;
            rocks.Add(((float)k.Rnd.NextDouble() * (c.W + c.H) - c.H * 0.5f, -3, 0.7f + (float)k.Rnd.NextDouble() * 0.6f, (float)k.Rnd.NextDouble()));
        }
        float a = angle.Value * MathF.PI / 180, dx = MathF.Sin(a), dy = MathF.Cos(a);
        for (int i = rocks.Count - 1; i >= 0; i--)
        {
            var r = rocks[i];
            float step = r.v * speed.Value * k.Dt * c.H * 0.9f;
            var color = rainbow.Value ? Rgba.Hsv(r.hue, 0.9f, 1) : Rgba.From(col.Value);
            // draw every pixel the head passed this frame, so fast meteors leave a solid line
            int n = Math.Max(1, (int)MathF.Ceiling(step));
            for (int s = 0; s < n; s++)
            {
                float hx = r.x + dx * step * s / n, hy = r.y + dy * step * s / n;
                int ix = (int)hx, iy = (int)hy;
                for (int oy = 0; oy <= 1; oy++)
                    for (int ox = 0; ox <= 1; ox++)
                    {
                        int px = ix + ox, py = iy + oy;
                        if (px < 0 || py < 0 || px >= c.W || py >= c.H) continue;
                        buf[py * c.W + px] = Rgba.Lerp(color, new Rgba(1, 1, 1), 0.35f);
                    }
            }
            r.x += dx * step; r.y += dy * step;
            if (r.y > c.H + 3 || r.x > c.W + 3) rocks.RemoveAt(i); else rocks[i] = r;
        }
        var b = Rgba.From(bg.Value);
        for (int i = 0; i < buf.Length; i++) c.Px[i] = Fx.Add(b, buf[i], 1);
    }
}

// Soft blobs that drift, merge and split, like a lava lamp.
sealed class LavaLampFx : Effect
{
    public override string Id => "lava";
    public override string Name => "Lava Lamp";
    readonly ColorParam a, b, bg;
    readonly FloatParam speed, size, count;
    public LavaLampFx()
    {
        a = C("a", "Blob color", Color.FromArgb(255, 60, 0));
        b = C("b", "Blob glow", Color.FromArgb(255, 0, 120));
        bg = C("bg", "Background", Color.FromArgb(20, 0, 40));
        speed = F("speed", "Speed", 0, 2, 0.35f);
        size = F("size", "Blob size", 0.4f, 2.5f, 1);
        count = F("count", "Blobs", 2, 9, 6);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)(k.T * speed.Value);
        int n = (int)count.Value;
        Span<float> bx = stackalloc float[n], by = stackalloc float[n];
        for (int i = 0; i < n; i++)
        {
            // each blob has its own slow path; vertical movement is bigger, like rising and sinking wax
            bx[i] = c.W * (0.5f + 0.38f * MathF.Sin(t * (0.31f + i * 0.07f) + i * 1.9f));
            by[i] = c.H * (0.5f + 0.42f * MathF.Sin(t * (0.23f + i * 0.05f) + i * 2.7f));
        }
        float r2 = MathF.Pow(c.H * 0.16f * size.Value, 2);
        Rgba ca = Rgba.From(a.Value), cb = Rgba.From(b.Value), cg = Rgba.From(bg.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float field = 0;
                for (int i = 0; i < n; i++) { float dx = x - bx[i], dy = (y - by[i]) * 1.2f; field += r2 / (dx * dx + dy * dy + 1); }
                float inside = Fx.Smooth(0.9f, 1.1f, field), halo = Fx.Smooth(0.3f, 1f, field);
                var col = Rgba.Lerp(cg, cb, halo * 0.6f);
                c.Px[y * c.W + x] = Rgba.Lerp(col, Rgba.Lerp(cb, ca, Fx.Smooth(1f, 2.5f, field)), inside);
            }
    }
}

// A double "lub-dub" beat that swells from the middle.
sealed class HeartbeatFx : Effect
{
    public override string Id => "heartbeat";
    public override string Name => "Heartbeat";
    readonly ColorParam col, bg;
    readonly FloatParam bpm, reach;
    public HeartbeatFx()
    {
        col = C("color", "Color", Color.FromArgb(255, 0, 40));
        bg = C("bg", "Background", Color.FromArgb(18, 0, 4));
        bpm = F("bpm", "Beats per minute", 30, 180, 66);
        reach = F("reach", "Reach", 0.2f, 1.5f, 0.8f);
    }
    static float Beat(float ph, float at) { float d = ph - at; return d < 0 ? 0 : MathF.Exp(-d * 6) * MathF.Min(1, d * 40); }
    public override void Render(Canvas c, Ctx k)
    {
        float ph = Fx.Frac((float)(k.T * bpm.Value / 60));
        float e = MathF.Min(1, 0.12f + Beat(ph, 0) + 0.75f * Beat(ph, 0.22f));
        float cx = c.W / 2f, cy = c.H / 2f, maxR = MathF.Sqrt(cx * cx + cy * cy) * reach.Value * (0.55f + 0.45f * e);
        Rgba cc = Rgba.From(col.Value), b = Rgba.From(bg.Value);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float dx = x - cx, dy = (y - cy) * 1.4f, d = MathF.Sqrt(dx * dx + dy * dy) / maxR;
                float glow = e * MathF.Max(0, 1 - d * d);
                c.Px[y * c.W + x] = Rgba.Lerp(b, cc, glow);
            }
    }
}

// Raindrops landing at random spots, each sending out a ring.
sealed class RippleRainFx : Effect
{
    public override string Id => "raindrops";
    public override string Name => "Ripple Rain";
    readonly ColorParam col, bg;
    readonly FloatParam rate, speed, size;
    readonly BoolParam random;
    readonly List<(float x, float y, float age, float hue)> drops = new();
    float spawn;
    public RippleRainFx()
    {
        col = C("color", "Color", Color.FromArgb(60, 160, 255));
        bg = C("bg", "Background", Color.FromArgb(0, 6, 24));
        rate = F("rate", "Drops per second", 0.2f, 12, 3);
        speed = F("speed", "Ring speed", 0.2f, 3, 1);
        size = F("size", "Ring size", 0.2f, 2, 1);
        random = B("random", "Random colors", false);
    }
    public override void Render(Canvas c, Ctx k)
    {
        c.Fill(Rgba.From(bg.Value));
        spawn += k.Dt * rate.Value;
        while (spawn >= 1 && drops.Count < 40) { spawn -= 1; drops.Add(((float)k.Rnd.NextDouble() * c.W, (float)k.Rnd.NextDouble() * c.H, 0, (float)k.Rnd.NextDouble())); }
        float life = 1.6f * size.Value / speed.Value;
        var cc = Rgba.From(col.Value);
        for (int i = drops.Count - 1; i >= 0; i--)
        {
            var d = drops[i];
            d.age += k.Dt;
            if (d.age >= life) { drops.RemoveAt(i); continue; }
            drops[i] = d;
            float radius = d.age * speed.Value * c.H * 0.35f, fade = 1 - d.age / life;
            var color = random.Value ? Rgba.Hsv(d.hue, 0.8f, 1) : cc;
            int r = (int)radius + 3;
            int x0 = Math.Max(0, (int)d.x - r), x1 = Math.Min(c.W - 1, (int)d.x + r), y0 = Math.Max(0, (int)d.y - r), y1 = Math.Min(c.H - 1, (int)d.y + r);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float dist = MathF.Sqrt((x - d.x) * (x - d.x) + (y - d.y) * (y - d.y));
                    float ring = MathF.Max(0, 1 - MathF.Abs(dist - radius) / 2.2f);
                    if (ring <= 0) continue;
                    ref var p = ref c.Px[y * c.W + x];
                    p = Fx.Add(p, color, ring * fade);
                }
        }
    }
}

// Two colors in a slowly turning gradient that breathes; the colors drift round the wheel.
sealed class BreathingGradientFx : Effect
{
    public override string Id => "breathgrad";
    public override string Name => "Breathing Gradient";
    readonly FloatParam hue, breath, drift, gap, low, turn;
    public BreathingGradientFx()
    {
        hue = F("hue", "Colors", 0, 1, 0.72f);
        breath = F("breath", "Breaths per second", 0.05f, 1.5f, 0.2f);
        drift = F("drift", "Color drift", 0, 0.2f, 0.04f);
        gap = F("gap", "Color difference", 0.05f, 0.5f, 0.2f);
        low = F("low", "Lowest brightness", 0, 1, 0.25f);
        turn = F("turn", "Turning speed", 0, 1, 0.08f);
    }
    public override void Render(Canvas c, Ctx k)
    {
        float t = (float)k.T;
        float v = low.Value + (1 - low.Value) * (0.5f - 0.5f * MathF.Cos(t * breath.Value * 2 * MathF.PI));
        float h = hue.Value + t * drift.Value;
        float ang = t * turn.Value * 2 * MathF.PI, cs = MathF.Cos(ang), sn = MathF.Sin(ang);
        float cx = c.W / 2f, cy = c.H / 2f, inv = 1f / c.W;
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                float d = ((x - cx) * cs + (y - cy) * sn) * inv + 0.5f;
                c.Px[y * c.W + x] = Rgba.Hsv(h + gap.Value * Fx.Smooth(0, 1, d), 1, v);
            }
    }
}
