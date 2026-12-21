using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GlowForge.UI;

static class Theme
{
    // Deep-navy palette (same family as SignalRGB's: base #0D1323, cards #1D2644-ish, periwinkle accent).
    // The UI stays monochrome navy so the only saturated colour on screen is the LEDs themselves.
    public static readonly Color Bg = Color.FromArgb(0x0D, 0x13, 0x23);      // Night: page background
    public static readonly Color Side = Color.FromArgb(0x08, 0x0C, 0x17);    // Deep: sidebar and player bar
    public static readonly Color Panel = Color.FromArgb(0x16, 0x1D, 0x35);   // card surface
    public static readonly Color Input = Color.FromArgb(0x1D, 0x26, 0x44);   // Surface: inputs, buttons
    public static readonly Color Hover = Color.FromArgb(0x28, 0x36, 0x60);   // Raised
    public static readonly Color Line = Color.FromArgb(0x28, 0x36, 0x60);    // borders
    public static readonly Color Text = Color.FromArgb(0xF8, 0xF8, 0xFF);    // Ghost
    public static readonly Color Dim = Color.FromArgb(0x9A, 0xA6, 0xD0);     // Mist, dimmed
    public static readonly Color Accent = Color.FromArgb(0x56, 0x64, 0xB1);  // Periwinkle
    public static readonly Color AccentHi = Color.FromArgb(0x7D, 0x8C, 0xE0);
    public static readonly Color Pink = Color.FromArgb(227, 131, 192);
    public static readonly Color Blue = Color.FromArgb(124, 186, 229);
    public static readonly Color AccentPress = Color.FromArgb(0x66, 0x75, 0xCC);
    public static readonly Color Edge = Color.FromArgb(0x45, 0x55, 0x8C);    // outlines of things you can use
    public static readonly Color Off = Color.FromArgb(0x6E, 0x7A, 0xA6);     // disabled text
    public static readonly Color Rose = Color.FromArgb(0xF0, 0x9A, 0xAA);    // only for deleting
    public static readonly Color RoseFill = Color.FromArgb(0x8E, 0x34, 0x4A);
    static readonly string UiFont = Installed("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    public static readonly Font Head = new(UiFont, 9f, FontStyle.Bold);
    public static readonly Font Body = new(UiFont, 9f);
    public static readonly Font Title = new(UiFont, 14f, FontStyle.Bold);
    public static readonly Font Big = new(UiFont, 11f, FontStyle.Bold);
    public static readonly string IconFont = Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static readonly Font Small = new(UiFont, 8.25f);
    public static readonly Font IconSmall = new(IconFont, 9f);
    public static readonly Font IconTiny = new(IconFont, 7f);
    public const TextFormatFlags Mid = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    public static readonly ToolTip Tips = MakeTips();

    static ToolTip MakeTips()
    {
        var t = new ToolTip { OwnerDraw = true, InitialDelay = 450, AutoPopDelay = 15000, BackColor = Input, ForeColor = Text };
        const TextFormatFlags f = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        t.Popup += (_, e) =>
        {
            var s = TextRenderer.MeasureText(t.GetToolTip(e.AssociatedControl), Body, new Size(380, 0), f);
            e.ToolTipSize = new Size(s.Width + 18, s.Height + 12);
        };
        t.Draw += (_, e) =>
        {
            e.Graphics.Clear(Input);
            using var p = new Pen(Edge);
            e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, Body, new Rectangle(9, 6, e.Bounds.Width - 14, e.Bounds.Height - 8), Text, f);
        };
        return t;
    }

    public static ContextMenuStrip Menu() => new() { Renderer = new MenuRenderer(), ForeColor = Text, BackColor = Panel, Font = Body, ShowImageMargin = true };

    sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Text : Dim; base.OnRenderItemText(e); }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Dim; base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) =>
            TextRenderer.DrawText(e.Graphics, "\uE73E", IconSmall, e.ImageRectangle, AccentHi, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Panel;
        public override Color ImageMarginGradientBegin => Panel;
        public override Color ImageMarginGradientMiddle => Panel;
        public override Color ImageMarginGradientEnd => Panel;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemBorder => Hover;
        public override Color MenuBorder => Edge;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Panel;
        public override Color CheckBackground => Panel;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }

    static bool Installed(string name)
    {
        using var f = new Font(name, 9f);
        return f.Name == name;
    }

    public static void Apply(Control root)
    {
        foreach (Control c in root.Controls) Apply(c);
        switch (root)
        {
            case NumericUpDown nu:
                nu.BackColor = Input; nu.ForeColor = Text; nu.BorderStyle = BorderStyle.FixedSingle;
                break;
            case Label:
                root.ForeColor = root.Tag as string == "dim" ? Dim : root.Tag as string == "accent" ? AccentHi : Text;
                break;
        }
    }

    public static Label Header(string text) => new()
    {
        Text = text, Font = Head, ForeColor = Text, AutoSize = false,
        Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.BottomLeft,
    };

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // Dark title bar in the page colour, rounded window corners (Windows 11).
    public static void DarkTitle(IntPtr hwnd)
    {
        int on = 1, round = 2, caption = ColorRef(Side), text = ColorRef(Text), border = ColorRef(Line);
        try
        {
            DwmSetWindowAttribute(hwnd, 20, ref on, 4);
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            DwmSetWindowAttribute(hwnd, 34, ref border, 4);
            DwmSetWindowAttribute(hwnd, 35, ref caption, 4);
            DwmSetWindowAttribute(hwnd, 36, ref text, 4);
        }
        catch { }
    }

    static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    // GlowForge.ico (embedded, also the exe's icon), with all its sizes; the drawn one only if it's missing
    public static Icon MakeIcon()
    {
        try
        {
            using var s = typeof(Theme).Assembly.GetManifestResourceStream("GlowForge.ico");
            if (s != null) return new Icon(s);
        }
        catch { }
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            path.AddEllipse(2, 2, 28, 28);
            using var br = new PathGradientBrush(path)
            {
                CenterColor = Color.White,
                SurroundColors = new[] { Color.FromArgb(108, 124, 230) },
            };
            g.FillEllipse(br, 2, 2, 28, 28);
            using var pen = new Pen(Color.FromArgb(227, 131, 192), 2.5f);
            g.DrawEllipse(pen, 3, 3, 26, 26);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
