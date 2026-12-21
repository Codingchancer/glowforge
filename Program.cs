namespace GlowForge;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // started by the "GlowForge Admin Launch" task: use the arguments the non-admin start left behind
        if (args.Contains("--launch-task")) args = UI.Startup.TakeLaunchArgs();
        if (args.Contains("--probe")) { Drivers.Probe.Run(args); return; }
        int guard = Array.FindIndex(args, a => a is "--fan-guard" or "--fan-guard-launch");
        if (guard >= 0 && guard + 1 < args.Length && int.TryParse(args[guard + 1], out int pid))
        {
            if (args[guard] == "--fan-guard") Engine.FanGuard.Guard(pid); else Engine.FanGuard.Launch(args[guard + 1]);
            return;
        }
        if (args.Contains("--mcp")) { Engine.McpBridge.Run(); return; }
        if (args.Contains("--exit")) { UI.MainForm.AskRunningCopyToExit(); return; }
        ApplicationConfiguration.Initialize();
        if (args.Contains("--uninstall")) { UI.Installer.Uninstall(); return; }
        if (args.Contains("--install") && UI.Installer.IsSingleFile) { UI.Installer.InstallElevated(args); return; }
        if (args.Contains("--setup-admin")) { UI.Installer.SetupAdmin(args.Contains("--autostart"), args.Contains("--fans")); return; }
        // the downloaded single-file release offers to install itself
        if (UI.Installer.ShouldOfferSetup && !args.Contains("--no-setup") && !args.Contains("--minimized") && UI.Installer.RunSetup()) return;
        UI.Installer.EnsureFanGuard();
        // GlowForge always runs as administrator (fan control, stopping SignalRGB's service): restart elevated
        if (!Engine.FanService.IsAdmin && Elevate(args)) return;
        using var mutex = new Mutex(true, "GlowForge_SingleInstance", out bool first);
        // "Restart as administrator": the old copy is still closing, so wait for it instead of quitting
        if (!first && args.Contains("--elevated-restart"))
        {
            try { first = mutex.WaitOne(10000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            if (!args.Contains("--minimized")) UI.MainForm.AskRunningCopyToShow();
            return;
        }
        // as admin: keep the no-prompt launch task pointing at this exe, and move a non-admin autostart to the admin task
        if (Engine.FanService.IsAdmin) Task.Run(() => { try { UI.Startup.EnsureLaunchTask(); UI.Startup.UpgradeRunKey(); } catch { } });

        // Fan safety: whatever goes wrong, the fans go back to the BIOS curve.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Engine.FanService.Current?.EmergencyStop();
            Engine.DevLog.Append("crash.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} (background thread)\n{e.ExceptionObject}\n\n");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Engine.FanService.Current?.EmergencyStop();
        Application.ThreadException += (_, e) =>
        {
            Engine.FanService.Current?.EmergencyStop();
            Engine.DevLog.Append("crash.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{e.Exception}\n\n");
            MessageBox.Show("GlowForge hit an error and handed the fans back to the BIOS:\n\n" + e.Exception.Message, "GlowForge");
        };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        // "Install PawnIO" on the Cooling page restarts as admin with this flag
        if (args.Contains("--install-pawnio") && Engine.FanService.IsAdmin && !UI.Installer.PawnIoInstalled
            && UI.Installer.InstallPawnIo() is { } err)
            MessageBox.Show(err, "GlowForge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Application.Run(new UI.MainForm(args.Contains("--minimized")));
    }

    // Starts an elevated copy and returns true (this one quits), or false to carry on without admin.
    // The "GlowForge Admin Launch" task does it with no UAC prompt; without it Windows asks once (setup makes the task).
    static bool Elevate(string[] args)
    {
        if (args.Contains("--no-elevate") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GLOWFORGE_NO_ELEVATE"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GLOWFORGE_INSTALL_DIR"))) return false;
        // a copy is already running: this one only brings it forward (and quits on the single-instance lock)
        try { if (Mutex.TryOpenExisting("GlowForge_SingleInstance", out var m)) { m.Dispose(); return false; } } catch { return false; }
        if (UI.Startup.LaunchTaskFits() && UI.Startup.RunLaunchTask(args)) return true;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)))
                { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory };
            System.Diagnostics.Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }   // the user said no: lighting still works without admin
    }
}
