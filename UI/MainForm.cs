using System.Diagnostics;
using System.Runtime.InteropServices;
using GlowForge.Engine;
using Microsoft.Win32;

namespace GlowForge.UI;

sealed class MainForm : Form
{
    readonly LightEngine eng;
    readonly AppConfig cfg;
    readonly CanvasView view;
    readonly ComboBox profileBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    readonly Slider brightBar = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Width = 150, Height = 26 };
    readonly CheckBox pauseBox = new() { Text = "Pause lighting" };   // state only; the player bar's play button drives it
    readonly TextBox appsBox = new() { Width = 260, PlaceholderText = "e.g. cs2, valorant, spotify" };
    // One line under the profile name; per-device rates are in its tooltip so the line never wraps.
    readonly Label status = new() { Dock = DockStyle.Top, Height = 20, TextAlign = ContentAlignment.TopLeft, Tag = "dim", AutoEllipsis = true };
    readonly ToolTip statusTip = new();
    string statusTipText;
    readonly Label nowLabel = new() { Dock = DockStyle.Top, Height = 24, Font = Theme.Big, AutoEllipsis = true };
    readonly Label brightLabel = new() { AutoSize = false, Width = 44, Height = 36, TextAlign = ContentAlignment.MiddleLeft, Tag = "dim" };
    IconButton playBtn;
    LedStrip ledStrip;
    Control lightingPage;
    NavButton navLighting, navCooling;
    readonly ThemedCheckedList deviceList = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    readonly Label devName = new() { AutoSize = false, Height = 36, Dock = DockStyle.Fill, Tag = "dim" };
    readonly ComboBox shapeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    readonly Slider devBright = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Dock = DockStyle.Fill };
    FlowLayoutPanel shapeRow;
    Label devBrightLabel;
    readonly ThemedCheckedList layerList = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly Slider opacityBar = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Dock = DockStyle.Fill };
    readonly ComboBox blendBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly ParamPanel paramPanel;
    readonly FanService fans;
    readonly CoolingPanel cooling;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer frameTimer = new() { Interval = 33 };
    readonly System.Windows.Forms.Timer slowTimer = new() { Interval = 250 };
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 1000 };

    bool allowShow, exiting, updatingUi;
    // the devices exactly as shown in deviceList, so a click maps to the right device even right after a rescan
    RgbDevice[] listed = Array.Empty<RgbDevice>();
    Profile manualProfile;
    bool autoSwitched;
    int slowTicks;
    (int, bool, bool) painted;
    readonly SelfUsage usage = new();

    public MainForm(bool startMinimized)
    {
        cfg = AppConfig.Load();
        eng = new LightEngine(cfg);
        fans = new FanService(cfg);
        allowShow = !(startMinimized || cfg.StartMinimized);
        manualProfile = eng.Active;

        Text = "GlowForge";
        Icon = Theme.MakeIcon();
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        MinimumSize = new Size(1000, 620);
        Size = new Size(1360, 820);
        StartPosition = FormStartPosition.CenterScreen;

        view = new CanvasView(eng) { Dock = DockStyle.Fill };
        paramPanel = new ParamPanel(eng.Sync) { Dock = DockStyle.Fill };

        cooling = new CoolingPanel(fans, cfg) { Dock = DockStyle.Fill, Visible = false };
        lightingPage = BuildLightingPage();
        // docking: the last added is laid out first, so the player bar spans the full width
        Controls.Add(cooling);
        Controls.Add(lightingPage);
        Controls.Add(BuildSidebar());
        Controls.Add(BuildPlayer());
        Theme.Apply(this);
        ShowPage(false);

        tray = new NotifyIcon { Icon = Icon, Text = "GlowForge", Visible = true, ContextMenuStrip = BuildTrayMenu() };
        tray.DoubleClick += (_, _) => ShowWindow();

        view.SelectionChanged += SyncDeviceSelection;
        view.LayoutChanged += MarkDirty;
        eng.DevicesChanged += () => { if (IsHandleCreated) BeginInvoke(RefreshDevices); };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        frameTimer.Tick += (_, _) =>
        {
            bool seen = Visible && WindowState != FormWindowState.Minimized;
            if (seen && !eng.PreviewVisible) { eng.PreviewVisible = true; eng.Touch(); }
            eng.PreviewVisible = seen;
            if (!seen) return;
            // repaint only when the colours changed since the last time
            var now = (eng.FrameVersion, lightingPage.Visible, eng.Paused);
            if (now == painted) return;
            painted = now;
            if (lightingPage.Visible) view.RefreshFrame();
            ledStrip.RefreshFrame();
        };
        slowTimer.Tick += (_, _) => SlowTick();
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); SaveNow(); };

        RefreshProfiles();
        RefreshDevices();
        RefreshLayers();
        updatingUi = true;
        brightBar.Value = (int)Math.Round(cfg.Brightness * 100);
        updatingUi = false;

        cooling.Changed += MarkDirty;
        cooling.RestartAsAdmin += RestartAsAdmin;
        SystemEvents.SessionEnding += OnSessionEnding;

        eng.Start();
        fans.Start();
        frameTimer.Start();
        slowTimer.Start();
    }

    // ---------------- layout ----------------

    Control BuildTop()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(8, 8, 8, 4), WrapContents = false,
        };
        Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(10, 7, 3, 3) };
        Button Btn(string t, Action a, int w = 70)
        {
            var b = new Button { Text = t, Width = w, Height = 27, Margin = new Padding(3, 2, 3, 2) };
            b.Click += (_, _) => a();
            return b;
        }

        profileBox.SelectedIndexChanged += (_, _) =>
        {
            if (updatingUi || profileBox.SelectedIndex < 0) return;
            SetProfile(cfg.Profiles[profileBox.SelectedIndex], manual: true);
        };
        brightBar.ValueChanged += (_, _) =>
        {
            brightLabel.Text = brightBar.Value + "%";
            if (updatingUi) return;
            cfg.Brightness = brightBar.Value / 100f;
            MarkDirty();
        };
        pauseBox.CheckedChanged += (_, _) =>
        {
            eng.Paused = pauseBox.Checked;
            eng.Touch();
            playBtn.Glyph = pauseBox.Checked ? "\uE768" : "\uE769";
        };
        appsBox.TextChanged += (_, _) => { if (updatingUi) return; lock (eng.Sync) eng.Active.Apps = appsBox.Text; MarkDirty(); };

        profileBox.Margin = new Padding(3, 4, 6, 3);
        appsBox.Margin = new Padding(3, 4, 3, 3);
        bar.Controls.AddRange(new Control[]
        {
            L("Profile"), profileBox,
            Btn("New", NewProfile, 52), Btn("Copy", CopyProfile, 52), Btn("Rename", RenameProfile, 66), Btn("Delete", DeleteProfile, 60),
            L("Switch to this profile when these apps run"), appsBox,
        });
        var card = new RoundPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(4, 0, 4, 0) };
        card.Controls.Add(bar);
        return card;
    }

    Control BuildLeft()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Panel, Padding = new Padding(8, 0, 8, 6) };
        t.Controls.Add(Theme.Header("Devices"));
        t.Controls.Add(deviceList);
        t.Controls.Add(Theme.Header("Selected device"));
        t.Controls.Add(devName);

        shapeRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        shapeBox.Items.AddRange(new object[] { "Auto", "Line", "Ring" });
        shapeRow.Controls.Add(new Label { Text = "Shape", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        shapeRow.Controls.Add(shapeBox);
        var rot = new Button { Text = "⟳ 90°", Width = 60, Height = 25 };
        rot.Click += (_, _) => EditDevice(l => l.Rotation = (l.Rotation + 90) % 360);
        shapeRow.Controls.Add(rot);
        t.Controls.Add(shapeRow);

        devBrightLabel = new Label { Text = "Device brightness", AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        t.Controls.Add(devBrightLabel);
        t.Controls.Add(devBright);

        var arrange = new Button { Text = "Auto-arrange all devices", Dock = DockStyle.Fill, Height = 28, Margin = new Padding(0, 8, 0, 0) };
        arrange.Click += (_, _) => { eng.ArrangeAll(); MarkDirty(); };
        t.Controls.Add(arrange);
        t.Controls.Add(new Label
        {
            Text = "Drag devices on the canvas to place them like they sit in your PC. Drag the purple corner to resize.",
            AutoSize = false, Height = 52, Dock = DockStyle.Fill, Tag = "dim", Margin = new Padding(0, 8, 0, 0),
        });

        // Pin every control to its row: rows that are hidden and shown again would otherwise be re-flowed out of order.
        t.RowCount = t.Controls.Count;
        for (int i = 0; i < t.Controls.Count; i++)
        {
            t.RowStyles.Add(new RowStyle(i == 1 ? SizeType.Percent : SizeType.AutoSize, 100));
            t.SetCellPosition(t.Controls[i], new TableLayoutPanelCellPosition(0, i));
        }

        deviceList.ItemCheck += (_, e) =>
        {
            if (updatingUi || e.Index < 0 || e.Index >= listed.Length) return;
            lock (eng.Sync) listed[e.Index].Layout.Enabled = e.NewValue == CheckState.Checked;
            MarkDirty();
        };
        deviceList.SelectedIndexChanged += (_, _) =>
        {
            if (updatingUi) return;
            int i = deviceList.SelectedIndex;
            lock (eng.Sync) view.Selected = i >= 0 && i < listed.Length ? listed[i] : null;
            SyncDeviceSelection();
        };
        shapeBox.SelectedIndexChanged += (_, _) => { if (!updatingUi) EditDevice(l => l.Shape = (string)shapeBox.SelectedItem); };
        devBright.ValueChanged += (_, _) => { if (!updatingUi) EditDevice(l => l.Brightness = devBright.Value / 100f); };
        return t;
    }

    Control BuildRight()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Panel, Padding = new Padding(8, 0, 8, 6) };
        t.Controls.Add(Theme.Header("Layers (top layer first)"));
        t.Controls.Add(layerList);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
        var add = new Button { Text = "+ Add effect", Width = 104, Height = 27 };
        var addMenu = BuildAddMenu();
        add.Click += (_, _) => addMenu.Show(add, new Point(0, add.Height));
        var remove = new Button { Text = "Remove", Width = 70, Height = 27 };
        remove.Click += (_, _) => RemoveLayer();
        var up = new Button { Text = "▲", Width = 36, Height = 27 };
        up.Click += (_, _) => MoveLayer(+1);
        var down = new Button { Text = "▼", Width = 36, Height = 27 };
        down.Click += (_, _) => MoveLayer(-1);
        buttons.Controls.AddRange(new Control[] { add, remove, up, down });
        t.Controls.Add(buttons);

        t.Controls.Add(new Label { Text = "Layer opacity", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
        t.Controls.Add(opacityBar);
        var blendRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        blendRow.Controls.Add(new Label { Text = "Blend", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        blendBox.Items.AddRange(Layer.Blends);
        blendRow.Controls.Add(blendBox);
        t.Controls.Add(blendRow);
        t.Controls.Add(Theme.Header("Effect settings"));
        t.Controls.Add(paramPanel);

        for (int i = 0; i < t.Controls.Count; i++)
        {
            var c = t.Controls[i];
            t.RowStyles.Add(c == layerList ? new RowStyle(SizeType.Absolute, 170) : c == paramPanel ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        }

        layerList.SelectedIndexChanged += (_, _) => { if (!updatingUi) ShowSelectedLayer(); };
        layerList.ItemCheck += (_, e) =>
        {
            if (updatingUi) return;
            var l = LayerAt(e.Index);
            if (l == null) return;
            lock (eng.Sync) l.Enabled = e.NewValue == CheckState.Checked;
            MarkDirty();
        };
        opacityBar.ValueChanged += (_, _) =>
        {
            if (updatingUi) return;
            var l = SelectedLayer();
            if (l == null) return;
            lock (eng.Sync) l.Opacity = opacityBar.Value / 100f;
            MarkDirty();
        };
        blendBox.SelectedIndexChanged += (_, _) =>
        {
            if (updatingUi) return;
            var l = SelectedLayer();
            if (l == null) return;
            lock (eng.Sync) l.Blend = (string)blendBox.SelectedItem;
            UpdateLayerText();
            MarkDirty();
        };
        paramPanel.Changed += MarkDirty;
        return t;
    }

    // Lighting page: profile bar on top, devices card | canvas | layers card.
    Control BuildLightingPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(14, 14, 14, 14) };
        RoundPanel Card(Control inner, DockStyle dock, int width)
        {
            var c = new RoundPanel { Dock = dock, Width = width, Padding = new Padding(6, 6, 6, 6) };
            c.Controls.Add(inner);
            return c;
        }
        var stage = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(14, 0, 14, 0) };
        stage.Controls.Add(view);
        page.Controls.Add(stage);
        page.Controls.Add(Card(BuildLeft(), DockStyle.Left, 262));
        page.Controls.Add(Card(BuildRight(), DockStyle.Right, 340));
        page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 14, BackColor = Theme.Bg });
        page.Controls.Add(BuildTop());
        return page;
    }

    Control BuildSidebar()
    {
        var side = new Panel { Dock = DockStyle.Left, Width = 76, BackColor = Theme.Side };
        var logo = new PictureBox { Dock = DockStyle.Top, Height = 64, SizeMode = PictureBoxSizeMode.CenterImage, Image = Icon.ToBitmap(), BackColor = Theme.Side };
        navLighting = new NavButton("\uEA80", "Lighting") { Dock = DockStyle.Top };
        navCooling = new NavButton("\uE9CA", "Cooling") { Dock = DockStyle.Top };
        var settings = new NavButton("\uE713", "Settings") { Dock = DockStyle.Bottom };
        navLighting.Click += (_, _) => ShowPage(false);
        navCooling.Click += (_, _) => ShowPage(true);
        var menu = BuildSettingsMenu();
        settings.Click += (_, _) => menu.Show(settings, new Point(settings.Width, 0));
        side.Controls.Add(navCooling);
        side.Controls.Add(navLighting);
        side.Controls.Add(logo);
        side.Controls.Add(settings);
        return side;
    }

    // Bottom bar on every page: live LED colours, what's playing, play/pause, profile skip, brightness.
    Control BuildPlayer()
    {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 82, BackColor = Theme.Side };
        ledStrip = new LedStrip(eng) { Dock = DockStyle.Top, Height = 3 };

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Side, Padding = new Padding(18, 10, 18, 10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var now = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Side, Margin = new Padding(0) };
        now.Controls.Add(status);
        now.Controls.Add(nowLabel);
        nowLabel.Cursor = Cursors.Hand;
        nowLabel.Click += (_, _) => ShowPage(false);

        var controls = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Side, Margin = new Padding(0), Anchor = AnchorStyles.None };
        var prev = new IconButton("\uE892", "Previous profile") { Margin = new Padding(4, 6, 4, 0) };
        playBtn = new IconButton("\uE769", "Pause or resume lighting (Ctrl+Alt+L)", 44) { Primary = true, Margin = new Padding(6, 2, 6, 0) };
        var next = new IconButton("\uE893", "Next profile (Ctrl+Alt+P)") { Margin = new Padding(4, 6, 4, 0) };
        prev.Click += (_, _) => PrevProfile();
        playBtn.Click += (_, _) => pauseBox.Checked = !pauseBox.Checked;
        next.Click += (_, _) => NextProfile();
        controls.Controls.AddRange(new Control[] { prev, playBtn, next });

        var right = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Theme.Side, Margin = new Padding(0) };
        var sun = new Label { Text = "\uE706", Font = new Font(Theme.IconFont, 12f), AutoSize = false, Width = 28, Height = 36, TextAlign = ContentAlignment.MiddleCenter, Tag = "dim" };
        brightBar.Width = 170; brightBar.Height = 36; brightBar.Margin = new Padding(0);
        new ToolTip().SetToolTip(brightBar, "Brightness (Ctrl+Alt+PgUp / PgDn)");
        right.Controls.AddRange(new Control[] { brightLabel, brightBar, sun });

        grid.Controls.Add(now, 0, 0);
        grid.Controls.Add(controls, 1, 0);
        grid.Controls.Add(right, 2, 0);
        bar.Controls.Add(grid);
        bar.Controls.Add(ledStrip);
        return bar;
    }

    ContextMenuStrip BuildAddMenu()
    {
        var m = DarkMenu();
        foreach (var group in Effects.Catalog.GroupBy(e => e.Category))
        {
            var sub = new ToolStripMenuItem(group.Key);
            foreach (var fx in group)
            {
                var id = fx.Id;
                sub.DropDownItems.Add(fx.Name, null, (_, _) => AddLayer(id));
            }
            m.Items.Add(sub);
        }
        return m;
    }

    ContextMenuStrip BuildSettingsMenu()
    {
        var m = DarkMenu();
        var fps = new ToolStripMenuItem("Frame rate");
        foreach (var f in new[] { 30, 60, 90 })
        {
            var item = new ToolStripMenuItem($"{f} FPS") { Tag = f };
            item.Click += (_, _) => { cfg.Fps = f; MarkDirty(); };
            fps.DropDownItems.Add(item);
        }
        fps.DropDownOpening += (_, _) => { foreach (ToolStripMenuItem i in fps.DropDownItems) i.Checked = (int)i.Tag == cfg.Fps; };
        var startup = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        startup.Click += (_, _) =>
        {
            var msg = Startup.Set(startup.Checked);
            if (msg != null) MessageBox.Show(this, msg, "GlowForge", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        var minimized = new ToolStripMenuItem("Start minimized to tray") { CheckOnClick = true };
        minimized.Click += (_, _) => { cfg.StartMinimized = minimized.Checked; MarkDirty(); };
        var address = new ToolStripMenuItem("OpenRGB address…");
        address.Click += (_, _) =>
        {
            var v = InputBox.Ask(this, "OpenRGB SDK server (host:port)", $"{cfg.Host}:{cfg.Port}");
            if (v == null) return;
            var parts = v.Split(':');
            cfg.Host = parts[0];
            if (parts.Length > 1 && int.TryParse(parts[1], out int port)) cfg.Port = port;
            MarkDirty();
            eng.Reconnect();
        };
        var reconnect = new ToolStripMenuItem("Rescan devices");
        reconnect.Click += (_, _) => eng.Reconnect();
        var argb = new ToolStripMenuItem("ARGB fan/strip LED counts…");
        argb.Click += (_, _) =>
        {
            var cur = cfg.ArgbLeds ?? new[] { 0, 0 };
            var v = InputBox.Ask(this, "LEDs on D_LED1, D_LED2 (0 = auto)", $"{cur[0]}, {cur[1]}");
            if (v == null) return;
            var parts = v.Split(',', ';', ' ').Where(s => s.Length > 0).Select(s => int.TryParse(s, out int n) ? Math.Clamp(n, 0, 1024) : 0).ToArray();
            cfg.ArgbLeds = new[] { parts.ElementAtOrDefault(0), parts.ElementAtOrDefault(1) };
            MarkDirty();
            eng.Reconnect();
        };
        var test = new ToolStripMenuItem("Test ARGB headers (D_LED1 red, D_LED2 blue)") { CheckOnClick = true };
        test.Click += (_, _) => { eng.TestHeaders = test.Checked; eng.Touch(); };
        m.Opening += (_, _) => test.Checked = eng.TestHeaders;
        var useOrgb = new ToolStripMenuItem("Also use OpenRGB (for other devices)") { CheckOnClick = true };
        useOrgb.Click += (_, _) => { cfg.UseOpenRgb = useOrgb.Checked; MarkDirty(); eng.Reconnect(); };
        m.Opening += (_, _) => useOrgb.Checked = cfg.UseOpenRgb;
        var folder = new ToolStripMenuItem("Open settings folder");
        folder.Click += (_, _) => Process.Start("explorer.exe", AppContext.BaseDirectory);
        var keys = new ToolStripMenuItem("Hotkeys: Ctrl+Alt+P next profile · Ctrl+Alt+L pause · Ctrl+Alt+PgUp/PgDn brightness") { Enabled = false };
        m.Items.AddRange(new ToolStripItem[] { fps, startup, minimized, new ToolStripSeparator(), reconnect, argb, test, useOrgb, address, folder, new ToolStripSeparator(), keys });
        m.Opening += (_, _) => { startup.Checked = Startup.IsOn; minimized.Checked = cfg.StartMinimized; };
        return m;
    }

    ContextMenuStrip BuildTrayMenu()
    {
        var m = DarkMenu();
        var profiles = new ToolStripMenuItem("Profile");
        profiles.DropDownItems.Add("-");
        profiles.DropDownOpening += (_, _) =>
        {
            profiles.DropDownItems.Clear();
            foreach (var p in cfg.Profiles)
            {
                var prof = p;
                var it = new ToolStripMenuItem(p.Name) { Checked = p == eng.Active };
                it.Click += (_, _) => SetProfile(prof, manual: true);
                profiles.DropDownItems.Add(it);
            }
        };
        var pause = new ToolStripMenuItem("Pause lighting");
        pause.Click += (_, _) => pauseBox.Checked = !pauseBox.Checked;
        m.Items.Add("Open GlowForge", null, (_, _) => ShowWindow());
        m.Items.Add(profiles);
        m.Items.Add(pause);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Exit", null, (_, _) => ExitApp());
        m.Opening += (_, _) => pause.Checked = pauseBox.Checked;
        return m;
    }

    static ContextMenuStrip DarkMenu() => new() { Renderer = new ToolStripProfessionalRenderer(new DarkColors()), ForeColor = Theme.Text, BackColor = Theme.Panel };

    sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Panel;
        public override Color ImageMarginGradientBegin => Theme.Panel;
        public override Color ImageMarginGradientMiddle => Theme.Panel;
        public override Color ImageMarginGradientEnd => Theme.Panel;
        public override Color MenuItemSelected => Theme.Hover;
        public override Color MenuItemBorder => Theme.Hover;
        public override Color MenuBorder => Theme.Line;
        public override Color SeparatorDark => Theme.Line;
        public override Color CheckBackground => Theme.Accent;
        public override Color CheckSelectedBackground => Theme.AccentHi;
        public override Color CheckPressedBackground => Theme.AccentHi;
    }

    // ---------------- profiles ----------------

    void RefreshProfiles()
    {
        updatingUi = true;
        profileBox.Items.Clear();
        foreach (var p in cfg.Profiles) profileBox.Items.Add(p.Name);
        profileBox.SelectedIndex = cfg.Profiles.IndexOf(eng.Active);
        nowLabel.Text = eng.Active.Name;
        appsBox.Text = eng.Active.Apps;
        updatingUi = false;
    }

    void SetProfile(Profile p, bool manual)
    {
        lock (eng.Sync) eng.Active = p;
        eng.Touch();
        if (manual)
        {
            manualProfile = p;
            autoSwitched = false;
            cfg.ActiveProfile = p.Name;
            MarkDirty();
        }
        RefreshProfiles();
        RefreshLayers();
        tray.Text = "GlowForge – " + Trim(p.Name, 50);
    }

    static string Trim(string s, int n) => s.Length <= n ? s : s[..n];

    string UniqueName(string baseName)
    {
        var name = baseName;
        for (int i = 2; cfg.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{baseName} {i}";
        return name;
    }

    void NewProfile()
    {
        var name = InputBox.Ask(this, "New profile", UniqueName("My profile"));
        if (name == null) return;
        var p = new Profile { Name = UniqueName(name), Layers = { Layer.Make("rainbow") } };
        lock (eng.Sync) cfg.Profiles.Add(p);
        SetProfile(p, true);
    }

    void CopyProfile()
    {
        Profile p;
        lock (eng.Sync) { p = eng.Active.Clone(UniqueName(eng.Active.Name + " copy")); cfg.Profiles.Add(p); }
        SetProfile(p, true);
    }

    void RenameProfile()
    {
        var name = InputBox.Ask(this, "Rename profile", eng.Active.Name);
        if (name == null || name == eng.Active.Name) return;
        // a different name for this same profile (even just in other capitals) isn't a clash with itself
        eng.Active.Name = name.Equals(eng.Active.Name, StringComparison.OrdinalIgnoreCase) ? name : UniqueName(name);
        cfg.ActiveProfile = eng.Active.Name;
        RefreshProfiles();
        MarkDirty();
    }

    void DeleteProfile()
    {
        if (cfg.Profiles.Count <= 1) return;
        if (MessageBox.Show(this, $"Delete profile \"{eng.Active.Name}\"?", "GlowForge", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Profile next;
        lock (eng.Sync)
        {
            int i = cfg.Profiles.IndexOf(eng.Active);
            cfg.Profiles.RemoveAt(i);
            next = cfg.Profiles[Math.Min(i, cfg.Profiles.Count - 1)];
        }
        SetProfile(next, true);
    }

    void PrevProfile()
    {
        int n = cfg.Profiles.Count;
        SetProfile(cfg.Profiles[(cfg.Profiles.IndexOf(eng.Active) - 1 + n) % n], true);
    }

    void NextProfile()
    {
        int i = (cfg.Profiles.IndexOf(eng.Active) + 1) % cfg.Profiles.Count;
        SetProfile(cfg.Profiles[i], true);
        tray.ShowBalloonTip(1200, "GlowForge", eng.Active.Name, ToolTipIcon.None);
    }

    // ---------------- layers ----------------

    Layer LayerAt(int listIndex)
    {
        var layers = eng.Active.Layers;
        int i = layers.Count - 1 - listIndex;
        return i >= 0 && i < layers.Count ? layers[i] : null;
    }

    Layer SelectedLayer() => layerList.SelectedIndex >= 0 ? LayerAt(layerList.SelectedIndex) : null;

    static string LayerText(Layer l) => l.Blend == "Normal" ? l.Effect.Name : $"{l.Effect.Name}  ·  {l.Blend}";

    void RefreshLayers(int select = 0)
    {
        updatingUi = true;
        layerList.Items.Clear();
        var layers = eng.Active.Layers;
        for (int i = layers.Count - 1; i >= 0; i--) layerList.Items.Add(LayerText(layers[i]), layers[i].Enabled);
        if (layerList.Items.Count > 0) layerList.SelectedIndex = Math.Clamp(select, 0, layerList.Items.Count - 1);
        updatingUi = false;
        ShowSelectedLayer();
    }

    void UpdateLayerText()
    {
        var l = SelectedLayer();
        if (l == null) return;
        updatingUi = true;
        layerList.Items[layerList.SelectedIndex] = LayerText(l);
        updatingUi = false;
    }

    void ShowSelectedLayer()
    {
        var l = SelectedLayer();
        updatingUi = true;
        opacityBar.Enabled = blendBox.Enabled = l != null;
        if (l != null)
        {
            opacityBar.Value = (int)Math.Round(l.Opacity * 100);
            blendBox.SelectedItem = l.Blend;
        }
        updatingUi = false;
        paramPanel.ShowEffect(l?.Effect);
    }

    void AddLayer(string id)
    {
        var l = Layer.Make(id);
        var fx = l.Effect;
        if (fx.Category == "Reactive" || fx.Id == "sweep" || fx.Id == "spectrum" || fx.Id == "pulse") l.Blend = "Normal";
        lock (eng.Sync) eng.Active.Layers.Add(l);
        RefreshLayers(0);
        MarkDirty();
    }

    void RemoveLayer()
    {
        var l = SelectedLayer();
        if (l == null) return;
        int sel = layerList.SelectedIndex;
        lock (eng.Sync) eng.Active.Layers.Remove(l);
        RefreshLayers(sel);
        MarkDirty();
    }

    void MoveLayer(int dir)
    {
        var l = SelectedLayer();
        if (l == null) return;
        var layers = eng.Active.Layers;
        int i = layers.IndexOf(l), j = i + dir;
        if (j < 0 || j >= layers.Count) return;
        lock (eng.Sync) { layers[i] = layers[j]; layers[j] = l; }
        RefreshLayers(layers.Count - 1 - j);
        MarkDirty();
    }

    // ---------------- devices ----------------

    void RefreshDevices()
    {
        updatingUi = true;
        deviceList.Items.Clear();
        lock (eng.Sync)
        {
            listed = eng.Devices.ToArray();
            foreach (var d in listed)
                deviceList.Items.Add($"{d.Name}  ({d.TypeName}, {d.LedCount} LEDs)", d.Layout.Enabled);
            if (view.Selected != null && !eng.Devices.Contains(view.Selected)) view.ClearSelection();
        }
        updatingUi = false;
        SyncDeviceSelection();
    }

    void SyncDeviceSelection()
    {
        updatingUi = true;
        var d = view.Selected;
        int idx;
        idx = d == null ? -1 : Array.IndexOf(listed, d);
        if (idx < deviceList.Items.Count) deviceList.SelectedIndex = idx;
        // With nothing selected, hide the per-device controls instead of showing dead (white, disabled) ones.
        shapeRow.Visible = devBrightLabel.Visible = devBright.Visible = d != null;
        if (d != null)
        {
            devName.Text = $"{d.Name}\n{(string.IsNullOrEmpty(d.Vendor) ? d.TypeName : d.Vendor + " · " + d.TypeName)} · {d.LedCount} LEDs";
            shapeBox.SelectedItem = d.Layout.Shape;
            devBright.Value = (int)Math.Round(Math.Clamp(d.Layout.Brightness, 0, 1) * 100);
        }
        else devName.Text = "Click a device on the canvas";
        updatingUi = false;
        view.Invalidate();
    }

    void EditDevice(Action<DeviceLayout> change)
    {
        var d = view.Selected;
        if (d == null) return;
        lock (eng.Sync) change(d.Layout);
        MarkDirty();
    }

    // ---------------- background work ----------------

    void SlowTick()
    {
        status.Text = eng.Paused ? "Paused. The lights are off until you press play."
            : $"{(eng.Idle ? "Colours not changing" : $"{eng.Fps:0} FPS")} · {eng.Status}{(autoSwitched ? " · switched automatically for a running app" : "")}";
        if (eng.TestHeaders) status.Text = eng.TestInfo + "    Untick Settings > Test ARGB headers to stop.";
        if (slowTicks % 8 == 0) usage.Update();
        var tip = (eng.Paused ? "" : eng.TestHeaders ? status.Text : eng.LedReport) + "\nGlowForge uses " + usage.Text;
        if (tip != statusTipText) { statusTipText = tip; statusTip.SetToolTip(status, tip); }

        if (eng.NeedsKeys && !KeyHook.Installed) KeyHook.Install();
        else if (!eng.NeedsKeys && KeyHook.Installed) KeyHook.Uninstall();

        if (++slowTicks % 4 != 0) return;
        var exe = Foreground.ExeName();
        if (exe == null || exe.Equals("GlowForge", StringComparison.OrdinalIgnoreCase)) return;
        var match = cfg.Profiles.FirstOrDefault(p => p.MatchesApp(exe));
        if (match != null && match != eng.Active)
        {
            if (!autoSwitched) manualProfile = eng.Active;
            SetProfile(match, manual: false);
            autoSwitched = true;
        }
        else if (match == null && autoSwitched)
        {
            autoSwitched = false;
            SetProfile(cfg.Profiles.Contains(manualProfile) ? manualProfile : cfg.Profiles[0], manual: false);
        }
    }

    void MarkDirty() { eng.Touch(); saveTimer.Stop(); saveTimer.Start(); }

    // Lights off while the PC sleeps; on wake, find and set up every device again,
    // because controllers can come back from sleep running their own built-in effect.
    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { fans.Sleep(); eng.Sleep(); }
        else if (e.Mode == PowerModes.Resume) { eng.Wake(); fans.Wake(); }
    }

    // Logoff or shutdown: the fans go back to the BIOS before Windows ends the process.
    void OnSessionEnding(object sender, SessionEndingEventArgs e) => fans.RestoreAll();

    void ShowPage(bool coolingPage)
    {
        SuspendLayout();
        lightingPage.Visible = !coolingPage;
        cooling.Visible = coolingPage;
        navLighting.Selected = !coolingPage;
        navCooling.Selected = coolingPage;
        ResumeLayout();
    }

    // PawnIO only opens for administrators. The new copy waits for this one to close (see Program.cs).
    void RestartAsAdmin()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--elevated-restart") { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception) { return; }   // the user said no to the UAC prompt
        ExitApp();
    }

    void SaveNow()
    {
        try { lock (eng.Sync) cfg.Save(); }
        catch (Exception ex) { status.Text = "  Could not save settings: " + ex.Message; }
    }

    // ---------------- startup / tray / hotkeys ----------------

    protected override void SetVisibleCore(bool value)
    {
        if (!allowShow)
        {
            value = false;
            if (!IsHandleCreated) CreateHandle();
        }
        base.SetVisibleCore(value);
    }

    void ShowWindow()
    {
        allowShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    // "GlowForge.exe --exit" closes the running copy the normal way (fans back to BIOS, lights off).
    // The message is let through UIPI so a non-admin command can close an admin copy.
    static readonly int ExitMsg = RegisterWindowMessage("GlowForge_Exit");

    public static void AskRunningCopyToExit()
    {
        // the fan guard ends by itself right after GlowForge does, but it must be gone too before a rebuild
        var procs = Process.GetProcessesByName("GlowForge").Concat(Process.GetProcessesByName(FanGuard.ProcessName)).Where(p => p.Id != Environment.ProcessId).ToList();
        var pids = procs.Select(p => (uint)p.Id).ToHashSet();
        // every top-level window of a running GlowForge, hidden ones too (it lives in the tray)
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pids.Contains(pid)) PostMessage(hwnd, ExitMsg, IntPtr.Zero, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
        // an admin copy can't be waited on from a normal one, so look for the process ids instead
        for (int i = 0; i < 150 && Process.GetProcesses().Any(p => pids.Contains((uint)p.Id)); i++) Thread.Sleep(100);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ChangeWindowMessageFilterEx(Handle, ExitMsg, 1, IntPtr.Zero);
        Theme.DarkTitle(Handle);
        RegisterHotKey(Handle, 1, 0x3, (uint)Keys.P);
        RegisterHotKey(Handle, 2, 0x3, (uint)Keys.L);
        RegisterHotKey(Handle, 3, 0x3, (uint)Keys.PageUp);
        RegisterHotKey(Handle, 4, 0x3, (uint)Keys.PageDown);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == ExitMsg && ExitMsg != 0) { ExitApp(); return; }
        if (m.Msg == 0x0312)
        {
            switch ((int)m.WParam)
            {
                case 1: NextProfile(); break;
                case 2: pauseBox.Checked = !pauseBox.Checked; break;
                case 3: brightBar.Value = Math.Min(100, brightBar.Value + 10); break;
                case 4: brightBar.Value = Math.Max(0, brightBar.Value - 10); break;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        Shutdown();
        base.OnFormClosing(e);
    }

    void ExitApp()
    {
        exiting = true;
        Close();
    }

    bool shutDown;
    void Shutdown()
    {
        if (shutDown) return;
        shutDown = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        fans.Dispose();
        frameTimer.Stop(); slowTimer.Stop();
        saveTimer.Stop();
        SaveNow();
        KeyHook.Uninstall();
        for (int i = 1; i <= 4; i++) UnregisterHotKey(Handle, i);
        eng.Dispose();
        tray.Visible = false;
        tray.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc fn, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, int msg, uint action, IntPtr info);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
