// Code-built controls; no designer serialization.
#pragma warning disable WFO1000
using System.Drawing.Drawing2D;

namespace GlowForge.UI;

// Base for everything that is clicked: hover/pressed state, Enter and Space, focus, screen readers.
abstract class Pressable : Control
{
    protected bool Hover, Down;
    string tip;
    public string Tip { get => tip; set { tip = value; Theme.Tips.SetToolTip(this, value); } }

    protected Pressable()
    {
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);   // a fast second click is a second press
    }

    public virtual void Press() { if (Enabled) OnClick(EventArgs.Empty); }

    protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover = Down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space && e.Modifiers == Keys.None) { e.SuppressKeyPress = true; Press(); }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override AccessibleObject CreateAccessibilityInstance() => new PressAccessible(this);
    protected override void Dispose(bool disposing) { if (disposing && tip != null) Theme.Tips.SetToolTip(this, null); base.Dispose(disposing); }

    protected bool ShowRing => Focused && ShowFocusCues;
    protected Color Behind => Parent?.BackColor ?? Theme.Bg;
    protected virtual AccessibleStates ExtraState => 0;

    protected sealed class PressAccessible : ControlAccessibleObject
    {
        readonly Pressable owner;
        public PressAccessible(Pressable p) : base(p) { owner = p; }
        public override string DefaultAction => "Press";
        // Pressed after the accessibility call has returned: a button that opens a dialog can't start its own
        // message loop inside that call, and an exception would vanish in it. This way both behave as a real click.
        public override void DoDefaultAction()
        {
            if (owner.IsHandleCreated) owner.BeginInvoke(owner.Press);
            else owner.Press();
        }
        public override AccessibleStates State => base.State | owner.ExtraState;
    }
}

enum BtnKind { Normal, Primary, Danger, Quiet }

// Standard text button. Danger stays quiet (rose text, no fill) until pointed at; Quiet has no fill until pointed at.
sealed class FlatBtn : Pressable, IButtonControl
{
    public BtnKind Kind { get; set; }
    string glyph;
    public string Glyph { get => glyph; set { glyph = value; Invalidate(); } }
    public DialogResult DialogResult { get; set; }
    bool on;
    // for buttons that switch something on and off
    public bool On { get => on; set { on = value; Invalidate(); } }

    public FlatBtn(string text, Action click = null, BtnKind kind = BtnKind.Normal, string glyph = null)
    {
        Kind = kind;
        this.glyph = glyph;
        Text = text;
        AccessibleName = text;
        Height = 28;
        Fit();
        Margin = new Padding(0, 0, 6, 0);
        if (click != null) Click += (_, _) => click();
    }

    public void Fit() => Width = (Text.Length > 0 ? TextRenderer.MeasureText(Text, Theme.Body).Width + 20 : 28) + (glyph != null && Text.Length > 0 ? 18 : 0);

    public void NotifyDefault(bool value) { }
    public void PerformClick() => Press();
    protected override AccessibleStates ExtraState => on ? AccessibleStates.Pressed : 0;

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (DialogResult != DialogResult.None && FindForm() is Form f) f.DialogResult = DialogResult;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool hot = Hover && Enabled, press = Down && Enabled;
        var (fill, text) = Kind switch
        {
            BtnKind.Primary => (press ? Theme.Accent : hot ? Theme.AccentPress : Theme.Accent, Color.White),
            BtnKind.Danger => (press || hot ? Theme.RoseFill : Color.Empty, hot ? Theme.Text : Theme.Rose),
            BtnKind.Quiet => (press ? Theme.Accent : hot || on ? Theme.Hover : Color.Empty, hot || on ? Theme.Text : Theme.Dim),
            _ => (press ? Theme.Accent : hot || on ? Theme.Hover : Theme.Input, Theme.Text),
        };
        if (!Enabled) { text = Theme.Off; if (Kind == BtnKind.Primary) fill = Theme.Input; }
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6);
        if (!fill.IsEmpty) { using var b = new SolidBrush(fill); g.FillPath(b, path); }
        if (Kind == BtnKind.Danger && !hot && !press) { using var dp = new Pen(Color.FromArgb(90, Theme.Rose)); g.DrawPath(dp, path); }
        if (on) { using var op = new Pen(Theme.AccentHi); g.DrawPath(op, path); }
        if (ShowRing) { using var fp = new Pen(Theme.Text, 1.6f); using var inner = Theme.Round(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), 5); g.DrawPath(fp, inner); }
        if (glyph != null)
        {
            int tw = Text.Length == 0 ? 0 : TextRenderer.MeasureText(Text, Theme.Body).Width;
            int x = (Width - tw - (tw > 0 ? 18 : 16)) / 2;
            TextRenderer.DrawText(g, glyph, Theme.IconSmall, new Rectangle(x, 0, 16, Height), text, Theme.Mid | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            if (tw > 0) TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(x + 18, 0, tw + 4, Height), text, Theme.Mid | TextFormatFlags.NoPadding);
        }
        else TextRenderer.DrawText(g, Text, Theme.Body, ClientRectangle, text, Theme.Mid | TextFormatFlags.HorizontalCenter);
    }
}

// Check box in the theme's colours (the Windows one is bright blue).
sealed class Check : Pressable
{
    bool on;
    public event EventHandler CheckedChanged;
    public bool Checked { get => on; set { if (on == value) return; on = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }

    public Check(string text) { Text = AccessibleName = text; AccessibleRole = AccessibleRole.CheckButton; Height = 28; Width = 200; }
    protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }
    protected override AccessibleStates ExtraState => on ? AccessibleStates.Checked : 0;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Behind);
        DrawBox(g, new Rectangle(1, (Height - 16) / 2, 16, 16), on, Hover);
        var r = new Rectangle(24, 0, Width - 24, Height);
        TextRenderer.DrawText(g, Text, Theme.Body, r, Enabled ? Theme.Text : Theme.Off, Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        if (ShowRing) { using var fp = new Pen(Theme.AccentHi); g.DrawRectangle(fp, 0, 1, Width - 1, Height - 3); }
    }

    public static void DrawBox(Graphics g, Rectangle r, bool on, bool hover)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 4);
        using var fill = new SolidBrush(on ? Theme.Accent : Theme.Side);
        g.FillPath(fill, path);
        using var edge = new Pen(on ? Theme.AccentHi : hover ? Theme.Dim : Theme.Edge);
        g.DrawPath(edge, path);
        if (!on) return;
        using var tick = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(tick, new[] { new PointF(r.X + 4, r.Y + 8.3f), new PointF(r.X + 6.8f, r.Y + 11), new PointF(r.X + 12, r.Y + 5.2f) });
    }
}

// Drop-down list. Same members the app used on ComboBox; the open list is a themed menu.
sealed class Picker : Pressable
{
    readonly List<object> items = new();
    int index = -1;
    long closedAt;
    string typed = "";
    long typedAt;
    public event EventHandler SelectedIndexChanged;
    public List<object> Items => items;

    public Picker(string name) { Height = 28; AccessibleName = name; AccessibleRole = AccessibleRole.ComboBox; }

    public int SelectedIndex
    {
        get => index;
        set
        {
            int v = value >= 0 && value < items.Count ? value : -1;
            Invalidate();
            if (v == index) return;
            index = v;
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public object SelectedItem { get => index >= 0 && index < items.Count ? items[index] : null; set => SelectedIndex = items.IndexOf(value); }

    protected override void OnClick(EventArgs e) { Open(); base.OnClick(e); }

    void Open()
    {
        if (!Enabled || items.Count == 0 || Environment.TickCount64 - closedAt < 250) return;   // the click that closed the list must not open it again
        var m = Theme.Menu();
        for (int i = 0; i < items.Count; i++)
        {
            int k = i;
            m.Items.Add(new ToolStripMenuItem(items[i].ToString().Replace("&", "&&"), null, (_, _) => SelectedIndex = k) { Checked = i == index });
        }
        m.MinimumSize = new Size(Width, 0);
        m.MaximumSize = new Size(0, 440);
        m.Closed += (_, _) => { closedAt = Environment.TickCount64; BeginInvoke(m.Dispose); };
        m.Show(this, new Point(0, Height + 2));
        if (index >= 0) m.Items[index].Select();
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F4 || e.Alt && e.KeyCode == Keys.Down) Open();
        else if (e.KeyCode == Keys.Up && index > 0) SelectedIndex = index - 1;
        else if (e.KeyCode == Keys.Down && index < items.Count - 1) SelectedIndex = index + 1;
        base.OnKeyDown(e);
    }
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar) && e.KeyChar != ' ')
        {
            typed = Environment.TickCount64 - typedAt > 900 ? e.KeyChar.ToString() : typed + e.KeyChar;
            typedAt = Environment.TickCount64;
            int hit = items.FindIndex(i => i.ToString().StartsWith(typed, StringComparison.CurrentCultureIgnoreCase));
            if (hit >= 0) SelectedIndex = hit;
        }
        base.OnKeyPress(e);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new PickerAccessible(this);
    sealed class PickerAccessible : ControlAccessibleObject
    {
        readonly Picker owner;
        public PickerAccessible(Picker p) : base(p) { owner = p; }
        public override string Value { get => owner.SelectedItem?.ToString(); set => owner.SelectedItem = owner.items.FirstOrDefault(i => i.ToString() == value); }
        public override string DefaultAction => "Open";
        public override void DoDefaultAction() => owner.Open();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6);
        using var b = new SolidBrush(Hover && Enabled ? Theme.Hover : Theme.Input);
        g.FillPath(b, path);
        using var edge = new Pen(ShowRing ? Theme.Text : Theme.Edge, ShowRing ? 1.6f : 1);
        g.DrawPath(edge, path);
        TextRenderer.DrawText(g, SelectedItem?.ToString() ?? "", Theme.Body, new Rectangle(9, 0, Width - 34, Height), Enabled ? Theme.Text : Theme.Off, Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "\uE70D", Theme.IconTiny, new Rectangle(Width - 26, 0, 18, Height), Theme.Dim, Theme.Mid | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
    }
}

// Text box in a rounded frame that lights up when focused.
sealed class Field : Control
{
    public readonly TextBox Box = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Input, ForeColor = Theme.Text };

    public Field(string placeholder = "", string name = null)
    {
        Box.PlaceholderText = placeholder;
        Box.AccessibleName = name ?? placeholder;
        Height = 28;
        TabStop = false;
        Cursor = Cursors.IBeam;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Controls.Add(Box);
    }

    protected override void OnMouseDown(MouseEventArgs e) => Box.Focus();
    protected override void OnLayout(LayoutEventArgs e) { Box.SetBounds(9, (Height - Box.Height) / 2, Math.Max(10, Width - 18), Box.Height); base.OnLayout(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6);
        using var b = new SolidBrush(Theme.Input);
        g.FillPath(b, path);
        using var edge = new Pen(Box.Focused ? Theme.AccentHi : Theme.Edge, Box.Focused ? 1.6f : 1);
        g.DrawPath(edge, path);
    }
}

// Moves several child controls in ONE Windows call (DeferWindowPos). Moving them one by one costs about
// 1 ms each per step of a window drag; batched it's about a third of that.
static class Batch
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr BeginDeferWindowPos(int n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr DeferWindowPos(IntPtr d, IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EndDeferWindowPos(IntPtr d);

    public static void SetBounds(Control parent, List<(Control c, Rectangle r)> moves)
    {
        moves.RemoveAll(m => m.c.Bounds == m.r);
        if (moves.Count == 0) return;
        if (moves.Count == 1 || moves.Any(m => !m.c.IsHandleCreated))
        {
            foreach (var (c, r) in moves) c.SetBounds(r.X, r.Y, r.Width, r.Height);
            return;
        }
        var dw = BeginDeferWindowPos(moves.Count);
        foreach (var (c, r) in moves)
            if (dw != IntPtr.Zero) dw = DeferWindowPos(dw, c.Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x0004 | 0x0010);   // NOZORDER | NOACTIVATE
        if (dw == IntPtr.Zero) { foreach (var (c, r) in moves) c.SetBounds(r.X, r.Y, r.Width, r.Height); return; }
        // each child reports its new bounds back (WM_WINDOWPOSCHANGED) and lays itself out; the parent mustn't
        // start its own layout again from those reports
        parent.SuspendLayout();
        try { EndDeferWindowPos(dw); }
        finally { parent.ResumeLayout(false); }
        // a child that sized itself on the way (wrapping text, a stack that grew) needs the others placed again, once
        if (moves.Any(m => m.c.Size != m.r.Size) && again.Add(parent))
        {
            try { parent.PerformLayout(); }
            finally { again.Remove(parent); }
        }
    }

    static readonly HashSet<Control> again = new();
}

// WinForms docking (Top/Bottom/Left/Right/Fill, last added docks first) with the moves batched.
// Containers with any undocked child use the normal layout, so anchors keep working.
sealed class BatchDock : System.Windows.Forms.Layout.LayoutEngine
{
    public static readonly BatchDock Instance = new();
    static readonly System.Windows.Forms.Layout.LayoutEngine Normal = new Panel().LayoutEngine;

    public override bool Layout(object container, LayoutEventArgs e)
    {
        var p = (Control)container;
        var kids = p.Controls;
        for (int i = 0; i < kids.Count; i++)
            if (kids[i].Dock == DockStyle.None && kids[i].Visible) return Normal.Layout(container, e);
        var r = p.DisplayRectangle;
        var moves = new List<(Control, Rectangle)>(kids.Count);
        for (int i = kids.Count - 1; i >= 0; i--)
        {
            var c = kids[i];
            if (!c.Visible) continue;
            int h = c.AutoSize && c.Dock is DockStyle.Top or DockStyle.Bottom ? c.GetPreferredSize(new Size(r.Width, 1)).Height : c.Height;
            int w = c.AutoSize && c.Dock is DockStyle.Left or DockStyle.Right ? c.GetPreferredSize(new Size(1, r.Height)).Width : c.Width;
            Rectangle b;
            switch (c.Dock)
            {
                case DockStyle.Top: b = new(r.X, r.Y, r.Width, h); r.Y += h; r.Height -= h; break;
                case DockStyle.Bottom: b = new(r.X, r.Bottom - h, r.Width, h); r.Height -= h; break;
                case DockStyle.Left: b = new(r.X, r.Y, w, r.Height); r.X += w; r.Width -= w; break;
                case DockStyle.Right: b = new(r.Right - w, r.Y, w, r.Height); r.Width -= w; break;
                default: b = r; break;
            }
            if (b.Width < 0) b.Width = 0;
            if (b.Height < 0) b.Height = 0;
            if (r.Width < 0) r.Width = 0;
            if (r.Height < 0) r.Height = 0;
            // mid-drag, a text label that would only get wider or narrower keeps its size: its background is the
            // panel's own colour, so nothing shows; it is sized (and its text re-wrapped) once the drag ends
            if (LiveResize.Active && c.GetType() == typeof(Label) && c.BackColor == p.BackColor
                && b.Location == c.Location && b.Height == c.Height && b.Width != c.Width)
            {
                if (stale.Add(p) && stale.Count == 1) LiveResize.Ended += Catch;
                continue;
            }
            moves.Add((c, b));
        }
        Batch.SetBounds(p, moves);
        return p.AutoSize;
    }

    static readonly HashSet<Control> stale = new();

    static void Catch()
    {
        LiveResize.Ended -= Catch;
        var list = stale.ToList();
        stale.Clear();
        foreach (var p in list) if (!p.IsDisposed) p.PerformLayout();
    }
}

// A row of controls left to right, centred vertically, each at its own size; Fill takes the width the others leave.
// Replaces a TableLayoutPanel of AutoSize columns, which measured every control again at each step of a window drag.
sealed class HRow : Panel
{
    public Control Fill { get; set; }
    // without a Fill: this control and the ones after it sit at the right end (an empty gap in between)
    public Control RightFrom { get; set; }

    protected override void OnLayout(LayoutEventArgs e)
    {
        var r = DisplayRectangle;
        int x = r.X;
        var moves = new List<(Control, Rectangle)>();
        // what comes after Fill keeps its own width, so Fill gets what the others leave
        int after = 0;
        bool past = false;
        foreach (Control c in Controls)
        {
            if (c == RightFrom) past = true;
            if (past && c.Visible) after += c.Width + c.Margin.Horizontal;
            if (c == Fill) past = true;
        }
        foreach (Control c in Controls)
        {
            if (!c.Visible) continue;
            if (c == RightFrom) x = Math.Max(x, r.Right - after);
            x += c.Margin.Left;
            var b = c == Fill
                ? new Rectangle(x, r.Y, Math.Max(0, r.Right - x - c.Margin.Right - after), r.Height)
                : new Rectangle(x, r.Y + c.Margin.Top + (r.Height - c.Margin.Vertical - c.Height) / 2, c.Width, c.Height);
            moves.Add((c, b));
            x += b.Width + c.Margin.Right;
        }
        Batch.SetBounds(this, moves);
    }
}

// A Panel whose docked children move together (see BatchDock).
class DockPanel : Panel
{
    // A panel that sizes itself to its content (AutoSize, e.g. the fan cards) keeps the normal engine: only that
    // one can tell WinForms its content size (the hook is internal), BatchDock would report an empty panel.
    public override System.Windows.Forms.Layout.LayoutEngine LayoutEngine => AutoSize ? base.LayoutEngine : BatchDock.Instance;
}

// Text drawn in one batch on the raw device context. TextRenderer on a Graphics hands the GDI+ state over to GDI
// and back at every call (~40 µs); a table with ~90 texts spent most of its paint on that. Queue the texts with
// Add while drawing shapes with the Graphics, then Flush once at the end (texts end up on top).
sealed class TextBatch
{
    readonly List<(string s, Font f, Rectangle r, Color c, TextFormatFlags fl)> items = new();
    public void Add(string s, Font f, Rectangle r, Color c, TextFormatFlags fl) => items.Add((s, f, r, c, fl));

    public void Flush(Graphics g)
    {
        if (items.Count == 0) return;
        // the double buffer draws through a translation; the raw context doesn't know it, so it's applied here
        using var m = g.Transform;
        int dx = (int)m.OffsetX, dy = (int)m.OffsetY;
        var dc = new Hdc(g.GetHdc());
        try
        {
            foreach (var (s, f, r, c, fl) in items)
                TextRenderer.DrawText(dc, s, f, new Rectangle(r.X + dx, r.Y + dy, r.Width, r.Height), c, fl);
        }
        finally { g.ReleaseHdc(dc.Handle); items.Clear(); }
    }

    sealed class Hdc : IDeviceContext
    {
        public readonly IntPtr Handle;
        public Hdc(IntPtr h) => Handle = h;
        public IntPtr GetHdc() => Handle;
        public void ReleaseHdc() { }
        public void Dispose() { }
    }
}

// True while the user drags the window's edge (MainForm sets it). Pages with costly layouts keep their
// arrangement during the drag and redo it once, on Ended, instead of at every pixel.
static class LiveResize
{
    public static bool Active { get; private set; }
    public static event Action Started, Ended;
    public static void Begin() { Active = true; Started?.Invoke(); }
    public static void End() { Active = false; Ended?.Invoke(); }
}

// A number in the same rounded box as Field, with up/down chevrons on the right. Drop-in for the
// NumericUpDown members the app uses: Minimum, Maximum, Value, DecimalPlaces, Increment, ValueChanged.
// Typing is applied on Enter or when the box loses focus; arrow keys, the chevrons and (while focused) the wheel step it.
sealed class NumBox : Control
{
    public readonly TextBox Box = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Input, ForeColor = Theme.Text };
    decimal min, max = 100, val;
    int dec;
    int hot;            // chevron under the mouse: 1 up, -1 down, 0 none
    readonly System.Windows.Forms.Timer repeat = new();
    int held;
    const int Arrows = 18;
    public decimal Increment { get; set; } = 1;
    public event EventHandler ValueChanged;

    public NumBox()
    {
        Height = 26;
        Width = 60;
        TabStop = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => { Commit(); Invalidate(); };
        Box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Up) { Commit(); Step(1); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { Commit(); Step(-1); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter) { Commit(); Box.SelectAll(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) { ShowValue(); Box.SelectAll(); e.Handled = e.SuppressKeyPress = true; }
        };
        Box.MouseWheel += (_, e) =>
        {
            if (!Box.Focused) return;
            Commit();
            Step(Math.Sign(e.Delta));
            if (e is HandledMouseEventArgs h) h.Handled = true;
        };
        repeat.Tick += (_, _) => { repeat.Interval = 60; Step(held); };
        Controls.Add(Box);
        ShowValue();
    }

    public decimal Minimum { get => min; set { min = value; if (max < min) max = min; Value = val; } }
    public decimal Maximum { get => max; set { max = value; if (min > max) min = max; Value = val; } }
    public int DecimalPlaces { get => dec; set { dec = Math.Clamp(value, 0, 6); Value = val; ShowValue(); } }
    public decimal Value
    {
        get => val;
        set
        {
            var v = Math.Round(Math.Clamp(value, min, max), dec);
            bool changed = v != val;
            val = v;
            ShowValue();
            if (changed) ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    void ShowValue() => Box.Text = val.ToString("F" + dec, System.Globalization.CultureInfo.CurrentCulture);

    void Commit()
    {
        var t = Box.Text.Trim().TrimEnd('%');
        if (decimal.TryParse(t, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out var v)
            || decimal.TryParse(t, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out v))
            Value = v;
        else ShowValue();
    }

    void Step(int dir) { if (dir != 0 && Enabled) Value = val + dir * Increment; }

    int ArrowAt(Point p) => p.X < Width - Arrows - 2 ? 0 : p.Y < Height / 2 ? 1 : -1;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int a = ArrowAt(e.Location);
        Box.Focus();
        if (a == 0 || e.Button != MouseButtons.Left) return;
        Commit();
        held = a;
        Step(a);
        repeat.Interval = 400;
        repeat.Start();
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); repeat.Stop(); held = 0; }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int a = ArrowAt(e.Location); if (a != hot) { hot = a; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); repeat.Stop(); held = 0; if (hot != 0) { hot = 0; Invalidate(); } }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Box.Enabled = Enabled; Box.ForeColor = Enabled ? Theme.Text : Theme.Off; Invalidate(); }
    protected override void Dispose(bool disposing) { if (disposing) repeat.Dispose(); base.Dispose(disposing); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        Box.SetBounds(8, (Height - Box.Height) / 2, Math.Max(10, Width - 8 - Arrows - 4), Box.Height);
        base.OnLayout(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6);
        using var b = new SolidBrush(Theme.Input);
        g.FillPath(b, path);
        using var edge = new Pen(Box.Focused ? Theme.AccentHi : Theme.Edge, Box.Focused ? 1.6f : 1);
        g.DrawPath(edge, path);
        int x = Width - Arrows - 2, half = Height / 2;
        var up = new Rectangle(x, 1, Arrows, half - 1);
        var down = new Rectangle(x, half, Arrows, Height - half - 1);
        Color Ink(int a) => !Enabled ? Theme.Off : hot == a ? Theme.Text : Theme.Dim;
        const TextFormatFlags f = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, "\uE70E", Theme.IconTiny, up, Ink(1), f);     // chevron up
        TextRenderer.DrawText(g, "\uE70D", Theme.IconTiny, down, Ink(-1), f);  // chevron down
    }
}

// Children one below the other, full width, in the order they were added; as tall as its contents.
class Stack : Panel
{
    readonly HashSet<Control> hidden = new();

    public Stack()
    {
        BackColor = Theme.Panel;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    // Control.Visible also reads false while the whole page is hidden, so what is meant to show is kept here
    public void Show(Control c, bool show)
    {
        if (show ? !hidden.Remove(c) : !hidden.Add(c)) return;
        c.Visible = show;
        PerformLayout();
    }

    protected override void OnControlRemoved(ControlEventArgs e) { hidden.Remove(e.Control); base.OnControlRemoved(e); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int y = Padding.Top, w = Width - Padding.Horizontal;
        var moves = new List<(Control, Rectangle)>();
        foreach (Control c in Controls)
        {
            if (hidden.Contains(c)) continue;
            y += c.Margin.Top;
            moves.Add((c, new Rectangle(Padding.Left + c.Margin.Left, y, Math.Max(1, w - c.Margin.Horizontal), c.Height)));
            y += c.Height + c.Margin.Bottom;
        }
        Batch.SetBounds(this, moves);
        y += Padding.Bottom;
        if (Height != y && Dock == DockStyle.None) Height = y;
    }
}

// Scrolls one content control. The thin bar is drawn by the panel itself in its right gutter (not a child
// control, so nothing extra moves while the window is resized). The content sets its own height.
sealed class ScrollPanel : Panel
{
    public const int Gutter = 12;
    public Control Content { get; }
    int offset;
    bool barHover;
    int grab = -1;
    public event Action Scrolled;

    public ScrollPanel(Control content)
    {
        Content = content;
        BackColor = content.BackColor;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        TabStop = false;
        Controls.Add(content);
        content.SizeChanged += (_, _) => Place();
        Hook(content);
    }

    public int Offset { get => offset; set { offset = value; Place(); } }
    public Rectangle View => new(0, offset, Math.Max(0, Width - Gutter), Height);

    // tabbing to a control that's scrolled out of sight brings it into view
    void Hook(Control c)
    {
        c.GotFocus += (_, _) => { if (c != Content) Reveal(Content.RectangleToClient(c.RectangleToScreen(c.ClientRectangle))); };
        c.ControlAdded += (_, e) => Hook(e.Control);
        foreach (Control k in c.Controls) Hook(k);
    }

    public void Reveal(Rectangle r)
    {
        if (r.Height > Height) return;
        if (r.Top < offset) Offset = r.Top - 6;
        else if (r.Bottom > offset + Height) Offset = r.Bottom - Height + 6;
    }

    bool placing;
    int lastOffset = -1;
    void Place()
    {
        if (placing) return;
        placing = true;
        int w = Math.Max(10, Width - Gutter);
        offset = Math.Clamp(offset, 0, Math.Max(0, Content.Height - Height));
        if (Content.Width != w || Content.Top != -offset) Content.SetBounds(0, -offset, w, Content.Height);
        Invalidate(BarRect);
        placing = false;
        // only a real scroll is news (a resize that keeps the offset made listeners repaint everything)
        if (offset != lastOffset) { lastOffset = offset; Scrolled?.Invoke(); }
    }

    protected override void OnLayout(LayoutEventArgs e) { Place(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Content.Height > Height)
        {
            Offset = offset - e.Delta / 2;
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }
        base.OnMouseWheel(e);
    }

    // ---- the bar ----
    Rectangle BarRect => new(Width - 9, 0, 9, Height);
    bool HasBar => Content.Height > Height;

    (float top, float len) Thumb()
    {
        float total = Math.Max(1, Content.Height), len = Math.Max(28, Height * Height / total);
        float room = Math.Max(1, total - Height);
        return (offset / room * (Height - len), len);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool over = HasBar && BarRect.Contains(e.Location);
        if (over != barHover) { barHover = over; Invalidate(BarRect); }
        if (grab >= 0)
        {
            float len = Thumb().len;
            Offset = (int)((e.Y - grab) / Math.Max(1, Height - len) * (Content.Height - Height));
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { if (barHover) { barHover = false; Invalidate(BarRect); } base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (HasBar && BarRect.Contains(e.Location) && e.Button == MouseButtons.Left)
        {
            var (top, len) = Thumb();
            if (e.Y >= top && e.Y <= top + len) { grab = (int)(e.Y - top); Capture = true; }
            else Offset += (e.Y < top ? -1 : 1) * Height * 9 / 10;
            Invalidate(BarRect);
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { if (grab >= 0) { grab = -1; Capture = false; Invalidate(BarRect); } base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (!HasBar) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (top, len) = Thumb();
        bool hot = barHover || grab >= 0;
        float w = hot ? 7 : 4;
        using var path = Theme.Round(new RectangleF(Width - w - 1, top + 1, w, len - 2), w / 2);
        using var b = new SolidBrush(hot ? Theme.AccentHi : Theme.Edge);
        g.FillPath(b, path);
    }
}

sealed class Row
{
    public string Title = "", Sub, Right, Tip;
    public bool Checked;
    public Color? Dot;      // a colour of its own (device or zone)
}

// List with a check box per row. Only the box switches a row on and off; the rest of the row selects it.
sealed class RowList : Control
{
    readonly List<Row> rows = new();
    int sel = -1, hot = -1;
    bool hotBox;
    public int RowHeight { get; }
    public bool Checkable { get; set; } = true;
    public string Empty { get; set; } = "";
    public event Action<int> Checked, RightClicked;
    public event Action Selected, Activated;

    public RowList(int rowHeight, string name)
    {
        RowHeight = rowHeight;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.List;
        BackColor = Theme.Panel;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    public int SelectedIndex
    {
        get => sel;
        set { int v = value >= 0 && value < rows.Count ? value : -1; if (v == sel) return; sel = v; Reveal(); Invalidate(); }
    }
    public int Count => rows.Count;
    public Row this[int i] => rows[i];

    // filling and selecting from code raises no events
    public void Fill(IEnumerable<Row> list, int select)
    {
        rows.Clear();
        rows.AddRange(list);
        sel = Math.Clamp(select, -1, rows.Count - 1);
        hot = -1;
        Height = Math.Max(1, rows.Count) * RowHeight;
        Reveal();
        Invalidate();
    }

    void Reveal() { if (sel >= 0 && Parent is ScrollPanel s) s.Reveal(new Rectangle(0, sel * RowHeight, 1, RowHeight)); }
    void Pick(int i) { if (i == sel) return; SelectedIndex = i; Selected?.Invoke(); if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, sel); }
    void Toggle(int i) { rows[i].Checked = !rows[i].Checked; Invalidate(); Checked?.Invoke(i); if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, i); }
    int At(int y) { int i = y / RowHeight; return y >= 0 && i < rows.Count ? i : -1; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        int i = At(e.Y);
        if (i >= 0)
        {
            if (Checkable && e.X < 30 && e.Button == MouseButtons.Left) Toggle(i);
            else
            {
                Pick(i);
                if (e.Button == MouseButtons.Right) RightClicked?.Invoke(i);
            }
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { if (At(e.Y) >= 0 && (!Checkable || e.X >= 30)) Activated?.Invoke(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = At(e.Y);
        bool box = Checkable && i >= 0 && e.X < 30;
        Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
        if (i == hot && box == hotBox) return;
        if (i != hot) Theme.Tips.SetToolTip(this, i >= 0 ? rows[i].Tip : null);
        hot = i;
        hotBox = box;
        Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; hotBox = false; Invalidate(); base.OnMouseLeave(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (rows.Count > 0 && e.Modifiers == Keys.None)
            switch (e.KeyCode)
            {
                case Keys.Up: Pick(Math.Max(0, sel - 1)); break;
                case Keys.Down: Pick(Math.Min(rows.Count - 1, sel + 1)); break;
                case Keys.Space when sel >= 0 && Checkable: Toggle(sel); e.SuppressKeyPress = true; break;
                case Keys.Enter when sel >= 0: Activated?.Invoke(); break;
                case Keys.Apps when sel >= 0: RightClicked?.Invoke(sel); break;
            }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { if (sel < 0 && rows.Count > 0 && MouseButtons == MouseButtons.None) Pick(0); Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (rows.Count == 0)
        {
            TextRenderer.DrawText(g, Empty, Theme.Body, new Rectangle(4, 6, Width - 8, Height), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return;
        }
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var r = new Rectangle(0, i * RowHeight, Width, RowHeight);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (i == sel || i == hot)
            {
                using var path = Theme.Round(new RectangleF(0.5f, r.Y + 1.5f, Width - 1.5f, RowHeight - 3f), 6);
                using var b = new SolidBrush(i == sel ? Theme.Hover : Theme.Input);
                g.FillPath(b, path);
                if (i == sel && Focused && ShowFocusCues) { using var p = new Pen(Theme.Text, 1.6f); g.DrawPath(p, path); }
            }
            int x = 10;
            bool off = Checkable && !row.Checked;
            if (Checkable) { Check.DrawBox(g, new Rectangle(8, r.Y + (RowHeight - 16) / 2, 16, 16), row.Checked, i == hot && hotBox); x = 34; }
            int right = Width - 10;
            if (row.Dot is Color c)
            {
                using var db = new SolidBrush(c);
                using var dp = new Pen(Theme.Edge);
                g.FillEllipse(db, right - 12, r.Y + RowHeight / 2 - 6, 12, 12);
                g.DrawEllipse(dp, right - 12, r.Y + RowHeight / 2 - 6, 12, 12);
                right -= 20;
            }
            if (!string.IsNullOrEmpty(row.Right))
            {
                int w = TextRenderer.MeasureText(row.Right, Theme.Small).Width;
                TextRenderer.DrawText(g, row.Right, Theme.Small, new Rectangle(right - w, r.Y, w, RowHeight), Theme.Dim, Theme.Mid);
                right -= w + 4;
            }
            const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            var title = off ? Theme.Dim : Theme.Text;
            if (row.Sub == null) TextRenderer.DrawText(g, row.Title, Theme.Body, new Rectangle(x, r.Y, right - x, RowHeight), title, flags | TextFormatFlags.VerticalCenter);
            else
            {
                int top = r.Y + (RowHeight - 34) / 2;
                TextRenderer.DrawText(g, row.Title, Theme.Body, new Rectangle(x, top, right - x, 18), title, flags);
                TextRenderer.DrawText(g, row.Sub, Theme.Small, new Rectangle(x, top + 18, right - x, 16), Theme.Dim, flags);
            }
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) Theme.Tips.SetToolTip(this, null); base.Dispose(disposing); }
    protected override AccessibleObject CreateAccessibilityInstance() => new ListAccessible(this);

    sealed class ListAccessible : ControlAccessibleObject
    {
        readonly RowList owner;
        public ListAccessible(RowList l) : base(l) { owner = l; }
        public override int GetChildCount() => owner.rows.Count;
        public override AccessibleObject GetChild(int i) => i >= 0 && i < owner.rows.Count ? new RowAccessible(owner, i, this) : null;
        public override AccessibleObject GetSelected() => GetChild(owner.sel);
        public override AccessibleObject GetFocused() => owner.Focused ? GetChild(owner.sel) : null;
        public override AccessibleObject HitTest(int x, int y) { int i = owner.At(owner.PointToClient(new Point(x, y)).Y); return i >= 0 ? GetChild(i) : this; }
    }

    sealed class RowAccessible : AccessibleObject
    {
        readonly RowList owner;
        readonly int i;
        readonly AccessibleObject parent;
        public RowAccessible(RowList l, int index, AccessibleObject p) { owner = l; i = index; parent = p; }
        Row R => i < owner.rows.Count ? owner.rows[i] : new Row();
        public override AccessibleObject Parent => parent;
        public override string Name { get => R.Sub == null ? R.Title : R.Title + ", " + R.Sub; set { } }
        public override AccessibleRole Role => owner.Checkable ? AccessibleRole.CheckButton : AccessibleRole.ListItem;
        public override AccessibleStates State => AccessibleStates.Selectable | AccessibleStates.Focusable | (R.Checked && owner.Checkable ? AccessibleStates.Checked : 0)
            | (i == owner.sel ? AccessibleStates.Selected | (owner.Focused ? AccessibleStates.Focused : 0) : 0);
        public override Rectangle Bounds => owner.RectangleToScreen(new Rectangle(0, i * owner.RowHeight, owner.Width, owner.RowHeight));
        public override string DefaultAction => owner.Checkable ? "Toggle" : "Select";
        public override void DoDefaultAction() { if (i >= owner.rows.Count) return; if (owner.Checkable) owner.Toggle(i); else owner.Pick(i); }
        public override void Select(AccessibleSelection f) { if (i < owner.rows.Count) owner.Pick(i); }
    }
}

// Small themed windows: ask for a text, or ask for a yes.
sealed class Dialog : Form
{
    readonly Field field;

    Dialog(string title, string message, string text, string yes, BtnKind kind)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        const int W = 380;
        int y = 18;
        if (message != null)
        {
            int h = TextRenderer.MeasureText(message, Theme.Body, new Size(W - 36, 0), TextFormatFlags.WordBreak).Height + 4;
            Controls.Add(new Label { Text = message, Left = 18, Top = y, Width = W - 36, Height = h, ForeColor = Theme.Text, UseMnemonic = false });
            y += h + 12;
        }
        if (text != null)
        {
            field = new Field(name: title) { Left = 18, Top = y, Width = W - 36 };
            field.Box.Text = text;
            Controls.Add(field);
            y += 44;
        }
        var ok = new FlatBtn(yes, null, kind) { DialogResult = DialogResult.OK };
        var cancel = new FlatBtn("Cancel") { DialogResult = DialogResult.Cancel };
        ok.Width = Math.Max(ok.Width, 84);
        cancel.Width = Math.Max(cancel.Width, 84);
        cancel.Location = new Point(W - 18 - cancel.Width, y);
        ok.Location = new Point(cancel.Left - 8 - ok.Width, y);
        Controls.AddRange(new Control[] { ok, cancel });
        if (field != null) AcceptButton = ok;
        CancelButton = cancel;
        ClientSize = new Size(W, y + 28 + 18);
        if (field == null) ActiveControl = cancel;
        else Shown += (_, _) => { field.Box.Focus(); field.Box.SelectAll(); };
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

    public static string Ask(IWin32Window owner, string title, string text, string yes = "Save", string message = null)
    {
        using var f = new Dialog(title, message, text, yes, BtnKind.Primary);
        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        var v = f.field.Box.Text.Trim();
        return v.Length > 0 ? v : null;
    }

    // A plain yes/no where yes isn't destructive.
    public static bool Okay(IWin32Window owner, string title, string message, string yes)
    {
        using var f = new Dialog(title, message, null, yes, BtnKind.Primary);
        return f.ShowDialog(owner) == DialogResult.OK;
    }

    // Cancel has the focus: deleting takes a deliberate press.
    public static bool Confirm(IWin32Window owner, string title, string message, string yes)
    {
        using var f = new Dialog(title, message, null, yes, BtnKind.Danger);
        return f.ShowDialog(owner) == DialogResult.OK;
    }
}
