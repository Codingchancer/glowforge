using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace GlowForge.UI;

// "Start with Windows". As admin it registers a scheduled task that runs GlowForge elevated at logon,
// so fan control works after every boot without a UAC prompt. Without admin it falls back to the
// Run key (lighting only; the fans stay on the BIOS curve until "Restart as administrator").
static class Startup
{
    const string TaskName = "GlowForge";
    // no trigger: a normal (non-admin) start runs it to get GlowForge elevated without a UAC prompt (Program.cs)
    const string LaunchTask = "GlowForge Admin Launch";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsAdmin => Engine.FanService.IsAdmin;

    public static bool HasTask => Schtasks($"/Query /TN \"{TaskName}\"", out _) == 0;
    static bool HasRunKey
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("GlowForge") != null; }
    }

    public static bool IsOn => HasTask || HasRunKey;

    // Returns a message for the user when something couldn't be done, or null.
    public static string Set(bool on)
    {
        if (!on)
        {
            RemoveRunKey();
            if (HasTask && Schtasks($"/Delete /TN \"{TaskName}\" /F", out var err) != 0)
                return "Couldn't remove the startup task (it needs administrator rights): " + err;
            return null;
        }
        if (!IsAdmin || !Protected && !HasTask)
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            k.SetValue("GlowForge", $"\"{Environment.ProcessPath}\" --minimized");
            if (IsAdmin) return "GlowForge will start with Windows, and Windows will ask for administrator rights each time. "
                 + "To start without that question, install GlowForge with its setup file.";
            return "GlowForge will start with Windows, but without administrator rights, so fan control stays off after boot. "
                 + "Use \"Restart as administrator\" on the Cooling page, then turn this on again to start as administrator.";
        }
        string xml = Path.Combine(WorkDir, "glowforge-task.xml");
        try
        {
            File.WriteAllText(xml, TaskXml(true, "--minimized"), System.Text.Encoding.Unicode);
            if (Schtasks($"/Create /TN \"{TaskName}\" /XML \"{xml}\" /F", out var err) != 0)
                return "Couldn't create the startup task: " + err;
        }
        finally { try { File.Delete(xml); } catch { } }
        RemoveRunKey();   // the task replaces it; both would start two copies
        return null;
    }

    static void RemoveRunKey()
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.DeleteValue("GlowForge", false);
    }

    // Runs at this user's logon, elevated, with no time limit and on battery too.
    // The 3-day limit schtasks sets by default would hard-kill GlowForge and leave the fans at their last speed.
    // ---- always run as administrator ----

    // Only administrators can change files under Program Files. A task that starts a program as administrator
    // without asking is only made for a copy that's there: anywhere else, any program running as the user could
    // replace GlowForge.exe and get administrator rights through the task. (Tasks from before Dec 2026 are left alone.)
    public static bool Protected => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        .Select(Environment.GetFolderPath)
        .Any(p => p.Length > 0 && AppContext.BaseDirectory.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    // The launch task runs this exe? (it must be re-made when GlowForge moved, e.g. from a download to the install folder)
    public static bool LaunchTaskFits()
    {
        if (Schtasks($"/Query /TN \"{LaunchTask}\" /XML", out _, out var xml) != 0) return false;
        return xml.Contains(SecurityElement.Escape(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);
    }

    // As admin: make (or fix) the launch task. Returns false if it couldn't.
    public static bool EnsureLaunchTask()
    {
        if (!IsAdmin) return false;
        if (LaunchTaskFits()) return true;
        if (!Protected) return false;
        string xml = Path.Combine(WorkDir, "glowforge-launch-task.xml");
        try
        {
            File.WriteAllText(xml, TaskXml(false, "--launch-task"), System.Text.Encoding.Unicode);
            return Schtasks($"/Create /TN \"{LaunchTask}\" /XML \"{xml}\" /F", out _) == 0;
        }
        finally { try { File.Delete(xml); } catch { } }
    }

    // A task can't take arguments when it's run, so they go through a file the elevated copy reads (and deletes).
    // Next to the exe, or in the user's own folder when the exe is in Program Files. Any program can write it, so
    // only harmless arguments are taken from it.
    public static string LaunchArgsDir => Protected ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlowForge") : AppContext.BaseDirectory;
    static string LaunchArgsFile => Path.Combine(LaunchArgsDir, "launch-args.txt");
    // For files that are used as administrator a moment after they're written: not the user's temp folder, where
    // another program could swap them in between.
    public static string WorkDir => IsAdmin && Protected ? AppContext.BaseDirectory : Path.GetTempPath();
    static readonly string[] LaunchArgsAllowed = { "--minimized", "--no-setup", "--install-pawnio" };

    public static bool RunLaunchTask(string[] args = null)
    {
        try
        {
            Directory.CreateDirectory(LaunchArgsDir);
            File.WriteAllLines(LaunchArgsFile, args ?? Array.Empty<string>());
        }
        catch { }
        return Schtasks($"/Run /TN \"{LaunchTask}\"", out _) == 0;
    }

    // In the copy the task started: the arguments the user's start had (older than a minute: a stale file, ignored)
    public static string[] TakeLaunchArgs()
    {
        try
        {
            var f = new FileInfo(LaunchArgsFile);
            if (!f.Exists) return Array.Empty<string>();
            string[] a = DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromMinutes(1) ? File.ReadAllLines(f.FullName) : Array.Empty<string>();
            f.Delete();
            return a.Where(s => LaunchArgsAllowed.Contains(s)).ToArray();
        }
        catch (Exception ex) { Engine.DevLog.Write("Admin launch: couldn't read the start arguments: " + ex.Message); return Array.Empty<string>(); }
    }

    // A "Start with Windows" made without admin (Run key) would start a non-admin copy that then asks for admin at
    // every logon: as admin, replace it with the logon task.
    public static void UpgradeRunKey()
    {
        if (IsAdmin && Protected && HasRunKey && !HasTask) Set(true);
    }

    public static void RemoveLaunchTask() => Schtasks($"/Delete /TN \"{LaunchTask}\" /F", out _);

    static string TaskXml(bool atLogon, string args)
    {
        string sid = WindowsIdentity.GetCurrent().User!.Value;
        string exe = SecurityElement.Escape(Environment.ProcessPath);
        string dir = SecurityElement.Escape(AppContext.BaseDirectory);
        string trigger = atLogon ? $"<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>" : "";
        string what = atLogon ? "Starts GlowForge (lighting and fan control) with administrator rights at logon."
                              : "Lets GlowForge restart itself with administrator rights without a UAC prompt each time it's opened.";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>{what}</Description></RegistrationInfo>
              {trigger}
              <Principals>
                <Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <Enabled>true</Enabled>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{exe}</Command><Arguments>{args}</Arguments><WorkingDirectory>{dir}</WorkingDirectory></Exec>
              </Actions>
            </Task>
            """;
    }

    static int Schtasks(string args, out string error) => Schtasks(args, out error, out _);

    static int Schtasks(string args, out string error, out string output)
    {
        error = output = "";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
            });
            var outTask = p.StandardOutput.ReadToEndAsync();   // both pipes at once: a task's XML can fill one while we wait on the other
            error = p.StandardError.ReadToEnd().Trim();
            output = outTask.GetAwaiter().GetResult();
            p.WaitForExit(10000);
            return p.ExitCode;
        }
        catch (Exception ex) { error = ex.Message; return -1; }
    }
}
