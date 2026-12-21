#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using GlowForge.Engine;

namespace GlowForge.UI;

// Headset: battery up top (the one big thing), then the few settings worth changing without G HUB.
sealed class HeadsetPage : DockPanel
{
    static readonly (int Min, string Text)[] AutoOff = { (0, "Never"), (5, "5 minutes"), (10, "10 minutes"), (15, "15 minutes"), (30, "30 minutes"), (60, "1 hour") };

    readonly Headset hs;
    readonly AppConfig cfg;
    readonly BatteryGauge gauge = new() { Dock = DockStyle.Top, Height = 128 };
    readonly Slider sidetone = new() { Dock = DockStyle.Top, Caption = "Hear your own voice (sidetone)", Minimum = 0, Maximum = 100 };
    readonly Picker autoOff = new("Turn off when idle for") { Width = 200 };
    readonly Check lowWarn = new("Warn me when the battery drops to 15%") { Dock = DockStyle.Top, Height = 30 };
    readonly System.Windows.Forms.Timer sendLater = new() { Interval = 120 };
    readonly List<Control> settings = new();
    bool loading;
    public event Action Changed;

    public HeadsetPage(Headset headset, AppConfig config)
    {
        hs = headset;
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

        var column = new DockPanel { Dock = DockStyle.Left, Width = 560, BackColor = Theme.Bg };

        var batteryCard = new RoundPanel { Dock = DockStyle.Top, Height = 156, Padding = new Padding(18, 14, 18, 14) };
        batteryCard.Controls.Add(gauge);

        var setCard = new RoundPanel { Dock = DockStyle.Top, Height = 214, Padding = new Padding(18, 12, 18, 12) };
        var offRow = new HRow { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 6) };
        var offLabel = new Label { Text = "Turn off when idle for", AutoSize = false, Margin = Padding.Empty, Width = 170, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
        offRow.Controls.Add(offLabel);
        offRow.Controls.Add(autoOff);
        setCard.Controls.Add(lowWarn);
        setCard.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6, BackColor = Theme.Panel });
        setCard.Controls.Add(offRow);
        setCard.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10, BackColor = Theme.Panel });
        setCard.Controls.Add(sidetone);
        setCard.Controls.Add(new Label { Text = "Changes go straight to the headset and stay there, also when GlowForge is closed.", Dock = DockStyle.Top, Height = 34, Tag = "dim" });
        setCard.Controls.Add(new Label { Text = "Settings", Font = Theme.Big, Dock = DockStyle.Top, Height = 26 });
        settings.AddRange(new Control[] { sidetone, autoOff, offLabel });

        column.Controls.Add(setCard);
        column.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = Theme.Bg });
        column.Controls.Add(batteryCard);
        Controls.Add(column);
        Controls.Add(new Label { Text = "Headset", Font = Theme.Title, Dock = DockStyle.Top, Height = 40 });
        Theme.Apply(this);

        hs.Changed += () => { if (IsHandleCreated) BeginInvoke(Fill); };
        HandleCreated += (_, _) => Fill();
        VisibleChanged += (_, _) => { if (Visible) hs.Refresh(); };
    }

    void Fill()
    {
        var s = hs.State;
        gauge.State = s;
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
}

// Battery: name and state on the left, the level as a big number and a capsule bar.
sealed class BatteryGauge : Control
{
    HeadsetState state = new();
    public HeadsetState State { get => state; set { state = value; AccessibleDescription = Status(); Invalidate(); } }

    public BatteryGauge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.ProgressBar;
        AccessibleName = "Headset battery";
    }

    string Status()
    {
        var s = state;
        if (!s.Found) return "No PRO X 2 receiver found. Plug in its USB receiver and it shows up here.";
        if (!s.Online) return "The headset is off or out of range. Turn it on and it shows up here.";
        if (s.Charging) return "Charging";
        int h = Headset.HoursLeft(s.Battery);
        return h >= 1 ? $"About {h} hours left" : "Less than an hour left";
    }

    static Color LevelColor(int b) => b <= 15 ? Theme.Rose : b <= 30 ? Color.FromArgb(0xF2, 0xC0, 0x6B) : Theme.AccentHi;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var s = state;
        bool on = s.Found && s.Online && s.Battery >= 0;
        TextRenderer.DrawText(g, s.Name, Theme.Big, new Rectangle(0, 0, Width, 24), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Status(), Theme.Body, new Rectangle(0, 26, Width, 40), on ? Theme.Dim : Theme.Text, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);

        using var big = new Font(Theme.Title.FontFamily, 30f, FontStyle.Bold);
        string pct = on ? s.Battery + "%" : "–";
        var sz = TextRenderer.MeasureText(g, pct, big, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, pct, big, new Point(0, Height - sz.Height - 2), on ? Theme.Text : Theme.Off, TextFormatFlags.NoPadding);

        // capsule bar with a small battery tip
        int x = sz.Width + 18, h = 26, y = Height - h - 12, w = Math.Max(60, Width - x - 10);
        var body = new RectangleF(x + 0.5f, y + 0.5f, w - 1, h - 1);
        using (var path = Theme.Round(body, h / 2f))
        {
            using var back = new SolidBrush(Theme.Input);
            g.FillPath(back, path);
            if (on && s.Battery > 0)
            {
                var clip = g.Clip;
                g.SetClip(path);
                using var fill = new SolidBrush(LevelColor(s.Battery));
                g.FillRectangle(fill, body.X, body.Y, body.Width * s.Battery / 100f, body.Height);
                g.Clip = clip;
            }
            using var edge = new Pen(Theme.Edge);
            g.DrawPath(edge, path);
        }
        using (var tip = new SolidBrush(Theme.Edge)) g.FillRectangle(tip, x + w + 2, y + h / 2 - 5, 4, 10);
        if (on && s.Charging)
            TextRenderer.DrawText(g, "\uE945", Theme.IconSmall, new Rectangle(x, y, w, h), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
