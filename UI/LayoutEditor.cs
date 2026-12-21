#pragma warning disable WFO1000
using GlowForge.Engine;

namespace GlowForge.UI;

// The strip under the layout canvas. With nothing picked it says how the canvas works; with LEDs picked it
// colours them (that makes a zone), saves them as a zone, identifies them or clears the pick.
sealed class SelectionBar : Panel
{
    string text = "";
    bool picking;
    readonly FlowLayoutPanel tools = new() { AutoSize = true, WrapContents = false, Padding = new Padding(0), Margin = new Padding(0) };
    bool twoLines;
    const int Line = 44;
    readonly List<Swatch> swatches = new();
    readonly Swatch effect, other;
    readonly FlatBtn save, identify, clear;
    LedZone zone;

    public event Action<string> Colour;
    public event Action SaveZone, Identify, Clear;

    static readonly (string Name, Color C)[] Palette =
    {
        ("Red", Color.FromArgb(255, 32, 48)), ("Orange", Color.FromArgb(255, 122, 16)), ("Yellow", Color.FromArgb(255, 210, 26)),
        ("Green", Color.FromArgb(34, 224, 106)), ("Cyan", Color.FromArgb(24, 216, 240)), ("Blue", Color.FromArgb(42, 91, 255)),
        ("Purple", Color.FromArgb(154, 60, 255)), ("Pink", Color.FromArgb(255, 60, 180)), ("White", Color.White),
    };

    public SelectionBar()
    {
        Dock = DockStyle.Bottom;
        Height = 44;
        BackColor = Theme.Bg;
        Padding = new Padding(2, 0, 0, 0);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        effect = new Swatch(null, "Follow the effect") { Tip = "These LEDs follow the effect", Margin = new Padding(0, 2, 3, 0), Size = new Size(24, 24) };
        effect.Click += (_, _) => Colour?.Invoke("");
        Add(effect);
        foreach (var (n, c) in Palette)
        {
            var s = new Swatch(c, n) { Tip = n, Margin = new Padding(0, 2, 3, 0), Size = new Size(24, 24) };
            s.Click += (_, _) => Colour?.Invoke(ColorTranslator.ToHtml(c));
            Add(s);
        }
        other = new Swatch(null, "Other color") { Custom = true, Tip = "Pick any color", Margin = new Padding(0, 2, 12, 0), Size = new Size(24, 24) };
        other.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { FullOpen = true };
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Colour?.Invoke(ColorTranslator.ToHtml(dlg.Color));
        };
        Add(other);
        save = new FlatBtn("Save as zone", () => SaveZone?.Invoke(), BtnKind.Normal, "\uE74E") { Margin = new Padding(0, 0, 4, 0) };
        identify = new FlatBtn("", () => Identify?.Invoke(), BtnKind.Quiet, "\uE7B3") { Margin = new Padding(0, 0, 2, 0), AccessibleName = "Identify", Tip = "Identify: flash these LEDs white (I)" };
        clear = new FlatBtn("", () => Clear?.Invoke(), BtnKind.Quiet, "\uE711") { Margin = new Padding(0), AccessibleName = "Clear selection", Tip = "Clear selection (Esc)" };
        tools.Controls.AddRange(new Control[] { save, identify, clear });
        Controls.Add(tools);
        Show(0, null);
    }

    void Add(Swatch s) { swatches.Add(s); tools.Controls.Add(s); }

    // count = LEDs picked; zone = the zone they are, if they came from one
    public void Show(int count, LedZone z)
    {
        zone = z;
        bool any = count > 0;
        tools.Visible = any;
        effect.Visible = z != null;   // "follow the effect" only means something for a zone
        picking = any;
        AccessibleName = text = !any
            ? "Drag a device to move it (hold Alt to stop snapping). Drag across empty space to pick LEDs. Ctrl+wheel zooms. Right-click for more."
            : z != null ? $"{z.Name} \u00B7 {count} LED{(count == 1 ? "" : "s")}" : $"{count} LED{(count == 1 ? "" : "s")}";
        Invalidate();
        PerformLayout();
        if (any)
        {
            save.Text = save.AccessibleName = z != null ? "Rename" : "Save as zone";
            save.Glyph = z != null ? "\uE8AC" : "\uE74E";
            save.Fit();
            Color? cur = z != null && !string.IsNullOrEmpty(z.Color) ? TryColor(z.Color) : null;
            bool hit = false;
            foreach (var s in swatches)
            {
                if (s == effect) s.Selected = z != null && cur == null;
                else if (s == other) s.Selected = cur != null && !hit;
                else { s.Selected = cur != null && s.Color.Value.ToArgb() == cur.Value.ToArgb(); hit |= s.Selected; }
            }
            other.Color = other.Selected ? cur : null;
        }
    }

    // One line when the tools fit next to the count; otherwise the count on its own line and the tools under it.
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (!picking) { twoLines = false; if (Height != Line) Height = Line; return; }   // tools hidden: nothing to measure
        var size = tools.GetPreferredSize(Size.Empty);
        twoLines = picking && size.Width + 120 > Width;
        int h = twoLines ? Line + 30 : Line;
        if (Height != h) Height = h;
        tools.Size = size;
        tools.Location = twoLines ? new Point(Padding.Left, 34) : new Point(Width - size.Width, (Line - size.Height) / 2);
    }

    // the hint wraps over two lines; the picked count stays on one line
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        int right = picking && !twoLines ? tools.Left - 10 : Width;
        var r = new Rectangle(Padding.Left, 0, Math.Max(0, right - Padding.Left), twoLines ? 36 : Height);
        var f = picking ? TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                        : TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics, text, picking ? Theme.Head : Theme.Body, r, picking ? Theme.Text : Theme.Dim, f | TextFormatFlags.NoPrefix | TextFormatFlags.Left);
    }

    static Color? TryColor(string hex) { try { return ColorTranslator.FromHtml(hex); } catch { return null; } }
}
