#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using GlowForge.Engine;

namespace GlowForge.UI;

// Devices page: one row per device with its live LEDs, an on/off switch and a colour of its own in one click.
// A row opens for the rest: name, brightness, Identify and (for ARGB headers) how many LEDs are on it.
sealed class DevicesPage : DockPanel
{
    readonly LightEngine eng;
    readonly AppConfig cfg;
    readonly Label count = new() { AutoSize = true, ForeColor = Theme.Dim, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 0, 0), UseMnemonic = false };
    readonly Stack list = new() { BackColor = Theme.Bg, Padding = new Padding(0, 0, 0, 8) };
    readonly ScrollPanel scroll;
    readonly FlatBtn find, rescan;
    readonly System.Windows.Forms.Timer tick = new() { Interval = 66 };
    readonly List<DeviceRow> rows = new();
    long seenFrame = -1;
    RgbDevice open;   // the row that's expanded
    public event Action Changed, Rescanned;

    public DevicesPage(LightEngine engine, AppConfig config)
    {
        eng = engine;
        cfg = config;
        BackColor = Theme.Bg;
        Padding = new Padding(24, 14, 18, 10);

        var title = new Label { Text = "Devices", Font = Theme.Title, AutoSize = true, Margin = new Padding(0, 0, 14, 0), ForeColor = Theme.Text, Anchor = AnchorStyles.Left };
        find = new FlatBtn("Find my LEDs", null, BtnKind.Quiet, "\uE81D") { Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 6, 0) };
        find.Tip = "Lights D_LED1 red, D_LED2 blue and D_LED3 green with a white dot walking along each, so you can count the LEDs and see which header is which.";
        find.Click += (_, _) => { eng.TestHeaders = !eng.TestHeaders; find.On = eng.TestHeaders; eng.Touch(); };
        find.Fit();
        rescan = new FlatBtn("Rescan", () => { eng.Reconnect(); Rescanned?.Invoke(); }, BtnKind.Quiet, "\uE72C") { Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        rescan.Tip = "Look for devices again";
        rescan.Fit();
        var head = new HRow { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Bg, Margin = new Padding(0), RightFrom = find };
        head.Controls.AddRange(new Control[] { title, count, find, rescan });

        var hint = new Label
        {
            Text = "Pick a color to light a device on its own, or Effect to let it follow what's playing. Click a row for more.",
            AutoSize = false, Height = 26, Dock = DockStyle.Top, ForeColor = Theme.Dim, UseMnemonic = false,
        };
        scroll = new ScrollPanel(list) { Dock = DockStyle.Fill };
        Controls.Add(scroll);
        Controls.Add(hint);
        Controls.Add(head);

        tick.Tick += (_, _) => Animate();
        VisibleChanged += (_, _) =>
        {
            if (Visible) { Rebuild(); find.On = eng.TestHeaders; tick.Start(); } else { tick.Stop(); EndCount(false); }
        };
    }

    // the devices themselves changed (start-up, rescan)
    public void Rebuild()
    {
        RgbDevice[] devs;
        lock (eng.Sync) devs = eng.Devices.ToArray();
        if (rows.Select(r => r.Device).SequenceEqual(devs)) { foreach (var r in rows) r.Sync(); UpdateCount(devs); return; }

        list.SuspendLayout();
        foreach (var r in rows) r.Dispose();
        rows.Clear();
        list.Controls.Clear();
        int tab = 0;
        foreach (var d in devs)
        {
            var r = new DeviceRow(d, this) { Margin = new Padding(0, 0, 0, 10), TabIndex = tab++ };
            rows.Add(r);
            list.Controls.Add(r);
        }
        if (devs.Length == 0)
            list.Controls.Add(new Label { Text = "No devices yet. Close other RGB apps, then click Rescan.", ForeColor = Theme.Dim, AutoSize = false, Height = 30 });
        // a rescan makes new device objects: keep the same row open (the LED counter rescans when it starts)
        if (open != null) open = devs.FirstOrDefault(d => d.Key == open.Key);
        foreach (var r in rows) r.Expanded = r.Device == open;
        list.ResumeLayout();
        list.PerformLayout();
        UpdateCount(devs);
        rows.FirstOrDefault(r => r.Expanded)?.ResumeCount();
    }

    void UpdateCount(RgbDevice[] devs)
    {
        int leds = devs.Sum(d => d.LedCount);
        count.Text = $"{devs.Length} device{(devs.Length == 1 ? "" : "s")} \u00B7 {leds} LEDs";
    }

    // the LED strips follow the lights, but only repaint when a new frame was made and only the rows in view
    void Animate()
    {
        var form = FindForm();
        // paused while the window edge is dragged: the drag gets the UI thread to itself
        if (form == null || !form.Visible || form.WindowState == FormWindowState.Minimized || LiveResize.Active) return;
        if (find.On != eng.TestHeaders) find.On = eng.TestHeaders;
        long f = eng.FrameVersion;
        if (f == seenFrame) return;
        seenFrame = f;
        var view = scroll.View;
        foreach (var r in rows)
            if (r.Bounds.IntersectsWith(view)) r.RefreshLeds();
    }

    internal void Toggle(RgbDevice d)
    {
        open = open == d ? null : d;
        foreach (var r in rows) r.Expanded = r.Device == open;
        list.PerformLayout();
        var row = rows.FirstOrDefault(r => r.Device == open);
        if (row != null) scroll.Reveal(row.Bounds);
    }

    internal void Edit(RgbDevice d, Action<DeviceLayout> change)
    {
        lock (eng.Sync) change(d.Layout);
        Changed?.Invoke();
    }

    internal void Identify(RgbDevice d) => eng.Identify(d);
    internal bool Paused => eng.Paused;

    // which ARGB header (0 = D_LED1, 1 = D_LED2, 2 = D_LED3) a device is, or -1
    internal static int Header(RgbDevice d) => d.Zones.Count == 0 ? -1 : Engine.LightEngine.HeaderOf(d.Zones[0].Name);

    internal int HeaderCount(int h) => cfg.ArgbLeds != null && cfg.ArgbLeds.Length > h ? cfg.ArgbLeds[h] : 0;

    // LED counter: the header is driven with room for CountMax LEDs and lit up to the number being counted
    internal int Counting => cfg.CountingHeader;
    internal void StartCount(int h, int n)
    {
        lock (eng.Sync) cfg.CountingHeader = h;
        eng.CountLeds = Math.Clamp(n, 1, AppConfig.CountMax);
        eng.CountHeader = h;
        eng.Reconnect();
    }
    internal void SetCount(int n) { eng.CountLeds = Math.Clamp(n, 1, AppConfig.CountMax); eng.Touch(); }
    internal int CountNow => eng.CountLeds;
    internal void EndCount(bool save)
    {
        int h = cfg.CountingHeader;
        if (h < 0) return;
        eng.CountHeader = -1;
        lock (eng.Sync) cfg.CountingHeader = -1;
        if (save && HeaderCount(h) != eng.CountLeds) SetHeaderCount(h, eng.CountLeds);   // reconnects
        else eng.Reconnect();
    }

    internal void SetHeaderCount(int h, int n)
    {
        var cur = new int[Math.Max(Math.Max(2, h + 1), cfg.ArgbLeds?.Length ?? 0)];
        cfg.ArgbLeds?.CopyTo(cur, 0);
        if (cur[h] == n) return;
        cur[h] = n;
        lock (eng.Sync) cfg.ArgbLeds = cur;
        Changed?.Invoke();
        eng.Reconnect();
    }
}

// One device. Collapsed: switch, name, live LEDs, colours. Expanded: name, brightness, Identify, LED count.
sealed class DeviceRow : Panel
{
    public const int HeadH = 72, Detail = 70;
    public readonly RgbDevice Device;
    readonly DevicesPage page;
    readonly Check on = new("") { Width = 24, Height = 24 };
    readonly List<Swatch> swatches = new();
    readonly Swatch effect, custom;
    readonly FlatBtn more;
    // the colour buttons and the chevron sit in one fixed-size holder at the right: resizing the window
    // moves this one control instead of ten (each moved control costs about 1 ms per step of a drag)
    readonly Panel tools = new() { Margin = new Padding(0), TabStop = false };
    readonly Field name = new("Name", "Device name") { Width = 220 };
    readonly Slider bright = new() { Minimum = 0, Maximum = 100, AutoSize = false, Width = 220 };
    readonly FlatBtn identify;
    readonly Field leds = new("Detect", "LEDs on this header") { Width = 80 };
    readonly FlatBtn countBtn;
    readonly Label ledsLabel = new() { Text = "LEDs on header", AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Small };
    readonly Label nameLabel = new() { Text = "Name", AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Small };
    bool expanded, syncing;
    Color[] last = Array.Empty<Color>();

    static readonly (string Name, Color C)[] Palette =
    {
        ("Red", Color.FromArgb(255, 32, 48)), ("Orange", Color.FromArgb(255, 122, 16)), ("Yellow", Color.FromArgb(255, 210, 26)),
        ("Green", Color.FromArgb(34, 224, 106)), ("Cyan", Color.FromArgb(24, 216, 240)), ("Blue", Color.FromArgb(42, 91, 255)),
        ("Purple", Color.FromArgb(154, 60, 255)), ("Pink", Color.FromArgb(255, 60, 180)), ("White", Color.White),
    };

    public DeviceRow(RgbDevice d, DevicesPage owner)
    {
        Device = d;
        page = owner;
        BackColor = Theme.Panel;
        Height = HeadH;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleName = d.DisplayName;
        AccessibleRole = AccessibleRole.Grouping;
        Cursor = Cursors.Hand;
        Theme.Tips.SetToolTip(this, d.Name);

        on.AccessibleName = $"Light {d.DisplayName}";
        on.Tip = "Turn this device's lights on or off";
        on.CheckedChanged += (_, _) => { if (!syncing) page.Edit(d, l => l.Enabled = on.Checked); Invalidate(); };
        Controls.Add(on);

        effect = new Swatch(null, "Effect") { Tip = "Follow the effect that's playing" };
        effect.Click += (_, _) => SetColor("");
        AddSwatch(effect);
        foreach (var (n, c) in Palette)
        {
            var s = new Swatch(c, n) { Tip = n };
            s.Click += (_, _) => SetColor(ColorTranslator.ToHtml(c));
            AddSwatch(s);
        }
        custom = new Swatch(null, "Other color") { Custom = true, Tip = "Pick any color" };
        custom.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { FullOpen = true, Color = Current ?? Color.White };
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK) SetColor(ColorTranslator.ToHtml(dlg.Color));
        };
        AddSwatch(custom);

        more = new FlatBtn("", () => page.Toggle(Device), BtnKind.Quiet, "\uE70D") { Width = 28, Height = 28, AccessibleName = "More settings", Tip = "Name, brightness, Identify" };
        tools.Controls.Add(more);
        tools.Size = new Size(SwatchesW + 16 + more.Width, 28);
        int sx = 0;
        foreach (var s in swatches) { s.SetBounds(sx, 2, 24, 24); sx += 30; }
        more.Location = new Point(SwatchesW + 16, 0);
        tools.BackColor = BackColor;
        tools.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) page.Toggle(Device); };   // the gaps act like the row
        Controls.Add(tools);

        // saved as you type, so nothing that re-reads the device (a colour click, a rescan) can drop an unsaved name
        name.Box.TextChanged += (_, _) => SaveName();
        name.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SelectNextControl(name, true, true, true, true); } };
        bright.Caption = "Brightness";
        bright.Format = v => v + "%";
        bright.ValueChanged += (_, _) => { if (!syncing) page.Edit(d, l => l.Brightness = bright.Value / 100f); };
        identify = new FlatBtn("Identify", () => page.Identify(Device), BtnKind.Normal, "\uE7B3") { Tip = "Flash this device white for 3 seconds" };
        identify.Fit();
        leds.Box.Leave += (_, _) => { if (!CountingHere) SaveLeds(); };
        leds.Box.KeyDown += (_, e) =>
        {
            if (CountingHere)
            {
                int step = e.KeyCode switch { Keys.Up or Keys.Right => 1, Keys.Down or Keys.Left => -1, Keys.PageUp => 10, Keys.PageDown => -10, _ => 0 };
                if (step != 0) { e.SuppressKeyPress = e.Handled = true; page.SetCount(page.CountNow + step); ShowCount(); return; }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; StopCount(false); return; }
            }
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (CountingHere) StopCount(true); else SaveLeds(); }
        };
        leds.Box.TextChanged += (_, _) =>
        {
            if (CountingHere && !syncing && int.TryParse(leds.Box.Text.Trim(), out int n) && n > 0) page.SetCount(n);
        };
        Theme.Tips.SetToolTip(leds.Box, "How many LEDs are on this ARGB header. Leave empty to detect, or press Count to find out.");
        countBtn = new FlatBtn("Count", null, BtnKind.Quiet, "\uE8EF")
        {
            Tip = "Lights this header green up to the number in the box. Press the arrow keys until the white LED is the last one on your last fan or strip, then Done.",
        };
        countBtn.Click += (_, _) =>
        {
            if (CountingHere) { StopCount(true); return; }
            int h = DevicesPage.Header(Device);
            if (h < 0) return;
            page.EndCount(false);
            page.StartCount(h, page.HeaderCount(h) > 0 ? page.HeaderCount(h) : Math.Max(1, Device.LedCount));
            ShowCount();
            leds.Box.Focus();
        };
        countBtn.Fit();
        foreach (Control c in new Control[] { nameLabel, name, bright, identify, leds, ledsLabel, countBtn }) { c.Visible = false; Controls.Add(c); }

        int t = 0;
        foreach (Control c in new Control[] { on, tools, name, bright, identify, leds }) c.TabIndex = t++;
        t = 0;
        foreach (Control c in swatches.Concat<Control>(new[] { more })) c.TabIndex = t++;
        Sync();
    }

    void AddSwatch(Swatch s) { swatches.Add(s); tools.Controls.Add(s); }

    Color? Current => string.IsNullOrEmpty(Device.Layout.Color) ? null : TryColor(Device.Layout.Color);
    static Color? TryColor(string hex) { try { return ColorTranslator.FromHtml(hex); } catch { return null; } }

    void SetColor(string hex)
    {
        page.Edit(Device, l => l.Color = hex);
        Sync();
    }

    void SaveName()
    {
        if (syncing) return;
        string v = name.Box.Text.Trim();
        if (v == (Device.Layout.Label ?? "")) return;
        page.Edit(Device, l => l.Label = v);
        AccessibleName = Device.DisplayName;
        Invalidate();
    }

    bool CountingHere => page.Counting >= 0 && page.Counting == DevicesPage.Header(Device);

    // the counter's number in the box, and the button and caption for counting or not
    void ShowCount()
    {
        bool was = syncing;
        syncing = true;
        leds.Box.Text = page.CountNow.ToString();
        leds.Box.SelectionStart = leds.Box.Text.Length;
        syncing = was;
        CountUi();
    }

    void CountUi()
    {
        bool c = CountingHere;
        string text = c ? "Done" : "Count";
        if (countBtn.Text == text) return;
        countBtn.Text = text;
        countBtn.Fit();
        ledsLabel.Text = c ? "Press \u2191 \u2193 until white is the last LED" : "LEDs on header";
        PerformLayout();
    }

    // after a rescan rebuilt this row in the middle of counting
    public void ResumeCount()
    {
        if (!CountingHere) return;
        ShowCount();
        leds.Box.Focus();
    }

    void StopCount(bool save)
    {
        page.EndCount(save);
        Sync();
    }

    void SaveLeds()
    {
        int h = DevicesPage.Header(Device);
        if (syncing || h < 0) return;
        string v = leds.Box.Text.Trim();
        int n = v.Length == 0 ? 0 : int.TryParse(v, out int k) ? Math.Clamp(k, 0, 1024) : -1;
        if (n < 0) { leds.Box.Text = page.HeaderCount(h) is > 0 and var c ? c.ToString() : ""; return; }
        page.SetHeaderCount(h, n);
    }

    // read the device's settings back into the controls
    public void Sync()
    {
        syncing = true;
        on.Checked = Device.Layout.Enabled;
        var cur = Current;
        bool inPalette = false;
        foreach (var s in swatches)
        {
            if (s == effect) s.Selected = cur == null;
            else if (s == custom) continue;
            else { s.Selected = cur != null && s.Color.Value.ToArgb() == cur.Value.ToArgb(); inPalette |= s.Selected; }
        }
        custom.Selected = cur != null && !inPalette;
        custom.Color = custom.Selected ? cur : null;
        if (!name.Box.Focused) name.Box.Text = Device.Layout.Label ?? "";
        name.Box.PlaceholderText = Device.ShortName ?? Device.Name;
        bright.Value = (int)Math.Round(Math.Clamp(Device.Layout.Brightness, 0, 1) * 100);
        int h = DevicesPage.Header(Device);
        if (CountingHere) ShowCount();
        else { leds.Box.Text = h >= 0 && page.HeaderCount(h) > 0 ? page.HeaderCount(h).ToString() : ""; CountUi(); }
        AccessibleName = Device.DisplayName;
        syncing = false;
        Invalidate();
    }

    public bool Expanded
    {
        get => expanded;
        set
        {
            if (expanded == value) return;
            expanded = value;
            Height = HeadH + (value ? Detail : 0);
            BackColor = tools.BackColor = value ? Theme.Input : Theme.Panel;   // the swatches and fields clear to their parent's colour
            bool hdr = DevicesPage.Header(Device) >= 0;
            nameLabel.Visible = name.Visible = bright.Visible = identify.Visible = value;
            leds.Visible = ledsLabel.Visible = countBtn.Visible = value && hdr;
            if (!value && CountingHere) StopCount(false);
            more.Glyph = value ? "\uE70E" : "\uE70D";
            more.AccessibleName = value ? "Fewer settings" : "More settings";
            PerformLayout();
            Invalidate();
        }
    }

    public void RefreshLeds()
    {
        var shown = Device.Shown;
        if (shown.Length == last.Length && shown.AsSpan().SequenceEqual(last)) return;
        last = (Color[])shown.Clone();
        Invalidate(StripRect);
    }

    // where things go: switch | name | LEDs (fills) | swatches | more
    const int NameW = 210;
    int SwatchesW => swatches.Count * 30 - 6;
    Rectangle StripRect
    {
        get
        {
            int x = 52 + NameW + 12, right = Width - 16 - 28 - 16 - SwatchesW - 18;
            return new Rectangle(x, 18, Math.Max(0, right - x), HeadH - 36);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (more == null) return;   // setting Height in the constructor lays out before the controls exist
        int cy = HeadH / 2;
        on.Location = new Point(16, cy - on.Height / 2);
        tools.Location = new Point(Width - 16 - tools.Width, cy - tools.Height / 2);
        if (!expanded) return;
        // one line of captions (the slider draws its own), one line of inputs under it
        int y = HeadH + 8, field = y + 18;
        nameLabel.Location = new Point(52, y);
        name.Location = new Point(52, field);
        bright.Location = new Point(name.Right + 28, y - 2);
        identify.Location = new Point(bright.Right + 28, field);
        ledsLabel.Location = new Point(identify.Right + 28, y);
        leds.Location = new Point(identify.Right + 28, field);
        countBtn.Location = new Point(leds.Right + 6, field + (leds.Height - countBtn.Height) / 2);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Y < HeadH) page.Toggle(Device);
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 10))
        {
            using var b = new SolidBrush(BackColor);
            g.FillPath(b, path);
            if (expanded) { using var p = new Pen(Theme.Line); g.DrawPath(p, path); }
        }
        bool lit = Device.Layout.Enabled;
        var nr = new Rectangle(52, 15, NameW, 22);
        TextRenderer.DrawText(g, Device.DisplayName, Theme.Head, nr, lit ? Theme.Text : Theme.Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Device.Summary, Theme.Small, new Rectangle(52, 37, NameW, 20), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        DrawLeds(g, StripRect);
        if (expanded) { using var p = new Pen(Theme.Line); g.DrawLine(p, 16, HeadH, Width - 16, HeadH); }
    }

    // the device's real LED colours, as dots; long devices show every n-th LED
    void DrawLeds(Graphics g, Rectangle r)
    {
        if (r.Width < 20) return;
        var shown = Device.Shown;
        int n = shown.Length;
        if (n == 0) return;
        const float pitch = 9f, dot = 6f;
        int fit = Math.Max(1, (int)(r.Width / pitch));
        int rowsOf = n > fit && n <= fit * 3 ? (int)Math.Ceiling(n / (float)fit) : 1;
        int perRow = (int)Math.Ceiling(Math.Min(n, fit * rowsOf) / (float)rowsOf);
        int total = perRow * rowsOf;
        float y0 = r.Top + (r.Height - rowsOf * pitch) / 2 + (pitch - dot) / 2;
        // mid-drag every row repaints at each step: plain dots without the glow keep that cheap
        bool fast = LiveResize.Active;
        if (fast) g.SmoothingMode = SmoothingMode.HighSpeed;
        using var b = new SolidBrush(Color.Black);
        using var glow = new SolidBrush(Color.Black);
        for (int k = 0; k < total; k++)
        {
            int i = total >= n ? k : (int)((long)k * n / total);
            if (i >= n) break;
            var c = Device.Layout.Enabled ? shown[i] : Color.Black;
            float x = r.Left + (k % perRow) * pitch, y = y0 + (k / perRow) * pitch;
            int lum = Math.Max(c.R, Math.Max(c.G, c.B));
            if (lum > 24 && !fast)
            {
                glow.Color = Color.FromArgb(Math.Min(70, lum / 3), c);
                g.FillEllipse(glow, x - 2, y - 2, dot + 4, dot + 4);
            }
            // a dark LED still shows as a faint dot so the strip reads as LEDs
            b.Color = Color.FromArgb(Math.Max((int)c.R, 34), Math.Max((int)c.G, 40), Math.Max((int)c.B, 64));
            g.FillEllipse(b, x, y, dot, dot);
        }
    }
}

// A round colour button. Without a colour it's the "Effect" pill, or the "+" for another colour.
sealed class Swatch : Pressable
{
    public Color? Color { get; set; }
    public bool Custom { get; set; }
    bool selected;
    public bool Selected { get => selected; set { selected = value; Invalidate(); } }
    readonly string label;

    public Swatch(Color? c, string name) { Color = c; label = name; AccessibleName = name; AccessibleRole = AccessibleRole.RadioButton; }
    protected override AccessibleStates ExtraState => selected ? AccessibleStates.Checked : 0;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(3.5f, 3.5f, Width - 8, Height - 8);
        if (Color is Color c)
        {
            using var b = new SolidBrush(c);
            g.FillEllipse(b, r);
        }
        else if (Custom)
        {
            using var p = new Pen(Hover ? Theme.Text : Theme.Dim, 1.2f) { DashStyle = DashStyle.Dot };
            g.DrawEllipse(p, r);
            TextRenderer.DrawText(g, "\uE710", Theme.IconTiny, Rectangle.Round(r), Hover ? Theme.Text : Theme.Dim, Theme.Mid | TextFormatFlags.HorizontalCenter);
        }
        else
        {
            // "follow the effect": a small colour wheel
            using var path = new GraphicsPath();
            path.AddEllipse(r);
            using var pb = new PathGradientBrush(path) { CenterColor = System.Drawing.Color.FromArgb(230, 230, 240) };
            pb.SurroundColors = new[] { System.Drawing.Color.FromArgb(255, 60, 80), System.Drawing.Color.FromArgb(255, 200, 40), System.Drawing.Color.FromArgb(40, 220, 120), System.Drawing.Color.FromArgb(40, 140, 255), System.Drawing.Color.FromArgb(170, 70, 255) };
            g.FillEllipse(pb, r);
        }
        if (selected || Hover || ShowRing)
        {
            using var p = new Pen(selected || ShowRing ? Theme.Text : Theme.Edge, selected ? 2f : 1.5f);
            g.DrawEllipse(p, 1, 1, Width - 3, Height - 3);
        }
    }
}
