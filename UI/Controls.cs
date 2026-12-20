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

// CheckedListBox without the Windows-blue selection: the selected row gets the Raised fill and a
// thin accent outline. CheckedListBox is owner-drawn inside,
// so the row is drawn by base with the Selected bit cleared and our colours.
sealed class ThemedCheckedList : CheckedListBox
{
    public ThemedCheckedList() { BorderStyle = BorderStyle.None; }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool sel = (e.State & DrawItemState.Selected) != 0;
        var state = e.State & ~(DrawItemState.Selected | DrawItemState.Focus);
        var args = new DrawItemEventArgs(e.Graphics, Font, e.Bounds, e.Index, state, Theme.Text, sel ? Theme.Hover : BackColor);
        base.OnDrawItem(args);
        if (sel)
        {
            using var p = new Pen(Theme.Accent);
            e.Graphics.DrawRectangle(p, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
        }
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
}

// Rounded accent button for a page's main action (same 8 px radius as the cards).
sealed class PillButton : Control
{
    bool hover, down;

    public PillButton(string text, int width = 200, int height = 34)
    {
        Text = text;
        Size = new Size(width, height);
        Cursor = Cursors.Hand;
        AccessibleName = text;
        AccessibleRole = AccessibleRole.PushButton;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); base.OnKeyDown(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override AccessibleObject CreateAccessibilityInstance() => new ClickableAccessible(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8);
        using var b = new SolidBrush(down ? Theme.Accent : hover ? Theme.AccentHi : Theme.Accent);
        g.FillPath(b, path);
        if (Focused && ShowFocusCues) { using var fp = new Pen(Theme.Text, 1.5f); g.DrawPath(fp, path); }
        TextRenderer.DrawText(g, Text, Theme.Head, ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Sidebar entry: icon glyph above a small label, accent bar when selected.
sealed class NavButton : Control
{
    readonly string glyph;
    bool hover, selected;
    public bool Selected { get => selected; set { selected = value; Invalidate(); } }

    public NavButton(string glyph, string text)
    {
        this.glyph = glyph;
        Text = text;
        Size = new Size(76, 62);
        Cursor = Cursors.Hand;
        BackColor = Theme.Side;
        AccessibleName = text;
        AccessibleRole = AccessibleRole.PushButton;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); base.OnKeyDown(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override AccessibleObject CreateAccessibilityInstance() => new ClickableAccessible(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (Focused && ShowFocusCues) { using var fp = new Pen(Theme.AccentHi); g.DrawRectangle(fp, 6, 2, Width - 13, Height - 5); }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (selected || hover)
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
        var col = selected ? Theme.AccentHi : hover ? Theme.Text : Theme.Dim;
        using var icon = new Font(Theme.IconFont, 15f);
        TextRenderer.DrawText(g, glyph, icon, new Rectangle(0, 8, Width, 28), col, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var small = new Font(Theme.Body.FontFamily, 7.5f, selected ? FontStyle.Bold : FontStyle.Regular);
        TextRenderer.DrawText(g, Text, small, new Rectangle(0, 37, Width, 18), selected ? Theme.Text : Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Round icon button for the player bar. Primary = filled accent circle.
sealed class IconButton : Control
{
    string glyph;
    bool hover, down;
    public bool Primary { get; set; }
    public string Glyph { get => glyph; set { glyph = value; Invalidate(); } }

    public IconButton(string glyph, string tip, int size = 36)
    {
        this.glyph = glyph;
        Size = new Size(size, size);
        Cursor = Cursors.Hand;
        AccessibleName = tip;
        AccessibleRole = AccessibleRole.PushButton;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        new ToolTip().SetToolTip(this, tip);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); base.OnKeyDown(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override AccessibleObject CreateAccessibilityInstance() => new ClickableAccessible(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Side);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color fill = Primary ? (down ? Theme.Accent : hover ? Theme.AccentHi : Theme.Accent)
                             : (down ? Theme.Input : hover ? Theme.Panel : Color.Empty);
        if (!fill.IsEmpty) { using var b = new SolidBrush(fill); g.FillEllipse(b, 1, 1, Width - 3, Height - 3); }
        if (Focused && ShowFocusCues) { using var fp = new Pen(Theme.AccentHi, 1.5f); g.DrawEllipse(fp, 1, 1, Width - 3, Height - 3); }
        using var f = new Font(Theme.IconFont, Primary ? 13f : 11f);
        TextRenderer.DrawText(g, glyph, f, ClientRectangle, Primary ? Color.White : hover ? Theme.Text : Theme.Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// Flat slider with the TrackBar members the app uses (Minimum, Maximum, Value, ValueChanged).
sealed class Slider : Control
{
    int min, max = 100, val;
    bool dragging, hover;
    public event EventHandler ValueChanged;
    public TickStyle TickStyle { get; set; }   // kept so old TrackBar initialisers still compile; not drawn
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
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Slider()
    {
        Height = 26;
        Cursor = Cursors.Hand;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    const int Pad = 8;
    float Frac => max == min ? 0 : (val - min) / (float)(max - min);

    void SetFromX(int x)
    {
        float f = Math.Clamp((x - Pad) / (float)Math.Max(1, Width - 2 * Pad), 0, 1);
        Value = min + (int)Math.Round(f * (max - min));
    }

    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { dragging = true; Focus(); SetFromX(e.X); } base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (dragging) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseWheel(MouseEventArgs e) { Value += Math.Sign(e.Delta) * Math.Max(1, (max - min) / 20); base.OnMouseWheel(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = Math.Max(1, (max - min) / 100);
        if (e.KeyCode is Keys.Left or Keys.Down) Value -= step;
        else if (e.KeyCode is Keys.Right or Keys.Up) Value += step;
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cy = Height / 2f, w = Width - 2 * Pad, x = Pad + w * Frac;
        using (var track = Theme.Round(new RectangleF(Pad, cy - 2, w, 4), 2))
        using (var tb = new SolidBrush(Theme.Input)) g.FillPath(tb, track);
        if (x - Pad > 1)
        {
            using var filled = Theme.Round(new RectangleF(Pad, cy - 2, x - Pad, 4), 2);
            using var fb = new SolidBrush(Theme.AccentHi);
            g.FillPath(fb, filled);
        }
        float r = hover || dragging || Focused ? 7.5f : 6.5f;
        using var knob = new SolidBrush(Color.White);
        g.FillEllipse(knob, x - r, cy - r, 2 * r, 2 * r);
        using var ring = new Pen(Theme.Accent, 2f);
        g.DrawEllipse(ring, x - r, cy - r, 2 * r, 2 * r);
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

// Lets screen readers and UI automation "press" an owner-drawn button.
sealed class ClickableAccessible : Control.ControlAccessibleObject
{
    readonly Control owner;
    public ClickableAccessible(Control c) : base(c) { owner = c; }
    public override string DefaultAction => "Press";
    public override void DoDefaultAction() => owner.GetType().GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(owner, new object[] { EventArgs.Empty });
}
