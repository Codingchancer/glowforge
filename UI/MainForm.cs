using System.Text.Json.Nodes;
#pragma warning disable WFO1000
using System.Diagnostics;
using System.Runtime.InteropServices;
using GlowForge.Engine;
using Microsoft.Win32;

namespace GlowForge.UI;

sealed class MainForm : Form, IApiHost
{
    readonly LightEngine eng;
    readonly AppConfig cfg;
    readonly CanvasView view;
    readonly Picker profileBox = new("Profile") { Width = 200 };
    readonly Slider brightBar = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Width = 150, Height = 26 };
    readonly CheckBox pauseBox = new() { Text = "Pause lighting" };   // state only; the player bar's play button drives it
    readonly Field appsField = new("e.g. cs2, valorant, spotify", "Apps that switch to this profile");
    TextBox appsBox => appsField.Box;
    // The player bar: profile name, one status line (per-device rates are in its tooltip so it never wraps), buttons, brightness.
    PlayerBar player;
    string statusTipText;
    Control lightingPage;
    enum Page { Lighting, Effects, Devices, Automation, Cooling, Monitoring, Headset }
    EffectsPage effectsPage;
    DevicesPage devicesPage;
    Page page;
    readonly Dictionary<Page, (Control view, NavButton nav)> pages = new();
    readonly RowList deviceList = new(44, "Devices") { Empty = "No devices yet." };
    readonly Label devName = new() { AutoSize = false, Height = 40, Dock = DockStyle.Fill, Tag = "dim", UseMnemonic = false };
    readonly Picker shapeBox = new("Shape") { Width = 110 };
    readonly Slider devBright = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Dock = DockStyle.Fill };
    FlowLayoutPanel shapeRow;
    ScrollPanel layerScroll;
    readonly RowStyle layerRow = new(SizeType.Absolute, 2 * 32 + 6);
    readonly RowList zoneList = new(36, "Zones") { Empty = "Drag across LEDs on the canvas to pick them, then save them as a zone." };
    readonly RowStyle zoneRow = new(SizeType.Absolute, 48);
    readonly SelectionBar selBar = new();
    LedZone activeZone;
    FlatBtn removeBtn, upBtn, downBtn;
    Label devBrightLabel;
    readonly RowList layerList = new(32, "Layers") { Empty = "No layers. Add an effect to light things up." };
    readonly Slider opacityBar = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Dock = DockStyle.Fill };
    readonly Picker blendBox = new("Blend") { Width = 150 };
    readonly ParamPanel paramPanel;
    readonly FanService fans;
    readonly CoolingPanel cooling;
    readonly MonitoringPage monitoring;
    readonly Headset headset = new();
    readonly Mice mouse = new();
    bool mouseWarned;
    readonly HeadsetPage headsetPage;
    bool headsetWarned;
    readonly AutomationPage automation;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer frameTimer = new() { Interval = 33 };
    readonly System.Windows.Forms.Timer slowTimer = new() { Interval = 250 };
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 1000 };

    bool allowShow, exiting, updatingUi;
    // the devices exactly as shown in deviceList, so a click maps to the right device even right after a rescan
    RgbDevice[] listed = Array.Empty<RgbDevice>();
    Profile manualProfile;
    bool autoSwitched;
    string autoWhy = "";
    Automation auto;
    long playlistNext;
    int slowTicks;
    (int, bool, bool) painted;
    readonly SelfUsage usage = new();

    public MainForm(bool startMinimized)
    {
        cfg = AppConfig.Load();
        eng = new LightEngine(cfg);
        fans = new FanService(cfg);
        auto = new Automation(cfg, () => fans.Temps);
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason is SessionSwitchReason.SessionLock) auto.Locked = true;
            else if (e.Reason is SessionSwitchReason.SessionUnlock) auto.Locked = false;
        };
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
        BuildPlayer();
        paramPanel = new ParamPanel(eng.Sync) { Dock = DockStyle.Fill };

        cooling = new CoolingPanel(fans, cfg) { Dock = DockStyle.Fill, Visible = false };
        monitoring = new MonitoringPage(fans, cfg) { Dock = DockStyle.Fill, Visible = false, CoolingVisible = () => cooling.Visible };
        monitoring.Changed += MarkDirty;
        headsetPage = new HeadsetPage(headset, mouse, cfg) { Dock = DockStyle.Fill, Visible = false };
        headsetPage.Changed += MarkDirty;
        headset.Changed += () => { if (IsHandleCreated) BeginInvoke(HeadsetWarn); };
        mouse.Changed += () => { if (IsHandleCreated) BeginInvoke(MouseWarn); };
        cooling.MonitoringVisible = () => monitoring.Visible;
        automation = new AutomationPage(cfg, cooling.SensorName, () => fans.Temps) { Dock = DockStyle.Fill, Visible = false };
        automation.Changed += MarkDirty;
        AutomationChanged += automation.Show;
        lightingPage = BuildLightingPage();
        effectsPage = new EffectsPage(cfg, () => eng.Active) { Dock = DockStyle.Fill, Visible = false };
        effectsPage.Use += UseEffect;
        effectsPage.AddLayer += id => { undoAdded = AddLayer(id); undoProfile = eng.Active; undoLayers = null; effectsPage.ShowUndo($"{Effects.Catalog.First(f => f.Id == id).Name} added on top in \u201C{eng.Active.Name}\u201D."); };
        effectsPage.Undo += UndoEffect;
        effectsPage.FavouritesChanged += MarkDirty;
        devicesPage = new DevicesPage(eng, cfg) { Dock = DockStyle.Fill, Visible = false };
        devicesPage.Changed += () => { MarkDirty(); RefreshDevices(); };
        // docking: the last added is laid out first, so the player bar spans the full width
        Controls.Add(cooling);
        Controls.Add(monitoring);
        Controls.Add(headsetPage);
        Controls.Add(automation);
        Controls.Add(effectsPage);
        Controls.Add(devicesPage);
        Controls.Add(lightingPage);
        var sidebar = BuildSidebar();
        Controls.Add(sidebar);
        Controls.Add(player);
        // Tab goes the way the eye reads: sidebar, the page, then the player bar
        sidebar.TabIndex = 0;
        lightingPage.TabIndex = effectsPage.TabIndex = devicesPage.TabIndex = cooling.TabIndex = monitoring.TabIndex = automation.TabIndex = 1;
        player.TabIndex = 2;
        Theme.Apply(this);
        ShowPage(Page.Lighting);
        PerfProbe.Attach(this);
        ResizeBegin += (_, _) => LiveResize.Begin();
        // one full repaint at the end: what was drawn the quick way mid-drag (graphs, LED glow) is drawn properly again
        ResizeEnd += (_, _) => { LiveResize.End(); Invalidate(true); };

        tray = new NotifyIcon { Icon = new Icon(Icon, SystemInformation.SmallIconSize), Text = "GlowForge", Visible = true, ContextMenuStrip = BuildTrayMenu() };
        tray.DoubleClick += (_, _) => ShowWindow();
        tray.BalloonTipClicked += (_, _) => { if (pendingUpdate != null && !updating && cfg.Updates == "Ask") InstallUpdate(pendingUpdate, true); };
        Updater.Clean();

        view.SelectionChanged += SyncDeviceSelection;
        view.PickChanged += OnPickChanged;
        view.IdentifyRequested += IdentifyPicked;
        view.MenuRequested += ShowCanvasMenu;
        selBar.Colour += ColourPicked;
        selBar.SaveZone += SaveOrRenameZone;
        selBar.Identify += IdentifyPicked;
        selBar.Clear += () => view.SetPicked(null);
        view.LayoutChanged += MarkDirty;
        eng.DevicesChanged += () => { if (IsHandleCreated) BeginInvoke(() => { RefreshDevices(); if (devicesPage.Visible) devicesPage.Rebuild(); }); };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        frameTimer.Tick += (_, _) =>
        {
            bool seen = Visible && WindowState != FormWindowState.Minimized;
            if (seen && !eng.PreviewVisible) { eng.PreviewVisible = true; eng.Touch(); }
            eng.PreviewVisible = seen;
            // while the window edge is dragged, the UI thread is busy re-laying out: the live preview waits (the lights don't)
            if (!seen || LiveResize.Active) return;
            // repaint only when the colours changed since the last time
            var now = (eng.FrameVersion, lightingPage.Visible, eng.Paused);
            if (now == painted) return;
            painted = now;
            if (lightingPage.Visible) view.RefreshFrame();
            player.RefreshFrame();
        };
        slowTimer.Tick += (_, _) => SlowTick();
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); SaveNow(); };

        RefreshProfiles();
        RefreshDevices();
        RefreshLayers();
        RefreshZones();
        updatingUi = true;
        brightBar.Value = (int)Math.Round(cfg.Brightness * 100);
        updatingUi = false;

        cooling.Changed += MarkDirty;
        cooling.RestartAsAdmin += RestartAsAdmin;
        cooling.InstallPawnIo += () => RestartAsAdmin("--install-pawnio");
        SystemEvents.SessionEnding += OnSessionEnding;

        eng.Start();
        fans.Start();
        StartApi();
        StartOrgbServer();
        if (AppConfig.LoadProblem is { } problem)
            HandleCreated += (_, _) => BeginInvoke(() => tray.ShowBalloonTip(8000, "GlowForge settings", problem, ToolTipIcon.Warning));
        frameTimer.Start();
        slowTimer.Start();
    }

    // ---------------- layout ----------------

    Control BuildTop()
    {
        // Profile picker and its actions on the left, Delete set apart, the auto-switch field takes the rest.
        var bar = new HRow { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(10, 9, 12, 9), Fill = appsField };
        Label L(string t, int left) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(left, 0, 8, 0), ForeColor = Theme.Dim };
        FlatBtn B(string t, string glyph, Action a, string tip, BtnKind k = BtnKind.Quiet) =>
            new(t, a, k, glyph) { Tip = tip, Margin = new Padding(0, 0, 2, 0), Anchor = AnchorStyles.Left };

        profileBox.SelectedIndexChanged += (_, _) =>
        {
            if (updatingUi || profileBox.SelectedIndex < 0) return;
            SetProfile(cfg.Profiles[profileBox.SelectedIndex], manual: true);
        };
        brightBar.ValueChanged += (_, _) =>
        {
            player.BrightText = brightBar.Value + "%";
            if (updatingUi) return;
            cfg.Brightness = brightBar.Value / 100f;
            MarkDirty();
        };
        pauseBox.CheckedChanged += (_, _) =>
        {
            eng.Paused = pauseBox.Checked;
            eng.Touch();
            player.Paused = pauseBox.Checked;
        };
        appsBox.TextChanged += (_, _) => { if (updatingUi) return; lock (eng.Sync) eng.Active.Apps = appsBox.Text; MarkDirty(); };

        profileBox.Anchor = AnchorStyles.Left;
        profileBox.Margin = new Padding(0, 0, 10, 0);
        appsField.Margin = new Padding(0);   // the row's Fill: takes the width that's left
        Theme.Tips.SetToolTip(appsBox, "Program names, separated by commas. While one of them is in front, GlowForge switches to this profile and switches back afterwards.");
        var delete = new FlatBtn("Delete", DeleteProfile, BtnKind.Danger, "\uE74D") { Tip = "Delete this profile", Anchor = AnchorStyles.Left, Margin = new Padding(14, 0, 0, 0) };
        bar.Controls.AddRange(new Control[]
        {
            L("Profile", 0), profileBox,
            B("New", "\uE710", NewProfile, "New profile"), B("Duplicate", "\uE8C8", CopyProfile, "Make a copy of this profile"),
            B("Rename", "\uE8AC", RenameProfile, "Rename this profile"), shareBtn = B("Share", "\uE72D", ShowShareMenu, "Save this profile to a file, or add one from a file"), delete,
            L("Auto-switch for", 28), new Label { Width = 0, Margin = new Padding(0) }, appsField,
        });
        var card = new RoundPanel { Dock = DockStyle.Top, Height = 50 };
        card.Controls.Add(bar);
        return card;
    }

    Control BuildLeft()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Panel, Padding = new Padding(8, 0, 8, 6) };
        t.Controls.Add(Theme.Header("Devices"));
        t.Controls.Add(new ScrollPanel(deviceList) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) });
        t.Controls.Add(Theme.Header("Selected device"));
        t.Controls.Add(devName);

        shapeRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0), WrapContents = false };
        shapeBox.Items.AddRange(new object[] { "Auto", "Line", "Ring" });
        shapeRow.Controls.Add(new Label { Text = "Shape", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        shapeBox.Margin = new Padding(0, 0, 6, 0);
        shapeRow.Controls.Add(shapeBox);
        var rot = new FlatBtn("90°", () => EditDevice(l => l.Rotation = (l.Rotation + 90) % 360), glyph: "\uE7AD") { Tip = "Rotate a quarter turn" };
        rot.AccessibleName = "Rotate 90 degrees";
        shapeRow.Controls.Add(rot);
        t.Controls.Add(shapeRow);

        devBright.Caption = "Device brightness";
        devBright.Format = v => v + "%";
        devBright.Margin = new Padding(0, 10, 0, 0);
        devBrightLabel = new Label { Height = 0, Margin = new Padding(0) };
        t.Controls.Add(devBrightLabel);
        t.Controls.Add(devBright);

        var arrange = new FlatBtn("Auto-arrange all devices", () => { eng.ArrangeAll(); MarkDirty(); }, glyph: "\uE8A9") { Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        t.Controls.Add(arrange);
        t.Controls.Add(Theme.Header("Zones"));
        t.Controls.Add(new ScrollPanel(zoneList) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) });

        // Pin every control to its row: rows that are hidden and shown again would otherwise be re-flowed out of order.
        t.RowCount = t.Controls.Count;
        for (int i = 0; i < t.Controls.Count; i++)
        {
            t.RowStyles.Add(i == t.Controls.Count - 1 ? zoneRow : new RowStyle(i == 1 ? SizeType.Percent : SizeType.AutoSize, 100));
            t.SetCellPosition(t.Controls[i], new TableLayoutPanelCellPosition(0, i));
        }

        deviceList.Checked += i =>
        {
            if (i >= listed.Length) return;
            lock (eng.Sync) listed[i].Layout.Enabled = deviceList[i].Checked;
            MarkDirty();
        };
        deviceList.Selected += () =>
        {
            int i = deviceList.SelectedIndex;
            lock (eng.Sync) view.Selected = i >= 0 && i < listed.Length ? listed[i] : null;
            SyncDeviceSelection();
        };
        zoneList.Checked += i =>
        {
            if (i >= cfg.Zones.Count) return;
            lock (eng.Sync) cfg.Zones[i].Enabled = zoneList[i].Checked;
            MarkDirty();
            RefreshZones();
        };
        zoneList.Selected += () =>
        {
            int i = zoneList.SelectedIndex;
            if (i < 0 || i >= cfg.Zones.Count) return;
            activeZone = cfg.Zones[i];
            view.SetPicked(ZoneLeds(activeZone));
        };
        zoneList.RightClicked += i => { if (i >= 0 && i < cfg.Zones.Count) ShowZoneMenu(cfg.Zones[i], zoneList, zoneList.PointToClient(Cursor.Position)); };
        shapeBox.SelectedIndexChanged += (_, _) => { if (!updatingUi) EditDevice(l => l.Shape = (string)shapeBox.SelectedItem); };
        devBright.ValueChanged += (_, _) => { if (!updatingUi) EditDevice(l => l.Brightness = devBright.Value / 100f); };
        return t;
    }

    Control BuildRight()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.Panel, Padding = new Padding(8, 0, 8, 6) };
        t.Controls.Add(Theme.Header("Layers, top layer first"));
        layerScroll = new ScrollPanel(layerList) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
        t.Controls.Add(layerScroll);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0), WrapContents = false };
        var addMenu = BuildAddMenu();
        FlatBtn add = null;
        add = new FlatBtn("Add effect", () => addMenu.Show(add, new Point(0, add.Height + 2)), glyph: "\uE710");
        removeBtn = new FlatBtn("Remove", RemoveLayer, glyph: "\uE738") { Tip = "Remove the selected layer" };
        upBtn = new FlatBtn("", () => MoveLayer(+1), glyph: "\uE70E") { Tip = "Move the layer up" };
        downBtn = new FlatBtn("", () => MoveLayer(-1), glyph: "\uE70D") { Tip = "Move the layer down" };
        upBtn.AccessibleName = "Move layer up";
        downBtn.AccessibleName = "Move layer down";
        buttons.Controls.AddRange(new Control[] { add, removeBtn, upBtn, downBtn });
        t.Controls.Add(buttons);

        opacityBar.Caption = "Layer opacity";
        opacityBar.Format = v => v + "%";
        opacityBar.Margin = new Padding(0, 10, 0, 0);
        t.Controls.Add(opacityBar);
        var blendRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0), WrapContents = false };
        blendRow.Controls.Add(new Label { Text = "Blend", AutoSize = true, Margin = new Padding(0, 6, 10, 0) });
        blendBox.Items.AddRange(Layer.Blends);
        blendRow.Controls.Add(blendBox);
        t.Controls.Add(blendRow);
        t.Controls.Add(Theme.Header("Effect settings"));
        t.Controls.Add(paramPanel);

        for (int i = 0; i < t.Controls.Count; i++)
        {
            var c = t.Controls[i];
            t.RowStyles.Add(c == layerScroll ? layerRow : c == paramPanel ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        }

        layerList.Selected += ShowSelectedLayer;
        layerList.Checked += i =>
        {
            var l = LayerAt(i);
            if (l == null) return;
            lock (eng.Sync) l.Enabled = layerList[i].Checked;
            MarkDirty();
        };
        layerList.RightClicked += _ => addMenu.Show(Cursor.Position);
        opacityBar.ValueChanged += (_, _) =>
        {
            if (updatingUi) return;
            var l = SelectedLayer();
            if (l == null) return;
            lock (eng.Sync) l.Opacity = opacityBar.Value / 100f;
            UpdateLayerText();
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
        paramPanel.SetUpGames += SetUpGames;
        return t;
    }

    // Lighting page: profile bar on top, devices card | canvas | layers card.
    Control BuildLightingPage()
    {
        var page = new DockPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(16, 14, 16, 14) };
        RoundPanel Card(Control inner, DockStyle dock, int width)
        {
            var c = new RoundPanel { Dock = dock, Width = width, Padding = new Padding(6, 6, 6, 6) };
            c.Controls.Add(inner);
            return c;
        }
        var stage = new DockPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(14, 0, 14, 0) };
        stage.Controls.Add(view);
        stage.Controls.Add(selBar);
        var left = Card(BuildLeft(), DockStyle.Left, 272);
        var right = Card(BuildRight(), DockStyle.Right, 340);
        var top = BuildTop();
        page.Controls.Add(stage);
        page.Controls.Add(left);
        page.Controls.Add(right);
        page.Controls.Add(new DockPanel { Dock = DockStyle.Top, Height = 14, BackColor = Theme.Bg, TabStop = false });
        page.Controls.Add(top);
        top.TabIndex = 0; left.TabIndex = 1; stage.TabIndex = 2; right.TabIndex = 3;
        // narrower side cards on small windows, so the canvas keeps a useful size
        page.Resize += (_, _) => { bool narrow = page.Width < 1150; left.Width = narrow ? 232 : 272; right.Width = narrow ? 300 : 340; };
        return page;
    }

    Control BuildSidebar()
    {
        var side = new DockPanel { Dock = DockStyle.Left, Width = 76, BackColor = Theme.Side };
        var logo = new PictureBox { Dock = DockStyle.Top, Height = 64, SizeMode = PictureBoxSizeMode.CenterImage, Image = Icon.ToBitmap(), BackColor = Theme.Side };
        var settings = new NavButton("\uE713", "Settings") { Dock = DockStyle.Bottom };
        var menu = BuildSettingsMenu();
        settings.Click += (_, _) => menu.Show(settings, new Point(settings.Width, 0));
        var order = new[] { (Page.Lighting, "\uEA80", "Lighting", lightingPage), (Page.Effects, "\uE790", "Effects", effectsPage), (Page.Devices, "\uE772", "Devices", devicesPage), (Page.Automation, "\uE945", "Automation", automation), (Page.Cooling, "\uE9CA", "Cooling", (Control)cooling), (Page.Monitoring, "\uE9D9", "Monitoring", monitoring), (Page.Headset, "\uE7F6", "Wireless", headsetPage) };
        // docked to the top: the last added is laid out first, so add bottom-up
        foreach (var (pg, glyph, name, view) in order.Reverse())
        {
            var nav = new NavButton(glyph, name) { Dock = DockStyle.Top, TabIndex = (int)pg };
            nav.Click += (_, _) => ShowPage(pg);
            pages[pg] = (view, nav);
            side.Controls.Add(nav);
        }
        side.Controls.Add(logo);
        side.Controls.Add(settings);
        settings.TabIndex = 50;
        return side;
    }

    // Bottom bar on every page: live LED colours, what's playing, play/pause, profile skip, brightness (one self-drawn control).
    void BuildPlayer()
    {
        player = new PlayerBar(eng, brightBar) { Dock = DockStyle.Bottom };
        player.NowClicked += () => ShowPage(Page.Lighting);
        player.PrevClicked += PrevProfile;
        player.PlayClicked += () => pauseBox.Checked = !pauseBox.Checked;
        player.NextClicked += NextProfile;
    }

    ContextMenuStrip BuildAddMenu()
    {
        var m = Theme.Menu();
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
        var m = Theme.Menu();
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
            var v = Dialog.Ask(this, "OpenRGB address", $"{cfg.Host}:{cfg.Port}", message: "Where the OpenRGB SDK server runs, as host:port.");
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
            var v = Dialog.Ask(this, "ARGB LED counts", string.Join(", ", cur.Length >= 2 ? cur : new[] { cur.ElementAtOrDefault(0), 0 }), message: "LEDs on D_LED1, D_LED2 and (on boards that have it) D_LED3, separated by commas. 0 = detect.");
            if (v == null) return;
            var parts = v.Split(',', ';', ' ').Where(s => s.Length > 0).Select(s => int.TryParse(s, out int n) ? Math.Clamp(n, 0, 1024) : 0).ToArray();
            cfg.ArgbLeds = parts.Length > 2 ? new[] { parts[0], parts[1], parts[2] } : new[] { parts.ElementAtOrDefault(0), parts.ElementAtOrDefault(1) };
            MarkDirty();
            eng.Reconnect();
        };
        var wled = new ToolStripMenuItem("WLED devices…");
        wled.Click += (_, _) =>
        {
            var v = Dialog.Ask(this, "WLED devices", string.Join(", ", cfg.Wled), message: "IP addresses or names of your WLED controllers, separated by commas. Their LED strips show up as devices.");
            if (v == null) return;
            cfg.Wled = v.Split(',', ';', ' ').Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            MarkDirty();
            eng.Reconnect();
        };
        var hue = new ToolStripMenuItem("Philips Hue…");
        hue.Click += (_, _) => SetUpHue();
        var chroma = new ToolStripMenuItem("Razer Chroma devices");
        foreach (var k in Drivers.ChromaDriver.Kinds)
        {
            var item = new ToolStripMenuItem(k.Kind == "chromalink" ? k.Name + " (cases, e.g. Lian Li O11 Razer Edition)" : k.Name)
                { CheckOnClick = true, Checked = cfg.Chroma.Contains(k.Kind) || Drivers.ChromaDriver.AutoKinds.Contains(k.Kind) };
            item.Click += (_, _) =>
            {
                // the user has chosen: what was on by itself stays on as their own choice, then this kind changes
                foreach (var a in Drivers.ChromaDriver.AutoKinds) if (!cfg.Chroma.Contains(a)) cfg.Chroma.Add(a);
                cfg.Chroma.Remove(k.Kind);
                if (item.Checked) cfg.Chroma.Add(k.Kind);
                cfg.ChromaAuto = false;   // no more switching on by itself
                MarkDirty();
                eng.Reconnect();
            };
            chroma.DropDownItems.Add(item);
        }
        chroma.DropDownItems.Add(new ToolStripSeparator());
        chroma.DropDownItems.Add(new ToolStripMenuItem("Needs Razer Synapse. Tick the kinds you own.") { Enabled = false });
        var autoClose = new ToolStripMenuItem("Close apps that fight GlowForge (SignalRGB, FanControl, iCUE…)") { CheckOnClick = true, Checked = cfg.AutoCloseConflicts };
        autoClose.Click += (_, _) => { cfg.AutoCloseConflicts = autoClose.Checked; MarkDirty(); if (autoClose.Checked) eng.Reconnect(); };
        var steel = new ToolStripMenuItem("SteelSeries keyboard (needs SteelSeries GG)") { CheckOnClick = true, Checked = cfg.SteelSeries || Drivers.SteelSeriesDriver.AutoOn };
        steel.Click += (_, _) => { cfg.SteelSeries = steel.Checked; cfg.SteelSeriesAuto = false; MarkDirty(); eng.Reconnect(); };
        var e131 = new ToolStripMenuItem("E1.31 (sACN) devices…");
        e131.Click += (_, _) =>
        {
            var v = Dialog.Ask(this, "E1.31 devices", string.Join(", ", cfg.E131), message: "One per receiver as address:start universe:LED count, separated by commas. Example: 192.168.1.60:1:300");
            if (v == null) return;
            var entries = v.Split(',', ';', ' ').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var bad = entries.Where(e => !Drivers.E131Driver.TryParse(e, out _, out _, out _)).ToList();
            if (bad.Count > 0) { Dialog.Okay(this, "E1.31 devices", $"Write each as address:universe:LEDs, like 192.168.1.60:1:300. Not understood: {string.Join(", ", bad)}", "OK"); return; }
            cfg.E131 = entries;
            MarkDirty();
            eng.Reconnect();
        };
        var test = new ToolStripMenuItem("Test ARGB headers (D_LED1 red, D_LED2 blue, D_LED3 green)") { CheckOnClick = true };
        test.Click += (_, _) => { eng.TestHeaders = test.Checked; eng.Touch(); };
        m.Opening += (_, _) => test.Checked = eng.TestHeaders;
        var useOrgb = new ToolStripMenuItem("Also use OpenRGB (for other devices)") { CheckOnClick = true };
        useOrgb.Click += (_, _) =>
        {
            if (useOrgb.Checked && cfg.OrgbServer && cfg.OpenRgbIsUs)
            {
                Dialog.Okay(this, "OpenRGB", $"GlowForge shares its own devices on port {cfg.OrgbServerPort}, so it would only find itself there. Turn off \u201CShare devices with OpenRGB apps\u201D first, or change OrgbServerPort in glowforge.json.", "OK");
                return;
            }
            cfg.UseOpenRgb = useOrgb.Checked;
            MarkDirty();
            eng.Reconnect();
        };
        m.Opening += (_, _) => useOrgb.Checked = cfg.UseOpenRgb;
        var restore = new ToolStripMenuItem("Restore settings from a backup");
        restore.DropDownOpening += (_, _) =>
        {
            restore.DropDownItems.Clear();
            foreach (var b in AppConfig.Backups())
            {
                var file = b;
                var when = File.GetLastWriteTime(file);
                var name = Path.GetFileNameWithoutExtension(file)["glowforge-".Length..];
                string label = name.Contains("before") ? $"{when:d MMM yyyy HH:mm} (before {name[(name.IndexOf("before") + 7)..].Replace('-', ' ')})" : $"{when:d MMM yyyy HH:mm}";
                restore.DropDownItems.Add(label, null, (_, _) =>
                {
                    if (!Dialog.Confirm(this, "Restore settings", $"Go back to your settings from {when:d MMM yyyy HH:mm}? GlowForge restarts. Today's settings are kept as a backup too.", "Restore and restart")) return;
                    AppConfig.Backup("before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    AppConfig.ChooseRestore(file);
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--elevated-restart") { UseShellExecute = false });
                    ExitApp();
                });
            }
            if (restore.DropDownItems.Count == 0) restore.DropDownItems.Add(new ToolStripMenuItem("No backups yet (one is made each day)") { Enabled = false });
        };
        restore.DropDownItems.Add("…");
        var folder = new ToolStripMenuItem("Open settings folder");
        folder.Click += (_, _) => Process.Start("explorer.exe", AppContext.BaseDirectory);
        var cs2 = new ToolStripMenuItem("Set up CS2 and Dota 2 for the Game Events effect");
        cs2.Click += (_, _) => SetUpGames();
        m.Opening += (_, _) => cs2.Text = GameInput.GamesSetUp ? "Games are set up for the Game Events effect (set up again)" : "Set up CS2 and Dota 2 for the Game Events effect";
        var share = new ToolStripMenuItem("Share devices with OpenRGB apps (port 6742)") { CheckOnClick = true };
        share.Click += (_, _) => { cfg.OrgbServer = share.Checked; MarkDirty(); StartOrgbServer(); };
        m.Opening += (_, _) =>
        {
            share.Checked = cfg.OrgbServer;
            share.Text = $"Share devices with OpenRGB apps (port {cfg.OrgbServerPort})" + (orgb?.Clients > 0 ? $" · {orgb.Clients} connected" : "");
        };
        var apiItem = new ToolStripMenuItem("Local API for scripts and AI assistants") { CheckOnClick = true };
        apiItem.Click += (_, _) => { cfg.ApiEnabled = apiItem.Checked; MarkDirty(); StartApi(); };
        var apiCopy = new ToolStripMenuItem("Copy API address and token");
        apiCopy.Click += (_, _) =>
        {
            Clipboard.SetText($"http://localhost:{cfg.ApiPort}/api/v1/state\nAuthorization: Bearer {cfg.ApiToken}");
            tray.ShowBalloonTip(1500, "GlowForge", "API address and token copied", ToolTipIcon.None);
        };
        m.Opening += (_, _) => { apiItem.Checked = cfg.ApiEnabled; apiCopy.Visible = cfg.ApiEnabled && api != null; };
        var updates = new ToolStripMenuItem("Updates");
        foreach (var (mode, text) in new[] { ("Auto", "Install updates by themselves"), ("Ask", "Ask me first"), ("Off", "Don't check") })
        {
            var item = new ToolStripMenuItem(text) { Tag = mode };
            item.Click += (_, _) => { cfg.Updates = mode; MarkDirty(); };
            updates.DropDownItems.Add(item);
        }
        var checkNow = new ToolStripMenuItem("Check for updates now");
        checkNow.Click += (_, _) => { _ = CheckForUpdate(true); };
        updates.DropDownItems.Add(new ToolStripSeparator());
        updates.DropDownItems.Add(checkNow);
        var version = new ToolStripMenuItem("") { Enabled = false };
        updates.DropDownItems.Add(version);
        updates.DropDownOpening += (_, _) =>
        {
            foreach (var i in updates.DropDownItems.OfType<ToolStripMenuItem>()) if (i.Tag is string t) i.Checked = t == cfg.Updates;
            version.Text = $"This is version {Updater.Current}" + (Updater.CanUpdate ? "" : " (not the installed copy: no updates)");
        };
        var keys = new ToolStripMenuItem("Hotkeys: Ctrl+Alt+P next profile · Ctrl+Alt+L pause · Ctrl+Alt+PgUp/PgDn brightness") { Enabled = false };
        var gameMode = new ToolStripMenuItem("Game mode: hold GPU lights and read sensors less often in full-screen games") { CheckOnClick = true };
        gameMode.Click += (_, _) => { cfg.GameMode = gameMode.Checked; MarkDirty(); };
        m.Opening += (_, _) => gameMode.Checked = cfg.GameMode;
        var add = BuildAddDevicesMenu(wled, e131, hue, chroma, steel, useOrgb, address);
        m.Items.AddRange(new ToolStripItem[] { fps, startup, minimized, gameMode, autoClose, updates, new ToolStripSeparator(), add, reconnect, argb, test, new ToolStripSeparator(), restore, folder, new ToolStripSeparator(), cs2, share, apiItem, apiCopy, new ToolStripSeparator(), keys });
        m.Opening += (_, _) => { startup.Checked = Startup.IsOn; minimized.Checked = cfg.StartMinimized; };
        return m;
    }

    // Settings › Add devices: every way GlowForge reaches lights it has no built-in driver for, grouped by what the
    // user has to own (lights on the network, a maker's app, a USB hub) so the list stays easy to scan.
    ToolStripMenuItem BuildAddDevicesMenu(params ToolStripItem[] existing)
    {
        var (wled, e131, hue, chroma, steel, useOrgb, address) = (existing[0], existing[1], existing[2], existing[3], existing[4], existing[5], existing[6]);
        var add = new ToolStripMenuItem("Add devices");
        ToolStripMenuItem Caption(string text) => new(text) { Enabled = false };
        ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set)
        {
            var i = new ToolStripMenuItem(text) { CheckOnClick = true };
            i.Click += (_, _) => { set(i.Checked); MarkDirty(); eng.Reconnect(); };
            add.DropDownOpening += (_, _) => i.Checked = get();
            return i;
        }

        var govee = Toggle("Govee lights (turn on LAN Control in the Govee app)", () => cfg.Govee, v => cfg.Govee = v);
        var lifx = Toggle("LIFX lights", () => cfg.Lifx, v => cfg.Lifx = v);
        var nano = new ToolStripMenuItem("Nanoleaf panels…");
        nano.Click += (_, _) => SetUpNanoleaf();
        add.DropDownOpening += (_, _) => nano.Text = cfg.Nanoleaf.Count > 0 ? $"Nanoleaf panels ({cfg.Nanoleaf.Count} paired)…" : "Nanoleaf panels…";

        var icue = Toggle($"Corsair iCUE (iCUE running, {Drivers.CorsairSdkDriver.Dll} next to GlowForge)", () => cfg.Icue, v => cfg.Icue = v);
        var msi = Toggle("MSI Mystic Light (MSI Center running)", () => cfg.MysticLight, v => cfg.MysticLight = v);
        var aura = Toggle("ASUS Aura (Armoury Crate running)", () => cfg.Aura, v => cfg.Aura = v);
        var ghub = Toggle("Logitech G HUB, one colour for all its devices", () => cfg.LogitechSdk, v => cfg.LogitechSdk = v);

        var ram = Toggle("Kingston FURY RGB RAM (DDR5, needs PawnIO and admin)", () => cfg.Ram, v => cfg.Ram = v);

        var hubs = new ToolStripMenuItem("Lian Li UNI hubs and NZXT Kraken coolers (Cooling page, not yet tried on real hardware)") { CheckOnClick = true };
        hubs.Click += (_, _) => { cfg.FanHubs = hubs.Checked; MarkDirty(); fans.Rediscover(); };
        add.DropDownOpening += (_, _) => hubs.Checked = cfg.FanHubs;

        var plugins = new ToolStripMenuItem("Open plugins folder");
        plugins.Click += (_, _) =>
        {
            Directory.CreateDirectory(Drivers.PluginDriver.Folder);
            Process.Start("explorer.exe", Drivers.PluginDriver.Folder);
        };
        var pluginCount = Caption("");
        add.DropDownOpening += (_, _) =>
        {
            int n = Drivers.PluginDriver.Files().Length;
            pluginCount.Text = n == 0 ? "No plugins yet: one .js file per device, see docs\\Plugins.md" : $"{n} plugin file{(n == 1 ? "" : "s")}; rescan after adding one";
        };

        add.DropDownItems.AddRange(new ToolStripItem[]
        {
            Caption("Lights on your network"), hue, govee, lifx, nano, wled, e131,
            new ToolStripSeparator(),
            Caption("Through the maker's app"), icue, msi, aura, ghub, chroma, steel,
            new ToolStripSeparator(),
            Caption("Built into the PC"), ram,
            new ToolStripSeparator(),
            Caption("Fan hubs and AIO coolers"), hubs,
            new ToolStripSeparator(),
            Caption("Plugins"), plugins, pluginCount,
            new ToolStripSeparator(),
            Caption("Anything OpenRGB supports"), useOrgb, address,
        });
        return add;
    }

    // Settings › Add devices › Nanoleaf: type the controller's address, hold its power button, pair; or forget it.
    async void SetUpNanoleaf()
    {
        if (cfg.Nanoleaf.Count > 0 && Dialog.Confirm(this, "Nanoleaf", $"GlowForge is paired with {string.Join(", ", cfg.Nanoleaf.Select(e => e.Split('|')[0]))}. Forget them? Choose Cancel to pair another one.", "Forget"))
        {
            cfg.Nanoleaf.Clear();
            MarkDirty();
            eng.Reconnect();
            return;
        }
        var ip = Dialog.Ask(this, "Nanoleaf", "", "Next", "The IP address of your Nanoleaf controller. The Nanoleaf app shows it under the device's settings.");
        if (string.IsNullOrWhiteSpace(ip)) return;
        ip = ip.Trim();
        if (!Dialog.Okay(this, "Pair with Nanoleaf", "Hold the power button on the controller for 5 to 7 seconds, until its lights flash. Then click Pair.", "Pair")) return;
        player.Status = "  Pairing with Nanoleaf…";
        var (token, err) = await Drivers.NanoleafDriver.Pair(ip, 30);
        if (token == null)
        {
            player.Status = "";
            Dialog.Okay(this, "Nanoleaf", $"Pairing didn't work ({err}). Hold the power button until the lights flash, then try again within 30 seconds.", "OK");
            return;
        }
        cfg.Nanoleaf.RemoveAll(e => e.StartsWith(ip + "|"));
        cfg.Nanoleaf.Add(ip + "|" + token);
        MarkDirty();
        eng.Reconnect();
        player.Status = "  Paired with Nanoleaf: its panels appear under Devices";
    }

    ContextMenuStrip BuildTrayMenu()
    {
        var m = Theme.Menu();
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

    // ---------------- profiles ----------------

    void RefreshProfiles()
    {
        updatingUi = true;
        profileBox.Items.Clear();
        foreach (var p in cfg.Profiles) profileBox.Items.Add(p.Name);
        profileBox.SelectedIndex = cfg.Profiles.IndexOf(eng.Active);
        player.Title = eng.Active.Name;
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
        if (effectsPage.Visible) effectsPage.Refresh();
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
        var name = Dialog.Ask(this, "New profile", UniqueName("My profile"), "Create");
        if (name == null) return;
        var p = new Profile { Name = UniqueName(name), Layers = { Layer.Make("rainbow") } };
        lock (eng.Sync) cfg.Profiles.Add(p);
        SetProfile(p, true);
    }

    FlatBtn shareBtn;

    void ShowShareMenu()
    {
        var m = Theme.Menu();
        m.Items.Add("Save this profile to a file…", null, (_, _) => ExportProfile());
        m.Items.Add("Add a profile from a file…", null, (_, _) => ImportProfile());
        m.Show(shareBtn, new Point(0, shareBtn.Height));
    }

    void ExportProfile()
    {
        using var d = new SaveFileDialog { Title = "Save profile", Filter = $"GlowForge profile (*{Profile.FileExt})|*{Profile.FileExt}", FileName = string.Concat(eng.Active.Name.Split(Path.GetInvalidFileNameChars())) + Profile.FileExt };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try { lock (eng.Sync) eng.Active.Export(d.FileName); tray.ShowBalloonTip(1500, "GlowForge", "Saved " + Path.GetFileName(d.FileName), ToolTipIcon.None); }
        catch (Exception ex) { Dialog.Okay(this, "Save profile", "Couldn't save the file: " + ex.Message, "OK"); }
    }

    void ImportProfile()
    {
        using var d = new OpenFileDialog { Title = "Add a profile", Filter = $"GlowForge profile (*{Profile.FileExt})|*{Profile.FileExt}|All files|*.*" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var p = Profile.Import(d.FileName, out var note);
        if (p == null) { Dialog.Okay(this, "Add a profile", note, "OK"); return; }
        p.Name = UniqueName(p.Name);
        lock (eng.Sync) cfg.Profiles.Add(p);
        SetProfile(p, true);
        if (note != null) Dialog.Okay(this, "Add a profile", $"Added \u201C{p.Name}\u201D. {note}", "OK");
    }

    void CopyProfile()
    {
        Profile p;
        lock (eng.Sync) { p = eng.Active.Clone(UniqueName(eng.Active.Name + " copy")); cfg.Profiles.Add(p); }
        SetProfile(p, true);
    }

    void RenameProfile()
    {
        var name = Dialog.Ask(this, "Rename profile", eng.Active.Name, "Rename");
        if (name == null || name == eng.Active.Name) return;
        // a different name for this same profile (even just in other capitals) isn't a clash with itself
        string was = eng.Active.Name;
        eng.Active.Name = name.Equals(eng.Active.Name, StringComparison.OrdinalIgnoreCase) ? name : UniqueName(name);
        cfg.ActiveProfile = eng.Active.Name;
        cfg.ProfileRenamed(was, eng.Active.Name);
        RefreshProfiles();
        MarkDirty();
    }

    void DeleteProfile()
    {
        if (cfg.Profiles.Count <= 1) { Dialog.Confirm(this, "Delete profile", "This is your only profile, so it can't be deleted. Make a new one first.", "OK"); return; }
        if (!Dialog.Confirm(this, "Delete profile", $"Delete \u201C{eng.Active.Name}\u201D and its layers? This can't be undone.", "Delete")) return;
        Profile next;
        lock (eng.Sync)
        {
            int i = cfg.Profiles.IndexOf(eng.Active);
            cfg.ProfileRenamed(cfg.Profiles[i].Name, null);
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

    static Row LayerRow(Layer l) => new()
    {
        Title = l.Effect.Name, Checked = l.Enabled,
        Right = l.Blend == "Normal" ? (l.Opacity < 1 ? $"{l.Opacity:0%}" : null) : l.Blend + (l.Opacity < 1 ? $" {l.Opacity:0%}" : ""),
    };

    // ---------------- zones and the LED pick on the canvas ----------------

    Dictionary<RgbDevice, HashSet<int>> ZoneLeds(LedZone z)
    {
        var map = new Dictionary<RgbDevice, HashSet<int>>();
        lock (eng.Sync)
            foreach (var d in eng.Devices)
                if (z.Leds.TryGetValue(d.Key, out var idx)) map[d] = idx.Where(i => i >= 0 && i < d.LedCount).ToHashSet();
        return map;
    }

    bool PickIs(LedZone z)
    {
        var a = ZoneLeds(z);
        return a.Count == view.Picked.Count && a.All(kv => view.Picked.TryGetValue(kv.Key, out var s) && s.SetEquals(kv.Value));
    }

    void OnPickChanged()
    {
        if (activeZone != null && (!cfg.Zones.Contains(activeZone) || !PickIs(activeZone))) activeZone = null;
        updatingUi = true;
        zoneList.SelectedIndex = activeZone == null ? -1 : cfg.Zones.IndexOf(activeZone);
        updatingUi = false;
        selBar.Show(view.PickedCount, activeZone);
    }

    void RefreshZones()
    {
        string Describe(LedZone z) => (z.Enabled ? string.IsNullOrEmpty(z.Color) ? "follows the effect" : z.Color.ToUpperInvariant() : "off");
        Color? Dot(LedZone z) { try { return z.Enabled && !string.IsNullOrEmpty(z.Color) ? ColorTranslator.FromHtml(z.Color) : null; } catch { return null; } }
        zoneList.Fill(cfg.Zones.Select(z => new Row { Title = z.Name, Sub = $"{z.Count} LEDs \u00B7 {Describe(z)}", Checked = z.Enabled, Dot = Dot(z) }),
            activeZone == null ? -1 : cfg.Zones.IndexOf(activeZone));
        zoneRow.Height = Math.Clamp(cfg.Zones.Count, 1, 4) * 36 + 12;
        selBar.Show(view.PickedCount, activeZone);
    }

    LedZone NewZone(string name)
    {
        var z = new LedZone { Name = name };
        foreach (var (d, set) in view.Picked) z.Leds[d.Key] = set.OrderBy(i => i).ToList();
        lock (eng.Sync) cfg.Zones.Add(z);
        activeZone = z;
        return z;
    }

    string NextZoneName()
    {
        int n = 1;
        while (cfg.Zones.Any(z => z.Name == $"Zone {n}")) n++;
        return $"Zone {n}";
    }

    // a colour on picked LEDs: recolour their zone, or make one ("Zone 2") that the user can rename later
    void ColourPicked(string hex)
    {
        if (view.PickedCount == 0) return;
        if (activeZone == null) { if (hex.Length == 0) return; NewZone(NextZoneName()); }
        lock (eng.Sync) { activeZone.Color = hex; activeZone.Enabled = true; }
        MarkDirty();
        RefreshZones();
    }

    void SaveOrRenameZone()
    {
        if (view.PickedCount == 0) return;
        var name = Dialog.Ask(this, activeZone == null ? "Save as zone" : "Rename zone", activeZone?.Name ?? NextZoneName(),
            activeZone == null ? "Save" : "Rename", activeZone == null ? "A zone keeps these LEDs together, so you can color them or turn them off in one click." : null);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (activeZone == null) NewZone(name.Trim());
        else lock (eng.Sync) activeZone.Name = name.Trim();
        MarkDirty();
        RefreshZones();
    }

    void IdentifyPicked()
    {
        if (view.PickedCount > 0) eng.Identify(view.Picked.ToDictionary(kv => kv.Key, kv => new HashSet<int>(kv.Value)));
        else if (view.Selected != null) eng.Identify(view.Selected);
        else return;
        if (eng.Paused) player.Status = "Lighting is paused: resume it to see Identify on your devices.";
    }

    void ShowZoneMenu(LedZone z, Control at, Point p)
    {
        var m = Theme.Menu();
        m.Items.Add("Pick its LEDs", null, (_, _) => { activeZone = z; view.SetPicked(ZoneLeds(z)); });
        m.Items.Add("Identify", null, (_, _) => eng.Identify(ZoneLeds(z)));
        m.Items.Add("Follow the effect", null, (_, _) => { lock (eng.Sync) z.Color = ""; MarkDirty(); RefreshZones(); });
        m.Items.Add("Rename\u2026", null, (_, _) =>
        {
            var name = Dialog.Ask(this, "Rename zone", z.Name, "Rename");
            if (string.IsNullOrWhiteSpace(name)) return;
            lock (eng.Sync) z.Name = name.Trim();
            MarkDirty();
            RefreshZones();
        });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Delete zone", null, (_, _) =>
        {
            lock (eng.Sync) cfg.Zones.Remove(z);
            if (activeZone == z) activeZone = null;
            MarkDirty();
            RefreshZones();
            OnPickChanged();
        });
        m.Show(at, p);
    }

    void ShowCanvasMenu(Point p)
    {
        var m = Theme.Menu();
        var d = view.Selected;
        if (view.PickedCount > 0)
        {
            m.Items.Add($"Identify {view.PickedCount} picked LED{(view.PickedCount == 1 ? "" : "s")}", null, (_, _) => IdentifyPicked());
            m.Items.Add(activeZone == null ? "Save as zone\u2026" : $"Rename \u201C{activeZone.Name}\u201D\u2026", null, (_, _) => SaveOrRenameZone());
            m.Items.Add("Clear pick", null, (_, _) => view.SetPicked(null));
        }
        if (d != null)
        {
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            m.Items.Add($"Identify \u201C{d.DisplayName}\u201D", null, (_, _) => eng.Identify(d));
            m.Items.Add("Pick all its LEDs", null, (_, _) => view.SetPicked(new() { [d] = Enumerable.Range(0, d.LedCount).ToHashSet() }));
            m.Items.Add("Turn 90\u00B0", null, (_, _) => view.EditSelected(l => l.Rotation = (l.Rotation + 90) % 360));
            m.Items.Add(d.Layout.Enabled ? "Turn off" : "Turn on", null, (_, _) => { lock (eng.Sync) d.Layout.Enabled = !d.Layout.Enabled; MarkDirty(); RefreshDevices(); });
        }
        if (view.CanUndo || view.CanRedo)
        {
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            if (view.CanUndo) m.Items.Add(new ToolStripMenuItem("Undo move", null, (_, _) => view.Undo()) { ShortcutKeyDisplayString = "Ctrl+Z" });
            if (view.CanRedo) m.Items.Add(new ToolStripMenuItem("Redo move", null, (_, _) => view.Redo()) { ShortcutKeyDisplayString = "Ctrl+Y" });
        }
        if (view.Zoom > 1)
        {
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Reset zoom", null, (_, _) => view.SetZoom(1)) { ShortcutKeyDisplayString = "Ctrl+0" });
        }
        if (m.Items.Count == 0) m.Items.Add(new ToolStripMenuItem("Drag across LEDs to pick them") { Enabled = false });
        m.Show(view, p);
    }

    void RefreshLayers(int select = 0)
    {
        var layers = eng.Active.Layers;
        var rows = new List<Row>();
        for (int i = layers.Count - 1; i >= 0; i--) rows.Add(LayerRow(layers[i]));
        layerList.Fill(rows, rows.Count > 0 ? Math.Clamp(select, 0, rows.Count - 1) : -1);
        // the list is as tall as its layers (2 to 5 rows), so Effect settings gets the rest
        layerRow.Height = Math.Clamp(rows.Count, 2, 5) * layerList.RowHeight + 6;
        ShowSelectedLayer();
    }

    void UpdateLayerText()
    {
        var l = SelectedLayer();
        if (l == null) return;
        var r = LayerRow(l);
        layerList[layerList.SelectedIndex].Right = r.Right;
        layerList.Invalidate();
    }

    void ShowSelectedLayer()
    {
        var l = SelectedLayer();
        updatingUi = true;
        opacityBar.Enabled = blendBox.Enabled = removeBtn.Enabled = l != null;
        upBtn.Enabled = l != null && layerList.SelectedIndex > 0;
        downBtn.Enabled = l != null && layerList.SelectedIndex < layerList.Count - 1;
        if (l != null)
        {
            opacityBar.Value = (int)Math.Round(l.Opacity * 100);
            blendBox.SelectedItem = l.Blend;
        }
        updatingUi = false;
        paramPanel.ShowEffect(l?.Effect);
    }

    void SetUpGames()
    {
        string msg;
        try { msg = GameInput.SetUpGames(); } catch (Exception ex) { msg = "Couldn't write the game's settings file: " + ex.Message; }
        Dialog.Okay(this, "Game events", msg, "OK");
        paramPanel.ShowEffect(SelectedLayer()?.Effect);   // the hint above the game effect's settings changes once set up
    }

    Layer AddLayer(string id)
    {
        var l = Layer.Make(id);
        var fx = l.Effect;
        if (fx.Category == "Reactive" || fx.Id == "sweep" || fx.Id == "spectrum" || fx.Id == "pulse") l.Blend = "Normal";
        lock (eng.Sync) eng.Active.Layers.Add(l);
        RefreshLayers(0);
        MarkDirty();
        return l;
    }

    // Effects page: play one effect alone in this profile. The layers it replaced can be brought back with Undo;
    // after "Add on top" Undo removes just the added layer.
    List<Layer> undoLayers;
    Layer undoAdded;
    Profile undoProfile;

    void UseEffect(string id)
    {
        lock (eng.Sync)
        {
            undoProfile = eng.Active;
            undoLayers = eng.Active.Layers.ToList();
            undoAdded = null;
            eng.Active.Layers = new List<Layer> { Layer.Make(id) };
        }
        RefreshLayers(0);
        MarkDirty();
        effectsPage.Refresh();
        effectsPage.ShowUndo($"{Effects.Catalog.First(f => f.Id == id).Name} now plays in \u201C{eng.Active.Name}\u201D.");
    }

    void UndoEffect()
    {
        if (undoProfile == null || !cfg.Profiles.Contains(undoProfile)) return;
        lock (eng.Sync)
        {
            if (undoLayers != null) undoProfile.Layers = undoLayers;
            else undoProfile.Layers.Remove(undoAdded);
        }
        undoLayers = null;
        undoAdded = null;
        undoProfile = null;
        RefreshLayers(0);
        MarkDirty();
        effectsPage.Refresh();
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

    static Row DeviceRow(RgbDevice d) => new()
    {
        Title = d.DisplayName, Sub = d.Summary, Checked = d.Layout.Enabled,
        Tip = $"{d.Name}\n{(string.IsNullOrEmpty(d.Vendor) ? d.TypeName : d.Vendor + " " + d.TypeName)}, {d.Summary}",
    };

    void RefreshDevices()
    {
        lock (eng.Sync)
        {
            listed = eng.Devices.ToArray();
            if (view.Selected != null && !eng.Devices.Contains(view.Selected)) view.ClearSelection();
            deviceList.Fill(listed.Select(DeviceRow), Array.IndexOf(listed, view.Selected));
        }
        SyncDeviceSelection();
    }

    void SyncDeviceSelection()
    {
        updatingUi = true;
        var d = view.Selected;
        deviceList.SelectedIndex = d == null ? -1 : Array.IndexOf(listed, d);
        // With nothing selected, hide the per-device controls instead of showing dead (white, disabled) ones.
        shapeRow.Visible = devBright.Visible = d != null;
        if (d != null)
        {
            devName.Text = $"{d.DisplayName}\n{d.Summary}";
            Theme.Tips.SetToolTip(devName, d.Name);
            shapeBox.SelectedItem = d.Layout.Shape;
            devBright.Value = (int)Math.Round(Math.Clamp(d.Layout.Brightness, 0, 1) * 100);
        }
        else { devName.Text = "Click a device on the canvas or in the list."; Theme.Tips.SetToolTip(devName, null); }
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
        player.Status = eng.Paused ? "Paused. The lights are off until you press play."
            : $"{(eng.Idle ? "Colours not changing" : $"{eng.Fps:0} FPS")} · {eng.Status}{(autoSwitched ? " · " + autoWhy : "")}{(float.IsNaN(eng.BrightnessOverride) ? "" : eng.BrightnessOverride == 0 ? " · lights off by a rule" : $" · brightness {eng.BrightnessOverride * 100:0}% by a rule")}";
        if (eng.TestHeaders) player.Status = eng.TestInfo + "    Untick Settings > Test ARGB headers to stop.";
        if (slowTicks % 8 == 0) usage.Update();
        var tip = (eng.Paused ? "" : eng.TestHeaders ? player.Status : eng.LedReport) + "\nGlowForge uses " + usage.Text;
        if (tip != statusTipText) { statusTipText = tip; player.StatusTip = tip; }

        if (eng.NeedsKeys && !KeyHook.Installed) KeyHook.Install();
        else if (!eng.NeedsKeys && KeyHook.Installed) KeyHook.Uninstall();

        if (++slowTicks % 4 != 0) return;
        Automate();
        UpdateTick();
    }

    // ---------------- updates from GitHub releases (Engine/Updater.cs) ----------------

    long nextUpdateCheck = Environment.TickCount64 + 60_000;   // a minute after start, then every 6 hours
    Updater.Release pendingUpdate;                             // newer release waiting (Auto: for the game to end; Ask: for a yes)
    bool updating, askedForUpdate, asking;   // asking: the "Install GlowForge …?" dialog is open
    readonly Updater.Retry retry = new();                      // a failed download that is tried again by itself
    bool retryAsked;                                           // the user pressed Install for it (not the automatic update)
    string declinedTag;                                        // answered "no" to this release: not installed by itself this session

    void UpdateTick()
    {
        // the timer keeps ticking while a dialog is open: nothing may install behind the user's back while they decide
        if (updating || asking) return;
        if (retry.Release != null)
        {
            if (!retryAsked && cfg.Updates != "Auto") retry.Clear();   // switched off in the meantime
            else if (retry.Due(Environment.TickCount64) && !GameMode.Active) InstallUpdate(retry.Release, false, again: true);
            return;
        }
        if (pendingUpdate != null && cfg.Updates == "Auto" && !GameMode.Active) { InstallUpdate(pendingUpdate, false); return; }
        if (Environment.TickCount64 < nextUpdateCheck || cfg.Updates == "Off" || !Updater.CanUpdate) return;
        nextUpdateCheck = Environment.TickCount64 + 6 * 3600_000L;
        _ = CheckForUpdate(false);
    }

    // manual: Settings › Check for updates now (says what it found, and asks before installing)
    async Task CheckForUpdate(bool manual)
    {
        Updater.Release r;
        try { r = await Updater.Latest(); }
        catch (Exception ex)
        {
            DevLog.Write("update check failed: " + ex.Message);
            if (manual) Dialog.Okay(this, "Updates", "Couldn't check for updates. " + Updater.Explain(ex), "OK");
            else nextUpdateCheck = Environment.TickCount64 + 15 * 60_000L;   // not only in 6 hours
            return;
        }
        if (!Updater.IsNewer(r))
        {
            if (manual) Dialog.Okay(this, "Updates", $"GlowForge {Updater.Current} is the newest version.", "OK");
            return;
        }
        DevLog.Write($"update: {r.Tag} is out (this is {Updater.Current})");
        if (!Updater.CanUpdate)
        {
            if (manual) Dialog.Okay(this, "Updates", $"GlowForge {r.Version} is out. This copy isn't the installed one, so it can't update itself: download {r.Name} from github.com/{Updater.Repo}/releases.", "OK");
            return;
        }
        // installed before, yet this copy still reports an older version: the release's exe carries the wrong version
        // number (publish.ps1 -Version), and installing it again would loop every 6 hours
        if (r.Tag == cfg.UpdatedTo)
        {
            DevLog.Write($"update: {r.Tag} was installed already but this copy says {Updater.Current}; not installing it again");
            if (manual) Dialog.Okay(this, "Updates", $"Release {r.Tag} is already installed, but its program says version {Updater.Current}. It was probably built without -Version {r.Version}; it won't be installed again.", "OK");
            return;
        }
        if (manual) { InstallUpdate(r, true); return; }
        if (r.Tag == declinedTag) return;
        pendingUpdate = r;
        if (cfg.Updates == "Ask" && !askedForUpdate)
        {
            askedForUpdate = true;
            tray.ShowBalloonTip(10000, "GlowForge update", $"Version {r.Version} is out. Click here to install it.", ToolTipIcon.Info);
        }
    }

    // again: another try after a failed download, without telling the user each time
    async void InstallUpdate(Updater.Release r, bool ask, bool again = false)
    {
        if (updating || asking) return;   // one install at a time, one question at a time
        bool yes = true;
        if (ask)
        {
            asking = true;
            try { yes = Dialog.Confirm(this, "Update GlowForge", $"Install GlowForge {r.Version}? It closes for a few seconds (fans go back to the BIOS meanwhile) and starts again on the new version. Your settings stay.", "Install"); }
            finally { asking = false; }
        }
        if (!yes)
        {
            // "no" holds: in Auto mode the next tick would otherwise install it anyway
            declinedTag = r.Tag;
            pendingUpdate = null;
            retry.Clear();
            return;
        }
        if (updating) return;
        updating = true;
        if (!again) { retry.Clear(); retryAsked = ask; }
        if (!again) tray.ShowBalloonTip(5000, "GlowForge update", $"Downloading version {r.Version}…", ToolTipIcon.Info);
        try
        {
            string file = await Updater.Download(r);
            retry.Clear();
            cfg.UpdatedTo = r.Tag;
            try { lock (eng.Sync) cfg.Save(); } catch { }
            Updater.Install(file);   // the setup asks this copy to exit, then starts the new one
        }
        catch (Exception ex)
        {
            updating = false;
            pendingUpdate = null;    // tried: wait for the next check instead of retrying every second
            DevLog.Write("update failed: " + ex.Message);
            if (retry.Failed(r, ex, Environment.TickCount64))
            {
                // the user is waiting for this one: say once that it goes on by itself
                if (retryAsked && !again) tray.ShowBalloonTip(8000, "GlowForge update", $"{Updater.Explain(ex)} GlowForge keeps trying for about 10 minutes.", ToolTipIcon.Info);
                return;
            }
            tray.ShowBalloonTip(8000, "GlowForge update", $"Version {r.Version} didn't install. {Updater.Explain(ex)} GlowForge looks again later, or use Settings \u203A Check for updates now.", ToolTipIcon.Warning);
        }
    }

    string lastExe;

    // Once a second: rules first, then the per-profile app list, then the playlist; otherwise the user's own pick.
    void Automate()
    {
        var exe = Foreground.ExeName();
        if (exe != null && !exe.Equals("GlowForge", StringComparison.OrdinalIgnoreCase)) lastExe = exe;   // GlowForge in front changes nothing
        // without admin, sensors are read only on demand: keep them coming while a temperature rule needs them
        bool tempRule;
        lock (cfg) tempRule = cfg.Rules.Any(x => x.Enabled && x.Trigger == "Temp");
        if (tempRule) Interlocked.Exchange(ref fans.WatchUntil, Environment.TickCount64 + 5000);
        var r = auto.Evaluate(lastExe, DateTime.Now);

        float b = r.Brightness ?? float.NaN;
        if (!(float.IsNaN(b) && float.IsNaN(eng.BrightnessOverride)) && b != eng.BrightnessOverride) { eng.BrightnessOverride = b; eng.Touch(); }
        // the player bar shows the brightness that's really used; the slider keeps the user's own
        string bl = float.IsNaN(b) ? brightBar.Value + "%" : $"{b * 100:0}%*";
        if (player.BrightText != bl)
        {
            player.BrightText = bl;
            player.BrightTip = (float.IsNaN(b) ? null : $"A rule sets the brightness to {b * 100:0}% right now (when {r.BrightnessRule.WhenText(cooling.SensorName)}). The slider is your own setting, used again when the rule lets go.");
        }

        Profile want = null;
        string why = null;
        if (r.Profile != null && cfg.Profiles.FirstOrDefault(p => p.Name == r.Profile) is { } rp)
        {
            want = rp;
            why = "rule: when " + r.ProfileRule.WhenText(cooling.SensorName);
        }
        else if (lastExe != null && cfg.Profiles.FirstOrDefault(p => p.MatchesApp(lastExe)) is { } ap)
        {
            want = ap;
            why = "switched automatically for " + lastExe;
        }
        AutomationChanged?.Invoke(r);

        if (want != null)
        {
            autoWhy = why;
            if (want == eng.Active) { autoSwitched = autoSwitched || want != manualProfile; return; }
            if (!autoSwitched) manualProfile = eng.Active;
            SetProfile(want, manual: false);
            autoSwitched = true;
            return;
        }
        if (autoSwitched)
        {
            autoSwitched = false;
            SetProfile(cfg.Profiles.Contains(manualProfile) ? manualProfile : cfg.Profiles[0], manual: false);
            playlistNext = 0;
        }
        Playlist();
    }

    public event Action<AutoResult> AutomationChanged;

    // The playlist moves the user's own pick along: a manual change just continues from there.
    void Playlist()
    {
        var pl = cfg.Playlist;
        var list = pl.Enabled ? pl.Profiles.Select(n => cfg.Profiles.FirstOrDefault(p => p.Name == n)).Where(p => p != null).ToList() : new();
        if (list.Count < 2 || eng.Paused) { playlistNext = 0; return; }
        long now = Environment.TickCount64;
        if (playlistNext == 0) { playlistNext = now + (long)(Math.Max(0.5f, pl.Minutes) * 60000); return; }
        if (now < playlistNext) return;
        playlistNext = now + (long)(Math.Max(0.5f, pl.Minutes) * 60000);
        int i = list.IndexOf(eng.Active);
        var next = list[(i + 1) % list.Count];
        manualProfile = next;
        SetProfile(next, manual: false);
    }

    void MarkDirty() { eng.Touch(); saveTimer.Stop(); saveTimer.Start(); }

    // Lights off while the PC sleeps; on wake, find and set up every device again,
    // because controllers can come back from sleep running their own built-in effect.
    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { fans.Sleep(); eng.Sleep(); }
        else if (e.Mode == PowerModes.Resume) { eng.Wake(); fans.Wake(); }
    }

    // Logoff or shutdown: the fans go back to the BIOS, and stay there, before Windows ends the process.
    // If the shutdown was cancelled GlowForge is still here a bit later and takes them again.
    void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        fans.Sleep();
        Task.Delay(30000).ContinueWith(_ => { if (!shutDown && !eng.Suspended) fans.Wake(); });
    }

    // Pages swap without a flash: drawing is held while they swap, then the window paints once, composited.
    void ShowPage(Page p)
    {
        page = p;
        bool shown = IsHandleCreated && Visible;
        if (shown) SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        SuspendLayout();
        try
        {
            foreach (var (k, (v, nav)) in pages)
            {
                if (k == p) v.Visible = true;
                nav.Selected = k == p;
            }
            foreach (var (k, (v, _)) in pages) if (k != p) v.Visible = false;
        }
        finally
        {
            // whatever a page does when it shows, drawing and layout must come back (WM_SETREDRAW off also hides the window)
            ResumeLayout();
            if (shown) SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
        }
        if (!shown) return;
        int ex = GetWindowLong(Handle, GWL_EXSTYLE);
        SetWindowLong(Handle, GWL_EXSTYLE, ex | WS_EX_COMPOSITED);
        RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x80 | 0x100);   // invalidate, erase, all children, update now
        SetWindowLong(Handle, GWL_EXSTYLE, ex);
        eng.Touch();
    }

    const int WM_SETREDRAW = 0x000B, GWL_EXSTYLE = -20, WS_EX_COMPOSITED = 0x02000000;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);

    // PawnIO only opens for administrators. The new copy waits for this one to close (see Program.cs).
    void RestartAsAdmin() => RestartAsAdmin("");

    void RestartAsAdmin(string extra)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath, ("--elevated-restart " + extra).Trim()) { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception) { return; }   // the user said no to the UAC prompt
        ExitApp();
    }

    void SaveNow()
    {
        try { lock (eng.Sync) cfg.Save(); }
        catch (Exception ex) { player.Status = "  Could not save settings: " + ex.Message; }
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
    static readonly int ShowMsg = RegisterWindowMessage("GlowForge_Show");

    // Opening GlowForge while it already runs (often hidden in the tray) brings that copy's window forward.
    public static void AskRunningCopyToShow()
    {
        var pids = Copies().Where(p => p.ProcessName != FanGuard.ProcessName).Select(p => (uint)p.Id).ToHashSet();
        foreach (var pid in pids) AllowSetForegroundWindow(pid);   // only the program the user just started may hand over the focus
        PostToWindowsOf(pids, ShowMsg);
    }

    // GlowForge, its fan guard, and a setup file that's "just run" (GlowForge-Setup-<version>.exe)
    static List<Process> Copies() => Process.GetProcesses().Where(p => p.Id != Environment.ProcessId
        && (p.ProcessName is "GlowForge" or FanGuard.ProcessName || p.ProcessName.StartsWith("GlowForge-Setup", StringComparison.OrdinalIgnoreCase))).ToList();

    // every top-level window of these processes, hidden ones too (GlowForge lives in the tray)
    static void PostToWindowsOf(HashSet<uint> pids, int msg) => EnumWindows((hwnd, _) =>
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pids.Contains(pid)) PostMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);
        return true;
    }, IntPtr.Zero);

    public static void AskRunningCopyToExit()
    {
        // the fan guard ends by itself right after GlowForge does, but it must be gone too before a rebuild
        var pids = Copies().Select(p => (uint)p.Id).ToHashSet();
        PostToWindowsOf(pids, ExitMsg);
        // an admin copy can't be waited on from a normal one, so look for the process ids instead
        for (int i = 0; i < 150 && Process.GetProcesses().Any(p => pids.Contains((uint)p.Id)); i++) Thread.Sleep(100);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ChangeWindowMessageFilterEx(Handle, ExitMsg, 1, IntPtr.Zero);
        ChangeWindowMessageFilterEx(Handle, ShowMsg, 1, IntPtr.Zero);
        Theme.DarkTitle(Handle);
        RegisterHotKey(Handle, 1, 0x3, (uint)Keys.P);
        RegisterHotKey(Handle, 2, 0x3, (uint)Keys.L);
        RegisterHotKey(Handle, 3, 0x3, (uint)Keys.PageUp);
        RegisterHotKey(Handle, 4, 0x3, (uint)Keys.PageDown);
    }

    // the page, the sidebar and the player bar move together on a resize (see BatchDock)
    public override System.Windows.Forms.Layout.LayoutEngine LayoutEngine => BatchDock.Instance;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == ExitMsg && ExitMsg != 0) { ExitApp(); return; }
        if (m.Msg == ShowMsg && ShowMsg != 0) { ShowWindow(); return; }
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

    // Settings › Philips Hue: find the bridge, press its link button, pair; or forget a paired bridge.
    async void SetUpHue()
    {
        if (cfg.HueBridge.Length > 0 && cfg.HueUser.Length > 0)
        {
            if (!Dialog.Confirm(this, "Philips Hue", $"GlowForge is paired with the Hue bridge at {cfg.HueBridge}. Forget it? Its lights stop following GlowForge.", "Forget")) return;
            cfg.HueBridge = cfg.HueUser = "";
            MarkDirty();
            eng.Reconnect();
            return;
        }
        player.Status = "  Looking for a Hue bridge…";
        var found = await Drivers.HueDriver.FindBridges();
        player.Status = "";
        var ip = Dialog.Ask(this, "Philips Hue", found.FirstOrDefault() ?? "", "Next",
            found.Count > 0 ? "Found a Hue bridge at this address. Change it if you have more than one."
                            : "No Hue bridge was found automatically. Type its IP address (the Hue app shows it under Settings › My Hue system).");
        if (ip == null) return;
        if (!Dialog.Okay(this, "Pair with Hue", "Press the round link button on top of the Hue bridge, then click Pair.", "Pair")) return;
        player.Status = "  Pairing with the Hue bridge…";
        var (user, err) = await Drivers.HueDriver.Pair(ip, 30);
        player.Status = "";
        if (user == null)
        {
            Dialog.Okay(this, "Philips Hue", $"Pairing didn't work ({err}). Press the link button and try again within 30 seconds.", "OK");
            return;
        }
        cfg.HueBridge = ip;
        cfg.HueUser = user;
        MarkDirty();
        eng.Reconnect();
        player.Status = "  Paired with Hue: its colour lights appear under Devices";
    }

    void ExitApp()
    {
        exiting = true;
        Close();
    }

    bool shutDown;
    // ---------------- local API ----------------

    LocalApi api;
    OrgbServer orgb;

    void StartOrgbServer()
    {
        orgb?.Dispose(); orgb = null;
        if (!cfg.OrgbServer) return;
        if (cfg.UseOpenRgb && cfg.OpenRgbIsUs)
        {
            Dialog.Okay(this, "Share devices", $"GlowForge also uses OpenRGB on port {cfg.Port}, so it can't share its own devices on that port. Turn off \u201CAlso use OpenRGB\u201D or change OrgbServerPort in glowforge.json.", "OK");
            cfg.OrgbServer = false; MarkDirty();
            return;
        }
        orgb = new OrgbServer(eng, cfg.OrgbServerPort);
        if (!orgb.Start())
        {
            Dialog.Okay(this, "Share devices", $"Port {cfg.OrgbServerPort} is taken (is OpenRGB's own server running?): {orgb.Error}", "OK");
            orgb = null;
        }
    }

    void StartApi()
    {
        api?.Dispose(); api = null;
        if (!cfg.ApiEnabled) return;
        if (string.IsNullOrEmpty(cfg.ApiToken)) { cfg.ApiToken = LocalApi.NewToken(); MarkDirty(); }
        api = new LocalApi(this, fans, cfg.ApiPort, cfg.ApiToken);
        if (!api.Start()) Dialog.Okay(this, "Local API", $"The API couldn't start on port {cfg.ApiPort}: {api.Error}", "OK");
    }

    T OnUi<T>(Func<T> f) => InvokeRequired ? (T)Invoke(f) : f();
    void OnUi(Action f) { if (InvokeRequired) Invoke(f); else f(); }

    JsonObject IApiHost.State() => OnUi(() =>
    {
        var devs = new JsonArray();
        lock (eng.Sync) foreach (var d in eng.Devices) devs.Add(new JsonObject { ["name"] = d.ShortName ?? d.Name, ["type"] = d.TypeName, ["leds"] = d.LedNames.Count });
        var profs = new JsonArray();
        foreach (var p in cfg.Profiles) profs.Add(p.Name);
        return new JsonObject
        {
            ["profile"] = eng.Active.Name,
            ["profiles"] = profs,
            ["chosenBy"] = autoSwitched ? autoWhy : "you",
            ["paused"] = eng.Paused,
            ["brightness"] = Math.Round(cfg.Brightness * 100),
            ["brightnessNow"] = Math.Round((float.IsNaN(eng.BrightnessOverride) ? cfg.Brightness : eng.BrightnessOverride) * 100),
            ["devices"] = devs,
            // for checking Screen Ambience from outside: how the screen is grabbed, and the average color the LEDs get now
            ["screenCapture"] = ScreenInput.Method,
            ["averageColor"] = eng.PreviewAverageHex(),
        };
    });

    string IApiHost.SetProfile(string name) => OnUi(() =>
    {
        var p = cfg.Profiles.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (p == null) return $"There's no profile called \u201C{name}\u201D.";
        SetProfile(p, manual: true);
        return null;
    });

    void IApiHost.SetBrightness(float percent) => OnUi(() => brightBar.Value = (int)Math.Round(percent));
    void IApiHost.SetPaused(bool paused) => OnUi(() => pauseBox.Checked = paused);
    void IApiHost.NextProfile() => OnUi(NextProfile);

    JsonObject IApiHost.Fans() => OnUi(() =>
    {
        var list = new JsonArray();
        var curves = new JsonArray();
        lock (cfg)
        {
            foreach (var h in fans.Headers)
            {
                cfg.Fans.TryGetValue(h.Id, out var s);
                s ??= new FanSetting();
                var o = new JsonObject
                {
                    ["id"] = h.Id,
                    ["name"] = s.Label.Length > 0 ? s.Label : h.Name,
                    ["header"] = h.Name,
                    ["rpm"] = h.Rpm is float r ? Math.Round(r) : null,
                    ["percent"] = h.Software && h.LastPct >= 0 ? Math.Round(h.LastPct) : h.Percent is float p ? Math.Round(p) : null,
                    ["mode"] = s.Mode,
                    ["now"] = h.Note,
                };
                if (s.Mode == "Fixed") o["fixedPercent"] = s.Fixed;
                if (s.Mode == "Shared") o["curve"] = cfg.Curves.FirstOrDefault(c => c.Id == s.CurveId)?.Name;
                if (s.Cal?.NoFan == true) o["noFanConnected"] = true;
                list.Add(o);
            }
            foreach (var c in cfg.Curves) curves.Add(c.Name);
        }
        return new JsonObject { ["fans"] = list, ["sharedCurves"] = curves, ["canChange"] = FanService.IsAdmin, ["status"] = fans.Status, ["automaticSwitching"] = cfg.FanAuto.Enabled ? fans.AutoText ?? "on" : "off" };
    });

    string IApiHost.SetFan(string fan, string mode, float? percent, string curve) => OnUi(() =>
    {
        if (!FanService.IsAdmin) return "Changing fans needs GlowForge running as administrator.";
        string err = null;
        lock (cfg)
        {
            var h = fans.Headers.FirstOrDefault(x => x.Id.Equals(fan, StringComparison.OrdinalIgnoreCase))
                 ?? fans.Headers.FirstOrDefault(x => (cfg.Fans.TryGetValue(x.Id, out var l) && l.Label.Equals(fan, StringComparison.OrdinalIgnoreCase)) || x.Name.Equals(fan, StringComparison.OrdinalIgnoreCase));
            if (h == null) return $"There's no fan called \u201C{fan}\u201D. list_fans gives their names.";
            if (!cfg.Fans.TryGetValue(h.Id, out var s)) cfg.Fans[h.Id] = s = new FanSetting();
            switch (mode.Trim().ToLowerInvariant())
            {
                case "fixed":
                    if (percent is not float p) { err = "Give the speed for fixed: \"percent\": 0 to 100."; break; }
                    s.Mode = "Fixed";
                    s.Fixed = Math.Clamp(p, 0, 100);
                    break;
                case "curve": s.Mode = "Curve"; break;
                case "shared":
                    if (cfg.FanAuto.Enabled && s.Mode == "Shared") { err = "Automatic switching picks the curves right now. Turn it off on the Cooling page to pick one yourself."; break; }
                    var c = cfg.Curves.FirstOrDefault(x => x.Name.Equals(curve ?? "", StringComparison.OrdinalIgnoreCase));
                    if (c == null) { err = cfg.Curves.Count == 0 ? "There are no shared curves yet." : $"There's no shared curve called \u201C{curve}\u201D. Shared curves: {string.Join(", ", cfg.Curves.Select(x => x.Name))}."; break; }
                    s.Mode = "Shared";
                    s.CurveId = c.Id;
                    break;
                case "bios": s.Mode = "BIOS"; break;
                default: err = "The mode is fixed, curve, shared or bios."; break;
            }
        }
        if (err != null) return err;
        fans.Nudge();
        cooling.ReloadCards();
        MarkDirty();   // saved to glowforge.json like a change on the Cooling page
        return null;
    });

    // once per low spell: warns at 15% on battery, re-armed by charging or going above 20%
    void HeadsetWarn()
    {
        var s = headset.State;
        if (!s.Online || s.Battery < 0) return;
        if (s.Charging || s.Battery > 20) { headsetWarned = false; return; }
        if (s.Battery > 15 || headsetWarned || !cfg.HeadsetLowWarn) return;
        headsetWarned = true;
        tray.ShowBalloonTip(8000, "Headset battery low", $"{s.Name} is at {s.Battery}%. About {Headset.HoursLeft(s.Battery)} hours left: plug it in soon.", ToolTipIcon.Warning);
    }

    void MouseWarn()
    {
        var s = mouse.State;
        if (!s.Online || s.Battery < 0) return;
        if (s.Charging || s.Battery > 20) { mouseWarned = false; return; }
        if (s.Battery > 15 || mouseWarned || !cfg.HeadsetLowWarn) return;
        mouseWarned = true;
        tray.ShowBalloonTip(8000, "Mouse battery low", $"{s.Name} is at {s.Battery}%. About {s.HoursLeft} hours left: plug it in soon.", ToolTipIcon.Warning);
    }

    void Shutdown()
    {
        if (shutDown) return;
        shutDown = true;
        api?.Dispose();
        orgb?.Dispose();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        fans.Dispose();
        headset.Dispose();
        mouse.Dispose();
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
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
