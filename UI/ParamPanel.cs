using GlowForge.Engine;

namespace GlowForge.UI;

// Builds editors for an effect's parameters.
sealed class ParamPanel : FlowLayoutPanel
{
    readonly object sync;
    public event Action Changed;

    public ParamPanel(object sync)
    {
        this.sync = sync;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoScroll = true;
        BackColor = Theme.Panel;
        Padding = new Padding(0, 4, 0, 4);
    }

    int EditorWidth => Math.Max(120, ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8);

    public void ShowEffect(Effect fx)
    {
        SuspendLayout();
        foreach (Control c in Controls.Cast<Control>().ToList()) c.Dispose();
        Controls.Clear();
        if (fx != null)
            foreach (var p in fx.Params) AddEditor(p);
        Theme.Apply(this);
        ResumeLayout();
    }

    void AddEditor(Param p)
    {
        int w = EditorWidth;
        switch (p)
        {
            case FloatParam f:
            {
                var label = new Label { AutoSize = false, Width = w, Height = 18, Margin = new Padding(3, 6, 3, 0) };
                void SetText() => label.Text = $"{f.Label}: {f.Value:0.##}";
                SetText();
                var tb = new TrackBar
                {
                    Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, AutoSize = false, Width = w, Height = 26,
                    Value = (int)Math.Round((f.Value - f.Min) / (f.Max - f.Min) * 1000),
                };
                tb.ValueChanged += (_, _) =>
                {
                    lock (sync) f.Value = f.Min + (f.Max - f.Min) * tb.Value / 1000f;
                    SetText();
                    Changed?.Invoke();
                };
                Controls.Add(label); Controls.Add(tb);
                break;
            }
            case ColorParam cp:
            {
                Controls.Add(new Label { Text = cp.Label, AutoSize = false, Width = w, Height = 18, Margin = new Padding(3, 6, 3, 0) });
                var btn = new Button { Width = w, Height = 26, Text = cp.Save() };
                Theme.Apply(btn);
                void Paint() { btn.BackColor = cp.Value; btn.ForeColor = cp.Value.GetBrightness() > 0.55f ? Color.Black : Color.White; btn.Text = cp.Save(); }
                btn.HandleCreated += (_, _) => Paint();
                btn.Click += (_, _) =>
                {
                    using var dlg = new ColorDialog { Color = cp.Value, FullOpen = true };
                    if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                    lock (sync) cp.Value = dlg.Color;
                    Paint();
                    Changed?.Invoke();
                };
                Controls.Add(btn);
                Paint();
                break;
            }
            case BoolParam bp:
            {
                var cb = new CheckBox { Text = bp.Label, Checked = bp.Value, AutoSize = false, Width = w, Height = 24, Margin = new Padding(3, 6, 3, 0) };
                cb.CheckedChanged += (_, _) => { lock (sync) bp.Value = cb.Checked; Changed?.Invoke(); };
                Controls.Add(cb);
                break;
            }
            case ChoiceParam ch:
            {
                Controls.Add(new Label { Text = ch.Label, AutoSize = false, Width = w, Height = 18, Margin = new Padding(3, 6, 3, 0) });
                var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = w };
                combo.Items.AddRange(ch.Options);
                combo.SelectedIndex = ch.Index;
                combo.SelectedIndexChanged += (_, _) => { lock (sync) ch.Index = combo.SelectedIndex; Changed?.Invoke(); };
                Controls.Add(combo);
                break;
            }
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int w = EditorWidth;
        foreach (Control c in Controls) c.Width = w;
    }
}
