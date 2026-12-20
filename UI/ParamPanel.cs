#pragma warning disable WFO1000
using GlowForge.Engine;

namespace GlowForge.UI;

// Editors for an effect's settings, in a themed scroller so the last one is never cut off.
sealed class ParamPanel : DockPanel
{
    readonly object sync;
    readonly Stack stack = new() { Padding = new Padding(0, 2, 2, 8) };
    readonly ScrollPanel scroll;
    public event Action Changed;

    public ParamPanel(object sync)
    {
        this.sync = sync;
        BackColor = Theme.Panel;
        scroll = new ScrollPanel(stack) { Dock = DockStyle.Fill };
        Controls.Add(scroll);
    }

    public void ShowEffect(Effect fx)
    {
        stack.SuspendLayout();
        foreach (Control c in stack.Controls.Cast<Control>().ToList()) c.Dispose();
        if (fx == null || fx.Params.Count == 0)
            stack.Controls.Add(new Label { Text = fx == null ? "Pick a layer to change its settings." : "This effect has no settings.", Height = 30, ForeColor = Theme.Dim });
        else
        {
            if (fx.UsesGame) stack.Controls.Add(GameHint());
            foreach (var p in fx.Params) stack.Controls.Add(Editor(p));
        }
        stack.ResumeLayout();
        scroll.Offset = 0;
    }

    static Padding Gap => new(0, 6, 0, 2);

    // Raised by the button on game effects; MainForm writes the CS2/Dota 2 config files.
    public event Action SetUpGames;

    // CS2 and Dota 2 only send events once their config file exists, so say so where the effect is set up.
    Control GameHint()
    {
        bool ready = GameInput.GamesSetUp;
        var box = new DockPanel { Height = ready ? 64 : 82, Margin = Gap, BackColor = Theme.Panel };
        var btn = new FlatBtn(ready ? "Set up games again" : "Set up CS2 and Dota 2", () => SetUpGames?.Invoke(), ready ? BtnKind.Normal : BtnKind.Primary, "\uE7FC") { Dock = DockStyle.Bottom };
        btn.Fit();
        var row = new DockPanel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
        btn.Dock = DockStyle.Left;
        row.Controls.Add(btn);
        box.Controls.Add(new Label
        {
            Text = ready
                ? "CS2 and Dota 2 are set up. League works on its own."
                : "CS2 and Dota 2 need a small settings file before they send events. League works on its own.",
            Dock = DockStyle.Fill, ForeColor = Theme.Dim, UseMnemonic = false,
        });
        box.Controls.Add(row);
        return box;
    }

    Control Editor(Param p)
    {
        switch (p)
        {
            case FloatParam f:
            {
                var s = new Slider { Minimum = 0, Maximum = 1000, Margin = Gap, Format = _ => f.Value.ToString(f.Max - f.Min >= 20 ? "0" : "0.##") };
                s.Value = (int)Math.Round((f.Value - f.Min) / (f.Max - f.Min) * 1000);
                s.Caption = f.Label;
                s.ValueChanged += (_, _) =>
                {
                    lock (sync) f.Value = f.Min + (f.Max - f.Min) * s.Value / 1000f;
                    Changed?.Invoke();
                };
                return s;
            }
            case ColorParam cp:
            {
                var b = new ColorChip(cp.Label, cp.Value) { Margin = Gap };
                b.Click += (_, _) =>
                {
                    using var dlg = new ColorDialog { Color = cp.Value, FullOpen = true };
                    if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                    lock (sync) cp.Value = dlg.Color;
                    b.Value = dlg.Color;
                    Changed?.Invoke();
                };
                return b;
            }
            case BoolParam bp:
            {
                var cb = new Check(bp.Label) { Checked = bp.Value, Margin = Gap };
                cb.CheckedChanged += (_, _) => { lock (sync) bp.Value = cb.Checked; Changed?.Invoke(); };
                return cb;
            }
            case ChoiceParam ch:
            {
                var row = new TableLayoutPanel { Height = 30, ColumnCount = 2, Margin = Gap, BackColor = Theme.Panel };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
                var combo = new Picker(ch.Label) { Dock = DockStyle.Fill, Margin = new Padding(0, 1, 0, 1) };
                combo.Items.AddRange(ch.Options);
                combo.SelectedIndex = ch.Index;
                combo.SelectedIndexChanged += (_, _) => { lock (sync) ch.Index = combo.SelectedIndex; Changed?.Invoke(); };
                row.Controls.Add(new Label { Text = ch.Label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text, Margin = new Padding(0), AutoEllipsis = true }, 0, 0);
                row.Controls.Add(combo, 1, 0);
                return row;
            }
        }
        return new Label();
    }
}

// "Color        [■ #FF00AA]": one row, the chip opens the colour picker.
sealed class ColorChip : Pressable
{
    Color value;
    public Color Value { get => value; set { this.value = value; Invalidate(); if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1); } }
    string Hex => $"#{value.R:X2}{value.G:X2}{value.B:X2}";

    public ColorChip(string label, Color c)
    {
        Text = label;
        value = c;
        Height = 30;
        AccessibleName = label;
        AccessibleDescription = "Opens the colour picker";
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new ChipAccessible(this);
    sealed class ChipAccessible : ControlAccessibleObject
    {
        readonly ColorChip owner;
        public ChipAccessible(ColorChip c) : base(c) { owner = c; }
        public override string Value { get => owner.Hex; set { } }
        public override string DefaultAction => "Press";
        public override void DoDefaultAction() => owner.Press();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Behind);
        int chipW = Math.Min(136, Width * 58 / 100);
        var chip = new RectangleF(Width - chipW + 0.5f, 1.5f, chipW - 1.5f, Height - 3);
        TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(0, 0, Width - chipW - 6, Height), Theme.Text, Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = Theme.Round(chip, 6);
        using var bg = new SolidBrush(Hover ? Theme.Hover : Theme.Input);
        g.FillPath(bg, path);
        using var edge = new Pen(ShowRing ? Theme.Text : Theme.Edge, ShowRing ? 1.6f : 1);
        g.DrawPath(edge, path);
        using var sw = Theme.Round(new RectangleF(chip.X + 5, chip.Y + 5, 26, chip.Height - 10), 4);
        using var sb = new SolidBrush(value);
        g.FillPath(sb, sw);
        using var se = new Pen(Color.FromArgb(70, 255, 255, 255));
        g.DrawPath(se, sw);
        TextRenderer.DrawText(g, Hex, Theme.Body, new Rectangle((int)chip.X + 38, 0, chipW - 40, Height), Theme.Text, Theme.Mid | TextFormatFlags.NoPadding);
    }
}
