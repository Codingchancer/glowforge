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
    static readonly string UiFont = Installed("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    public static readonly Font Head = new(UiFont, 9f, FontStyle.Bold);
    public static readonly Font Body = new(UiFont, 9f);
    public static readonly Font Title = new(UiFont, 14f, FontStyle.Bold);
    public static readonly Font Big = new(UiFont, 11f, FontStyle.Bold);
    public static readonly string IconFont = Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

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
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Line;
                b.FlatAppearance.MouseOverBackColor = Hover;
                b.FlatAppearance.MouseDownBackColor = Accent;
                if (b.Tag as string != "keep") { b.BackColor = Input; b.ForeColor = Text; }
                b.Cursor = Cursors.Hand;
                break;
            case TextBox or ListBox or ComboBox or NumericUpDown:
                root.BackColor = Input; root.ForeColor = Text;
                if (root is ComboBox cb) cb.FlatStyle = FlatStyle.Flat;
                if (root is TextBox tb) tb.BorderStyle = BorderStyle.FixedSingle;
                if (root is ListBox lb) lb.BorderStyle = BorderStyle.None;
                if (root is NumericUpDown nu) nu.BorderStyle = BorderStyle.FixedSingle;
                break;
            case CheckBox or Label:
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

    public static Icon MakeIcon()
    {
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

sealed class InputBox : Form
{
    readonly TextBox box;
    public string Value => box.Text.Trim();

    InputBox(string title, string text)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ClientSize = new Size(320, 90);
        BackColor = Theme.Panel;
        Font = Theme.Body;
        box = new TextBox { Text = text, Left = 12, Top = 14, Width = 296 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 152, Top = 50, Width = 74, Height = 28 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 234, Top = 50, Width = 74, Height = 28 };
        Controls.AddRange(new Control[] { box, ok, cancel });
        AcceptButton = ok; CancelButton = cancel;
        Theme.Apply(this);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

    public static string Ask(IWin32Window owner, string title, string text)
    {
        using var f = new InputBox(title, text);
        return f.ShowDialog(owner) == DialogResult.OK && f.Value.Length > 0 ? f.Value : null;
    }
}
