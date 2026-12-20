// Code-built controls; no designer serialization.
#pragma warning disable WFO1000
using System.Drawing.Drawing2D;

namespace GlowForge.UI;

// A card with anti-aliased rounded corners. BackColor is the card colour, so child controls blend in;
// the corners are painted in the parent's colour.
class RoundPanel : Panel
{
    public int Radius { get; set; } = 10;
    public Color Border { get; set; } = Color.Empty;

    public RoundPanel()
    {
        BackColor = Theme.Panel;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius);
        using var fill = new SolidBrush(BackColor);
        g.FillPath(fill, path);
        if (!Border.IsEmpty) { using var pen = new Pen(Border); g.DrawPath(pen, path); }
    }
}

// Rounded accent button for a page's main action (same 8 px radius as the cards).
sealed class PillButton : Pressable
{

    public PillButton(string text, int width = 200, int height = 34)
    {
        Text = text;
        Size = new Size(width, height);
        AccessibleName = text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8);
        using var b = new SolidBrush(Down ? Theme.Accent : Hover ? Theme.AccentHi : Theme.Accent);
        g.FillPath(b, path);
        if (ShowRing) { using var fp = new Pen(Theme.Text, 1.5f); g.DrawPath(fp, path); }
        TextRenderer.DrawText(g, Text, Theme.Head, ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Sidebar entry: icon glyph above a small label, accent bar when selected.
sealed class NavButton : Pressable
{
    readonly string glyph;
    bool selected;
    public bool Selected { get => selected; set { selected = value; Invalidate(); } }

    public NavButton(string glyph, string text)
    {
        this.glyph = glyph;
        Text = text;
        Size = new Size(76, 62);
        BackColor = Theme.Side;
        AccessibleName = text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (ShowRing) { using var fp = new Pen(Theme.AccentHi); g.DrawRectangle(fp, 6, 2, Width - 13, Height - 5); }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (selected || Hover)
        {
            using var path = Theme.Round(new RectangleF(8, 4, Width - 16, Height - 8), 8);
            using var b = new SolidBrush(selected ? Theme.Panel : Color.FromArgb(16, 22, 40));
            g.FillPath(b, path);
        }
        if (selected)
        {
            using var bar = Theme.Round(new RectangleF(2, 18, 4, Height - 36), 2);
            using var ab = new SolidBrush(Theme.AccentHi);
            g.FillPath(ab, bar);
        }
        var col = selected ? Theme.AccentHi : Hover ? Theme.Text : Theme.Dim;
        using var icon = new Font(Theme.IconFont, 15f);
        TextRenderer.DrawText(g, glyph, icon, new Rectangle(0, 8, Width, 28), col, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var small = new Font(Theme.Body.FontFamily, 7.5f, selected ? FontStyle.Bold : FontStyle.Regular);
        TextRenderer.DrawText(g, Text, small, new Rectangle(0, 37, Width, 18), selected ? Theme.Text : Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Round icon button for the player bar. Primary = filled accent circle.
sealed class IconButton : Pressable
{
    string glyph;
    public bool Primary { get; set; }
    public string Glyph { get => glyph; set { glyph = value; Invalidate(); } }

    public IconButton(string glyph, string tip, int size = 36)
    {
        this.glyph = glyph;
        Size = new Size(size, size);
        AccessibleName = tip;
        Tip = tip;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Side);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color fill = Primary ? (Down ? Theme.Accent : Hover ? Theme.AccentHi : Theme.Accent)
                             : (Down ? Theme.Input : Hover ? Theme.Panel : Color.Empty);
        if (!fill.IsEmpty) { using var b = new SolidBrush(fill); g.FillEllipse(b, 1, 1, Width - 3, Height - 3); }
        if (ShowRing) { using var fp = new Pen(Theme.AccentHi, 1.5f); g.DrawEllipse(fp, 1, 1, Width - 3, Height - 3); }
        using var f = new Font(Theme.IconFont, Primary ? 13f : 11f);
        TextRenderer.DrawText(g, glyph, f, ClientRectangle, Primary ? Color.White : Hover ? Theme.Text : Theme.Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Flat slider with the TrackBar members the app uses (Minimum, Maximum, Value, ValueChanged).
// With a Caption it draws its own label and value on one line above the track.
sealed class Slider : Control
{
    int min, max = 100, val;
    bool dragging, hover;
    string caption;
    public event EventHandler ValueChanged;
    public TickStyle TickStyle { get; set; }   // kept so old TrackBar initialisers still compile; not drawn
    public Func<int, string> Format { get; set; }
    public string Caption { get => caption; set { caption = value; AccessibleName = value; Height = value == null ? 26 : 44; Invalidate(); } }
    public int Minimum { get => min; set { min = value; Value = val; Invalidate(); } }
    public int Maximum { get => max; set { max = value; Value = val; Invalidate(); } }
    public int Value
    {
        get => val;
        set
        {
            int v = Math.Clamp(value, min, Math.Max(min, max));
            if (v == val) return;
            val = v;
            Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public string ValueText => Format?.Invoke(val) ?? val.ToString();

    public Slider()
    {
        Height = 26;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    const int Pad = 8;
    float Frac => max == min ? 0 : (val - min) / (float)(max - min);
    int TrackY => caption == null ? Height / 2 : Height - 12;

    void SetFromX(int x)
    {
        float f = Math.Clamp((x - Pad) / (float)Math.Max(1, Width - 2 * Pad), 0, 1);
        Value = min + (int)Math.Round(f * (max - min));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && (caption == null || e.Y >= TrackY - 12)) { dragging = true; Focus(); SetFromX(e.X); }
        else Focus();
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (dragging) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    // The wheel only moves a slider that has the focus; otherwise it scrolls the panel underneath.
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!Focused) { base.OnMouseWheel(e); return; }
        Value += Math.Sign(e.Delta) * Math.Max(1, (max - min) / 20);
        if (e is HandledMouseEventArgs h) h.Handled = true;
        base.OnMouseWheel(e);
    }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = Math.Max(1, (max - min) / 100), page = Math.Max(1, (max - min) / 10);
        switch (e.KeyCode)
        {
            case Keys.Left or Keys.Down: Value -= step; break;
            case Keys.Right or Keys.Up: Value += step; break;
            case Keys.PageDown: Value -= page; break;
            case Keys.PageUp: Value += page; break;
            case Keys.Home: Value = min; break;
            case Keys.End: Value = max; break;
        }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessible(this);

    sealed class SliderAccessible : ControlAccessibleObject
    {
        readonly Slider owner;
        public SliderAccessible(Slider s) : base(s) { owner = s; }
        public override string Value { get => owner.ValueText; set { if (int.TryParse(value, out int v)) owner.Value = v; } }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Panel);
        if (caption != null)
        {
            var vt = ValueText;
            int vw = TextRenderer.MeasureText(vt, Theme.Body).Width;
            TextRenderer.DrawText(g, caption, Theme.Body, new Rectangle(0, 0, Width - vw - 8, 20), Enabled ? Theme.Text : Theme.Off, Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, vt, Theme.Body, new Rectangle(Width - vw - 2, 0, vw + 2, 20), Theme.Dim, Theme.Mid | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cy = TrackY, w = Width - 2 * Pad, x = Pad + w * Frac;
        using (var track = Theme.Round(new RectangleF(Pad, cy - 2, w, 4), 2))
        using (var tb = new SolidBrush(Theme.Input)) g.FillPath(tb, track);
        if (x - Pad > 1)
        {
            using var filled = Theme.Round(new RectangleF(Pad, cy - 2, x - Pad, 4), 2);
            using var fb = new SolidBrush(Enabled ? Theme.AccentHi : Theme.Off);
            g.FillPath(fb, filled);
        }
        float r = hover || dragging || Focused ? 7.5f : 6.5f;
        using var knob = new SolidBrush(Enabled ? Color.White : Theme.Dim);
        g.FillEllipse(knob, x - r, cy - r, 2 * r, 2 * r);
        using var ring = new Pen(Focused && ShowFocusCues ? Theme.Text : Theme.Accent, 2f);
        g.DrawEllipse(ring, x - r, cy - r, 2 * r, 2 * r);
        if (Focused && ShowFocusCues) { using var halo = new Pen(Color.FromArgb(120, Theme.AccentHi), 2f); g.DrawEllipse(halo, x - r - 3, cy - r - 3, 2 * r + 6, 2 * r + 6); }
    }
}

// A thin line of the LEDs' real colours (left to right as placed on the canvas): the one bright thing in the chrome.
sealed class LedStrip : Control
{
    readonly Engine.LightEngine eng;
    Color[] cols = Array.Empty<Color>();

    public LedStrip(Engine.LightEngine engine)
    {
        eng = engine;
        BackColor = Theme.Side;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void RefreshFrame()
    {
        var list = new List<Color>();
        lock (eng.Sync)
            foreach (var d in eng.Devices.Where(d => d.Layout.Enabled).OrderBy(d => d.Layout.X))
                list.AddRange(d.Shown);
        cols = list.ToArray();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (cols.Length == 0 || eng.Paused) return;
        float w = Width / (float)cols.Length;
        for (int i = 0; i < cols.Length; i++)
        {
            using var b = new SolidBrush(cols[i]);
            g.FillRectangle(b, i * w, 0, w + 1, Height);
        }
    }
}
