namespace GlowForge;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--probe")) { Drivers.Probe.Run(args); return; }
        using var mutex = new Mutex(true, "GlowForge_SingleInstance", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new UI.MainForm(args.Contains("--minimized")));
    }
}
