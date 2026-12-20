namespace GlowForge;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--probe")) { Drivers.Probe.Run(args); return; }
        int guard = Array.FindIndex(args, a => a is "--fan-guard" or "--fan-guard-launch");
        if (guard >= 0 && guard + 1 < args.Length && int.TryParse(args[guard + 1], out int pid))
        {
            if (args[guard] == "--fan-guard") Engine.FanGuard.Guard(pid); else Engine.FanGuard.Launch(args[guard + 1]);
            return;
        }
        if (args.Contains("--mcp")) { Engine.McpBridge.Run(); return; }
        if (args.Contains("--exit")) { UI.MainForm.AskRunningCopyToExit(); return; }
        using var mutex = new Mutex(true, "GlowForge_SingleInstance", out bool first);
        // "Restart as administrator": the old copy is still closing, so wait for it instead of quitting
        if (!first && args.Contains("--elevated-restart"))
        {
            try { first = mutex.WaitOne(10000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first) return;

        // Fan safety: whatever goes wrong, the fans go back to the BIOS curve.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Engine.FanService.Current?.EmergencyStop();
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} (background thread)\n{e.ExceptionObject}\n\n"); } catch { }
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Engine.FanService.Current?.EmergencyStop();
        Application.ThreadException += (_, e) =>
        {
            Engine.FanService.Current?.EmergencyStop();
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{e.Exception}\n\n"); } catch { }
            MessageBox.Show("GlowForge hit an error and handed the fans back to the BIOS:\n\n" + e.Exception.Message, "GlowForge");
        };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize();
        Application.Run(new UI.MainForm(args.Contains("--minimized")));
    }
}
