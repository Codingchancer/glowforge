#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using GlowForge.Engine;

namespace GlowForge.UI;

// Monitoring: every sensor GlowForge can read, grouped by hardware, with the last 5 minutes as a trace.
// One owner-drawn table (not a control per sensor), repainted once a second only while the page shows.
sealed class MonitoringPage : DockPanel
{
    readonly FanService fans;
    readonly AppConfig cfg;
    readonly Field filter = new("Filter sensors", "Filter sensors") { Width = 240, Dock = DockStyle.Right };
    readonly Label note = new() { AutoSize = false, Dock = DockStyle.Top, Height = 22, Tag = "dim", UseMnemonic = false };
    readonly SensorTable table;
    readonly ScrollPanel scroll;
    readonly System.Windows.Forms.Timer tick = new() { Interval = 1000 };
    public event Action Changed;

    public MonitoringPage(FanService fanService, AppConfig config)
    {
        fans = fanService;
        cfg = config;
        BackColor = Theme.Bg;
        Padding = new Padding(20, 14, 20, 6);
        table = new SensorTable(this) { BackColor = Theme.Bg };
        scroll = new ScrollPanel(table) { Dock = DockStyle.Fill };
        scroll.Scrolled += table.Invalidate;

        var head = new DockPanel { Dock = DockStyle.Top, Height = 38, BackColor = Theme.Bg };
        head.Controls.Add(new Label { Text = "Monitoring", Font = Theme.Title, Dock = DockStyle.Fill, Height = 34 });
        filter.Margin = new Padding(0);
        var fwrap = new DockPanel { Dock = DockStyle.Right, Width = 240, Padding = new Padding(0, 4, 0, 6), BackColor = Theme.Bg };
        filter.Dock = DockStyle.Fill;
        fwrap.Controls.Add(filter);
        head.Controls.Add(fwrap);
        filter.Box.TextChanged += (_, _) => { table.Rebuild(); scroll.Offset = 0; };

        Controls.Add(scroll);
        Controls.Add(note);
        Controls.Add(head);
        Theme.Apply(this);
        note.Text = FanService.IsAdmin ? "" : "Without administrator rights only the CPU load, the GPU and memory can be read. Fan speeds and CPU temperatures need admin.";
        note.Visible = !FanService.IsAdmin;

        tick.Tick += (_, _) => table.Rebuild();
        VisibleChanged += (_, _) =>
        {
            fans.Watching = Visible || CoolingVisible?.Invoke() == true;
            if (Visible) { table.Rebuild(); tick.Start(); } else tick.Stop();
        };
    }

    public Func<bool> CoolingVisible;

    bool IsPinned(string key) { lock (cfg) return cfg.Pinned.Contains(key); }

    void TogglePin(string key)
    {
        lock (cfg) { if (!cfg.Pinned.Remove(key)) cfg.Pinned.Add(key); }
        table.Rebuild();
        Changed?.Invoke();
    }

    static readonly string[] TypeOrder = { "Temperature", "Load", "Fan", "Control", "Power", "Clock", "Voltage", "Data", "SmallData" };

    public static string Format(string type, float v) => type switch
    {
        "Temperature" => $"{v:0} °C",
        "Load" or "Control" => $"{v:0} %",
        "Fan" => $"{v:0} RPM",
        "Power" => v < 10 ? $"{v:0.0} W" : $"{v:0} W",
        "Clock" => $"{v:0} MHz",
        "Voltage" => $"{v:0.000} V",
        "Data" => $"{v:0.0} GB",
        "SmallData" => $"{v:0} MB",
        _ => $"{v:0.##}",
    };

    // A line of the table: a group heading or a sensor.
    // for a heading or a fold, Pinned means folded
    sealed record Line(string Heading, SensorReading Sensor, bool Pinned) { public int Count; public string Sub, SubKey; }

    readonly HashSet<string> folded = new(), opened = new();

    static bool Numbered(SensorReading s) => System.Text.RegularExpressions.Regex.IsMatch(s.Name, @"#\d+");
    static string Stem(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"\s*#\d+", "");
    static bool Main(SensorReading s) => s.Name.Contains("Total") || s.Name.Contains("Package") || s.Name.Contains("Tctl") || s.Name is "GPU Core" or "GPU Hot Spot" or "Memory";
    static string Kind(string type) => type switch
    {
        "Load" => "load", "Clock" => "clocks", "Temperature" => "temperatures", "Voltage" => "voltages", "Power" => "power", "Fan" => "fans", _ => type.ToLowerInvariant(),
    };

    void Open(string key)
    {
        if (!opened.Remove(key)) opened.Add(key);
        table.Rebuild();
    }

    void Fold(string group)
    {
        if (!folded.Remove(group)) folded.Add(group);
        table.Rebuild();
    }

    // "Core #2" before "Core #10"
    static readonly IComparer<string> Natural = Comparer<string>.Create((a, b) =>
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                int c = long.Parse(a[si..i]).CompareTo(long.Parse(b[sj..j]));
                if (c != 0) return c;
                continue;
            }
            int d = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
            if (d != 0) return d;
            i++; j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    });

    sealed class SensorTable : Control
    {
        readonly MonitoringPage page;
        List<Line> lines = new();
        int hot = -1, sel = -1;
        const int RowH = 36, HeadH = 34, ColsH = 26;

        public SensorTable(MonitoringPage p)
        {
            page = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleName = "Sensors";
            AccessibleRole = AccessibleRole.Table;
        }

        public void Rebuild()
        {
            var all = page.fans.Sensors;
            string f = page.filter.Box.Text.Trim();
            // a temperature of 0 is a sensor that can't be read (without admin the CPU reports 0)
            var shown = all.Where(s => !(s.Type is "Temperature" or "Power" or "Clock" or "Voltage" && s.Value <= 0)).Where(s => f.Length == 0 || (s.Group + " " + s.Name + " " + s.Type).Contains(f, StringComparison.CurrentCultureIgnoreCase)).ToList();
            var list = new List<Line>();
            var pinned = shown.Where(s => page.IsPinned(s.Key)).ToList();
            if (pinned.Count > 0)
            {
                list.Add(new Line("Pinned", null, false));
                list.AddRange(pinned.Select(s => new Line(null, s, true)));
            }
            foreach (var g in shown.GroupBy(s => s.Group))
            {
                bool folded = page.folded.Contains(g.Key) && f.Length == 0;
                list.Add(new Line(g.Key, null, folded) { Count = g.Count() });
                if (folded) continue;
                // numbered readings ("Core #1" … "Core #16") go into their own fold, folded at first, so the
                // totals that matter stay at the top
                var sorted = g.OrderBy(s => Main(s) ? 0 : 1).ThenBy(s => Array.IndexOf(TypeOrder, s.Type)).ThenBy(s => s.Name, Natural).ToList();
                var series = sorted.Where(s => Numbered(s)).GroupBy(s => (s.Type, Stem(s.Name))).Where(x => x.Count() >= 4).ToList();
                var inSeries = series.SelectMany(x => x).ToHashSet();
                list.AddRange(sorted.Where(s => !inSeries.Contains(s)).Select(s => new Line(null, s, page.IsPinned(s.Key))));
                foreach (var x in series)
                {
                    string key = g.Key + "\u0001" + x.Key.Type + x.Key.Item2;
                    bool open = page.opened.Contains(key) || f.Length > 0;
                    list.Add(new Line(null, null, !open) { Count = x.Count(), Sub = $"{x.Count()} × {Stem(x.First().Name).Trim()} {Kind(x.Key.Type)}", SubKey = key });
                    if (open) list.AddRange(x.Select(s => new Line(null, s, page.IsPinned(s.Key))));
                }
            }
            lines = list;
            int h = ColsH + lines.Sum(l => l.Heading != null ? HeadH : RowH) + 8;
            if (lines.Count == 0) h = 120;
            if (Height != h) Height = h;
            sel = Math.Min(sel, lines.Count - 1);
            Invalidate();
        }

        // the table is as tall as all its rows; on a resize only the part in view is repainted
        // (repainting the whole height, rows out of view included, cost ~4 ms per step of a window drag)
        Rectangle InView => Parent is ScrollPanel sp ? Rectangle.Intersect(ClientRectangle, sp.View) : ClientRectangle;
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Invalidate(InView); }

        int Top(int i) { int y = ColsH; for (int k = 0; k < i; k++) y += lines[k].Heading != null ? HeadH : RowH; return y; }
        int At(int y)
        {
            int top = ColsH;
            for (int i = 0; i < lines.Count; i++) { int h = lines[i].Heading != null ? HeadH : RowH; if (y >= top && y < top + h) return i; top += h; }
            return -1;
        }

        // columns: name | now | trace | low | high | pin
        (Rectangle name, Rectangle now, Rectangle trace, Rectangle lo, Rectangle hi, Rectangle pin) Cols(int y, int h)
        {
            int w = Width, pinW = 32, numW = 78, nowW = 92;
            int nameW = Math.Clamp(w * 30 / 100, 180, 340);
            int traceW = Math.Max(60, w - nameW - nowW - 2 * numW - pinW - 24);
            int x = 4;
            var name = new Rectangle(x, y, nameW, h); x += nameW;
            var now = new Rectangle(x, y, nowW, h); x += nowW + 12;
            var trace = new Rectangle(x, y + 7, traceW, h - 14); x += traceW + 12;
            var lo = new Rectangle(x, y, numW, h); x += numW;
            var hi = new Rectangle(x, y, numW, h); x += numW;
            return (name, now, trace, lo, hi, new Rectangle(x, y, pinW, h));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = At(e.Y);
            bool heading = i >= 0 && (lines[i].Heading != null && lines[i].Heading != "Pinned" || lines[i].SubKey != null);
            if (i >= 0 && lines[i].Sensor == null) i = -1;
            Cursor = heading || i >= 0 && Cols(0, RowH).pin.Contains(e.X, 4) ? Cursors.Hand : Cursors.Default;
            if (i == hot) return;
            hot = i;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = At(e.Y);
            if (i >= 0 && lines[i].Heading != null && lines[i].Heading != "Pinned") { page.Fold(lines[i].Heading); return; }
            if (i >= 0 && lines[i].SubKey != null) { page.Open(lines[i].SubKey); return; }
            if (i < 0 || lines[i].Sensor == null) return;
            sel = i;
            if (e.X >= Cols(0, RowH).pin.X - 4) page.TogglePin(lines[i].Sensor.Key);
            Invalidate();
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { int i = At(e.Y); if (i >= 0 && lines[i].Sensor != null && e.X < Cols(0, RowH).pin.X - 4) page.TogglePin(lines[i].Sensor.Key); }

        protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int Step(int from, int d) { for (int i = from + d; i >= 0 && i < lines.Count; i += d) if (lines[i].Sensor != null) return i; return from; }
            if (e.KeyCode == Keys.Down) sel = Step(sel, 1);
            else if (e.KeyCode == Keys.Up) sel = Step(sel < 0 ? lines.Count : sel, -1);
            else if (e.KeyCode is Keys.Space or Keys.Enter && sel >= 0 && lines[sel].Sensor != null) { page.TogglePin(lines[sel].Sensor.Key); e.SuppressKeyPress = true; }
            else { base.OnKeyDown(e); return; }
            if (sel >= 0 && Parent is ScrollPanel sp) sp.Reveal(new Rectangle(0, Top(sel), 1, RowH));
            if (sel >= 0 && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Focus, sel);
            Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { if (sel < 0) sel = lines.FindIndex(l => l.Sensor != null); Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        static readonly Font NumFont = new(Theme.Body.FontFamily, 10f, FontStyle.Bold);
        readonly TextBatch text = new();

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            const TextFormatFlags L = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            const TextFormatFlags R = L | TextFormatFlags.Right;
            if (lines.Count == 0)
            {
                string msg = page.filter.Box.Text.Length > 0 ? "No sensor matches the filter." : "Reading sensors…";
                TextRenderer.DrawText(g, msg, Theme.Body, new Rectangle(4, 8, Width - 8, 40), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.NoPadding);
                return;
            }
            // column titles (all text goes in one batch at the end: see TextBatch)
            var text = this.text;
            var c0 = Cols(0, ColsH);
            text.Add("Sensor", Theme.Small, c0.name, Theme.Dim, L);
            text.Add("Now", Theme.Small, c0.now, Theme.Dim, R);
            text.Add("Last 5 minutes", Theme.Small, new Rectangle(c0.trace.X, 0, c0.trace.Width, ColsH), Theme.Dim, L);
            text.Add("Low", Theme.Small, c0.lo, Theme.Dim, R);
            text.Add("High", Theme.Small, c0.hi, Theme.Dim, R);

            var clip = Rectangle.Intersect(e.ClipRectangle, InView);
            int y = ColsH;
            for (int i = 0; i < lines.Count; i++)
            {
                var ln = lines[i];
                int h = ln.Heading != null ? HeadH : RowH;
                if (y + h < clip.Top || y > clip.Bottom) { y += h; continue; }
                if (ln.Heading != null)
                {
                    bool foldable = ln.Heading != "Pinned";
                    int tx = 4;
                    if (foldable)
                    {
                        text.Add(ln.Pinned ? "\uE76C" : "\uE70D", Theme.IconTiny, new Rectangle(4, y + 10, 14, h - 10), Theme.Dim, L);
                        tx = 22;
                    }
                    text.Add(ln.Heading, Theme.Head, new Rectangle(tx, y + 10, Width - tx - 8, h - 10), Theme.Text, L);
                    if (ln.Pinned) text.Add($"{ln.Count} sensors", Theme.Small, new Rectangle(4, y + 10, Width - 12, h - 10), Theme.Dim, R);
                    using var line = new Pen(Theme.Line);
                    g.DrawLine(line, 4, y + h - 1, Width - 4, y + h - 1);
                    y += h;
                    continue;
                }
                if (ln.SubKey != null)
                {
                    text.Add(ln.Pinned ? "\uE76C" : "\uE70D", Theme.IconTiny, new Rectangle(14, y, 14, h), Theme.Dim, L);
                    text.Add(ln.Sub, Theme.Body, new Rectangle(32, y, Width - 40, h), Theme.Dim, L);
                    y += h;
                    continue;
                }
                var s = ln.Sensor;
                var c = Cols(y, h);
                if (i == hot || i == sel)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using var path = Theme.Round(new RectangleF(0.5f, y + 1.5f, Width - 1.5f, h - 3), 6);
                    using var b = new SolidBrush(i == sel ? Theme.Hover : Theme.Panel);
                    g.FillPath(b, path);
                    if (i == sel && Focused && ShowFocusCues) { using var p = new Pen(Theme.Text, 1.6f); g.DrawPath(p, path); }
                }
                text.Add(s.Name, Theme.Body, new Rectangle(c.name.X + 10, c.name.Y, c.name.Width - 10, h), Theme.Text, L);
                text.Add(Format(s.Type, s.Value), NumFont, c.now, Theme.Text, R);

                var hist = page.fans.History.Get(s.Key);
                var vals = hist.Where(v => !float.IsNaN(v)).ToArray();
                if (vals.Length > 0)
                {
                    text.Add(Format(s.Type, vals.Min()), Theme.Body, c.lo, Theme.Dim, R);
                    text.Add(Format(s.Type, vals.Max()), Theme.Body, c.hi, Theme.Dim, R);
                }
                DrawTrace(g, c.trace, hist, s.Type);

                // pin: a filled star when pinned, an outline on hover, nothing otherwise
                if (ln.Pinned || i == hot || i == sel)
                    text.Add(ln.Pinned ? "\uE735" : "\uE734", Theme.IconSmall, c.pin, ln.Pinned ? Theme.Text : Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                y += h;
            }
            text.Flush(g);
        }

        static void DrawTrace(Graphics g, Rectangle r, float[] hist, string type)
        {
            g.SmoothingMode = LiveResize.Active ? SmoothingMode.HighSpeed : SmoothingMode.AntiAlias;   // mid-drag: speed first
            if (hist.Length < 2) return;
            // the base line only under the part that has data, so a fresh trace doesn't look like an empty rule
            float bx = r.Right - (hist.Length - 1) * r.Width / (float)(SensorHistory.Length - 1);
            using var baseLine = new Pen(Color.FromArgb(70, Theme.Edge));
            g.DrawLine(baseLine, bx, r.Bottom, r.Right, r.Bottom);
            var vals = hist.Where(v => !float.IsNaN(v)).ToArray();
            if (vals.Length < 2) return;
            float lo, hi;
            if (type is "Load" or "Control") { lo = 0; hi = 100; }
            else
            {
                lo = vals.Min(); hi = vals.Max();
                float minSpan = type switch { "Temperature" => 10, "Fan" => 200, "Clock" => 200, "Power" => 10, "Voltage" => 0.05f, _ => 1 };
                if (hi - lo < minSpan) { float mid = (hi + lo) / 2; lo = mid - minSpan / 2; hi = mid + minSpan / 2; }
            }
            // the trace fills the width from the right: newest at the right edge, 1 sample per second
            float dx = r.Width / (float)(SensorHistory.Length - 1);
            float x0 = r.Right - (hist.Length - 1) * dx;
            var pts = new List<PointF>();
            using var pen = new Pen(Theme.AccentHi, 1.5f) { LineJoin = LineJoin.Round };
            using var fill = new SolidBrush(Color.FromArgb(46, Theme.Accent));
            void Flush()
            {
                if (pts.Count >= 2)
                {
                    var area = new List<PointF>(pts) { new(pts[^1].X, r.Bottom), new(pts[0].X, r.Bottom) };
                    if (!LiveResize.Active) g.FillPolygon(fill, area.ToArray());   // mid-drag: the line only (the see-through fill is the slow part)
                    g.DrawLines(pen, pts.ToArray());
                }
                pts.Clear();
            }
            for (int i = 0; i < hist.Length; i++)
            {
                if (float.IsNaN(hist[i])) { Flush(); continue; }
                float yv = r.Bottom - (Math.Clamp(hist[i], lo, hi) - lo) / (hi - lo) * r.Height;
                pts.Add(new PointF(x0 + i * dx, yv));
            }
            Flush();
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new TableAccessible(this);
        sealed class TableAccessible : ControlAccessibleObject
        {
            readonly SensorTable t;
            public TableAccessible(SensorTable o) : base(o) { t = o; }
            public override int GetChildCount() => t.lines.Count;
            public override AccessibleObject GetChild(int i) => i >= 0 && i < t.lines.Count ? new LineAccessible(t, i, this) : null;
            public override AccessibleObject GetFocused() => t.Focused && t.sel >= 0 ? GetChild(t.sel) : null;
        }
        sealed class LineAccessible : AccessibleObject
        {
            readonly SensorTable t; readonly int i; readonly AccessibleObject parent;
            public LineAccessible(SensorTable o, int index, AccessibleObject p) { t = o; i = index; parent = p; }
            public override AccessibleObject Parent => parent;
            public override string Name
            {
                get
                {
                    if (i >= t.lines.Count) return "";
                    var l = t.lines[i];
                    if (l.Heading != null) return l.Heading;
                    if (l.SubKey != null) return l.Sub + (l.Pinned ? ", folded" : ", open");
                    var s = l.Sensor;
                    return $"{s.Name}, {Format(s.Type, s.Value)}" + (l.Pinned ? ", pinned" : "");
                }
                set { }
            }
            public override AccessibleRole Role => i < t.lines.Count && t.lines[i].Heading != null ? AccessibleRole.StaticText : AccessibleRole.Row;
            public override Rectangle Bounds => t.RectangleToScreen(new Rectangle(0, t.Top(i), t.Width, i < t.lines.Count && t.lines[i].Heading != null ? HeadH : RowH));
            public override string DefaultAction => i < t.lines.Count && t.lines[i].Sensor == null ? "Fold or unfold" : "Pin or unpin";
            public override void DoDefaultAction()
            {
                if (i >= t.lines.Count) return;
                if (t.lines[i].Sensor is { } s) t.page.TogglePin(s.Key);
                else if (t.lines[i].Heading is { } hd && hd != "Pinned") t.page.Fold(hd);
                else if (t.lines[i].SubKey is { } sk) t.page.Open(sk);
            }
        }
    }
}
