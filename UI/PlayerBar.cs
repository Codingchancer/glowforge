// Code-built controls; no designer serialization.
#pragma warning disable WFO1000
using System.Drawing.Drawing2D;

namespace GlowForge.UI;

// The player bar along the bottom, drawn as ONE control: the LED strip, the profile name and status line,
// previous / play / next, and the brightness slider. It used to be 12 controls; every one of them moved
// or resized at each step of a window drag (about 1 ms each), so this is what makes resizing smooth.
// Keyboard: Tab walks through the three buttons and the slider; Enter/Space presses, arrows move the slider.
sealed class PlayerBar : Control
{
    enum Part { None, Now, Prev, Play, Next, Bright }

    readonly Engine.LightEngine eng;
    readonly Slider bright;   // the brightness value lives here (not shown itself), so MainForm's code keeps using it
    Color[] cols = Array.Empty<Color>();
    string title = "", status = "", brightText = "", statusTip, brightTip;
    bool paused;
    Part hover, down, focus = Part.Prev;
    bool dragging;

    public event Action PrevClicked, PlayClicked, NextClicked, NowClicked;

    public PlayerBar(Engine.LightEngine engine, Slider brightness)
    {
        eng = engine;
        bright = brightness;
        bright.ValueChanged += (_, _) => { Invalidate(Rect(Part.Bright)); Notify(Part.Bright, AccessibleEvents.ValueChange); };
        BackColor = Theme.Side;
        Height = 82;
        TabStop = true;
        AccessibleName = "Player";
        AccessibleRole = AccessibleRole.Grouping;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
    }

    public string Title { get => title; set { if (title == value) return; title = value ?? ""; Invalidate(NowRect); } }
    public string Status { get => status; set { if (status == value) return; status = value ?? ""; Invalidate(NowRect); } }
    public string StatusTip { set { statusTip = value; if (hover == Part.Now) Theme.Tips.SetToolTip(this, TipFor(Part.Now)); } }
    public string BrightText { get => brightText; set { if (brightText == value) return; brightText = value ?? ""; Invalidate(Rect(Part.Bright)); } }
    public string BrightTip { set { brightTip = value; if (hover == Part.Bright) Theme.Tips.SetToolTip(this, TipFor(Part.Bright)); } }
    public bool Paused { get => paused; set { if (paused == value) return; paused = value; Invalidate(Rect(Part.Play)); Notify(Part.Play, AccessibleEvents.NameChange); } }

    // the LED colours, left to right as placed on the canvas; only the 3 px strip is repainted
    public void RefreshFrame()
    {
        var list = new List<Color>();
        lock (eng.Sync)
            foreach (var d in eng.Devices.Where(d => d.Layout.Enabled).OrderBy(d => d.Layout.X))
                list.AddRange(d.Shown);
        cols = list.ToArray();
        Invalidate(new Rectangle(0, 0, Width, Strip));
    }

    // ---------------- geometry (same places as the old docked layout) ----------------

    const int Strip = 3, PadX = 18, RowTop = Strip + 10, Inner = 82 - Strip - 20, GroupW = 144;
    int GroupX => PadX + (Width - 2 * PadX - GroupW) / 2;
    int RightEdge => Width - PadX;
    Rectangle NowRect => new(PadX, RowTop, Math.Max(0, GroupX - PadX - 12), Inner);
    Rectangle SliderRect => new(RightEdge - 47 - 170, RowTop + (Inner - 36) / 2, 170, 36);

    Rectangle Rect(Part p) => p switch
    {
        Part.Now => NowRect,
        Part.Prev => new(GroupX + 4, RowTop + 6 + (Inner - 46) / 2, 36, 36),
        Part.Play => new(GroupX + 50, RowTop + 2 + (Inner - 46) / 2, 44, 44),
        Part.Next => new(GroupX + 104, RowTop + 6 + (Inner - 46) / 2, 36, 36),
        Part.Bright => new(SliderRect.X - 31, SliderRect.Y, 31 + 170 + 47, 36),   // sun, slider and value: repainted together
        _ => Rectangle.Empty,
    };

    Part HitTest(Point pt)
    {
        foreach (var p in new[] { Part.Prev, Part.Play, Part.Next })
            if (Rect(p).Contains(pt)) return p;
        var s = SliderRect; s.Inflate(0, 4);
        if (s.Contains(pt)) return Part.Bright;
        return NowRect.Contains(pt) ? Part.Now : Part.None;   // only the name line is clickable; the status line shows its tip
    }

    bool Clickable(Part p, Point pt) => p is Part.Prev or Part.Play or Part.Next or Part.Bright || p == Part.Now && pt.Y < RowTop + 24;

    string TipFor(Part p) => p switch
    {
        Part.Prev => "Previous profile",
        Part.Play => "Pause or resume lighting (Ctrl+Alt+L)",
        Part.Next => "Next profile (Ctrl+Alt+P)",
        Part.Bright => brightTip ?? "Brightness (Ctrl+Alt+PgUp / PgDn)",
        Part.Now => statusTip,
        _ => null,
    };

    // ---------------- mouse ----------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragging) { SetFromX(e.X); return; }
        var p = HitTest(e.Location);
        Cursor = Clickable(p, e.Location) ? Cursors.Hand : Cursors.Default;
        if (p == hover) return;
        Invalidate(Rect(hover));
        hover = p;
        Invalidate(Rect(hover));
        Theme.Tips.SetToolTip(this, TipFor(p));
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        Invalidate(Rect(hover));
        hover = Part.None;
        if (!dragging) { Invalidate(Rect(down)); down = Part.None; }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }
        var p = HitTest(e.Location);
        if (p is Part.Prev or Part.Play or Part.Next or Part.Bright) { MoveFocus(p); Focus(); }
        if (p == Part.Bright) { dragging = true; SetFromX(e.X); }
        else if (Clickable(p, e.Location)) { down = p; Invalidate(Rect(p)); }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var was = down;
        down = Part.None;
        dragging = false;
        Invalidate(Rect(was));
        if (was != Part.None && HitTest(e.Location) == was) Press(was);
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (hover == Part.Bright || Focused && focus == Part.Bright)
        {
            bright.Value += Math.Sign(e.Delta) * 5;
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }
        base.OnMouseWheel(e);
    }

    void SetFromX(int x)
    {
        var s = SliderRect;
        float f = Math.Clamp((x - s.X - 8) / (float)Math.Max(1, s.Width - 16), 0, 1);
        bright.Value = bright.Minimum + (int)Math.Round(f * (bright.Maximum - bright.Minimum));
    }

    void Press(Part p)
    {
        switch (p)
        {
            case Part.Prev: PrevClicked?.Invoke(); break;
            case Part.Play: PlayClicked?.Invoke(); break;
            case Part.Next: NextClicked?.Invoke(); break;
            case Part.Now: NowClicked?.Invoke(); break;
        }
    }

    // ---------------- keyboard ----------------

    static readonly Part[] Stops = { Part.Prev, Part.Play, Part.Next, Part.Bright };

    void MoveFocus(Part p)
    {
        if (p == focus) return;
        Invalidate(Rect(focus));
        focus = p;
        Invalidate(Rect(focus));
        Notify(p, AccessibleEvents.Focus);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        // Tab walks the parts before leaving the bar
        if (Focused && (keyData & Keys.KeyCode) == Keys.Tab && (keyData & (Keys.Control | Keys.Alt)) == 0)
        {
            int i = Array.IndexOf(Stops, focus) + ((keyData & Keys.Shift) != 0 ? -1 : 1);
            if (i >= 0 && i < Stops.Length) { MoveFocus(Stops[i]); return true; }
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override bool IsInputKey(Keys k) => focus == Part.Bright && k is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (focus == Part.Bright)
        {
            switch (e.KeyCode)
            {
                case Keys.Left or Keys.Down: bright.Value -= 1; break;
                case Keys.Right or Keys.Up: bright.Value += 1; break;
                case Keys.PageDown: bright.Value -= 10; break;
                case Keys.PageUp: bright.Value += 10; break;
                case Keys.Home: bright.Value = bright.Minimum; break;
                case Keys.End: bright.Value = bright.Maximum; break;
            }
        }
        else if (e.KeyCode is Keys.Enter or Keys.Space && e.Modifiers == Keys.None) { e.SuppressKeyPress = true; Press(focus); }
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(Rect(focus)); Notify(focus, AccessibleEvents.Focus); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(Rect(focus)); base.OnLostFocus(e); }

    bool Ring(Part p) => Focused && ShowFocusCues && focus == p;

    // ---------------- paint ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var clip = e.ClipRectangle;

        if (clip.Top < Strip && cols.Length > 0 && !eng.Paused)
        {
            float w = Width / (float)cols.Length;
            using var b = new SolidBrush(Color.Black);
            for (int i = 0; i < cols.Length; i++) { b.Color = cols[i]; g.FillRectangle(b, i * w, 0, w + 1, Strip); }
        }

        var n = NowRect;
        if (clip.IntersectsWith(n) && n.Width > 0)
        {
            TextRenderer.DrawText(g, title, Theme.Big, new Rectangle(n.X, n.Y, n.Width, 24), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, status, Theme.Body, new Rectangle(n.X, n.Y + 24, n.Width, 20), Theme.Dim,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawButton(g, clip, Part.Prev, "\uE892", false);
        DrawButton(g, clip, Part.Play, paused ? "\uE768" : "\uE769", true);
        DrawButton(g, clip, Part.Next, "\uE893", false);

        var br = Rect(Part.Bright);
        if (clip.IntersectsWith(br)) DrawBrightness(g);
    }

    void DrawButton(Graphics g, Rectangle clip, Part p, string glyph, bool primary)
    {
        var r = Rect(p);
        if (!clip.IntersectsWith(r)) return;
        bool hot = hover == p, press = down == p;
        Color fill = primary ? (press ? Theme.Accent : hot ? Theme.AccentHi : Theme.Accent)
                             : (press ? Theme.Input : hot ? Theme.Panel : Color.Empty);
        if (!fill.IsEmpty) { using var b = new SolidBrush(fill); g.FillEllipse(b, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3); }
        if (Ring(p)) { using var fp = new Pen(Theme.AccentHi, 1.5f); g.DrawEllipse(fp, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3); }
        TextRenderer.DrawText(g, glyph, primary ? IconBig : IconMid, r, primary ? Color.White : hot ? Theme.Text : Theme.Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    static readonly Font IconBig = new(Theme.IconFont, 13f), IconMid = new(Theme.IconFont, 11f), Sun = new(Theme.IconFont, 12f);

    void DrawBrightness(Graphics g)
    {
        var s = SliderRect;
        TextRenderer.DrawText(g, "\uE706", Sun, new Rectangle(s.X - 31, s.Y, 28, s.Height), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, brightText, Theme.Body, new Rectangle(s.Right + 3, s.Y, 44, s.Height), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        const int pad = 8;
        int min = bright.Minimum, max = bright.Maximum;
        float frac = max == min ? 0 : (bright.Value - min) / (float)(max - min);
        float cy = s.Y + s.Height / 2f, w = s.Width - 2 * pad, x = s.X + pad + w * frac;
        using (var track = Theme.Round(new RectangleF(s.X + pad, cy - 2, w, 4), 2))
        using (var tb = new SolidBrush(Theme.Input)) g.FillPath(tb, track);
        if (x - s.X - pad > 1)
        {
            using var filled = Theme.Round(new RectangleF(s.X + pad, cy - 2, x - s.X - pad, 4), 2);
            using var fb = new SolidBrush(Theme.AccentHi);
            g.FillPath(fb, filled);
        }
        bool ring = Ring(Part.Bright);
        float r = hover == Part.Bright || dragging || ring ? 7.5f : 6.5f;
        using var knob = new SolidBrush(Color.White);
        g.FillEllipse(knob, x - r, cy - r, 2 * r, 2 * r);
        using var edge = new Pen(ring ? Theme.Text : Theme.Accent, 2f);
        g.DrawEllipse(edge, x - r, cy - r, 2 * r, 2 * r);
        if (ring) { using var halo = new Pen(Color.FromArgb(120, Theme.AccentHi), 2f); g.DrawEllipse(halo, x - r - 3, cy - r - 3, 2 * r + 6, 2 * r + 6); }
    }

    // ---------------- screen readers: each part is its own element ----------------

    void Notify(Part p, AccessibleEvents ev) { if (IsHandleCreated) AccessibilityNotifyClients(ev, Array.IndexOf(Parts, p)); }

    static readonly Part[] Parts = { Part.Now, Part.Prev, Part.Play, Part.Next, Part.Bright };

    protected override AccessibleObject CreateAccessibilityInstance() => new BarAccessible(this);

    sealed class BarAccessible : ControlAccessibleObject
    {
        readonly PlayerBar bar;
        public BarAccessible(PlayerBar b) : base(b) { bar = b; }
        public override int GetChildCount() => Parts.Length;
        public override AccessibleObject GetChild(int i) => i >= 0 && i < Parts.Length ? new PartAccessible(bar, Parts[i], this) : null;
        public override AccessibleObject GetFocused() => bar.Focused ? GetChild(Array.IndexOf(Parts, bar.focus)) : null;
    }

    sealed class PartAccessible : AccessibleObject
    {
        readonly PlayerBar bar; readonly Part part; readonly AccessibleObject parent;
        public PartAccessible(PlayerBar b, Part p, AccessibleObject owner) { bar = b; part = p; parent = owner; }
        public override AccessibleObject Parent => parent;
        public override string Name
        {
            get => part switch
            {
                Part.Now => bar.title,
                Part.Prev => "Previous profile",
                Part.Play => bar.paused ? "Resume lighting" : "Pause lighting",
                Part.Next => "Next profile",
                _ => "Brightness",
            };
            set { }
        }
        public override string Description => part == Part.Now ? bar.status : null;
        public override AccessibleRole Role => part switch { Part.Bright => AccessibleRole.Slider, Part.Now => AccessibleRole.Link, _ => AccessibleRole.PushButton };
        public override string Value
        {
            get => part == Part.Bright ? bar.bright.Value + "%" : null;
            set { if (part == Part.Bright && int.TryParse(value?.TrimEnd('%'), out int v)) bar.bright.Value = v; }
        }
        public override AccessibleStates State => AccessibleStates.Focusable | (bar.Focused && bar.focus == part ? AccessibleStates.Focused : 0);
        public override Rectangle Bounds => bar.RectangleToScreen(part == Part.Bright ? bar.SliderRect : bar.Rect(part));
        public override string DefaultAction => part switch { Part.Bright => null, Part.Now => "Show the Lighting page", _ => "Press" };
        // pressed after the call returns, like Pressable: a press that opens a dialog must not run inside it
        public override void DoDefaultAction() { if (part != Part.Bright) bar.BeginInvoke(() => bar.Press(part)); }
    }
}
