#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using GlowForge.Engine;

namespace GlowForge.UI;

// Wireless gear: the headset's and the mouse's battery side by side (the big thing), then the headset settings
// worth changing without G HUB.
sealed class HeadsetPage : DockPanel
{
    static readonly (int Min, string Text)[] AutoOff = { (0, "Never"), (5, "5 minutes"), (10, "10 minutes"), (15, "15 minutes"), (30, "30 minutes"), (60, "1 hour") };

    readonly Headset hs;
    readonly Mice mouse;
    readonly BatteryGauge mouseGauge = new() { Dock = DockStyle.Top, Height = 132, AccessibleName = "Mouse battery", Glyph = "\uE962" };
    readonly Label dpiLine = new() { Dock = DockStyle.Top, Height = 34, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Big };
    readonly Label appNote = new() { Dock = DockStyle.Top, Height = 44, Tag = "dim" };
    readonly AppConfig cfg;
    readonly BatteryGauge gauge = new() { Dock = DockStyle.Top, Height = 132, AccessibleName = "Headset battery", Glyph = "\uE7F6" };
    readonly Slider sidetone = new() { Dock = DockStyle.Top, Caption = "Hear your own voice (sidetone)", Minimum = 0, Maximum = 100 };
    readonly Picker autoOff = new("Turn off when idle for") { Width = 200 };
    readonly Check lowWarn = new("Warn me when the headset or mouse battery drops to 15%") { Dock = DockStyle.Top, Height = 30 };
    readonly System.Windows.Forms.Timer sendLater = new() { Interval = 120 };
    readonly List<Control> settings = new();
    bool loading;
    // only the gear that is plugged in gets a card (the other PC has a different headset and mouse)
    RoundPanel hsCard, msCard;
    Panel gap;
    DockPanel row;
    readonly Label none = new() { Text = "No wireless headset or mouse found. Plug in its USB receiver and it shows up here.\nGlowForge knows the Logitech PRO X 2 headset, Logitech LIGHTSPEED mice and the Razer Viper V3 Pro.", Dock = DockStyle.Top, Height = 60, Tag = "dim", Visible = false };
    public event Action Changed;

    public HeadsetPage(Headset headset, Mice mice, AppConfig config)
    {
        hs = headset;
        mouse = mice;
        cfg = config;
        BackColor = Theme.Bg;
        Padding = new Padding(20, 14, 20, 6);

        sidetone.Format = v => v == 0 ? "Off" : v + "%";
        // a drag sends many values: only the last one in each 120 ms goes to the headset
        sidetone.ValueChanged += (_, _) => { if (!loading) { sendLater.Stop(); sendLater.Start(); } };
        sendLater.Tick += (_, _) => { sendLater.Stop(); hs.SetSidetone(sidetone.Value); };
        foreach (var (_, t) in AutoOff) autoOff.Items.Add(t);
        autoOff.SelectedIndexChanged += (_, _) =>
        {
            if (loading || autoOff.SelectedIndex < 0) return;
            var t = autoOff.SelectedItem.ToString();
            var hit = AutoOff.FirstOrDefault(a => a.Text == t);
            if (hit.Text != null) hs.SetAutoOff(hit.Min);
        };
        lowWarn.Checked = cfg.HeadsetLowWarn;
        lowWarn.CheckedChanged += (_, _) => { cfg.HeadsetLowWarn = lowWarn.Checked; Changed?.Invoke(); };

        // one card per device, the same size side by side: battery on top, that device's settings below a line
        row = new DockPanel { Dock = DockStyle.Top, Height = 336, BackColor = Theme.Bg };
        hsCard = new RoundPanel { Dock = DockStyle.Left, Padding = new Padding(20, 16, 20, 16) };
        msCard = new RoundPanel { Dock = DockStyle.Left, Padding = new Padding(20, 16, 20, 16) };
        gap = new Panel { Dock = DockStyle.Left, Width = 14, BackColor = Theme.Bg };
        // each card half the row, also when it is the only one
        row.Resize += (_, _) => hsCard.Width = msCard.Width = Math.Max(300, (Math.Min(row.Width, 980) - 14) / 2);
        row.Controls.Add(msCard);
        row.Controls.Add(gap);
        row.Controls.Add(hsCard);
        // keep the pair from stretching on very wide windows
        var wrap = new DockPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        wrap.Resize += (_, _) => row.Width = Math.Min(wrap.Width, 980);
        row.Dock = DockStyle.None;
        row.Location = Point.Empty;
        wrap.Controls.Add(lowWarn);
        lowWarn.Dock = DockStyle.None;
        lowWarn.Width = 420;
        wrap.Resize += (_, _) => lowWarn.Location = new Point(2, row.Bottom + 12);
        wrap.Controls.Add(row);
        wrap.Controls.Add(none);

        var offRow = new HRow { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 6) };
        var offLabel = new Label { Text = "Turn off when idle for", AutoSize = false, Margin = Padding.Empty, Width = 170, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
        offRow.Controls.Add(offLabel);
        offRow.Controls.Add(autoOff);
        hsCard.Controls.Add(new Label { Text = "Saved in the headset, so they stay when GlowForge is closed.", Dock = DockStyle.Top, Height = 26, Tag = "dim" });
        hsCard.Controls.Add(offRow);
        hsCard.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Theme.Panel });
        hsCard.Controls.Add(sidetone);
        hsCard.Controls.Add(Divider());
        hsCard.Controls.Add(gauge);
        settings.AddRange(new Control[] { sidetone, autoOff, offLabel });

        msCard.Controls.Add(appNote);
        msCard.Controls.Add(dpiLine);
        msCard.Controls.Add(Divider());
        msCard.Controls.Add(mouseGauge);

        Controls.Add(wrap);
        Controls.Add(new Label { Text = "Wireless", Font = Theme.Title, Dock = DockStyle.Top, Height = 40 });
        Theme.Apply(this);

        hs.Changed += () => { if (IsHandleCreated) BeginInvoke(Fill); };
        mouse.Changed += () => { if (IsHandleCreated) BeginInvoke(FillMouse); };
        HandleCreated += (_, _) => { Fill(); FillMouse(); };
        hs.Changed += () => { if (IsHandleCreated) BeginInvoke(ShowFound); };
        mouse.Changed += () => { if (IsHandleCreated) BeginInvoke(ShowFound); };
        HandleCreated += (_, _) => ShowFound();
        VisibleChanged += (_, _) => { mouse.Watching = Visible; if (Visible) hs.Refresh(); };
    }

    void Fill()
    {
        var s = hs.State;
        gauge.Show(s.Name, s.Online, s.Battery, s.Charging,
            !s.Found ? "No PRO X 2 receiver found. Plug in its USB receiver and it shows up here."
            : !s.Online ? "The headset is off or out of range. Turn it on and it shows up here."
            : Left(Headset.HoursLeft(s.Battery), s.Charging));
        loading = true;
        try
        {
            if (s.Sidetone >= 0 && !sendLater.Enabled) sidetone.Value = s.Sidetone;
            if (s.AutoOffMin >= 0)
            {
                var t = AutoOff.FirstOrDefault(a => a.Min == s.AutoOffMin).Text ?? $"{s.AutoOffMin} minutes";
                if (!autoOff.Items.Contains(t)) autoOff.Items.Add(t);
                autoOff.SelectedItem = t;
            }
        }
        finally { loading = false; }
        foreach (var c in settings) c.Enabled = s.Online;
    }

    void FillMouse()
    {
        var m = mouse.State;
        mouseGauge.Show(m.Name, m.Online, m.Battery, m.Charging,
            !m.Found ? "No wireless mouse found (Logitech LIGHTSPEED or Razer Viper V3 Pro). Plug in its receiver and it shows up here."
            : !m.Online ? "The mouse is asleep or off. Move it and it shows up here."
            : Left(m.HoursLeft, m.Charging));
        appNote.Text = $"DPI steps and buttons live in the mouse's own memory and are set in {m.App}. GlowForge leaves them alone.";
        dpiLine.Text = m.Online && m.Dpi > 0 ? $"{m.Dpi} DPI" : "DPI: –";
        dpiLine.ForeColor = m.Online ? Theme.Text : Theme.Off;
    }

    // a card for each device whose receiver is plugged in; a short note when there is none
    void ShowFound()
    {
        bool h = hs.State.Found, m = mouse.State.Found;
        if (hsCard.Visible == h && msCard.Visible == m && none.Visible == !(h || m)) return;
        SuspendLayout();
        hsCard.Visible = h;
        msCard.Visible = m;
        gap.Visible = h && m;
        row.Visible = h || m;
        none.Visible = !(h || m);
        lowWarn.Text = h && m ? "Warn me when the headset or mouse battery drops to 15%" : h ? "Warn me when the headset battery drops to 15%" : "Warn me when the mouse battery drops to 15%";
        lowWarn.Visible = h || m;
        ResumeLayout(true);
    }

    static Control Divider()
    {
        var d = new Panel { Dock = DockStyle.Top, Height = 25, BackColor = Theme.Panel };
        d.Paint += (_, e) => { using var p = new Pen(Theme.Line); e.Graphics.DrawLine(p, 0, 12, d.Width, 12); };
        return d;
    }

    static string Left(int hours, bool charging) => charging ? "Charging" : hours >= 1 ? $"About {hours} hours left" : "Less than an hour left";
}

// A device's battery: icon, name and a status tag on the first line; the level as a big number with the time
// left beside it; a slim bar under both. Off or missing: the reason in place of the number.
sealed class BatteryGauge : Control
{
    string title = "", status = "";
    bool online, charging;
    int battery = -1;
    public string Glyph = "\uE7F6";

    public BatteryGauge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.ProgressBar;
    }

    public void Show(string name, bool on, int level, bool isCharging, string text)
    {
        title = name; online = on; battery = level; charging = isCharging; status = text;
        AccessibleDescription = on && level >= 0 ? $"{level}%. {text}" : text;
        Invalidate();
    }

    static readonly Color Amber = Color.FromArgb(0xF2, 0xC0, 0x6B);
    static Color LevelColor(int b) => b <= 15 ? Theme.Rose : b <= 30 ? Amber : Theme.AccentHi;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool on = online && battery >= 0;
        const TextFormatFlags L = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        // icon in a soft circle, name, status tag on the right
        using (var circle = new SolidBrush(on ? Theme.Hover : Theme.Input)) g.FillEllipse(circle, 0, 0, 36, 36);
        TextRenderer.DrawText(g, Glyph, Theme.IconSmall, new Rectangle(0, 0, 36, 36), on ? Theme.Text : Theme.Off, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        string tag = !on ? "Off" : charging ? "Charging" : "Connected";
        var tagSize = TextRenderer.MeasureText(g, tag, Theme.Small, Size.Empty, TextFormatFlags.NoPadding);
        var tagRect = new Rectangle(Width - tagSize.Width - 20, 7, tagSize.Width + 18, 22);
        using (var path = Theme.Round(new RectangleF(tagRect.X + 0.5f, tagRect.Y + 0.5f, tagRect.Width - 1, tagRect.Height - 1), 11))
        {
            using var b = new SolidBrush(on ? Color.FromArgb(0x24, 0x3B, 0x3A) : Theme.Input);
            g.FillPath(b, path);
        }
        TextRenderer.DrawText(g, tag, Theme.Small, tagRect, on ? Color.FromArgb(0x8F, 0xE3, 0xC0) : Theme.Off, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, title, Theme.Big, new Rectangle(48, 0, tagRect.X - 56, 36), Theme.Text, L);

        if (!on)
        {
            TextRenderer.DrawText(g, status, Theme.Body, new Rectangle(0, 56, Width, 60), Theme.Dim, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
            return;
        }

        // big level, time left beside it on the same baseline
        using var big = new Font(Theme.Title.FontFamily, 28f, FontStyle.Bold);
        string pct = battery + "%";
        var sz = TextRenderer.MeasureText(g, pct, big, Size.Empty, TextFormatFlags.NoPadding);
        int top = 50;
        TextRenderer.DrawText(g, pct, big, new Point(-2, top), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, status, Theme.Body, new Rectangle(sz.Width + 12, top, Width - sz.Width - 12, sz.Height - 6), Theme.Dim, TextFormatFlags.NoPadding | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);

        // slim bar
        float y = top + sz.Height + 10, h = 8;
        var track = new RectangleF(0.5f, y, Width - 1.5f, h);
        using (var tp = Theme.Round(track, h / 2))
        using (var back = new SolidBrush(Theme.Input)) g.FillPath(back, tp);
        float fw = Math.Max(h, track.Width * battery / 100f);
        using (var fp = Theme.Round(new RectangleF(track.X, y, fw, h), h / 2))
        using (var fill = new SolidBrush(LevelColor(battery))) g.FillPath(fill, fp);
    }
}
