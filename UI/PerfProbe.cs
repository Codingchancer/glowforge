using System.Diagnostics;

namespace GlowForge.UI;

// Debug only, off unless GLOWFORGE_PERF=1: times every window's paint, erase and size messages
// (time spent in that window itself, children's time taken out) and writes the most expensive to perf.txt.
// Create a file "perf.reset" next to the exe to start counting, "perf.dump" to write perf.txt.
static class PerfProbe
{
    public static readonly bool On = Environment.GetEnvironmentVariable("GLOWFORGE_PERF") == "1";
    static readonly Dictionary<string, (double ms, int n)> totals = new();
    static readonly Stack<double> childTime = new();
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly HashSet<IntPtr> hooked = new();

    public static void Attach(Control root)
    {
        if (!On) return;
        void Hook(Control c)
        {
            if (c.IsHandleCreated) Wrap(c); else c.HandleCreated += (_, _) => Wrap(c);
            c.ControlAdded += (_, e) => Hook(e.Control);
            foreach (Control k in c.Controls) Hook(k);
        }
        Hook(root);
        var t = new System.Windows.Forms.Timer { Interval = 500 };
        string dir = AppContext.BaseDirectory;
        t.Tick += (_, _) =>
        {
            string reset = Path.Combine(dir, "perf.reset"), dump = Path.Combine(dir, "perf.dump");
            if (File.Exists(reset)) { File.Delete(reset); totals.Clear(); }
            if (File.Exists(dump)) { File.Delete(dump); Dump(Path.Combine(dir, "perf.txt")); }
        };
        t.Start();
    }

    static void Wrap(Control c)
    {
        if (!hooked.Add(c.Handle)) return;
        var w = new Hook(c);
        c.HandleDestroyed += (_, _) => { hooked.Remove(c.Handle); w.ReleaseHandle(); };
    }

    static void Dump(string path)
    {
        var lines = totals.OrderByDescending(x => x.Value.ms).Take(40)
            .Select(x => $"{x.Value.ms,9:0.0} ms {x.Value.n,6}x  {x.Key}");
        File.WriteAllLines(path, new[] { $"total {totals.Values.Sum(v => v.ms):0.0} ms" }.Concat(lines));
    }

    sealed class Hook : NativeWindow
    {
        readonly string name;
        public Hook(Control c)
        {
            name = c.GetType().Name + (c.Parent != null ? " in " + c.Parent.GetType().Name : "");
            AssignHandle(c.Handle);
        }

        protected override void WndProc(ref Message m)
        {
            string kind = m.Msg switch { 0x000F => "paint", 0x0014 => "erase", 0x0005 => "size", 0x0047 => "posChanged", _ => null };
            if (kind == null) { base.WndProc(ref m); return; }
            double start = clock.Elapsed.TotalMilliseconds;
            childTime.Push(0);
            try { base.WndProc(ref m); }
            finally
            {
                double spent = clock.Elapsed.TotalMilliseconds - start;
                double own = spent - childTime.Pop();
                if (childTime.Count > 0) childTime.Push(childTime.Pop() + spent);
                string key = kind + "  " + name;
                totals[key] = totals.TryGetValue(key, out var v) ? (v.ms + own, v.n + 1) : (own, 1);
            }
        }
    }
}
