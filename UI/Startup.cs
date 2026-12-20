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
        if (!IsAdmin)
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            k.SetValue("GlowForge", $"\"{Environment.ProcessPath}\" --minimized");
            return "GlowForge will start with Windows, but without administrator rights, so fan control stays off after boot. "
                 + "Use \"Restart as administrator\" on the Cooling page, then turn this on again to start as administrator.";
        }
        string xml = Path.Combine(Path.GetTempPath(), "glowforge-task.xml");
        try
        {
            File.WriteAllText(xml, TaskXml(), System.Text.Encoding.Unicode);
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
    static string TaskXml()
    {
        string sid = WindowsIdentity.GetCurrent().User!.Value;
        string exe = SecurityElement.Escape(Environment.ProcessPath);
        string dir = SecurityElement.Escape(AppContext.BaseDirectory);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts GlowForge (lighting and fan control) with administrator rights at logon.</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT10S</Delay></LogonTrigger>
              </Triggers>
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
                <Exec><Command>{exe}</Command><Arguments>--minimized</Arguments><WorkingDirectory>{dir}</WorkingDirectory></Exec>
              </Actions>
            </Task>
            """;
    }

    static int Schtasks(string args, out string error)
    {
        error = "";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
            });
            error = p.StandardError.ReadToEnd().Trim();
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return p.ExitCode;
        }
        catch (Exception ex) { error = ex.Message; return -1; }
    }
}
