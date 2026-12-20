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
    public event Action SelectionChanged, LayoutChanged, PickChanged;
    public event Action<Point> MenuRequested;

    // LEDs picked with a box drag (device -> LED indices), shown with a ring; the zones list and selection bar use it
    public readonly Dictionary<RgbDevice, HashSet<int>> Picked = new();
    public int PickedCount => Picked.Values.Sum(s => s.Count);

    RectangleF area;
    float scale = 1;
    enum DragMode { None, Move, Resize, Box }
    DragMode drag;
    PointF grab;
    Point boxFrom, boxTo;
    bool boxAdd;

    // layout undo: the device's layout before each move, resize, nudge or turn
    readonly Stack<(RgbDevice Dev, DeviceLayout Was)> undo = new();
    static DeviceLayout Copy(DeviceLayout l) => new() { X = l.X, Y = l.Y, W = l.W, H = l.H, Rotation = l.Rotation, Enabled = l.Enabled, Brightness = l.Brightness, Shape = l.Shape, Label = l.Label, Color = l.Color };

    public CanvasView(LightEngine engine)
    {
        eng = engine;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        TabStop = true;
        AccessibleName = "Layout canvas";
        AccessibleDescription = "Arrow keys or WASD move the selected device, Q and E turn it, I identifies, Esc clears, Ctrl+Z undoes.";
    }

    public void SetPicked(Dictionary<RgbDevice, HashSet<int>> leds)
    {
        Picked.Clear();
        if (leds != null) foreach (var (d, set) in leds) if (set.Count > 0) Picked[d] = new HashSet<int>(set);
        Invalidate();
        PickChanged?.Invoke();
    }

    // a rescan removed the selected device: drop it, and any drag that was holding it
    public void ClearSelection()
    {
        Selected = null;
        drag = DragMode.None;
        foreach (var d in Picked.Keys.ToList()) if (!eng.Devices.Contains(d)) Picked.Remove(d);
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

    // While the window edge is dragged, the canvas shows a snapshot taken when the drag began, scaled to fit
    // (a full paint, about 4 ms, made dragging stutter). It is painted for real again when the drag ends.
    Bitmap snap;
    RectangleF snapArea;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LiveResize.Started += TakeSnapshot;
        LiveResize.Ended += DropSnapshot;
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        LiveResize.Started -= TakeSnapshot;
        LiveResize.Ended -= DropSnapshot;
        DropSnapshot();
        base.OnHandleDestroyed(e);
    }

    void TakeSnapshot()
    {
        DropSnapshot();
        if (!Visible || Width < 2 || Height < 2) return;
        snap = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(snap)) PaintScene(g);
        snapArea = area;
    }

    void DropSnapshot()
    {
        if (snap == null) return;
        snap.Dispose();
        snap = null;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (snap != null && snapArea.Width > 0)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            scale = Math.Min((Width - 24f) / LightEngine.CW, (Height - 24f) / LightEngine.CH);
            if (scale <= 0) return;
            area = new RectangleF((Width - LightEngine.CW * scale) / 2, (Height - LightEngine.CH * scale) / 2, LightEngine.CW * scale, LightEngine.CH * scale);
            float k = area.Width / snapArea.Width;
            // smooth scaling of a whole-canvas image is itself ~4 ms in GDI+; the plain kind is fast and only shows mid-drag
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(snap, new RectangleF(area.X - snapArea.X * k, area.Y - snapArea.Y * k, snap.Width * k, snap.Height * k));
            return;
        }
        PaintScene(e.Graphics);
    }

    void PaintScene(Graphics g)
    {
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
            // long strips (WLED, hundreds of LEDs): dots that would overlap get smaller and lose their edge,
            // so the strip shows its colours instead of a band of outlines
            float spacing = leds > 1 ? MathF.Max(MathF.Sqrt(r.Width * r.Height / leds), MathF.Max(r.Width, r.Height) / leds) : 99;
            bool dense = spacing < ledR * 2.4f;
            if (dense) ledR = MathF.Max(1.5f, spacing * 0.5f);
            Picked.TryGetValue(d.Dev, out var picks);
            using var b = new SolidBrush(Color.Black);
            using var ring = new Pen(Theme.Text, 1.6f);
            for (int i = 0; i < leds; i++)
            {
                var p = d.Pos[i];
                float x = area.X + p.X * scale, y = area.Y + p.Y * scale;
                b.Color = d.Enabled ? d.Cols[i] : Color.FromArgb(40, 40, 48);
                g.FillEllipse(b, x - ledR, y - ledR, ledR * 2, ledR * 2);
                if (!dense) g.DrawEllipse(ledEdge, x - ledR, y - ledR, ledR * 2, ledR * 2);
                if (picks != null && picks.Contains(i)) g.DrawEllipse(ring, x - ledR - 2, y - ledR - 2, ledR * 2 + 4, ledR * 2 + 4);
            }
            if (sel)
            {
                using var hb = new SolidBrush(Theme.Accent);
                g.FillRectangle(hb, r.Right - 5, r.Bottom - 5, 10, 10);
            }
        }
        DrawLabels(g, shots);
        if (drag == DragMode.Box)
        {
            var r = BoxRect;
            using var fill = new SolidBrush(Color.FromArgb(46, Theme.AccentHi));
            using var edge = new Pen(Theme.AccentHi, 1f) { DashStyle = DashStyle.Dash };
            g.FillRectangle(fill, r);
            g.DrawRectangle(edge, r);
        }
        if (Focused && ShowFocusCues)
        {
            using var fp = new Pen(Color.FromArgb(120, Theme.Text), 1f) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(fp, area.X - 4, area.Y - 4, area.Width + 8, area.Height + 8);
        }
    }

    Rectangle BoxRect => Rectangle.FromLTRB(Math.Min(boxFrom.X, boxTo.X), Math.Min(boxFrom.Y, boxTo.Y), Math.Max(boxFrom.X, boxTo.X), Math.Max(boxFrom.Y, boxTo.Y));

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
        if (e.Button == MouseButtons.Right)
        {
            var hitR = DeviceAt(p);
            if (hitR != null && hitR != Selected) { Selected = hitR; SelectionChanged?.Invoke(); Invalidate(); }
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        bool boxKey = (ModifierKeys & (Keys.Shift | Keys.Alt | Keys.Control)) != 0;
        lock (eng.Sync)
        {
            if (!boxKey && Selected != null)
            {
                var r = ToScreen(Selected.Layout);
                if (Math.Abs(e.X - r.Right) <= 8 && Math.Abs(e.Y - r.Bottom) <= 8) { drag = DragMode.Resize; return; }
            }
            var hit = boxKey ? null : DeviceAt(p);
            if (hit == null)
            {
                // empty space (or Shift/Ctrl/Alt anywhere): draw a box to pick LEDs
                drag = DragMode.Box;
                boxFrom = boxTo = e.Location;
                boxAdd = (ModifierKeys & (Keys.Shift | Keys.Control)) != 0;
                Invalidate();
                return;
            }
            if (hit != Selected) { Selected = hit; SelectionChanged?.Invoke(); }
            drag = DragMode.Move;
            grab = new PointF(p.X - hit.Layout.X, p.Y - hit.Layout.Y);
        }
        if (Selected != null) undo.Push((Selected, Copy(Selected.Layout)));
        Invalidate();
    }

    // the top-most device under a canvas point (call under eng.Sync)
    RgbDevice DeviceAt(PointF p)
    {
        lock (eng.Sync)
            for (int i = eng.Devices.Count - 1; i >= 0; i--)
            {
                var l = eng.Devices[i].Layout;
                if (p.X >= l.X && p.X <= l.X + l.W && p.Y >= l.Y && p.Y <= l.Y + l.H) return eng.Devices[i];
            }
        return null;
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
        if (drag == DragMode.Box) { boxTo = e.Location; Invalidate(); return; }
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
        if (e.Button == MouseButtons.Right) { MenuRequested?.Invoke(e.Location); return; }
        if (drag == DragMode.Box)
        {
            drag = DragMode.None;
            var r = BoxRect;
            if (!boxAdd) Picked.Clear();
            if (r.Width < 3 && r.Height < 3)
            {
                // a plain click on empty space clears both selections
                if (Selected != null && !boxAdd) { Selected = null; SelectionChanged?.Invoke(); }
            }
            else
            {
                lock (eng.Sync)
                    foreach (var d in eng.Devices)
                        for (int i = 0; i < d.CanvasPos.Length; i++)
                        {
                            var q = d.CanvasPos[i];
                            if (!r.Contains((int)(area.X + q.X * scale), (int)(area.Y + q.Y * scale))) continue;
                            if (!Picked.TryGetValue(d, out var set)) Picked[d] = set = new HashSet<int>();
                            set.Add(i);
                        }
            }
            Invalidate();
            PickChanged?.Invoke();
            return;
        }
        if (drag != DragMode.None)
        {
            drag = DragMode.None;
            // a click that moved nothing leaves nothing to undo
            if (undo.Count > 0 && undo.Peek().Dev == Selected && Same(undo.Peek().Was, Selected?.Layout)) undo.Pop();
            LayoutChanged?.Invoke();
        }
    }

    static bool Same(DeviceLayout a, DeviceLayout b) => b != null && a.X == b.X && a.Y == b.Y && a.W == b.W && a.H == b.H && a.Rotation == b.Rotation;

    // ---- keyboard: nudge, turn, identify, clear, undo ----

    public event Action IdentifyRequested;

    protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Control && e.KeyCode == Keys.Z) { Undo(); e.Handled = true; return; }
        if (e.Control || e.Alt) return;
        float step = e.Shift ? 5 : 1;
        (float dx, float dy) = e.KeyCode switch
        {
            Keys.Left or Keys.A => (-step, 0f), Keys.Right or Keys.D => (step, 0f),
            Keys.Up or Keys.W => (0f, -step), Keys.Down or Keys.S => (0f, step), _ => (0f, 0f),
        };
        if ((dx != 0 || dy != 0) && Selected != null)
        {
            EditSelected(l => { l.X = Math.Clamp(l.X + dx, -l.W / 2, LightEngine.CW - l.W / 2); l.Y = Math.Clamp(l.Y + dy, -l.H / 2, LightEngine.CH - l.H / 2); });
            e.Handled = true;
        }
        else if (e.KeyCode is Keys.Q or Keys.E && Selected != null)
        {
            EditSelected(l => l.Rotation = ((l.Rotation + (e.KeyCode == Keys.E ? 90 : 270)) % 360));
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.I) { IdentifyRequested?.Invoke(); e.Handled = true; }
        else if (e.KeyCode == Keys.Escape && (Picked.Count > 0 || Selected != null))
        {
            if (Picked.Count > 0) SetPicked(null);
            else { Selected = null; SelectionChanged?.Invoke(); Invalidate(); }
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift)
        {
            var at = Selected != null ? Rectangle.Round(ToScreen(Selected.Layout)) : Rectangle.Round(area);
            MenuRequested?.Invoke(new Point(at.X + 8, at.Y + 8));
            e.Handled = true;
        }
    }

    public void EditSelected(Action<DeviceLayout> change)
    {
        if (Selected == null) return;
        lock (eng.Sync)
        {
            undo.Push((Selected, Copy(Selected.Layout)));
            change(Selected.Layout);
        }
        eng.Touch();
        Invalidate();
        LayoutChanged?.Invoke();
    }

    public bool CanUndo => undo.Count > 0;

    public void Undo()
    {
        while (undo.Count > 0)
        {
            var (d, was) = undo.Pop();
            lock (eng.Sync)
            {
                if (!eng.Devices.Contains(d)) continue;
                var l = d.Layout;
                if (l.X == was.X && l.Y == was.Y && l.W == was.W && l.H == was.H && l.Rotation == was.Rotation) continue;   // a click that moved nothing
                l.X = was.X; l.Y = was.Y; l.W = was.W; l.H = was.H; l.Rotation = was.Rotation;
            }
            eng.Touch();
            Invalidate();
            LayoutChanged?.Invoke();
            return;
        }
    }
}
