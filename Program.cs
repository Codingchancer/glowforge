namespace GlowForge;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--probe")) { Drivers.Probe.Run(args); return; }
        if (args.Contains("--exit")) { UI.MainForm.AskRunningCopyToExit(); return; }
        using var mutex = new Mutex(true, "GlowForge_SingleInstance", out bool first);
        // "Restart as administrator": the old copy is still closing, so wait for it instead of quitting
        if (!first && args.Contains("--elevated-restart"))
        {
            try { first = mutex.WaitOne(10000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first) return;

        // Fan safety: whatever goes wrong, the fans go back to the BIOS curve.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Engine.FanService.Current?.EmergencyStop();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Engine.FanService.Current?.EmergencyStop();
        Application.ThreadException += (_, e) =>
        {
            Engine.FanService.Current?.EmergencyStop();
            MessageBox.Show("GlowForge hit an error and handed the fans back to the BIOS:\n\n" + e.Exception.Message, "GlowForge");
        };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize();
        Application.Run(new UI.MainForm(args.Contains("--minimized")));
    }
}
