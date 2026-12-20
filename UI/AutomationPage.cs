#pragma warning disable WFO1000
using GlowForge.Engine;

namespace GlowForge.UI;

// Automation: "when …, then …" rules on the left, the playlist on the right, and a line saying what decides now.
sealed class AutomationPage : Panel
{
    readonly AppConfig cfg;
    readonly Func<string, string> sensorName;
    readonly Func<TempReading[]> temps;
    readonly RowList rules = new(52, "Rules") { Empty = "No rules yet. A rule changes the lights while something is true, like dimming them at night or turning them off when you're away." };
    readonly Label now = new() { AutoSize = false, Dock = DockStyle.Top, Height = 40, Tag = "dim", UseMnemonic = false };
    readonly Check playOn = new("Cycle through profiles") { Dock = DockStyle.Top, Height = 30 };
    readonly NumericUpDown playMin = new() { Minimum = 1, Maximum = 240, Width = 60 };
    readonly FlowLayoutPanel playList = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Panel };
    readonly FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, Height = 36, WrapContents = false, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
    AutoResult last;
    bool loading;
    public event Action Changed;

    public AutomationPage(AppConfig config, Func<string, string> sensorName, Func<TempReading[]> temps)
    {
        cfg = config;
        this.sensorName = sensorName;
        this.temps = temps;
        BackColor = Theme.Bg;
        Padding = new Padding(20, 14, 20, 6);

        // rules card
        var left = new RoundPanel { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 12) };
        buttons.Controls.Add(new FlatBtn("New rule", AddRule, BtnKind.Primary, "\uE710"));
        buttons.Controls.Add(new FlatBtn("Edit", EditRule));
        buttons.Controls.Add(new FlatBtn("Move up", () => Move(-1), glyph: "\uE70E"));
        buttons.Controls.Add(new FlatBtn("Move down", () => Move(1), glyph: "\uE70D"));
        var del = new FlatBtn("Delete", DeleteRule, BtnKind.Danger) { Margin = new Padding(12, 0, 0, 0) };
        buttons.Controls.Add(del);
        rules.Checked += i => { lock (cfg) cfg.Rules[i].Enabled = rules[i].Checked; Changed?.Invoke(); Fill(); };
        rules.Activated += EditRule;
        rules.Selected += EnableButtons;
        rules.RightClicked += _ =>
        {
            var m = Theme.Menu();
            m.Items.Add("Edit…", null, (_, _) => EditRule());
            m.Items.Add("Move up", null, (_, _) => Move(-1));
            m.Items.Add("Move down", null, (_, _) => Move(1));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Delete…", null, (_, _) => DeleteRule());
            m.Show(Cursor.Position);
        };
        left.Controls.Add(new ScrollPanel(rules) { Dock = DockStyle.Fill });
        left.Controls.Add(buttons);
        left.Controls.Add(new Label { Text = "A rule holds while its condition is true, then lets go. When two rules want the same thing, the higher one wins.", Dock = DockStyle.Top, Height = 38, Tag = "dim" });
        left.Controls.Add(new Label { Text = "Rules", Font = Theme.Big, Dock = DockStyle.Top, Height = 26 });

        // playlist card
        var side = new Panel { Dock = DockStyle.Right, Width = 320, Padding = new Padding(12, 0, 0, 0), BackColor = Theme.Bg };
        var right = new RoundPanel { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 12) };
        var everyRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false, BackColor = Theme.Panel };
        everyRow.Controls.Add(new Label { Text = "Next profile every", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        everyRow.Controls.Add(playMin);
        everyRow.Controls.Add(new Label { Text = "min", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
        var listWrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(0, 6, 0, 0) };
        listWrap.Controls.Add(new ScrollPanel(playList) { Dock = DockStyle.Fill });
        right.Controls.Add(listWrap);
        right.Controls.Add(new Label { Text = "Profiles in the playlist", Dock = DockStyle.Top, Height = 24, Tag = "dim" });
        right.Controls.Add(everyRow);
        right.Controls.Add(playOn);
        right.Controls.Add(new Label { Text = "Plays while no rule or app picks a profile. Changing the profile yourself just carries on from there.", Dock = DockStyle.Top, Height = 54, Tag = "dim" });
        right.Controls.Add(new Label { Text = "Playlist", Font = Theme.Big, Dock = DockStyle.Top, Height = 26 });
        side.Controls.Add(right);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(0, 6, 0, 0) };
        body.Controls.Add(left);
        body.Controls.Add(side);
        Controls.Add(body);
        Controls.Add(now);
        Controls.Add(new Label { Text = "Automation", Font = Theme.Title, Dock = DockStyle.Top, Height = 34 });
        Theme.Apply(this);

        playOn.CheckedChanged += (_, _) => { if (loading) return; lock (cfg) cfg.Playlist.Enabled = playOn.Checked; Changed?.Invoke(); ShowNow(); };
        playMin.ValueChanged += (_, _) => { if (loading) return; lock (cfg) cfg.Playlist.Minutes = (float)playMin.Value; Changed?.Invoke(); };
        VisibleChanged += (_, _) => { if (Visible) { Fill(); FillPlaylist(); } };
    }

    // Called once a second by the main window with what the rules decided.
    public void Show(AutoResult r)
    {
        last = r;
        if (!Visible) return;
        ShowNow();
        // the "on now" marks follow the PC's state
        var on = Active();
        for (int i = 0; i < rules.Count; i++)
            if ((rules[i].Right == "on now") != on.Contains(i)) { Fill(); break; }
    }

    HashSet<int> Active()
    {
        var set = new HashSet<int>();
        List<AutoRule> list;
        lock (cfg) list = cfg.Rules.ToList();
        if (last?.ProfileRule is { } p) set.Add(list.IndexOf(p));
        if (last?.BrightnessRule is { } b) set.Add(list.IndexOf(b));
        return set;
    }

    void ShowNow()
    {
        string s;
        if (last?.ProfileRule is { } p) s = $"Right now the rule \u201Cwhen {p.WhenText(sensorName)}\u201D picks the profile";
        else if (cfg.Playlist.Enabled && cfg.Playlist.Profiles.Count >= 2) s = "Right now the playlist picks the profile";
        else if (cfg.Playlist.Enabled) s = "The playlist waits for at least two profiles to be ticked. Right now you pick the profile";
        else s = "Right now you pick the profile";
        if (last?.BrightnessRule is { } b) s += b.Action == "Off" ? ", and a rule has turned the lights off." : $", and a rule sets the brightness to {b.Brightness:0}%.";
        else s += ".";
        now.Text = s;
    }

    void Fill()
    {
        List<AutoRule> list;
        lock (cfg) list = cfg.Rules.ToList();
        var on = Active();
        rules.Fill(list.Select((r, i) => new Row
        {
            Title = "When " + r.WhenText(sensorName),
            Sub = "then " + r.ThenText(),
            Checked = r.Enabled,
            Right = on.Contains(i) ? "on now" : null,
            Dot = on.Contains(i) ? Theme.AccentHi : null,
            Tip = r.Enabled ? "Untick to keep the rule but switch it off" : "Switched off",
        }), rules.SelectedIndex);
        EnableButtons();
        ShowNow();
    }

    void EnableButtons()
    {
        bool any = rules.SelectedIndex >= 0;
        foreach (var b in buttons.Controls.OfType<FlatBtn>().Skip(1)) b.Enabled = any;
    }

    void FillPlaylist()
    {
        loading = true;
        playOn.Checked = cfg.Playlist.Enabled;
        playMin.Value = (decimal)Math.Clamp(cfg.Playlist.Minutes, 1, 240);
        playList.SuspendLayout();
        foreach (Control c in playList.Controls.Cast<Control>().ToList()) c.Dispose();
        foreach (var p in cfg.Profiles)
        {
            var name = p.Name;
            var c = new Check(name) { Width = 260, Checked = cfg.Playlist.Profiles.Contains(name), BackColor = Theme.Panel };
            c.CheckedChanged += (_, _) =>
            {
                if (loading) return;
                lock (cfg)
                {
                    cfg.Playlist.Profiles.Remove(name);
                    // keep the order of the profile list
                    if (c.Checked) cfg.Playlist.Profiles = cfg.Profiles.Select(x => x.Name).Where(n => n == name || cfg.Playlist.Profiles.Contains(n)).ToList();
                }
                Changed?.Invoke();
                ShowNow();
            };
            playList.Controls.Add(c);
        }
        playList.ResumeLayout();
        loading = false;
    }

    void AddRule()
    {
        var r = new AutoRule { Profile = cfg.Profiles.FirstOrDefault()?.Name ?? "" };
        if (!RuleEditor.Edit(FindForm(), r, cfg, sensorName, temps(), isNew: true)) return;
        lock (cfg) cfg.Rules.Add(r);
        Changed?.Invoke();
        Fill();
        rules.SelectedIndex = rules.Count - 1;
        EnableButtons();
    }

    void EditRule()
    {
        int i = rules.SelectedIndex;
        if (i < 0) return;
        AutoRule copy;
        lock (cfg) copy = Copy(cfg.Rules[i]);
        if (!RuleEditor.Edit(FindForm(), copy, cfg, sensorName, temps())) return;
        lock (cfg) cfg.Rules[i] = copy;
        Changed?.Invoke();
        Fill();
    }

    static AutoRule Copy(AutoRule r) => System.Text.Json.JsonSerializer.Deserialize<AutoRule>(
        System.Text.Json.JsonSerializer.Serialize(r, new System.Text.Json.JsonSerializerOptions { IncludeFields = true }),
        new System.Text.Json.JsonSerializerOptions { IncludeFields = true });

    void Move(int d)
    {
        int i = rules.SelectedIndex, j = i + d;
        lock (cfg)
        {
            if (i < 0 || j < 0 || j >= cfg.Rules.Count) return;
            (cfg.Rules[i], cfg.Rules[j]) = (cfg.Rules[j], cfg.Rules[i]);
        }
        Changed?.Invoke();
        Fill();
        rules.SelectedIndex = j;
    }

    void DeleteRule()
    {
        int i = rules.SelectedIndex;
        if (i < 0) return;
        string what;
        lock (cfg) what = "When " + cfg.Rules[i].WhenText(sensorName) + ", " + cfg.Rules[i].ThenText();
        if (!Dialog.Confirm(FindForm(), "Delete rule", $"Delete \u201C{what}\u201D?", "Delete")) return;
        lock (cfg) cfg.Rules.RemoveAt(i);
        Changed?.Invoke();
        Fill();
    }
}

// Edits one rule: a "When" part and a "Then" part; only the fields of the chosen kinds show.
sealed class RuleEditor : Form
{
    readonly AutoRule r;
    readonly AppConfig cfg;
    readonly Picker when = new("When") { Width = 360 }, then = new("Then") { Width = 360 };
    readonly Field apps = new("e.g. cs2, eldenring", "Apps") { Width = 360 };
    readonly Picker appMode = new("App must be") { Width = 360 };
    readonly NumericUpDown minutes = new() { Minimum = 1, Maximum = 240, Width = 64 };
    readonly Field from = new(name: "From") { Width = 70 }, to = new(name: "To") { Width = 70 };
    readonly FlowLayoutPanel days = new() { AutoSize = true, WrapContents = false, BackColor = Theme.Panel, Margin = new Padding(0, 4, 0, 0) };
    readonly Picker power = new("Power") { Width = 360 };
    readonly Picker sensor = new("Temperature") { Width = 360 };
    readonly NumericUpDown above = new() { Minimum = 20, Maximum = 110, Width = 64 };
    readonly Picker profile = new("Profile") { Width = 360 };
    readonly NumericUpDown bright = new() { Minimum = 0, Maximum = 100, Width = 64 };
    readonly Label error = new() { AutoSize = false, Width = 360, Height = 20, Tag = "accent", UseMnemonic = false };
    readonly Dictionary<string, Control[]> whenParts = new(), thenParts = new();
    List<string> sensorKeys;
    static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    RuleEditor(AutoRule rule, AppConfig config, Func<string, string> sensorName, TempReading[] temps, bool isNew)
    {
        r = rule;
        cfg = config;
        Text = isNew ? "New rule" : "Edit rule";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        BackColor = Theme.Panel; ForeColor = Theme.Text; Font = Theme.Body;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18, 14, 18, 14);

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Panel, Dock = DockStyle.Fill };
        Label L(string t, bool big = false) => new() { Text = t, AutoSize = true, Margin = new Padding(0, big ? 4 : 8, 0, 2), Font = big ? Theme.Big : Theme.Body };
        Label T(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(0, 6, 6, 0) };
        FlowLayoutPanel Line(params Control[] cs) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0), BackColor = Theme.Panel }; p.Controls.AddRange(cs); return p; }

        when.Items.AddRange(AutoRule.TriggerNames);
        then.Items.AddRange(AutoRule.ActionNames);
        appMode.Items.AddRange(new object[] { "In front", "Running, even in the background" });
        power.Items.AddRange(new object[] { "On battery", "Plugged in" });
        var (keys, names) = CoolingPanel.SensorChoices(temps);
        if (!keys.Contains(r.Sensor)) { keys.Add(r.Sensor); names.Add("(sensor not found now)"); }
        sensorKeys = keys;
        sensor.Items.AddRange(names.ToArray());
        profile.Items.AddRange(cfg.Profiles.Select(p => (object)p.Name).ToArray());
        foreach (var d in DayNames) days.Controls.Add(new Check(d) { Width = 50, BackColor = Theme.Panel, Checked = r.Days.Contains(d) });

        var appsL = L("Program names (the .exe, without .exe)");
        var modeL = L("The app must be");
        var idleRow = Line(T("No keyboard or mouse for"), minutes, T("minutes"));
        var timeRow = Line(T("From"), from, T("to"), to, T("(24-hour, e.g. 22:00)"));
        var daysL = L("On these days (none ticked = every day)");
        var tempRow = Line(T("Above"), above, T("°C (lets go 3 °C lower)"));
        var tempL = L("Temperature");
        var profL = L("Profile");
        var brightRow = Line(T("Brightness"), bright, T("%"));

        col.Controls.Add(L("When", true));
        col.Controls.Add(when);
        foreach (var c in new Control[] { appsL, apps, modeL, appMode, idleRow, timeRow, daysL, days, power, tempL, sensor, tempRow }) col.Controls.Add(c);
        col.Controls.Add(L("Then", true));
        col.Controls.Add(then);
        foreach (var c in new Control[] { profL, profile, brightRow }) col.Controls.Add(c);
        whenParts["App"] = new Control[] { appsL, apps, modeL, appMode };
        whenParts["Fullscreen"] = Array.Empty<Control>();
        whenParts["Idle"] = new Control[] { idleRow };
        whenParts["Locked"] = Array.Empty<Control>();
        whenParts["Time"] = new Control[] { timeRow, daysL, days };
        whenParts["Power"] = new Control[] { power };
        whenParts["Temp"] = new Control[] { tempL, sensor, tempRow };
        thenParts["Profile"] = new Control[] { profL, profile };
        thenParts["Brightness"] = new Control[] { brightRow };
        thenParts["Off"] = Array.Empty<Control>();

        col.Controls.Add(error);
        var ok = new FlatBtn(isNew ? "Add rule" : "Save", null, BtnKind.Primary) { Width = 84 };
        var cancel = new FlatBtn("Cancel") { DialogResult = DialogResult.Cancel, Width = 84 };
        ok.Click += (_, _) => { if (Commit()) DialogResult = DialogResult.OK; };
        var btns = Line(ok, cancel);
        btns.Margin = new Padding(196, 8, 0, 0);
        col.Controls.Add(btns);
        Controls.Add(col);
        AcceptButton = ok;
        CancelButton = cancel;
        Theme.Apply(this);

        when.SelectedIndex = Math.Max(0, Array.IndexOf(AutoRule.Triggers, r.Trigger));
        then.SelectedIndex = Math.Max(0, Array.IndexOf(AutoRule.Actions, r.Action));
        apps.Box.Text = r.Apps;
        appMode.SelectedIndex = r.AppForeground ? 0 : 1;
        minutes.Value = (decimal)Math.Clamp(r.Minutes, 1, 240);
        from.Box.Text = r.From; to.Box.Text = r.To;
        power.SelectedIndex = r.Power == "Battery" ? 0 : 1;
        sensor.SelectedIndex = keys.IndexOf(r.Sensor);
        above.Value = (decimal)Math.Clamp(r.Above, 20, 110);
        profile.SelectedIndex = cfg.Profiles.FindIndex(p => p.Name == r.Profile);
        bright.Value = (decimal)Math.Clamp(r.Brightness, 0, 100);
        when.SelectedIndexChanged += (_, _) => ShowParts();
        then.SelectedIndexChanged += (_, _) => ShowParts();
        ShowParts();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }

    void ShowParts()
    {
        var w = whenParts[AutoRule.Triggers[Math.Max(0, when.SelectedIndex)]].ToHashSet();
        foreach (var cs in whenParts.Values) foreach (var c in cs) c.Visible = w.Contains(c);
        var t = thenParts[AutoRule.Actions[Math.Max(0, then.SelectedIndex)]].ToHashSet();
        foreach (var cs in thenParts.Values) foreach (var c in cs) c.Visible = t.Contains(c);
        error.Text = "";
    }

    // Shows the message right under the field it's about and puts the cursor there.
    bool Fail(Control field, string message)
    {
        error.Text = message;
        var col = error.Parent;
        var anchor = field.Parent == col ? field : field.Parent;
        col.Controls.SetChildIndex(error, col.Controls.GetChildIndex(anchor) + 1);
        (field is Field f ? f.Box : field).Focus();
        return false;
    }

    bool Commit()
    {
        string trig = AutoRule.Triggers[Math.Max(0, when.SelectedIndex)], act = AutoRule.Actions[Math.Max(0, then.SelectedIndex)];
        static bool Time(string s) => TimeSpan.TryParseExact(s.Trim(), "h\\:mm", System.Globalization.CultureInfo.InvariantCulture, out _);
        if (trig == "App" && apps.Box.Text.Trim().Length == 0) return Fail(apps, "Type at least one program name.");
        if (trig == "Time" && !Time(from.Box.Text)) return Fail(from, "Write the times as hours:minutes, like 22:00.");
        if (trig == "Time" && !Time(to.Box.Text)) return Fail(to, "Write the times as hours:minutes, like 07:00.");
        if (trig == "Time" && from.Box.Text.Trim() == to.Box.Text.Trim()) return Fail(to, "The start and end time are the same.");
        if (trig == "Temp" && sensor.SelectedIndex < 0) return Fail(sensor, "Pick a temperature.");
        if (act == "Profile" && profile.SelectedIndex < 0) return Fail(profile, "Pick a profile.");
        r.Trigger = trig;
        r.Action = act;
        r.Apps = apps.Box.Text.Trim();
        r.AppForeground = appMode.SelectedIndex != 1;
        r.Minutes = (float)minutes.Value;
        r.From = from.Box.Text.Trim(); r.To = to.Box.Text.Trim();
        r.Days = string.Join(",", days.Controls.OfType<Check>().Where(c => c.Checked).Select(c => c.Text));
        r.Power = power.SelectedIndex == 0 ? "Battery" : "Plugged in";
        if (sensor.SelectedIndex >= 0) r.Sensor = sensorKeys[sensor.SelectedIndex];
        r.Above = (float)above.Value;
        if (profile.SelectedIndex >= 0) r.Profile = cfg.Profiles[profile.SelectedIndex].Name;
        r.Brightness = (float)bright.Value;
        return true;
    }

    public static bool Edit(IWin32Window owner, AutoRule rule, AppConfig cfg, Func<string, string> sensorName, TempReading[] temps, bool isNew = false)
    {
        using var f = new RuleEditor(rule, cfg, sensorName, temps, isNew);
        return f.ShowDialog(owner) == DialogResult.OK;
    }
}
