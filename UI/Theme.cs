using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GlowForge.UI;

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(20, 20, 26);
    public static readonly Color Panel = Color.FromArgb(30, 30, 38);
    public static readonly Color Input = Color.FromArgb(42, 42, 52);
    public static readonly Color Text = Color.FromArgb(230, 230, 238);
    public static readonly Color Dim = Color.FromArgb(150, 150, 165);
    public static readonly Color Accent = Color.FromArgb(150, 95, 255);
    public static readonly Font Head = new("Segoe UI Semibold", 9f);
    public static readonly Font Body = new("Segoe UI", 9f);

    public static void Apply(Control root)
    {
        foreach (Control c in root.Controls) Apply(c);
        switch (root)
        {
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 85);
                b.BackColor = Input; b.ForeColor = Text;
                b.Cursor = Cursors.Hand;
                break;
            case TextBox or ListBox or ComboBox:
                root.BackColor = Input; root.ForeColor = Text;
                if (root is ComboBox cb) cb.FlatStyle = FlatStyle.Flat;
                if (root is TextBox tb) tb.BorderStyle = BorderStyle.FixedSingle;
                if (root is ListBox lb) lb.BorderStyle = BorderStyle.None;
                break;
            case TrackBar:
                root.BackColor = root.Parent?.BackColor ?? Panel;
                break;
            case CheckBox or Label:
                root.ForeColor = root.Tag as string == "dim" ? Dim : Text;
                break;
        }
    }

    public static Label Header(string text) => new()
    {
        Text = text.ToUpperInvariant(), Font = Head, ForeColor = Accent, AutoSize = false,
        Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.BottomLeft,
    };

    public static void DarkTitle(IntPtr hwnd)
    {
        int on = 1;
        try { DwmSetWindowAttribute(hwnd, 20, ref on, 4); } catch { }
    }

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
                SurroundColors = new[] { Color.FromArgb(150, 60, 255) },
            };
            g.FillEllipse(br, 2, 2, 28, 28);
            using var pen = new Pen(Color.FromArgb(0, 200, 255), 2.5f);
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
