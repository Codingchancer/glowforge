#pragma warning disable WFO1000
using GlowForge.Engine;

namespace GlowForge.UI;

// Edits one shared fan curve. Only the settings of the chosen kind show.
sealed class CurveEditor : Form
{
    readonly FanCurve c;
    readonly CoolingPanel owner;
    readonly FanService fans;
    readonly Field name = new(name: "Curve name") { Width = 360 };
    readonly Picker kind = new("Kind") { Width = 360 };
    readonly Label explain = new() { AutoSize = false, Width = 360, Height = 34, Tag = "dim", UseMnemonic = false };
    readonly Picker sensor = new("Temperature from") { Width = 360 };
    readonly Field pointsField = new(name: "Curve points") { Width = 360 };
    readonly CoolingPanel.CurveGraph graph = new() { Width = 360, Height = 120 };
    readonly NumBox hystUp = N(0, 20, 1), hystDown = N(0, 20, 1), response = N(0, 60, 1);
    readonly Check ends = new("React at once below the first and above the last point") { Width = 360 };
    readonly NumBox minT = N(0, 110), maxT = N(0, 110), minS = N(0, 100), maxS = N(0, 100);
    readonly NumBox idleT = N(0, 110), loadT = N(0, 110), idleS = N(0, 100), loadS = N(0, 100);
    readonly NumBox flat = N(0, 100);
    readonly Picker fn = new("Mix function") { Width = 360 };
    readonly FlowLayoutPanel inputs = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0), BackColor = Theme.Panel };
    readonly Picker syncFan = new("Fan to follow") { Width = 360 };
    readonly NumBox offset = N(-100, 100);
    readonly Label error = new() { AutoSize = false, Width = 360, Height = 20, Tag = "accent", UseMnemonic = false };
    readonly Dictionary<string, Control[]> byKind = new();
    List<string> sensorKeys = new(), fanIds = new(), curveIds = new();

    static NumBox N(decimal min, decimal max, int decimals = 0) =>
        new() { Minimum = min, Maximum = max, Width = 64, DecimalPlaces = decimals, Increment = decimals > 0 ? 0.5m : 1, Margin = new Padding(0, 2, 6, 0) };

    static readonly string[] Explain =
    {
        "Speed follows the temperature along your points.",
        "A straight line between two points, flat outside them.",
        "Idle speed until the load temperature, load speed until it falls back to the idle temperature. Stops fans hunting.",
        "Always the same speed.",
        "Combines other curves. Max of a CPU and a GPU curve is the usual pick for case fans.",
        "Runs at the speed another fan runs at, plus an offset.",
    };

    CurveEditor(CoolingPanel owner, FanCurve curve, FanService fans)
    {
        this.owner = owner;
        this.fans = fans;
        c = curve;
        Text = "Shared curve";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18, 14, 18, 14);

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Panel, Dock = DockStyle.Fill };
        Control L(string t) => new Label { Text = t, AutoSize = true, Margin = new Padding(0, 8, 0, 2) };
        FlowLayoutPanel Line(params Control[] cs)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0), BackColor = Theme.Panel };
            foreach (var x in cs) p.Controls.Add(x);
            return p;
        }
        Label T(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(0, 5, 6, 0) };

        col.Controls.Add(L("Name"));
        col.Controls.Add(name);
        col.Controls.Add(L("Kind"));
        kind.Items.AddRange(FanCurve.KindNames);
        col.Controls.Add(kind);
        col.Controls.Add(explain);

        var sensorL = L("Temperature from");
        var pointsL = L("Points (°C:% , …)");
        var hystRow = Line(T("Wait for"), hystUp, T("°C up,"), hystDown, T("°C down"));
        var respRow = Line(T("and"), response, T("s before following"));
        Theme.Tips.SetToolTip(hystUp, "How far the temperature must rise before the speed goes up."); Theme.Tips.SetToolTip(hystUp.Box, "How far the temperature must rise before the speed goes up.");
        Theme.Tips.SetToolTip(hystDown, "How far the temperature must fall before the speed goes down."); Theme.Tips.SetToolTip(hystDown.Box, "How far the temperature must fall before the speed goes down.");
        Theme.Tips.SetToolTip(response, "How long the change must last. Filters out short spikes."); Theme.Tips.SetToolTip(response.Box, "How long the change must last. Filters out short spikes.");
        var linRow1 = Line(minS, T("% at"), minT, T("°C"));
        var linRow2 = Line(maxS, T("% at"), maxT, T("°C"));
        var trgRow1 = Line(T("Idle:"), idleS, T("% until"), loadT, T("°C"));
        var trgRow2 = Line(T("Load:"), loadS, T("% until back to"), idleT, T("°C"));
        var flatRow = Line(flat, T("%"));
        var fnL = L("Use the");
        fn.Items.AddRange(new object[] { "Highest", "Lowest", "Average", "Sum", "First minus the others" });
        var inputsL = L("Of these curves");
        var syncL = L("Fan to follow");
        var offRow = Line(T("Offset"), offset, T("%"));

        foreach (var x in new Control[] { sensorL, sensor, pointsL, pointsField, graph, linRow1, linRow2, trgRow1, trgRow2, flatRow, fnL, fn, inputsL, inputs, syncL, syncFan, hystRow, respRow, ends, offRow })
            col.Controls.Add(x);
        byKind["Graph"] = new Control[] { sensorL, sensor, pointsL, pointsField, graph, hystRow, respRow, ends, offRow };
        byKind["Linear"] = new Control[] { sensorL, sensor, linRow1, linRow2, hystRow, respRow, ends, offRow };
        byKind["Trigger"] = new Control[] { sensorL, sensor, trgRow1, trgRow2, respRow, offRow };
        byKind["Flat"] = new Control[] { flatRow };
        byKind["Mix"] = new Control[] { fnL, fn, inputsL, inputs, offRow };
        byKind["Sync"] = new Control[] { syncL, syncFan, offRow };

        col.Controls.Add(error);
        var ok = new FlatBtn("Save", null, BtnKind.Primary) { Width = 84 };
        var cancel = new FlatBtn("Cancel") { DialogResult = DialogResult.Cancel, Width = 84 };
        ok.Click += (_, _) => { if (Commit()) DialogResult = DialogResult.OK; };
        var btns = Line(ok, cancel);
        btns.Margin = new Padding(196, 8, 0, 0);
        col.Controls.Add(btns);
        Controls.Add(col);
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);

        Load();
        kind.SelectedIndexChanged += (_, _) => ShowKind();
        pointsField.Box.TextChanged += (_, _) => { graph.Points = FanService.ParsePoints(pointsField.Box.Text); graph.Invalidate(); };
        Shown += (_, _) => { name.Box.Focus(); name.Box.SelectAll(); };
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

    new void Load()
    {
        name.Box.Text = c.Name;
        kind.SelectedIndex = Math.Max(0, Array.IndexOf(FanCurve.Kinds, c.Kind));
        var (keys, names) = CoolingPanel.SensorChoices(fans.Temps);
        if (!keys.Contains(c.Sensor)) { keys.Add(c.Sensor); names.Add("(sensor not found now)"); }
        sensorKeys = keys;
        sensor.Items.AddRange(names.ToArray());
        sensor.SelectedIndex = keys.IndexOf(c.Sensor);
        pointsField.Box.Text = c.Points;
        graph.Points = FanService.ParsePoints(c.Points);
        hystUp.Value = (decimal)Math.Clamp(c.HystUp, 0, 20);
        hystDown.Value = (decimal)Math.Clamp(c.HystDown, 0, 20);
        response.Value = (decimal)Math.Clamp(c.Response, 0, 60);
        ends.Checked = c.IgnoreHystAtEnds;
        minT.Value = (decimal)Math.Clamp(c.MinTemp, 0, 110); maxT.Value = (decimal)Math.Clamp(c.MaxTemp, 0, 110);
        minS.Value = (decimal)Math.Clamp(c.MinSpeed, 0, 100); maxS.Value = (decimal)Math.Clamp(c.MaxSpeed, 0, 100);
        idleT.Value = (decimal)Math.Clamp(c.IdleTemp, 0, 110); loadT.Value = (decimal)Math.Clamp(c.LoadTemp, 0, 110);
        idleS.Value = (decimal)Math.Clamp(c.IdleSpeed, 0, 100); loadS.Value = (decimal)Math.Clamp(c.LoadSpeed, 0, 100);
        flat.Value = (decimal)Math.Clamp(c.Value, 0, 100);
        fn.SelectedIndex = Math.Max(0, Array.IndexOf(FanCurve.Fns, c.Fn));
        offset.Value = (decimal)Math.Clamp(c.Offset, -100, 100);

        // mix inputs: every other curve, ticked when used
        var others = OtherCurves();
        curveIds = others.Select(o => o.Id).ToList();
        foreach (var o in others)
            inputs.Controls.Add(new Check(o.Name) { Checked = c.Inputs.Contains(o.Id), Width = 360, BackColor = Theme.Panel });
        if (others.Count == 0) inputs.Controls.Add(new Label { Text = "Make two other curves first, e.g. one on the CPU and one on the GPU.", AutoSize = false, Width = 360, Height = 34, Tag = "dim" });

        fanIds = fans.Headers.Select(h => h.Id).ToList();
        syncFan.Items.AddRange(fans.Headers.Select(h => (object)owner.FanName(h.Id)).ToArray());
        if (!fanIds.Contains(c.SyncFan) && c.SyncFan.Length > 0) { fanIds.Add(c.SyncFan); syncFan.Items.Add("(fan not found now)"); }
        syncFan.SelectedIndex = fanIds.IndexOf(c.SyncFan);
        ShowKind();
    }

    List<FanCurve> OtherCurves()
    {
        return owner.Curves().Where(o => o.Id != c.Id).ToList();
    }

    void ShowKind()
    {
        string k = FanCurve.Kinds[Math.Max(0, kind.SelectedIndex)];
        explain.Text = Explain[Math.Max(0, kind.SelectedIndex)];
        var show = byKind[k].ToHashSet();
        foreach (var ctrls in byKind.Values) foreach (var x in ctrls) x.Visible = show.Contains(x);
        error.Text = "";
    }

    bool Commit()
    {
        string k = FanCurve.Kinds[Math.Max(0, kind.SelectedIndex)];
        string n = name.Box.Text.Trim();
        if (n.Length == 0) { error.Text = "Give the curve a name."; return false; }
        var pts = FanService.ParsePoints(pointsField.Box.Text);
        if (k == "Graph" && pts.Count == 0) { error.Text = "Add at least one point, like 40:30, 70:80."; return false; }
        if (k == "Linear" && maxT.Value <= minT.Value) { error.Text = "The second temperature must be above the first."; return false; }
        if (k == "Trigger" && loadT.Value <= idleT.Value) { error.Text = "The load temperature must be above the idle temperature."; return false; }
        var picked = inputs.Controls.OfType<Check>().Select((x, i) => (x, i)).Where(t => t.x.Checked).Select(t => curveIds[t.i]).ToList();
        if (k == "Mix" && picked.Count == 0) { error.Text = "Tick at least one curve to mix."; return false; }
        if (k == "Sync" && syncFan.SelectedIndex < 0) { error.Text = "Pick the fan to follow."; return false; }
        // no loops: a mix may not contain itself, a fan may not follow a fan that runs on this curve
        var all = owner.Curves();
        var settings = owner.FanSettings();
        if (k == "Mix" && picked.FirstOrDefault(i => FanCurve.Uses(i, c.Id, all, settings)) is { } loop)
        { error.Text = $"\u201C{all.First(x => x.Id == loop).Name}\u201D already uses this curve."; return false; }
        if (k == "Sync" && settings.TryGetValue(fanIds[syncFan.SelectedIndex], out var fs) && fs.Mode == "Shared" && FanCurve.Uses(fs.CurveId, c.Id, all, settings))
        { error.Text = "That fan runs on this curve, so it can't follow itself."; return false; }

        c.Name = n;
        c.Kind = k;
        if (sensor.SelectedIndex >= 0) c.Sensor = sensorKeys[sensor.SelectedIndex];
        if (pts.Count > 0) c.Points = pointsField.Box.Text.Trim();
        c.HystUp = (float)hystUp.Value; c.HystDown = (float)hystDown.Value; c.Response = (float)response.Value;
        c.IgnoreHystAtEnds = ends.Checked;
        c.MinTemp = (float)minT.Value; c.MaxTemp = (float)maxT.Value; c.MinSpeed = (float)minS.Value; c.MaxSpeed = (float)maxS.Value;
        c.IdleTemp = (float)idleT.Value; c.LoadTemp = (float)loadT.Value; c.IdleSpeed = (float)idleS.Value; c.LoadSpeed = (float)loadS.Value;
        c.Value = (float)flat.Value;
        c.Fn = FanCurve.Fns[Math.Max(0, fn.SelectedIndex)];
        c.Inputs = picked;
        if (syncFan.SelectedIndex >= 0) c.SyncFan = fanIds[syncFan.SelectedIndex];
        c.Offset = (float)offset.Value;
        c.Reset();
        return true;
    }

    public static bool Edit(IWin32Window parent, CoolingPanel owner, FanCurve curve, FanService fans)
    {
        using var f = new CurveEditor(owner, curve, fans);
        return f.ShowDialog(parent) == DialogResult.OK;
    }
}
