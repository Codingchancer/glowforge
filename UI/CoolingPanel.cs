#pragma warning disable WFO1000
using System.Diagnostics;
using System.Drawing.Drawing2D;
using GlowForge.Engine;

namespace GlowForge.UI;

// Cooling page: one card per fan header (FanControl style), plus the temperatures the curves can use.
sealed class CoolingPanel : Panel
{
    readonly FanService fans;
    readonly AppConfig cfg;
    readonly Label status = new() { AutoSize = false, Dock = DockStyle.Top, Height = 40, Tag = "dim" };
    readonly PillButton adminBtn = new("Restart as administrator") { Dock = DockStyle.Left };
    readonly Label temps = new() { AutoSize = false, Dock = DockStyle.Top, Height = 22, Tag = "dim", Padding = new Padding(4, 0, 0, 0) };
    readonly FlowLayoutPanel cards = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 10, 0, 0) };
    readonly System.Windows.Forms.Timer tick = new() { Interval = 1000 };
    readonly List<Card> built = new();
    public event Action Changed;
    public event Action RestartAsAdmin;

    public CoolingPanel(FanService fanService, AppConfig config)
    {
        fans = fanService;
        cfg = config;
        BackColor = Theme.Bg;
        Padding = new Padding(20, 14, 20, 6);

        // Without admin rights the page is one card that says why and offers the restart.
        var top = new Panel { Dock = DockStyle.Top, Height = 150, Padding = new Padding(0, 6, 0, 0), Visible = !FanService.IsAdmin };
        var card = new RoundPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 16) };
        adminBtn.Click += (_, _) => RestartAsAdmin?.Invoke();
        var btnRow = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Panel };
        btnRow.Controls.Add(adminBtn);
        card.Controls.Add(new Label
        {
            Text = "GlowForge reads and controls the fan chip through the PawnIO driver, which Windows only allows for administrators. "
                 + "Until then the BIOS keeps controlling your fans.",
            Dock = DockStyle.Fill, Tag = "dim", Padding = new Padding(0, 4, 0, 0),
        });
        card.Controls.Add(btnRow);
        card.Controls.Add(new Label { Text = "Fan control needs administrator rights", Font = Theme.Big, Dock = DockStyle.Top, Height = 24 });
        top.Controls.Add(card);
        status.Visible = FanService.IsAdmin;

        Controls.Add(cards);
        Controls.Add(temps);
        Controls.Add(top);
        Controls.Add(status);
        Controls.Add(new Label { Text = "Cooling", Font = Theme.Title, Dock = DockStyle.Top, Height = 34 });
        Theme.Apply(this);

        tick.Tick += (_, _) => RefreshView();
        VisibleChanged += (_, _) => { if (Visible) { RefreshView(); tick.Start(); } else tick.Stop(); };
    }

    void RefreshView()
    {
        status.Text = fans.Status;
        var t = fans.Temps;
        temps.Text = t.Length == 0 ? "" : string.Join("   ·   ", t.Take(8).Select(x => $"{x.Name} {x.Value:0} °C"));

        var headers = fans.Headers;
        if (built.Count != headers.Length || built.Where((c, i) => c.Header != headers[i]).Any())
        {
            cards.SuspendLayout();
            foreach (Control c in cards.Controls.Cast<Control>().ToList()) c.Dispose();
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
    }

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
        readonly NumericUpDown min = new() { Minimum = (decimal)FanService.HardMin, Maximum = 100, Width = 60 };
        readonly FlatBtn spin = new("Spin test (3 s at 100%)", glyph: "\uE9CA") { Margin = new Padding(0, 8, 0, 0) };
        readonly FlowLayoutPanel fixedRow, curveRow;
        List<string> sensorKeys = new();
        bool loading;

        static readonly string[] Modes = { "BIOS", "Fixed", "Curve" };
        static readonly string[] ModeNames = { "BIOS curve", "Fixed speed", "Temperature curve" };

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

            fixedRow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0), BackColor = Theme.Panel };
            fixedRow.Controls.Add(fixedLabel);
            fixedRow.Controls.Add(fixedBar);
            col.Controls.Add(fixedRow);

            curveRow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0), BackColor = Theme.Panel };
            curveRow.Controls.Add(new Label { Text = "Temperature from", AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            curveRow.Controls.Add(sensor);
            curveRow.Controls.Add(new Label { Text = "Points (°C:% , …)", AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            curveRow.Controls.Add(pointsField);
            curveRow.Controls.Add(graph);
            col.Controls.Add(curveRow);

            var minRow = Row();
            minRow.Controls.Add(new Label { Text = "Never below", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            minRow.Controls.Add(min);
            minRow.Controls.Add(new Label { Text = "%", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
            col.Controls.Add(minRow);
            col.Controls.Add(spin);
            Controls.Add(col);

            Load();
            label.TextChanged += (_, _) => { if (!loading) owner.Edit(Header.Id, s => s.Label = label.Text.Trim()); };
            mode.SelectedIndexChanged += (_, _) => { if (!loading) { owner.Edit(Header.Id, s => s.Mode = Modes[mode.SelectedIndex]); ShowRows(); } };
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
            points.TextChanged += (_, _) =>
            {
                graph.Points = FanService.ParsePoints(points.Text);
                graph.Invalidate();
                if (!loading && graph.Points.Count > 0) owner.Edit(Header.Id, s => s.Points = points.Text);
            };
            min.ValueChanged += (_, _) => { if (!loading) owner.Edit(Header.Id, s => s.Min = (float)min.Value); };
            spin.Click += (_, _) => owner.fans.SpinTest(Header);
        }

        static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0), BackColor = Theme.Panel };

        void Load()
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
            loading = false;
            ShowRows();
        }

        void ShowRows()
        {
            fixedRow.Visible = mode.SelectedIndex == 1;
            curveRow.Visible = mode.SelectedIndex == 2;
        }

        public void Update(bool ready, TempReading[] temps)
        {
            string rpm = Header.Rpm is float r ? $"{r:0} RPM" : "– RPM";
            string pct = Header.Percent is float p ? $"{p:0}%" : "BIOS";
            readout.Text = $"{rpm}   ·   {pct}";
            note.Text = ready ? Header.Note : "Not controlled";
            spin.Enabled = ready;

            // sensor list: CPU, GPU, hottest of both, then every temperature LHM found
            var keys = new List<string>();
            var names = new List<string>();
            void Add(string k, string n) { if (!keys.Contains(k)) { keys.Add(k); names.Add(n); } }
            Add(FanService.CpuKey, "CPU");
            Add(FanService.GpuKey, "GPU");
            Add(FanService.MaxKey, "Hottest of CPU and GPU");
            foreach (var t in temps) Add(t.Key, t.Name);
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

    // Small temp → speed chart: the curve, and a dot where the fan is right now.
    sealed class CurveGraph : Control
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
                g.DrawString($"{t}°", font, dim, a.X - 8, r.Bottom + 2);
            }
            if (Points.Count == 0) return;
            var line = new List<PointF> { Map(TMin, Points[0].p, r) };
            line.AddRange(Points.Select(x => Map(x.t, x.p, r)));
            line.Add(Map(TMax, Points[^1].p, r));
            using var pen = new Pen(Theme.Accent, 2f);
            g.DrawLines(pen, line.ToArray());
            using var dot = new SolidBrush(Theme.Accent);
            foreach (var x in Points) { var m = Map(x.t, x.p, r); g.FillEllipse(dot, m.X - 3, m.Y - 3, 6, 6); }
            if (Current is float c)
            {
                var m = Map(c, FanService.Curve(Points, c), r);
                using var now = new SolidBrush(Color.White);
                g.FillEllipse(now, m.X - 4, m.Y - 4, 8, 8);
            }
        }
    }
}
