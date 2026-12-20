#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GlowForge.Engine;

namespace GlowForge.UI;

// The layout canvas: live effect preview with every device drawn where its LEDs sample from.
sealed class CanvasView : Control
{
    readonly LightEngine eng;
    readonly Bitmap bmp = new(LightEngine.CW, LightEngine.CH, PixelFormat.Format32bppRgb);
    public RgbDevice Selected;
    RgbDevice hovered;
    public event Action SelectionChanged, LayoutChanged;

    RectangleF area;
    float scale = 1;
    enum DragMode { None, Move, Resize }
    DragMode drag;
    PointF grab;

    public CanvasView(LightEngine engine)
    {
        eng = engine;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }

    // a rescan removed the selected device: drop it, and any drag that was holding it
    public void ClearSelection()
    {
        Selected = null;
        drag = DragMode.None;
    }

    public void RefreshFrame()
    {
        eng.CopyPreview(bmp);
        Invalidate();
    }

    // what the paint code needs from one device, copied so drawing never holds up the light engine
    readonly record struct Shot(RgbDevice Dev, string Name, bool Enabled, RectangleF Rect, PointF[] Pos, Color[] Cols);

    PointF ToCanvas(Point p) => new((p.X - area.X) / scale, (p.Y - area.Y) / scale);

    RectangleF ToScreen(DeviceLayout l) => new(area.X + l.X * scale, area.Y + l.Y * scale, l.W * scale, l.H * scale);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg);
        scale = Math.Min((Width - 24f) / LightEngine.CW, (Height - 24f) / LightEngine.CH);
        if (scale <= 0) return;
        area = new RectangleF((Width - LightEngine.CW * scale) / 2, (Height - LightEngine.CH * scale) / 2, LightEngine.CW * scale, LightEngine.CH * scale);

        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(bmp, area);
        using (var dim = new SolidBrush(Color.FromArgb(150, 10, 10, 14))) g.FillRectangle(dim, area);
        g.PixelOffsetMode = PixelOffsetMode.Default;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var outline = new Pen(Color.FromArgb(110, 255, 255, 255), 1f) { DashStyle = DashStyle.Dash };
        using var selPen = new Pen(Theme.Accent, 2f);
        using var ledEdge = new Pen(Color.FromArgb(120, 0, 0, 0), 1f);

        List<Shot> shots;
        lock (eng.Sync)
            shots = eng.Devices.Select(d => new Shot(d, d.DisplayName, d.Layout.Enabled, ToScreen(d.Layout), (PointF[])d.CanvasPos.Clone(), (Color[])d.Shown.Clone())).ToList();
        foreach (var d in shots)
        {
            var r = d.Rect;
            bool sel = d.Dev == Selected;
            g.DrawRectangle(sel ? selPen : outline, r.X, r.Y, r.Width, r.Height);

            float ledR = Math.Clamp(scale * 1.3f, 2.5f, 9f);
            int leds = Math.Min(d.Pos.Length, d.Cols.Length);
            if (leds > 0)
            {
                float minDim = Math.Min(r.Width, r.Height);
                ledR = Math.Min(ledR, Math.Max(2f, minDim / 2.2f));
            }
            for (int i = 0; i < leds; i++)
            {
                var p = d.Pos[i];
                float x = area.X + p.X * scale, y = area.Y + p.Y * scale;
                using var b = new SolidBrush(d.Enabled ? d.Cols[i] : Color.FromArgb(40, 40, 48));
                g.FillEllipse(b, x - ledR, y - ledR, ledR * 2, ledR * 2);
                g.DrawEllipse(ledEdge, x - ledR, y - ledR, ledR * 2, ledR * 2);
            }
            if (sel)
            {
                using var hb = new SolidBrush(Theme.Accent);
                g.FillRectangle(hb, r.Right - 5, r.Bottom - 5, 10, 10);
            }
        }
        DrawLabels(g, shots);
    }

    // Each name goes above its device, else below, else inside, wherever it covers no other device or name.
    // A name with no free spot shows only while its device is pointed at or selected.
    void DrawLabels(Graphics g, List<Shot> shots)
    {
        var placed = new List<RectangleF>();
        var boxes = shots.Select(s => s.Rect).ToList();
        var bounds = RectangleF.Inflate(new RectangleF(0, 0, Width, Height), -2, -2);
        foreach (var d in shots.OrderByDescending(s => s.Dev == Selected).ThenByDescending(s => s.Dev == hovered))
        {
            bool must = d.Dev == Selected || d.Dev == hovered;
            string text = d.Name + (d.Enabled ? "" : " (off)");
            var size = TextRenderer.MeasureText(text, Theme.Small, Size.Empty, TextFormatFlags.NoPadding);
            float w = Math.Min(size.Width + 12, 260), h = size.Height + 4;
            var r = d.Rect;
            float midY = r.Y + (r.Height - h) / 2;
            var spots = new[]
            {
                new RectangleF(r.X, r.Y - h - 3, w, h),
                new RectangleF(r.X, r.Bottom + 3, w, h),
                new RectangleF(r.Right + 5, midY, w, h),
                new RectangleF(r.X - w - 5, midY, w, h),
                new RectangleF(r.X + 3, r.Y + 3, Math.Min(w, r.Width - 6), h),
            };
            RectangleF? spot = null;
            foreach (var c in spots)
            {
                bool inside = c == spots[4];
                if (inside && (r.Height < h * 2.5f || c.Width < w)) continue;
                if (!bounds.Contains(c)) continue;
                if (placed.Any(p => p.IntersectsWith(c))) continue;
                if (boxes.Where(b => b != r).Any(b => b.IntersectsWith(c))) continue;
                spot = c;
                break;
            }
            if (spot == null && must) spot = RectangleF.Intersect(spots[0], bounds).Height > 0 ? spots[0] : spots[1];
            if (spot is not RectangleF s) continue;
            placed.Add(s);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.Round(s, 4);
            using var bg = new SolidBrush(Color.FromArgb(d.Dev == Selected ? 235 : 200, d.Dev == Selected ? Theme.Accent : Theme.Side));
            g.FillPath(bg, path);
            TextRenderer.DrawText(g, text, Theme.Small, Rectangle.Round(new RectangleF(s.X + 6, s.Y, s.Width - 8, s.Height)), d.Enabled ? Theme.Text : Theme.Dim,
                Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        var p = ToCanvas(e.Location);
        lock (eng.Sync)
        {
            if (Selected != null)
            {
                var r = ToScreen(Selected.Layout);
                if (Math.Abs(e.X - r.Right) <= 8 && Math.Abs(e.Y - r.Bottom) <= 8) { drag = DragMode.Resize; return; }
            }
            RgbDevice hit = null;
            for (int i = eng.Devices.Count - 1; i >= 0; i--)
            {
                var l = eng.Devices[i].Layout;
                if (p.X >= l.X && p.X <= l.X + l.W && p.Y >= l.Y && p.Y <= l.Y + l.H) { hit = eng.Devices[i]; break; }
            }
            if (hit != Selected) { Selected = hit; SelectionChanged?.Invoke(); }
            if (hit != null) { drag = DragMode.Move; grab = new PointF(p.X - hit.Layout.X, p.Y - hit.Layout.Y); }
        }
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = ToCanvas(e.Location);
        if (drag == DragMode.None)
        {
            RgbDevice over = null;
            lock (eng.Sync)
                for (int i = eng.Devices.Count - 1; i >= 0 && over == null; i--)
                {
                    var l = eng.Devices[i].Layout;
                    if (p.X >= l.X && p.X <= l.X + l.W && p.Y >= l.Y && p.Y <= l.Y + l.H) over = eng.Devices[i];
                }
            if (over != hovered) { hovered = over; Invalidate(); }
            Cursor = over != null ? Cursors.SizeAll : Cursors.Default;
            if (Selected != null)
            {
                var r = ToScreen(Selected.Layout);
                if (Math.Abs(e.X - r.Right) <= 8 && Math.Abs(e.Y - r.Bottom) <= 8) Cursor = Cursors.SizeNWSE;
            }
            return;
        }
        lock (eng.Sync)
        {
            if (Selected == null) { drag = DragMode.None; return; }
            var l = Selected.Layout;
            if (drag == DragMode.Move)
            {
                l.X = Math.Clamp(p.X - grab.X, -l.W / 2, LightEngine.CW - l.W / 2);
                l.Y = Math.Clamp(p.Y - grab.Y, -l.H / 2, LightEngine.CH - l.H / 2);
            }
            else
            {
                l.W = Math.Clamp(p.X - l.X, 2, LightEngine.CW);
                l.H = Math.Clamp(p.Y - l.Y, 2, LightEngine.CH);
            }
        }
        eng.Touch();
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { if (hovered != null) { hovered = null; Invalidate(); } base.OnMouseLeave(e); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (drag != DragMode.None) { drag = DragMode.None; LayoutChanged?.Invoke(); }
    }
}
