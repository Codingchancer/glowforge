#pragma warning disable WFO1000
using GlowForge.Engine;

namespace GlowForge.UI;

// Cooling page: which shared curve the fans follow in a game, normally and while the user is away.
sealed class FanAutoCard : DockPanel
{
    readonly AppConfig cfg;
    readonly FanService fans;
    readonly Check on = new("Switch curves automatically") { Dock = DockStyle.Top, Height = 30 };
    readonly Picker game = new("Curve in a game") { Width = 146 }, normal = new("Curve while you use the PC") { Width = 146 }, away = new("Curve while you're away") { Width = 146 };
    readonly NumBox load = new() { Minimum = 0, Maximum = 95, Width = 52 };
    readonly NumBox minutes = new() { Minimum = 1, Maximum = 240, Width = 52 };
    readonly Field apps = new("e.g. mygame, emulator", "Other programs that count as games") { Dock = DockStyle.Top };
    readonly Label now = new() { Dock = DockStyle.Top, Height = 40, Tag = "dim", UseMnemonic = false, Padding = new Padding(0, 4, 0, 0) };
    readonly DockPanel body = new() { Dock = DockStyle.Top, BackColor = Theme.Panel };
    readonly RoundPanel card = new() { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 8) };
    List<string> ids = new();
    string shown;
    bool loading;
    public event Action Changed;

    public FanAutoCard(AppConfig config, FanService fanService)
    {
        cfg = config;
        fans = fanService;
        Dock = DockStyle.Top;
        BackColor = Theme.Bg;
        Padding = new Padding(0, 0, 0, 10);

        FlowLayoutPanel Words(params Control[] left)
        {
            var words = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Panel };
            foreach (var c in left) { c.Margin = c is Label ? new Padding(0, 7, 4, 0) : new Padding(0, 2, 4, 0); words.Controls.Add(c); }
            return words;
        }
        Control Row(Control picker, params Control[] left)
        {
            var row = new DockPanel { Dock = DockStyle.Top, Height = 36, BackColor = Theme.Panel };
            var right = new Panel { Dock = DockStyle.Right, Width = picker.Width, BackColor = Theme.Panel };
            picker.Location = new Point(0, 2);
            right.Controls.Add(picker);
            row.Controls.Add(Words(left));
            row.Controls.Add(right);
            return row;
        }
        Label L(string t) => new() { Text = t, AutoSize = true, UseMnemonic = false };
        // docked to the top: the last one added is the highest
        body.Controls.Add(apps);
        body.Controls.Add(new Label { Text = "Also games (.exe names, separated by commas)", Dock = DockStyle.Top, Height = 24, Tag = "dim", Padding = new Padding(0, 4, 0, 0) });
        body.Controls.Add(Row(away, L("Away after"), minutes, L("min")));
        body.Controls.Add(Row(normal, L("Using the PC")));
        var heavy = Words(L("if it uses over"), load, L("% of the GPU or CPU"));
        heavy.Dock = DockStyle.Top;
        heavy.Height = 36;
        Theme.Tips.SetToolTip(load, "Lighter games use the normal curve. 0 = every game.");
        body.Controls.Add(heavy);
        body.Controls.Add(Row(game, L("In a heavy game")));
        body.Height = 36 * 4 + 24 + apps.Height + 2;
        card.Controls.Add(body);
        card.Controls.Add(now);
        card.Controls.Add(on);
        card.Controls.Add(new Label { Text = "Automatic switching", Font = Theme.Big, Dock = DockStyle.Top, Height = 26 });
        Controls.Add(card);

        on.CheckedChanged += (_, _) => Save(s => { s.Enabled = on.Checked; if (s.Enabled) s.FillIn(cfg.Curves); });
        game.SelectedIndexChanged += (_, _) => { if (game.SelectedIndex >= 0) Save(s => s.Game = ids[game.SelectedIndex]); };
        normal.SelectedIndexChanged += (_, _) => { if (normal.SelectedIndex >= 0) Save(s => s.Normal = ids[normal.SelectedIndex]); };
        away.SelectedIndexChanged += (_, _) => { if (away.SelectedIndex >= 0) Save(s => s.Away = ids[away.SelectedIndex]); };
        load.ValueChanged += (_, _) => Save(s => s.GameLoad = (float)load.Value);
        minutes.ValueChanged += (_, _) => Save(s => s.AwayMinutes = (float)minutes.Value);
        apps.Box.TextChanged += (_, _) => Save(s => s.Apps = apps.Box.Text.Trim());
        now.SizeChanged += (_, _) => { if (now.Width != fitWidth) { fitWidth = now.Width; Fit(); } };
        Reload();
    }

    int fitWidth;

    void Save(Action<FanAutoSetting> change)
    {
        if (loading) return;
        lock (cfg) change(cfg.FanAuto);
        fans.Nudge();
        Reload();
        Changed?.Invoke();
    }

    // Fills the lists only when something in them changed, so an open list isn't pulled away.
    public void Reload()
    {
        List<FanCurve> list;
        FanAutoSetting s;
        int followers;
        lock (cfg)
        {
            s = cfg.FanAuto;
            list = cfg.Curves.Where(c => FanAutoSetting.Usable(c.Id, cfg.Curves)).ToList();
            followers = cfg.Fans.Values.Count(f => f.Mode == "Shared");
        }
        string Name(string id, string usual) => list.FirstOrDefault(c => c.Id == id)?.Name ?? usual;
        now.Text = !s.Enabled ? $"{Name(s.Game, "Performance")} in heavy games, {Name(s.Normal, "Balanced")} at the PC, {Name(s.Away, "Silent")} when you're away and no game is running."
            : !FanService.IsAdmin ? "Starts once GlowForge runs as administrator."
            : followers == 0 ? "No fan uses a shared curve yet. Set your fans to \u201CShared curve\u201D."
            : fans.AutoText ?? "Starting…";
        var key = $"{s.Enabled}|{s.Game}|{s.Normal}|{s.Away}|{s.AwayMinutes}|{s.GameLoad}|" + string.Join("|", list.Select(c => c.Id + c.Name));
        if (key == shown) { Fit(); return; }
        shown = key;
        loading = true;
        ids = list.Select(c => c.Id).ToList();
        on.Checked = s.Enabled;
        foreach (var (p, id) in new[] { (game, s.Game), (normal, s.Normal), (away, s.Away) })
        {
            p.Items.Clear();
            p.Items.AddRange(list.Select(c => (object)c.Name).ToArray());
            p.SelectedIndex = ids.IndexOf(id);
        }
        load.Value = (decimal)Math.Clamp(s.GameLoad, 0, 95);
        minutes.Value = (decimal)Math.Clamp(s.AwayMinutes, 1, 240);
        if (apps.Box.Text.Trim() != s.Apps) apps.Box.Text = s.Apps;
        body.Visible = s.Enabled;
        loading = false;
        Fit();
    }

    // the status line takes one or two lines; the card follows it
    void Fit()
    {
        int text = TextRenderer.MeasureText(now.Text, now.Font, new Size(Math.Max(100, now.Width), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        now.Height = Math.Min(text, 2 * now.Font.Height + 2) + 10;
        Height = Padding.Vertical + card.Padding.Vertical + 26 + on.Height + now.Height + (cfg.FanAuto.Enabled ? body.Height : 0);
    }
}
