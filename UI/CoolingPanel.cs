#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using GlowForge.Engine;

namespace GlowForge.UI;

// Cooling page: one card per fan header (FanControl style), the shared curves on the right.
sealed class CoolingPanel : DockPanel
{
    readonly FanService fans;
    readonly AppConfig cfg;
    readonly Label status = new() { AutoSize = false, Dock = DockStyle.Top, Height = 40, Tag = "dim" };
    readonly PillButton adminBtn = new("Restart as administrator") { Dock = DockStyle.Left };
    readonly Label temps = new() { AutoSize = false, Dock = DockStyle.Top, Height = 22, Tag = "dim", Padding = new Padding(4, 0, 0, 0) };
    // sits in the themed ScrollPanel, which needs the content to set its own height
    readonly FlowLayoutPanel cards = new() { BackColor = Theme.Bg, Padding = new Padding(0, 10, 0, 0) };
    readonly RowList curveList = new(48, "Shared curves") { Checkable = false, Empty = "No shared curves yet. A shared curve can drive several fans, or mix the CPU and GPU." };
    readonly System.Windows.Forms.Timer tick = new() { Interval = 1000 };
    readonly List<Card> built = new();
    public event Action Changed;
    public event Action RestartAsAdmin;
    public event Action InstallPawnIo;

    public CoolingPanel(FanService fanService, AppConfig config)
    {
        fans = fanService;
        cfg = config;
        BackColor = Theme.Bg;
        Padding = new Padding(20, 14, 20, 6);

        // Without admin rights the page is one card that says why and offers the restart.
        bool pawn = Installer.PawnIoInstalled;
        var top = new DockPanel { Dock = DockStyle.Top, Height = 150, Padding = new Padding(0, 6, 0, 0), Visible = !FanService.IsAdmin || !pawn };
        var card = new RoundPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 16) };
        if (!pawn) adminBtn.Text = adminBtn.AccessibleName = "Install PawnIO";
        adminBtn.Click += (_, _) => { if (pawn) RestartAsAdmin?.Invoke(); else InstallPawnIo?.Invoke(); };
        var btnRow = new DockPanel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Panel };
        btnRow.Controls.Add(adminBtn);
        card.Controls.Add(new Label
        {
            Text = pawn
                ? "GlowForge reads and controls the fan chip through the PawnIO driver, which Windows only allows for administrators. "
                  + "Until then the BIOS keeps controlling your fans. You can still set up shared curves."
                : "GlowForge controls fans through PawnIO, a small signed driver. Install PawnIO downloads its official setup, "
                  + "asks for administrator once and restarts GlowForge. Until then the BIOS keeps controlling your fans.",
            Dock = DockStyle.Fill, Tag = "dim", Padding = new Padding(0, 4, 0, 0),
        });
        card.Controls.Add(btnRow);
        card.Controls.Add(new Label { Text = pawn ? "Fan control needs administrator rights" : "Fan control needs the PawnIO driver", Font = Theme.Big, Dock = DockStyle.Top, Height = 24 });
        top.Controls.Add(card);
        status.Visible = FanService.IsAdmin;

        cards.Layout += (_, _) =>
        {
            // Stretching re-lays out every control in every card, far too slow to do at each step of a window drag:
            // while the user drags, the cards keep their width and only re-flow; they stretch once on release.
            if (!LiveResize.Active) Stretch();
            int h = FlowHeight();
            if (cards.Height != h) cards.Height = h;
        };
        LiveResize.Ended += () =>
        {
            if (!Visible || !IsHandleCreated) return;
            // one stretch with drawing off, then one repaint, so the cards don't flicker through in-between sizes
            SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try { cards.SuspendLayout(); Stretch(); cards.ResumeLayout(true); }
            finally { SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero); }
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x80 | 0x100);
        };
        Controls.Add(new ScrollPanel(cards) { Dock = DockStyle.Fill });
        Controls.Add(BuildCurves());
        Controls.Add(temps);
        Controls.Add(top);
        Controls.Add(status);
        Controls.Add(new Label { Text = "Cooling", Font = Theme.Title, Dock = DockStyle.Top, Height = 34 });
        Theme.Apply(this);
        RefreshCurves();

        fans.CalibrationEnded += r => { if (IsHandleCreated) BeginInvoke(() => { Changed?.Invoke(); RefreshView(); }); };
        tick.Tick += (_, _) => RefreshView();
        VisibleChanged += (_, _) =>
        {
            fans.Watching = Visible || MonitoringVisible?.Invoke() == true;
            if (Visible) { RefreshView(); tick.Start(); } else tick.Stop();
        };
    }

    // The flow panel's height from the cards' current sizes, wrapped the way FlowLayoutPanel wraps them.
    // (GetPreferredSize asked every control in every card for its size again, at each layout: the resize lag.)
    int FlowHeight()
    {
        var pad = cards.Padding;
        int right = cards.ClientSize.Width - pad.Right, x = pad.Left, y = pad.Top, row = 0;
        foreach (Control c in cards.Controls)
        {
            if (!c.Visible) continue;
            int w = c.Width + c.Margin.Horizontal;
            if (x > pad.Left && x + w > right) { y += row; x = pad.Left; row = 0; }
            x += w;
            row = Math.Max(row, c.Height + c.Margin.Vertical);
        }
        return Math.Max(1, y + row + pad.Bottom);
    }

    // as many 330 px columns as fit, then stretch them so no empty strip is left before the curves
    void Stretch()
    {
        var list = cards.Controls.OfType<Card>().ToList();
        if (list.Count == 0) return;
        const int minW = 330, gap = 12;
        int avail = cards.ClientSize.Width - cards.Padding.Horizontal;
        int cols = Math.Clamp((avail + gap) / (minW + gap), 1, list.Count);
        int w = Math.Clamp(avail / cols - gap - 1, minW, 480);
        foreach (var c in list) c.SetWidth(w);
    }

    const int WM_SETREDRAW = 0x000B;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);

    public Func<bool> MonitoringVisible;
    FlowLayoutPanel buttonRow;
    readonly Label noFans = new()
    {
        Text = "Your fan headers show up here once GlowForge runs as administrator. You can set up shared curves now and pick them for each fan later.",
        AutoSize = false, Width = 440, Height = 60, Tag = "dim", ForeColor = Theme.Dim, Margin = new Padding(4, 8, 0, 0), UseMnemonic = false,
    };

    // ---------------- shared curves ----------------

    Control BuildCurves()
    {
        var side = new DockPanel { Dock = DockStyle.Right, Width = 340 + ScrollPanel.Gutter, Padding = new Padding(12, 10, 0, 6), BackColor = Theme.Bg };
        var column = new DockPanel { BackColor = Theme.Bg };
        var card = new RoundPanel { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 12) };
        var buttons = buttonRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, WrapContents = false, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
        var add = new FlatBtn("New curve", AddCurve, glyph: "\uE710");
        // switching profiles: one click puts every fan GlowForge controls on the selected curve
        useAll = new FlatBtn("Use for all fans", UseForAll, BtnKind.Primary, "\uE9CA") { Enabled = false };
        useAll.Margin = new Padding(0, 6, 0, 0);
        var useRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, WrapContents = false, BackColor = Theme.Panel };
        useRow.Controls.Add(useAll);
        var edit = new FlatBtn("Edit", EditSelected);
        var copy = new FlatBtn("Copy", CopySelected);
        var del = new FlatBtn("Delete", DeleteSelected, BtnKind.Danger);
        del.Margin = new Padding(12, 0, 0, 0);
        buttons.Controls.AddRange(new Control[] { add, edit, copy, del });
        var listScroll = new ScrollPanel(curveList) { Dock = DockStyle.Fill };
        curveList.Activated += EditSelected;
        curveList.Selected += () => { foreach (var b in buttonRow.Controls.OfType<FlatBtn>().Skip(1)) b.Enabled = curveList.SelectedIndex >= 0; EnableUseAll(); };
        curveList.RightClicked += _ =>
        {
            var m = Theme.Menu();
            if (fans.Headers.Length > 0 && !cfg.FanAuto.Enabled) m.Items.Add("Use for all fans", null, (_, _) => UseForAll());
            m.Items.Add("Edit…", null, (_, _) => EditSelected());
            m.Items.Add("Copy", null, (_, _) => CopySelected());
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Delete…", null, (_, _) => DeleteSelected());
            m.Show(Cursor.Position);
        };
        card.Controls.Add(listScroll);
        card.Controls.Add(useRow);
        card.Controls.Add(buttons);
        card.Controls.Add(new Label { Text = "Several fans can use one curve. Mix curves to follow whichever of CPU or GPU needs more air.", Dock = DockStyle.Top, Height = 38, Tag = "dim" });
        card.Controls.Add(new Label { Text = "Shared curves", Font = Theme.Big, Dock = DockStyle.Top, Height = 26 });
        column.Controls.Add(card);
        autoCard = new FanAutoCard(cfg, fans);
        autoCard.Changed += () => { Changed?.Invoke(); RefreshCurves(); EnableUseAll(); };
        column.Controls.Add(autoCard);
        // fills the window's height; in a low window the curves keep room for three and the column scrolls instead
        var scroll = new ScrollPanel(column) { Dock = DockStyle.Fill };
        void Fit() { int h = Math.Max(scroll.Height, autoCard.Height + 330); if (column.Height != h) column.Height = h; }
        scroll.SizeChanged += (_, _) => Fit();
        autoCard.SizeChanged += (_, _) => Fit();
        side.Controls.Add(scroll);
        return side;
    }

    FlatBtn useAll;
    FanAutoCard autoCard;

    void EnableUseAll()
    {
        useAll.Enabled = curveList.SelectedIndex >= 0 && fans.Headers.Length > 0 && !cfg.FanAuto.Enabled;
        Theme.Tips.SetToolTip(useAll, fans.Headers.Length == 0 ? "Needs GlowForge running as administrator."
            : cfg.FanAuto.Enabled ? "Automatic switching picks the curve. Turn it off to pick one yourself." : "Puts every fan GlowForge controls on this curve.");
    }

    // every fan GlowForge controls (not on BIOS) goes onto the selected curve; with none controlled yet, every
    // header that has a fan on it
    void UseForAll()
    {
        var curve = Selected();
        if (curve == null || fans.Headers.Length == 0) return;
        lock (cfg)
        {
            var heads = fans.Headers.Where(h => SettingFor(h.Id).Mode != "BIOS").ToList();
            if (heads.Count == 0) heads = fans.Headers.Where(h => SettingFor(h.Id).Cal?.NoFan != true).ToList();
            foreach (var h in heads) { var s = SettingFor(h.Id); s.Mode = "Shared"; s.CurveId = curve.Id; }
        }
        fans.Nudge();
        Changed?.Invoke();
        ReloadCards();
        RefreshCurves(curve.Id);
    }

    internal Dictionary<string, FanSetting> FanSettings() { lock (cfg) return new(cfg.Fans); }
    internal List<FanCurve> Curves() { lock (cfg) return cfg.Curves.ToList(); }
    FanCurve Selected() { var c = Curves(); int i = curveList.SelectedIndex; return i >= 0 && i < c.Count ? c[i] : null; }

    internal string SensorName(string key) => key switch
    {
        FanService.CpuKey => "CPU",
        FanService.GpuKey => "GPU",
        FanService.MaxKey => "hottest of CPU and GPU",
        _ => fans.Temps.FirstOrDefault(t => t.Key == key)?.Name ?? "a sensor",
    };
    internal string CurveName(string id) => Curves().FirstOrDefault(c => c.Id == id)?.Name ?? "(deleted curve)";
    internal string FanName(string id)
    {
        lock (cfg) if (cfg.Fans.TryGetValue(id, out var s) && s.Label.Length > 0) return s.Label;
        return fans.Headers.FirstOrDefault(h => h.Id == id)?.Name ?? "a fan";
    }

    // how many fans use a curve, directly or through a mix
    int UsedBy(string id)
    {
        lock (cfg) return cfg.Fans.Values.Count(f => f.Mode == "Shared" && f.CurveId == id) + cfg.Curves.Count(c => c.Kind == "Mix" && c.Inputs.Contains(id))
            + (cfg.FanAuto.Enabled && (cfg.FanAuto.Game == id || cfg.FanAuto.Normal == id || cfg.FanAuto.Away == id) ? 1 : 0);
    }

    internal void RefreshCurves(string select = null)
    {
        var list = Curves();
        int sel = select != null ? list.FindIndex(c => c.Id == select) : curveList.SelectedIndex;
        curveList.Fill(list.Select(c =>
        {
            int n = UsedBy(c.Id);
            return new Row
            {
                Title = c.Name,
                Sub = c.Describe(SensorName, CurveName, FanName),
                Right = n == 0 ? "unused" : null,
                Tip = c.Describe(SensorName, CurveName, FanName),
            };
        }), Math.Min(sel, list.Count - 1));
        foreach (var card in built) card.RefreshCurvePicker();
        // Edit, Copy and Delete only mean something with a curve picked
        foreach (var b in buttonRow.Controls.OfType<FlatBtn>().Skip(1)) b.Enabled = curveList.SelectedIndex >= 0;
    }

    internal void AddCurve()
    {
        var c = new FanCurve { Name = NextName("Curve") };
        if (!CurveEditor.Edit(FindForm(), this, c, fans)) return;
        lock (cfg) cfg.Curves.Add(c);
        fans.Nudge();
        Changed?.Invoke();
        RefreshCurves(c.Id);
    }

    void EditSelected()
    {
        if (Selected() is not { } c) return;
        var copy = c.Clone(c.Name);
        copy.Id = c.Id;
        if (!CurveEditor.Edit(FindForm(), this, copy, fans)) return;
        lock (cfg)
        {
            int i = cfg.Curves.FindIndex(x => x.Id == c.Id);
            if (i >= 0) cfg.Curves[i] = copy;
        }
        fans.Nudge();
        Changed?.Invoke();
        RefreshCurves(c.Id);
    }

    void CopySelected()
    {
        if (Selected() is not { } c) return;
        var copy = c.Clone(NextName(c.Name + " copy"));
        lock (cfg) cfg.Curves.Add(copy);
        Changed?.Invoke();
        RefreshCurves(copy.Id);
    }

    void DeleteSelected()
    {
        if (Selected() is not { } c) return;
        int n = UsedBy(c.Id);
        string msg = n == 0 ? $"Delete \u201C{c.Name}\u201D?"
            : $"\u201C{c.Name}\u201D is in use ({n}×). Fans on it go back to the BIOS curve, and mixes stop using it.";
        if (!Dialog.Confirm(FindForm(), "Delete curve", msg, "Delete")) return;
        lock (cfg)
        {
            cfg.Curves.RemoveAll(x => x.Id == c.Id);
            foreach (var m in cfg.Curves) m.Inputs.Remove(c.Id);
            foreach (var f in cfg.Fans.Values) if (f.Mode == "Shared" && f.CurveId == c.Id) { f.Mode = "BIOS"; f.CurveId = ""; }
        }
        fans.Nudge();
        Changed?.Invoke();
        RefreshCurves();
        foreach (var card in built) card.Reload();
    }

    string NextName(string stem)
    {
        var names = Curves().Select(c => c.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!names.Contains(stem)) return stem;
        for (int i = 2; ; i++) if (!names.Contains($"{stem} {i}")) return $"{stem} {i}";
    }

    // ---------------- fan cards ----------------

    void RefreshView()
    {
        status.Text = fans.Status;
        var t = fans.Temps;
        // just the two that drive most curves; every sensor is on the Monitoring page
        var main = t.Where(x => x.Key is FanService.CpuKey or FanService.GpuKey).Select(x => $"{x.Name} {x.Value:0} °C").ToList();
        temps.Text = main.Count == 0 ? "" : string.Join("      ", main) + "      All sensors are on the Monitoring page.";

        var headers = fans.Headers;
        if (headers.Length == 0 && !cards.Controls.Contains(noFans)) cards.Controls.Add(noFans);
        if (headers.Length > 0) cards.Controls.Remove(noFans);
        if (built.Count != headers.Length || built.Where((c, i) => c.Header != headers[i]).Any())
        {
            cards.SuspendLayout();
            foreach (Control c in cards.Controls.Cast<Control>().Where(x => x != noFans).ToList()) c.Dispose();
            cards.Controls.Clear();
            built.Clear();
            foreach (var h in headers)
            {
                var card = new Card(this, h);
                built.Add(card);
                cards.Controls.Add(card);
            }
            Theme.Apply(cards);
            cards.ResumeLayout();
        }
        foreach (var c in built) c.Update(fans.Ready, t);
        autoCard.Reload();
        EnableUseAll();
        // curve descriptions name sensors and fans: refresh them now and then, without losing the selection
        if (curveList.Count > 0 && !curveList.Focused) RefreshCurves();
    }

    // a setting changed elsewhere (the local API): show it on the cards
    public void ReloadCards() { foreach (var card in built) card.Reload(); }

    FanSetting SettingFor(string id)
    {
        lock (cfg)
        {
            if (!cfg.Fans.TryGetValue(id, out var s)) cfg.Fans[id] = s = new FanSetting();
            return s;
        }
    }

    void Edit(string id, Action<FanSetting> change)
    {
        lock (cfg) change(SettingFor(id));
        fans.Nudge();
        Changed?.Invoke();
    }

    static NumBox Num(decimal min, decimal max, int width = 60, int decimals = 0) =>
        new() { Minimum = min, Maximum = max, Width = width, DecimalPlaces = decimals, Margin = new Padding(0, 2, 4, 0) };

    sealed class Card : RoundPanel
    {
        public readonly FanHeader Header;
        readonly CoolingPanel owner;
        readonly Field labelField = new(name: "Fan name") { Width = 180 };
        TextBox label => labelField.Box;
        readonly Label hwName = new() { AutoSize = true, Tag = "dim", Margin = new Padding(6, 6, 0, 0) };
        readonly Label readout = new() { AutoSize = false, Width = 300, Height = 30, Font = Theme.Title };
        readonly Label note = new() { AutoSize = false, Width = 300, Height = 18, Tag = "dim" };
        readonly Picker mode = new("Mode") { Width = 160 };
        readonly Label fixedLabel = new() { AutoSize = false, Width = 300, Height = 18 };
        readonly Slider fixedBar = new() { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Width = 300, Height = 26 };
        readonly Picker sensor = new("Temperature from") { Width = 298 };
        readonly Field pointsField = new(name: "Curve points") { Width = 298 };
        TextBox points => pointsField.Box;
        readonly CurveGraph graph = new() { Width = 300, Height = 110 };
        readonly Picker shared = new("Shared curve") { Width = 298 };
        readonly NumBox min = Num((decimal)FanService.HardMin, 100);
        readonly NumBox up = Num(0, 100), down = Num(0, 100);
        readonly FlatBtn spin = new("Spin test", glyph: "\uE9CA");
        readonly FlatBtn calBtn = new("Calibrate", glyph: "\uE9E9");
        readonly Label calText = new() { AutoSize = false, Width = 300, Height = 34, Tag = "dim", UseMnemonic = false };
        readonly CalChart calChart = new() { Width = 300, Height = 64 };
        readonly FlowLayoutPanel fixedRow, curveRow, sharedRow;
        List<string> sensorKeys = new();
        List<string> curveIds = new();
        bool loading;

        static readonly string[] Modes = { "BIOS", "Fixed", "Curve", "Shared" };
        static readonly string[] ModeNames = { "BIOS curve", "Fixed speed", "Own curve", "Shared curve" };

        public Card(CoolingPanel owner, FanHeader header)
        {
            this.owner = owner;
            Header = header;
            Width = 330;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = Theme.Panel;
            Margin = new Padding(0, 0, 12, 12);
            Padding = new Padding(16, 12, 16, 14);

            var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, BackColor = Theme.Panel };
            var nameRow = Row();
            label.PlaceholderText = header.Name;
            hwName.Text = header.Name;
            nameRow.Controls.Add(labelField);
            nameRow.Controls.Add(hwName);
            col.Controls.Add(nameRow);
            col.Controls.Add(readout);
            col.Controls.Add(note);

            var modeRow = Row();
            modeRow.Controls.Add(new Label { Text = "Mode", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            mode.Items.AddRange(ModeNames);
            modeRow.Controls.Add(mode);
            col.Controls.Add(modeRow);

            fixedRow = Column();
            fixedRow.Controls.Add(fixedLabel);
            fixedRow.Controls.Add(fixedBar);
            col.Controls.Add(fixedRow);

            curveRow = Column();
            curveRow.Controls.Add(new Label { Text = "Temperature from", AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            curveRow.Controls.Add(sensor);
            curveRow.Controls.Add(new Label { Text = "Points (°C:% , …)", AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            curveRow.Controls.Add(pointsField);
            curveRow.Controls.Add(graph);
            col.Controls.Add(curveRow);

            sharedRow = Column();
            sharedRow.Controls.Add(new Label { Text = "Curve", AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            sharedRow.Controls.Add(shared);
            col.Controls.Add(sharedRow);

            var minRow = Row();
            minRow.Controls.Add(new Label { Text = "Never below", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            minRow.Controls.Add(min);
            minRow.Controls.Add(new Label { Text = "%", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            col.Controls.Add(minRow);

            // ramp: how fast the speed may follow, so fans don't jump
            var rampRow = Row();
            rampRow.Controls.Add(new Label { Text = "Speed up", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            rampRow.Controls.Add(up);
            rampRow.Controls.Add(new Label { Text = "%/s   slow down", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            rampRow.Controls.Add(down);
            rampRow.Controls.Add(new Label { Text = "%/s", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            Theme.Tips.SetToolTip(up, "Most the speed may rise per second. 0 = at once."); Theme.Tips.SetToolTip(up.Box, "Most the speed may rise per second. 0 = at once.");
            Theme.Tips.SetToolTip(down, "Most the speed may fall per second. 0 = at once."); Theme.Tips.SetToolTip(down.Box, "Most the speed may fall per second. 0 = at once.");
            col.Controls.Add(rampRow);

            var calRow = Row();
            calRow.Margin = new Padding(0, 10, 0, 0);
            calRow.Controls.Add(calBtn);
            calRow.Controls.Add(spin);
            Theme.Tips.SetToolTip(spin, "Runs this fan at 100% for 3 s, so you can tell which one it is.");
            Theme.Tips.SetToolTip(calBtn, "Measures the lowest speed this fan keeps turning at, where it starts, and its RPM at each speed.");
            col.Controls.Add(calRow);
            col.Controls.Add(calText);
            col.Controls.Add(calChart);
            Controls.Add(col);

            Reload();
            label.TextChanged += (_, _) =>
            {
                ShowHwName();
                if (!loading) owner.Edit(Header.Id, s => s.Label = label.Text.Trim());
            };
            ShowHwName();
            mode.SelectedIndexChanged += (_, _) =>
            {
                if (loading) return;
                owner.Edit(Header.Id, s =>
                {
                    s.Mode = Modes[mode.SelectedIndex];
                    if (s.Mode == "Shared" && s.CurveId.Length == 0 && curveIds.Count > 0) s.CurveId = curveIds[0];
                });
                ShowRows();
                RefreshCurvePicker();
                owner.RefreshCurves();
            };
            fixedBar.ValueChanged += (_, _) =>
            {
                fixedLabel.Text = $"Speed: {fixedBar.Value}%";
                if (!loading) owner.Edit(Header.Id, s => s.Fixed = fixedBar.Value);
            };
            sensor.SelectedIndexChanged += (_, _) =>
            {
                if (!loading && sensor.SelectedIndex >= 0 && sensor.SelectedIndex < sensorKeys.Count)
                    owner.Edit(Header.Id, s => s.Sensor = sensorKeys[sensor.SelectedIndex]);
            };
            shared.SelectedIndexChanged += (_, _) =>
            {
                if (loading || shared.SelectedIndex < 0) return;
                if (shared.SelectedIndex >= curveIds.Count) { owner.AddCurve(); RefreshCurvePicker(); return; }   // "New curve…"
                owner.Edit(Header.Id, s => s.CurveId = curveIds[shared.SelectedIndex]);
                owner.RefreshCurves();
            };
            points.TextChanged += (_, _) =>
            {
                graph.Points = FanService.ParsePoints(points.Text);
                graph.Invalidate();
                if (!loading && graph.Points.Count > 0) owner.Edit(Header.Id, s => s.Points = points.Text);
            };
            min.ValueChanged += (_, _) => { if (!loading) owner.Edit(Header.Id, s => s.Min = (float)min.Value); };
            up.ValueChanged += (_, _) => { if (!loading) owner.Edit(Header.Id, s => s.StepUp = (float)up.Value); };
            down.ValueChanged += (_, _) => { if (!loading) owner.Edit(Header.Id, s => s.StepDown = (float)down.Value); };
            spin.Click += (_, _) => owner.fans.SpinTest(Header);
            calBtn.Click += (_, _) => Calibrate();
        }

        static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0), BackColor = Theme.Panel };
        static FlowLayoutPanel Column() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0), BackColor = Theme.Panel };

        void Calibrate()
        {
            var fans = owner.fans;
            if (fans.Calibrating?.Header == Header) { fans.CancelCalibration(); return; }
            if (fans.Calibrating != null) return;
            bool cpu = Header.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase);
            string msg = "This fan runs at full speed, then slows down step by step until it stops, then speeds up until it starts again. "
                       + "It takes 1 to 3 minutes. Calibration stops by itself if the CPU or GPU reaches 80 °C."
                       + (cpu ? "\n\nThis is a CPU fan: it will stand still for a few seconds. Do it while the PC is idle." : "");
            if (!Dialog.Okay(FindForm(), $"Calibrate {owner.FanName(Header.Id)}", msg, "Calibrate")) return;
            fans.StartCalibration(Header);
        }

        // The name box shows the header's name as its placeholder; once the user names the fan,
        // the header's name moves beside the box so they still see where it's plugged in.
        void ShowHwName() => hwName.Visible = label.Text.Trim().Length > 0;

        // Cards share the row's width evenly (CoolingPanel works out how wide); the full-width parts follow.
        int assigned;
        public void SetWidth(int w)
        {
            if (w == assigned) return;
            assigned = w;
            int inner = w - Padding.Horizontal;
            foreach (var c in new Control[] { readout, note, fixedLabel, fixedBar, graph, calText, calChart }) c.Width = inner;
            foreach (var c in new Control[] { sensor, pointsField, shared }) c.Width = inner - 2;
            Width = w;
        }

        public void Reload()
        {
            loading = true;
            var s = owner.SettingFor(Header.Id);
            label.Text = s.Label;
            mode.SelectedIndex = Math.Max(0, Array.IndexOf(Modes, s.Mode));
            fixedBar.Value = (int)Math.Clamp(s.Fixed, 0, 100);
            fixedLabel.Text = $"Speed: {fixedBar.Value}%";
            points.Text = s.Points;
            graph.Points = FanService.ParsePoints(s.Points);
            min.Value = (decimal)Math.Clamp(s.Min, FanService.HardMin, 100);
            up.Value = (decimal)Math.Clamp(s.StepUp, 0, 100);
            down.Value = (decimal)Math.Clamp(s.StepDown, 0, 100);
            loading = false;
            RefreshCurvePicker();
            ShowRows();
        }

        public void RefreshCurvePicker()
        {
            var list = owner.Curves();
            var ids = list.Select(c => c.Id).ToList();
            string cur = owner.SettingFor(Header.Id).CurveId;
            loading = true;
            curveIds = ids;
            shared.Items.Clear();
            shared.Items.AddRange(list.Select(c => (object)c.Name).ToArray());
            shared.Items.Add("New curve…");
            shared.SelectedIndex = ids.IndexOf(cur);
            loading = false;
            shared.Enabled = !owner.cfg.FanAuto.Enabled;   // automatic switching picks it
        }

        void ShowRows()
        {
            fixedRow.Visible = mode.SelectedIndex == 1;
            curveRow.Visible = mode.SelectedIndex == 2;
            sharedRow.Visible = mode.SelectedIndex == 3;
        }

        public void Update(bool ready, TempReading[] temps)
        {
            var fans = owner.fans;
            string rpm = Header.Rpm is float r ? $"{r:0} RPM" : "– RPM";
            string pct = Header.Percent is float p ? $"{p:0}%" : "BIOS";
            readout.Text = $"{rpm}     {pct}";
            var run = fans.Calibrating;
            bool mine = run?.Header == Header;
            note.Text = mine ? "Calibrating" : ready ? Header.Note : "Not controlled";
            spin.Enabled = ready && run == null;
            calBtn.Enabled = ready && !Header.IsPump && (run == null || mine);
            calBtn.Visible = !Header.IsPump;   // a pump is never stopped to measure it
            calBtn.Text = mine ? "Cancel" : "Calibrate";
            calBtn.Glyph = mine ? "\uE711" : "\uE9E9";
            calBtn.Fit();

            var cal = owner.SettingFor(Header.Id).Cal;
            calText.Text = mine ? run.Status
                : cal == null ? "Not calibrated. Calibrating lets the floor follow this fan instead of a flat 20%."
                : cal.NoFan ? $"No fan turned on this header ({cal.When})."
                : cal.NoControl ? "This fan keeps its speed whatever GlowForge sets. Check the header's DC/PWM mode in the BIOS."
                : cal.StopPct <= 0 ? $"Never stops: still {cal.RpmAt(0):0} RPM at 0% (the board keeps a minimum). {cal.MaxRpm:0} RPM at full speed. ({cal.When})"
                : $"Turns down to {cal.StopPct:0}%, starts at {cal.StartPct:0}%. {cal.MaxRpm:0} RPM at full speed. ({cal.When})";
            calChart.Cal = mine ? null : cal is { NoFan: false, NoControl: false } ? cal : null;
            calChart.Live = mine ? run.Table.ToList() : null;
            calChart.Visible = calChart.Cal != null || mine;
            calChart.Invalidate();

            // sensor list: CPU, GPU, hottest of both, then every temperature LHM found
            var (keys, names) = SensorChoices(temps);
            if (!keys.SequenceEqual(sensorKeys))
            {
                loading = true;
                sensorKeys = keys;
                sensor.Items.Clear();
                sensor.Items.AddRange(names.ToArray());
                sensor.SelectedIndex = Math.Max(0, keys.IndexOf(owner.SettingFor(Header.Id).Sensor));
                loading = false;
            }
            graph.Current = Header.Temp;
            graph.Invalidate();
        }
    }

    internal static (List<string> keys, List<string> names) SensorChoices(TempReading[] temps)
    {
        var keys = new List<string>();
        var names = new List<string>();
        void Add(string k, string n) { if (!keys.Contains(k)) { keys.Add(k); names.Add(n); } }
        Add(FanService.CpuKey, "CPU");
        Add(FanService.GpuKey, "GPU");
        Add(FanService.MaxKey, "Hottest of CPU and GPU");
        foreach (var t in temps) Add(t.Key, t.Name);
        return (keys, names);
    }

    // Small temp → speed chart: the curve, and a dot where the fan is right now.
    internal sealed class CurveGraph : Control
    {
        public List<(float t, float p)> Points = new();
        public float? Current;
        const float TMin = 20, TMax = 100;

        public CurveGraph()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Input;
            Margin = new Padding(0, 6, 0, 0);
        }

        PointF Map(float t, float p, RectangleF r) =>
            new(r.X + (Math.Clamp(t, TMin, TMax) - TMin) / (TMax - TMin) * r.Width, r.Bottom - p / 100f * r.Height);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(28, 6, Width - 36, Height - 22);
            using var grid = new Pen(Color.FromArgb(55, 255, 255, 255));
            using var font = new Font("Segoe UI", 7f);
            using var dim = new SolidBrush(Theme.Dim);
            for (int p = 0; p <= 100; p += 50)
            {
                var a = Map(TMin, p, r);
                g.DrawLine(grid, r.X, a.Y, r.Right, a.Y);
                g.DrawString($"{p}%", font, dim, 0, a.Y - 6);
            }
            for (int t = 20; t <= 100; t += 20)
            {
                var a = Map(t, 0, r);
                g.DrawString($"{t}°", font, dim, t == 100 ? a.X - 18 : a.X - 8, r.Bottom + 2);   // the last label stays inside
            }
            if (Points.Count == 0) return;
            var line = new List<PointF> { Map(TMin, Points[0].p, r) };
            line.AddRange(Points.Select(x => Map(x.t, x.p, r)));
            line.Add(Map(TMax, Points[^1].p, r));
            using var pen = new Pen(Theme.AccentHi, 2f);
            g.DrawLines(pen, line.ToArray());
            using var dot = new SolidBrush(Theme.AccentHi);
            foreach (var x in Points) { var m = Map(x.t, x.p, r); g.FillEllipse(dot, m.X - 3, m.Y - 3, 6, 6); }
            if (Current is float c)
            {
                var m = Map(c, FanService.Curve(Points, c), r);
                using var now = new SolidBrush(Color.White);
                g.FillEllipse(now, m.X - 4, m.Y - 4, 8, 8);
            }
        }
    }

    // % → RPM from calibration: where the fan stalls is the gap at the left.
    sealed class CalChart : Control
    {
        public FanCalibration Cal;
        public List<(float pct, float rpm)> Live;

        public CalChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Input;
            Margin = new Padding(0, 4, 0, 0);
            AccessibleRole = AccessibleRole.Chart;
            AccessibleName = "Speed to RPM";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pts = Live ?? Cal?.Points() ?? new();
            var r = new RectangleF(8, 8, Width - 16, Height - 24);
            using var font = new Font("Segoe UI", 7f);
            using var dim = new SolidBrush(Theme.Dim);
            g.DrawString("0%", font, dim, r.X - 2, r.Bottom + 2);
            g.DrawString("100%", font, dim, r.Right - 24, r.Bottom + 2);
            if (pts.Count == 0) return;
            float max = Math.Max(1, pts.Max(p => p.rpm));
            PointF Map((float pct, float rpm) p) => new(r.X + p.pct / 100f * r.Width, r.Bottom - p.rpm / max * r.Height);
            var sorted = pts.OrderBy(p => p.pct).ToList();
            if (Cal != null && Cal.StopPct > 0)
            {
                // the range this fan can't run in, shaded
                using var shade = new SolidBrush(Color.FromArgb(50, Theme.Side));
                g.FillRectangle(shade, r.X, r.Y, Cal.StopPct / 100f * r.Width, r.Height);
            }
            if (sorted.Count >= 2) { using var pen = new Pen(Theme.AccentHi, 1.6f); g.DrawLines(pen, sorted.Select(Map).ToArray()); }
            using var dot = new SolidBrush(Theme.AccentHi);
            foreach (var p in sorted) { var m = Map(p); g.FillEllipse(dot, m.X - 2, m.Y - 2, 4, 4); }
            string top = $"{max:0} RPM";
            g.DrawString(top, font, dim, r.Right - g.MeasureString(top, font).Width, 0);
        }
    }
}
