namespace GlowForge.Engine;

public struct Rgba
{
    public float R, G, B, A;
    public Rgba(float r, float g, float b, float a = 1) { R = r; G = g; B = b; A = a; }

    public static readonly Rgba Black = new(0, 0, 0, 1);
    public static readonly Rgba Clear = new(0, 0, 0, 0);

    public static Rgba From(Color c, float a = 1) => new(c.R / 255f, c.G / 255f, c.B / 255f, a);
    public Rgba Scale(float k) => new(R * k, G * k, B * k, A);
    public Rgba WithA(float a) => new(R, G, B, a);

    public static Rgba Lerp(Rgba a, Rgba b, float t) =>
        new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

    public static Rgba Hsv(float h, float s, float v, float a = 1)
    {
        h -= MathF.Floor(h);
        float i = MathF.Floor(h * 6), f = h * 6 - i;
        float p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        return ((int)i % 6) switch
        {
            0 => new(v, t, p, a),
            1 => new(q, v, p, a),
            2 => new(p, v, t, a),
            3 => new(p, q, v, a),
            4 => new(t, p, v, a),
            _ => new(v, p, q, a),
        };
    }

    public void ToHsv(out float h, out float s, out float v)
    {
        float max = MathF.Max(R, MathF.Max(G, B)), min = MathF.Min(R, MathF.Min(G, B)), d = max - min;
        v = max;
        s = max <= 0 ? 0 : d / max;
        if (d <= 1e-6f) { h = 0; return; }
        if (max == R) h = (G - B) / d / 6f;
        else if (max == G) h = ((B - R) / d + 2) / 6f;
        else h = ((R - G) / d + 4) / 6f;
        if (h < 0) h += 1;
    }

    public Color ToColor() =>
        Color.FromArgb(Byte(R), Byte(G), Byte(B));

    public static int Byte(float v) => (int)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);
}

public sealed class Canvas
{
    public readonly int W, H;
    public readonly Rgba[] Px;

    public Canvas(int w, int h) { W = w; H = h; Px = new Rgba[w * h]; }

    public void Fill(Rgba c) => Array.Fill(Px, c);

    public Rgba Sample(float x, float y) => SampleArray(Px, W, H, x, y);

    public static Rgba SampleArray(Rgba[] px, int w, int h, float x, float y)
    {
        x = Math.Clamp(x - 0.5f, 0, w - 1);
        y = Math.Clamp(y - 0.5f, 0, h - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
        float fx = x - x0, fy = y - y0;
        var top = Rgba.Lerp(px[y0 * w + x0], px[y0 * w + x1], fx);
        var bot = Rgba.Lerp(px[y1 * w + x0], px[y1 * w + x1], fx);
        return Rgba.Lerp(top, bot, fy);
    }
}
