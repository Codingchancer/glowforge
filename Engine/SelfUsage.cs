using System.Diagnostics;

namespace GlowForge.Engine;

// GlowForge's own CPU and memory use, shown in the status tooltip.
public sealed class SelfUsage
{
    TimeSpan cpu0;
    long t0;
    public string Text { get; private set; } = "…";

    public void Update()
    {
        using var p = Process.GetCurrentProcess();
        var cpu = p.TotalProcessorTime;
        long t = Stopwatch.GetTimestamp();
        if (t0 != 0)
        {
            double pct = (cpu - cpu0).TotalSeconds / Stopwatch.GetElapsedTime(t0, t).TotalSeconds * 100 / Environment.ProcessorCount;
            Text = $"{pct:0.0}% of the CPU and {p.PrivateMemorySize64 / 1048576.0:0} MB of memory";
        }
        cpu0 = cpu; t0 = t;
    }
}
