#pragma warning disable WFO1000
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using GlowForge.Engine;

namespace GlowForge.UI;

// Effects page: every effect as a live preview made of LED dots, with search, categories and favourites.
// Previews render only while the page is on screen, at 15 frames a second, and only the cards in view.
sealed class EffectsPage : DockPanel
{
    readonly AppConfig cfg;
    readonly Func<Profile> active;
    readonly Field search = new("Search effects", "Search effects") { Width = 240 };
    readonly FlowLayoutPanel chips = new() { AutoSize = true, WrapContents = false, BackColor = Theme.Bg, Margin = new Padding(0) };
    readonly Label hint = new() { AutoSize = false, Height = 22, Dock = DockStyle.Top, ForeColor = Theme.Dim, UseMnemonic = false };
    readonly Panel grid = new() { BackColor = Theme.Bg };
    readonly ScrollPanel scroll;
    readonly List<EffectCard> cards = new();
    readonly System.Windows.Forms.Timer tick = new() { Interval = 66 };
    readonly UndoBar undo = new();
    readonly Label empty = new() { Text = "No effect matches. Try another word or pick All.", ForeColor = Theme.Dim, AutoSize = true, Visible = false };
    string category = "All";
    public event Action<string> Use, AddLayer;
    public event Action Undo, FavouritesChanged;

    // two kinds of filter, kept apart by a wider gap: how an effect plays (on its own or on top of another), then what drives it
    static readonly string[] Categories = { "All", "Favourites", "Play", "On top", "Ambient", "Audio", "Screen", "Reactive", "System", "Game" };

    public EffectsPage(AppConfig config, Func<Profile> activeProfile)
    {
        cfg = config;
        active = activeProfile;
        BackColor = Theme.Bg;
        Padding = new Padding(24, 14, 18, 10);

        var title = new Label { Text = "Effects", Font = Theme.Title, AutoSize = true, Margin = new Padding(0, 0, 22, 0), ForeColor = Theme.Text, Anchor = AnchorStyles.Left };
        foreach (var c in Categories)
        {
            var chip = new FlatBtn(c, null, BtnKind.Quiet) { Margin = new Padding(0, 0, c == "On top" ? 22 : 4, 0), Tag = c };
            chip.Click += (_, _) => { category = (string)chip.Tag; Filter(); };
            chips.Controls.Add(chip);
        }
        // HRow places controls by their own size, which an AutoSize FlowLayoutPanel only gets once it's laid out
        // (it stayed 200x100 and was centred above the 36 px row, so the chips were cut off): size it to its buttons
        chips.Size = chips.PreferredSize;
        // the chips get a row of their own: with ten of them, title and search on one row didn't fit the narrowest window
        var head = new HRow { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Bg, Margin = new Padding(0), RightFrom = search };
        head.Controls.AddRange(new Control[] { title, search });
        var chipRow = new HRow { Dock = DockStyle.Top, Height = 36, BackColor = Theme.Bg, Margin = new Padding(0) };
        chipRow.Controls.Add(chips);
        search.Box.TextChanged += (_, _) => Filter();

        foreach (var fx in Effects.Catalog)
        {
            var card = new EffectCard(fx.Id);
            card.Primary += () => { if (card.Overlay) AddLayer?.Invoke(card.Id); else Use?.Invoke(card.Id); };
            card.Menu += () => ShowMenu(card);
            card.Star += () => ToggleFavourite(card);
            cards.Add(card);
            grid.Controls.Add(card);
        }
        grid.Controls.Add(empty);
        scroll = new ScrollPanel(grid) { Dock = DockStyle.Fill };
        // moving 20 card windows at every pixel of a window drag made it stutter: re-arrange once the drag ends
        scroll.Resize += (_, _) => { if (!LiveResize.Active) LayoutGrid(); };
        LiveResize.Ended += () => { if (Visible) LayoutGrid(); };
        scroll.Scrolled += () => tickNow = true;

        undo.Undo += () => { undo.Hide(); Undo?.Invoke(); };
        Controls.Add(scroll);
        Controls.Add(new DockPanel { Dock = DockStyle.Top, Height = 8, BackColor = Theme.Bg });
        Controls.Add(undo);
        Controls.Add(hint);
        Controls.Add(chipRow);
        Controls.Add(head);

        tick.Tick += (_, _) => Animate();
        VisibleChanged += (_, _) =>
        {
            if (Visible) { Refresh(); tick.Start(); } else tick.Stop();
        };
        Filter();
    }

    bool tickNow;

    // what changed outside this page: the active profile, its layers or the favourites
    public new void Refresh()
    {
        var p = active();
        var playing = p.Layers.Where(l => l.Enabled).Select(l => l.EffectId).ToHashSet();
        foreach (var c in cards)
        {
            c.Playing = playing.Contains(c.Id);
            c.Favourite = cfg.Favourites.Contains(c.Id);
        }
        hint.Text = $"Click an effect to play it in \u201C{p.Name}\u201D. Effects marked \u201COn top\u201D are added over it.";
        foreach (FlatBtn chip in chips.Controls) chip.On = (string)chip.Tag == category;
        if (category == "Favourites") Filter();
    }

    public void ShowUndo(string text) => undo.Show(text);

    void Filter()
    {
        string q = search.Box.Text.Trim();
        foreach (FlatBtn chip in chips.Controls) chip.On = (string)chip.Tag == category;
        foreach (var c in cards)
        {
            bool cat = category switch
            {
                "All" => true,
                "Favourites" => cfg.Favourites.Contains(c.Id),
                "Play" => !c.Overlay,
                "On top" => c.Overlay,
                _ => c.Category == category,
            };
            bool text = q.Length == 0 || c.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || c.About.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            c.Visible = cat && text;
        }
        empty.Text = category == "Favourites" && q.Length == 0 ? "No favourites yet. Point at an effect and click its star, or right-click it and choose Add to favourites." : "No effect matches. Try another word or pick All.";
        LayoutGrid();
        tickNow = true;
    }

    void LayoutGrid()
    {
        const int gap = 14, minW = 200;
        int w = Math.Max(minW, scroll.Width - ScrollPanel.Gutter);
        int cols = Math.Max(1, (w + gap) / (minW + gap));
        int cw = (w - gap * (cols - 1)) / cols, ch = EffectCard.HeightFor(cw);
        int i = 0;
        grid.SuspendLayout();
        foreach (var c in cards)
        {
            if (!c.Visible) continue;
            c.SetBounds(i % cols * (cw + gap), i / cols * (ch + gap), cw, ch);
            i++;
        }
        empty.Visible = i == 0;
        empty.Location = new Point(2, 8);
        grid.Height = Math.Max(1, i == 0 ? 40 : (i + cols - 1) / cols * (ch + gap));
        grid.ResumeLayout();
    }

    void ToggleFavourite(EffectCard c)
    {
        if (!cfg.Favourites.Remove(c.Id)) cfg.Favourites.Add(c.Id);
        c.Favourite = cfg.Favourites.Contains(c.Id);
        FavouritesChanged?.Invoke();
        if (category == "Favourites") Filter();
    }

    void ShowMenu(EffectCard c)
    {
        var m = Theme.Menu();
        m.Items.Add($"Play {c.Title} alone", null, (_, _) => Use?.Invoke(c.Id));
        m.Items.Add("Add on top of what's playing", null, (_, _) => AddLayer?.Invoke(c.Id));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(c.Favourite ? "Remove from favourites" : "Add to favourites", null, (_, _) => ToggleFavourite(c));
        m.Closed += (_, _) => BeginInvoke(m.Dispose);
        m.Show(c, c.PointToClient(Cursor.Position) is var p && c.ClientRectangle.Contains(p) ? p : new Point(12, 40));
    }

    // Moves the previews that are on screen one frame on.
    void Animate()
    {
        var form = FindForm();
        // paused while the window edge is dragged: the drag gets the UI thread to itself
        if (form == null || !form.Visible || form.WindowState == FormWindowState.Minimized || LiveResize.Active) return;
        var view = scroll.View;
        bool motion = Motion.Allowed;
        foreach (var c in cards)
            if (c.Visible && c.Bounds.IntersectsWith(view)) c.Step(motion || c.Hot, tickNow);
        tickNow = false;
    }

    // "Fire now plays in X. [Undo]" after a click replaced what was playing.
    sealed class UndoBar : RoundPanel
    {
        readonly Label text = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text, UseMnemonic = false };
        readonly System.Windows.Forms.Timer hide = new() { Interval = 10000 };
        public event Action Undo;

        public UndoBar()
        {
            Dock = DockStyle.Top;
            Height = 40;
            Visible = false;
            BackColor = Theme.Input;
            Padding = new Padding(14, 6, 8, 6);
            var b = new FlatBtn("Undo", () => Undo?.Invoke(), BtnKind.Normal, "\uE7A7") { Dock = DockStyle.Right, BackColor = Theme.Input };
            Controls.Add(text);
            Controls.Add(b);
            hide.Tick += (_, _) => Hide();
        }

        public void Show(string msg) { text.Text = msg; Visible = true; hide.Stop(); hide.Start(); }
        public new void Hide() { hide.Stop(); Visible = false; }
    }
}

// Whether Windows wants animations (Settings > Accessibility > Visual effects > Animation effects).
static class Motion
{
    static long checkedAt = -10000;
    static bool allowed = true;
    public static bool Allowed
    {
        get
        {
            if (Environment.TickCount64 - checkedAt > 5000)
            {
                checkedAt = Environment.TickCount64;
                bool on = true;
                allowed = !SystemParametersInfo(0x1042, 0, ref on, 0) || on;   // SPI_GETCLIENTAREAANIMATION
            }
            return allowed;
        }
    }
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);
}

// One effect: its own instance, rendered small with made-up inputs, and shown as a grid of LED dots.
sealed class EffectCard : Pressable
{
    const int CellsX = 20, CellsY = 12, CanvasW = 80, CanvasH = 50, Footer = 52;
    public readonly string Id, Title, About, Category;
    public readonly bool Overlay;
    readonly Effect fx;
    readonly Canvas canvas = new(CanvasW, CanvasH);
    readonly Ctx ctx = new();
    readonly Color[] cells = new Color[CellsX * CellsY];
    Bitmap dots;
    float[] mask;
    int[] cellOf;
    double t;
    bool drawn, playing, favourite, hoverStar;
    float keyTimer;
    public bool Hot => Hover || Focused;
    public event Action Primary, Menu, Star;

    public bool Playing { get => playing; set { if (playing != value) { playing = value; Invalidate(); } } }
    public bool Favourite { get => favourite; set { if (favourite != value) { favourite = value; Invalidate(); } } }

    public static int HeightFor(int width) => (int)(width * CellsY / (float)CellsX) + Footer;

    public EffectCard(string id)
    {
        Id = id;
        fx = Effects.Create(id);
        Title = fx.Name;
        Category = fx.Category;
        Overlay = fx.Overlay;
        About = EffectInfo.About(id);
        AccessibleName = Title;
        AccessibleDescription = (Overlay ? "Adds on top of what's playing. " : "Plays this effect. ") + About;
        Tip = About;
        Margin = new Padding(0);
        ctx.Rnd.Next();
        t = id.GetHashCode() % 7 + 7;   // cards don't all start on the same frame
    }

    // Each card is pressed as a whole; the star in the corner only marks a favourite.
    protected override void OnClick(EventArgs e)
    {
        if (hoverStar) Star?.Invoke(); else Primary?.Invoke();
        base.OnClick(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) Menu?.Invoke();
        base.OnMouseUp(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool s = StarRect.Contains(e.Location);
        if (s != hoverStar) { hoverStar = s; Invalidate(); Tip = s ? (favourite ? "Remove from favourites" : "Add to favourites") : About; }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hoverStar = false; base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift) { Menu?.Invoke(); e.Handled = true; }
        else if (e.KeyCode == Keys.F && e.Modifiers == Keys.None) Star?.Invoke();
        base.OnKeyDown(e);
    }

    Rectangle PreviewRect => new(0, 0, Width, Height - Footer);
    Rectangle StarRect => new(Width - 34, 6, 28, 28);

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        var r = PreviewRect;
        if (r.Width < 4 || r.Height < 4) return;
        if (dots != null && dots.Width == r.Width && dots.Height == r.Height) return;
        dots?.Dispose();
        dots = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
        BuildMask(r.Width, r.Height);
        Compose();
    }

    // For every pixel of the preview: which LED it belongs to and how much of that LED's light it shows.
    void BuildMask(int w, int h)
    {
        mask = new float[w * h];
        cellOf = new int[w * h];
        float cw = w / (float)CellsX, ch = h / (float)CellsY, rad = Math.Min(cw, ch) * 0.30f, glow = Math.Min(cw, ch) * 0.62f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int cx = Math.Min(CellsX - 1, (int)(x / cw)), cy = Math.Min(CellsY - 1, (int)(y / ch));
                float dx = x + 0.5f - (cx + 0.5f) * cw, dy = y + 0.5f - (cy + 0.5f) * ch, d = MathF.Sqrt(dx * dx + dy * dy);
                float a = d <= rad - 0.6f ? 1 : d <= rad + 0.6f ? (rad + 0.6f - d) / 1.2f : 0;
                if (d > rad) a = MathF.Max(a, 0.22f * MathF.Pow(MathF.Max(0, 1 - (d - rad) / (glow - rad)), 2));
                mask[y * w + x] = a;
                cellOf[y * w + x] = cy * CellsX + cx;
            }
    }

    // Moves the effect on by one preview frame (or just draws its first frame when motion is off).
    public void Step(bool animate, bool force)
    {
        if (drawn && !animate && !force) return;
        if (drawn && animate && fx.Still && !NeedsFakeInput) return;   // a still effect needs no new frames
        float dt = drawn ? 0.066f : 0;
        t += dt;
        Feed(dt);
        canvas.Fill(Rgba.Black);
        try { fx.Render(canvas, ctx); } catch { }
        for (int cy = 0; cy < CellsY; cy++)
            for (int cx = 0; cx < CellsX; cx++)
            {
                var c = canvas.Sample((cx + 0.5f) * CanvasW / CellsX, (cy + 0.5f) * CanvasH / CellsY);
                float a = Math.Clamp(c.A, 0, 1);
                cells[cy * CellsX + cx] = Color.FromArgb(Rgba.Byte(c.R * a), Rgba.Byte(c.G * a), Rgba.Byte(c.B * a));
            }
        drawn = true;
        Compose();
        Invalidate(PreviewRect);
    }

    bool NeedsFakeInput => fx.UsesKeys || fx.UsesAudio || fx.UsesSensors || fx.UsesScreen || fx.UsesGame;

    // Made-up inputs, so audio, screen, key and sensor effects show what they do without listening to anything.
    void Feed(float dt)
    {
        ctx.T = t;
        ctx.Dt = dt;
        ctx.Keys.Clear();
        if (fx.UsesKeys)
        {
            keyTimer -= dt;
            if (keyTimer <= 0)
            {
                keyTimer = 0.45f + (float)ctx.Rnd.NextDouble() * 0.5f;
                ctx.Keys.Add(new PointF(8 + (float)ctx.Rnd.NextDouble() * (CanvasW - 16), 6 + (float)ctx.Rnd.NextDouble() * (CanvasH - 12)));
            }
        }
        if (fx.UsesAudio)
        {
            var a = ctx.Audio;
            double beat = t * 2.1 % 1;
            float kick = (float)Math.Exp(-beat * 6);
            for (int i = 0; i < a.Bands.Length; i++)
            {
                float f = i / (float)a.Bands.Length;
                a.Bands[i] = Math.Clamp(0.25f + 0.55f * kick * (1 - f) + 0.25f * (float)(0.5 + 0.5 * Math.Sin(t * 5 + i * 0.7)) * f, 0, 1);
            }
            a.Bass = 0.3f + 0.65f * kick;
            a.Mid = 0.45f + 0.2f * (float)Math.Sin(t * 3);
            a.High = 0.35f + 0.2f * (float)Math.Sin(t * 7 + 1);
            a.Level = 0.35f + 0.4f * kick;
            int n = (int)(t * 2.1);
            if (n != a.Beats) a.Beats = n;
            a.Beat = (float)Math.Max(0, 1 - beat / 2.1 / 0.2);   // 200 ms fade after each beat
            a.Bpm = 126;
        }
        if (fx.UsesGame)
        {
            // a made-up CS2 round: health falls in steps over 8 s, a kill every 3 s, then it starts again
            var g = ctx.Game;
            double r = t % 8;
            g.Game = "CS2"; g.Team = "CT"; g.Alive = true; g.Bomb = ""; g.Flash = 0; g.Burning = 0;
            g.Health = (float)Math.Max(0.1, 1 - Math.Floor(r * 1.2) * 0.13);
            if ((int)(t / 3) != g.Kills) { g.Kills = (int)(t / 3); g.KillAt = Environment.TickCount64; }
        }
        if (fx.UsesSensors)
        {
            float v = 0.5f + 0.45f * (float)Math.Sin(t * 0.6);
            ctx.Sys.Cpu = ctx.Sys.GpuLoad = v;
            ctx.Sys.GpuTemp = 40 + 40 * v;
        }
        if (fx.UsesScreen)
        {
            var s = ctx.Screen;
            if (s.Px.Length != 32 * 18) { s.W = 32; s.H = 18; s.Px = new Rgba[32 * 18]; }
            // a sunset that drifts sideways: sky, sun and ground
            float pan = (float)(t * 2 % 32);
            for (int y = 0; y < 18; y++)
                for (int x = 0; x < 32; x++)
                {
                    float fx2 = (x + pan) % 32 / 32f, fy = y / 18f;
                    float sun = MathF.Max(0, 1 - MathF.Sqrt((fx2 - 0.5f) * (fx2 - 0.5f) * 4 + (fy - 0.55f) * (fy - 0.55f) * 9) * 1.6f);
                    var c = fy > 0.62f ? new Rgba(0.05f, 0.25f + 0.1f * fx2, 0.12f) : Rgba.Lerp(new Rgba(0.15f, 0.2f, 0.65f), new Rgba(1f, 0.45f, 0.15f), fy * 1.4f);
                    s.Px[y * 32 + x] = Rgba.Lerp(c, new Rgba(1, 0.85f, 0.4f), sun);
                }
            s.Avg = new Rgba(0.6f, 0.4f, 0.3f);
        }
    }

    unsafe void Compose()
    {
        if (dots == null || mask == null) return;
        int w = dots.Width, h = dots.Height;
        var data = dots.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            const int br = 0x0A, bg = 0x0E, bb = 0x1B;   // the dark behind the LEDs
            for (int y = 0; y < h; y++)
            {
                byte* row = (byte*)data.Scan0 + y * data.Stride;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float a = mask[i];
                    var c = cells[cellOf[i]];
                    // even a dark LED shows as a faint dot, so the grid reads as LEDs
                    row[x * 4] = (byte)(bb + (Math.Max((int)c.B, 26) - bb) * a);
                    row[x * 4 + 1] = (byte)(bg + (Math.Max((int)c.G, 22) - bg) * a);
                    row[x * 4 + 2] = (byte)(br + (Math.Max((int)c.R, 20) - br) * a);
                    row[x * 4 + 3] = 255;
                }
            }
        }
        finally { dots.UnlockBits(data); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var pr = PreviewRect;
        using var clip = Theme.Round(new RectangleF(0, 0, Width, Height), 10);
        using (var bg = new SolidBrush(Hover || Focused ? Theme.Input : Theme.Panel)) g.FillPath(bg, clip);
        g.SetClip(clip);
        if (dots != null) g.DrawImageUnscaled(dots, 0, 0);
        g.ResetClip();

        if (playing)
        {
            const string txt = "Playing";
            var sz = TextRenderer.MeasureText(txt, Theme.Small);
            var pill = new RectangleF(8, pr.Bottom - sz.Height - 12, sz.Width + 14, sz.Height + 4);
            using var pp = Theme.Round(pill, pill.Height / 2);
            using var pb = new SolidBrush(Color.FromArgb(225, Theme.Accent));
            g.FillPath(pb, pp);
            TextRenderer.DrawText(g, txt, Theme.Small, Rectangle.Round(pill), Color.White, Theme.Mid | TextFormatFlags.HorizontalCenter);
        }
        if (favourite || Hover || Focused)
        {
            var s = StarRect;
            using var sb = new SolidBrush(Color.FromArgb(hoverStar ? 235 : 170, Theme.Side));
            g.FillEllipse(sb, s);
            TextRenderer.DrawText(g, favourite ? "\uE735" : "\uE734", Theme.IconSmall, s, favourite ? Theme.Text : Theme.Dim, Theme.Mid | TextFormatFlags.HorizontalCenter);
        }

        var fr = new Rectangle(12, pr.Bottom + 7, Width - 24, 20);
        // overlays say so at rest too ("On top"), so the two kinds can be told apart without pointing at each card
        bool active = Hover || Focused;
        string action = active ? (Overlay ? "Add on top" : "Play") : Overlay ? "On top" : null;
        int aw = action != null ? TextRenderer.MeasureText(action, Theme.Small).Width + 4 : 0;
        TextRenderer.DrawText(g, Title, Theme.Head, new Rectangle(fr.X, fr.Y, fr.Width - aw, fr.Height), Theme.Text, Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        if (aw > 0) TextRenderer.DrawText(g, action, Theme.Small, new Rectangle(fr.Right - aw, fr.Y, aw, fr.Height), active ? Theme.AccentHi : Theme.Dim, Theme.Mid | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, About, Theme.Small, new Rectangle(fr.X, fr.Y + 20, fr.Width, 18), Theme.Dim, Theme.Mid | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (ShowRing) { using var fp = new Pen(Theme.Text, 2f); using var rp = Theme.Round(new RectangleF(1, 1, Width - 2, Height - 2), 9); g.DrawPath(fp, rp); }
    }

    protected override void Dispose(bool disposing) { if (disposing) dots?.Dispose(); base.Dispose(disposing); }
}

static class EffectInfo
{
    static readonly Dictionary<string, string> about = new()
    {
        ["solid"] = "One color everywhere",
        ["rainbow"] = "A rainbow that slides across",
        ["spiral"] = "A rainbow turning around a center",
        ["gradient"] = "Two colors blending, slowly moving",
        ["breathing"] = "One color fading in and out",
        ["cycle"] = "Every LED shifts through all colors",
        ["plasma"] = "Soft, swirling color fields",
        ["aurora"] = "Northern-lights ribbons",
        ["fire"] = "Flames rising from the bottom",
        ["rain"] = "Falling streaks, like digital rain",
        ["twinkle"] = "Stars that sparkle and fade",
        ["sweep"] = "A bar of light that passes over",
        ["neon"] = "Neon bands sliding at an angle",
        ["sidetoside"] = "A glowing bar gliding back and forth",
        ["starfield"] = "Stars flying towards you",
        ["meteor"] = "Comets falling with long tails",
        ["lava"] = "Soft blobs that merge and split",
        ["heartbeat"] = "A double beat swelling from the middle",
        ["raindrops"] = "Drops landing and sending out rings",
        ["breathgrad"] = "Two colors turning slowly as they breathe",
        ["flow"] = "Three colors of your choice flowing in soft waves",
        ["radar"] = "A radar beam sweeping round with a fading glow",
        ["cottoncandy"] = "Pastel pinks and blues drifting together",
        ["ocean"] = "Layered blue waves with foam",
        ["fireworks"] = "Rockets bursting into falling sparks",
        ["nebula"] = "Swirling color clouds from a palette you pick",
        ["candle"] = "Warm candlelight that flickers and gutters",
        ["galaxy"] = "A spiral galaxy turning slowly",
        ["kaleido"] = "Mirrored slices of color, turning",
        ["synthwave"] = "An 80s sun sinking into a neon grid",
        ["storm"] = "Dark clouds lit up by lightning",
        ["silk"] = "Silky ribbons of color folding over",
        ["plasmaball"] = "Glowing tendrils reaching for the glass",
        ["interference"] = "Waves crossing into shifting patterns",
        ["colorwaves"] = "Palette waves of changing width",
        ["sparkle"] = "Glitter flashing over everything",
        ["lightning"] = "Forked bolts and flashes",
        ["shootingstars"] = "Streaks with long fading tails",
        ["snow"] = "Snow drifting down in the wind",
        ["bubbles"] = "Bubbles rising and wobbling",
        ["fireflies"] = "Little lights wandering and glowing",
        ["spectrum"] = "Bars that move with your music",
        ["pulse"] = "Flashes on the beat",
        ["audiorainbow"] = "A rainbow that speeds up with the bass",
        ["screen"] = "Colors from what's on your screen",
        ["ripple"] = "Rings spread from every key you press",
        ["keyglow"] = "Keys glow where you type",
        ["system"] = "Shows CPU or GPU load and temperature",
        ["game"] = "Health and events in CS2, Dota 2, League",
    };
    public static string About(string id) => about.TryGetValue(id, out var s) ? s : "";
}
