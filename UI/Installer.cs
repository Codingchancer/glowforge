using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace GlowForge.UI;

// The release is one self-contained GlowForge.exe (tools\publish.ps1 -Setup). Run from anywhere else, it offers to
// install itself in Program Files (one UAC prompt), with a Start menu entry, an entry under Settings > Apps
// (uninstall runs "GlowForge.exe --uninstall"), a task that starts it as admin without asking, and optionally fan
// control: the official PawnIO driver (downloaded from its GitHub release, signature checked).
// Program Files, because that task may only start a file other programs can't replace (see Startup.Protected).
// Settings stay next to the exe: GlowForge itself runs as admin, so it can write there.
// GLOWFORGE_INSTALL_DIR redirects everything (folder, shortcuts, Apps entry) for tests and skips the admin part.
static class Installer
{
    static readonly string TestDir = Environment.GetEnvironmentVariable("GLOWFORGE_INSTALL_DIR");
    static bool Test => !string.IsNullOrEmpty(TestDir);
    public static string Dir => Test ? TestDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GlowForge");
    // where versions before Dec 2026 installed themselves
    static string OldDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GlowForge");
    static RegistryKey Root => Test ? Registry.CurrentUser : Registry.LocalMachine;
    static string AppName => Test ? "GlowForge (test)" : "GlowForge";
    static string Exe => Path.Combine(Dir, "GlowForge.exe");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    static string KeyName => Test ? "GlowForgeTest" : "GlowForge";
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Test ? Environment.SpecialFolder.Programs : Environment.SpecialFolder.CommonPrograms), AppName + ".lnk");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Test ? Environment.SpecialFolder.DesktopDirectory : Environment.SpecialFolder.CommonDesktopDirectory), AppName + ".lnk");
    const string PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";

    // a single-file bundle has no assembly path; a normal build (bin\Release) never offers setup
    public static bool IsSingleFile => string.IsNullOrEmpty(typeof(Installer).Assembly.Location);
    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    public static bool RunningInstalled => SamePath(AppContext.BaseDirectory, Dir);
    public static bool ShouldOfferSetup => IsSingleFile && !RunningInstalled;
    public static bool Installed => File.Exists(Exe) || !Test && File.Exists(Path.Combine(OldDir, "GlowForge.exe"));

    public static bool PawnIoInstalled
    {
        get { try { return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled; } catch { return false; } }
    }

    // A single-file build is its own fan guard: keep GlowForgeFanGuard.exe next to it a copy of this exe.
    public static void EnsureFanGuard()
    {
        if (!IsSingleFile || Environment.ProcessPath is not { } me) return;
        try
        {
            var guard = Path.Combine(AppContext.BaseDirectory, Engine.FanGuard.ProcessName + ".exe");
            var a = new FileInfo(me);
            var g = new FileInfo(guard);
            if (!g.Exists || g.Length != a.Length || g.LastWriteTimeUtc < a.LastWriteTimeUtc) File.Copy(me, guard, true);
        }
        catch { }   // the guard is running: it's the same version anyway
    }

    // ---------------- setup ----------------

    // Shows the setup window. Returns true when GlowForge was installed and the installed copy started (quit this one).
    public static bool RunSetup()
    {
        using var f = new SetupForm(Installed, PawnIoInstalled);
        var r = f.ShowDialog();
        if (r == DialogResult.Ignore) return false;   // "Just run it"
        if (r != DialogResult.OK) return true;        // closed: do nothing
        string err = null;
        if (Test) err = Install(f.Desktop, f.Autostart, false);
        else
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--install" + (f.Desktop ? " --desktop" : "") + (f.Autostart ? " --autostart" : "") + (f.Fans ? " --fans" : ""))
                    { UseShellExecute = true, Verb = "runas" });
            }
            catch (System.ComponentModel.Win32Exception) { err = "GlowForge wasn't installed: Windows needs your permission once to put it in Program Files. Run the setup again and choose Yes, or choose \"Just run it\"."; }
        if (err != null) MessageBox.Show(err, "GlowForge setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return true;
    }

    // The setup's elevated half: "--install [--desktop] [--autostart] [--fans]".
    public static void InstallElevated(string[] args)
    {
        string err = Startup.IsAdmin ? Install(args.Contains("--desktop"), args.Contains("--autostart"), args.Contains("--fans")) : "The setup needs administrator rights.";
        if (err != null) MessageBox.Show(err, "GlowForge setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // Settings and backups of a copy in the old per-user folder move along, unless the new folder has its own already.
    static void TakeOldSettings()
    {
        var from = Path.Combine(OldDir, "glowforge.json");
        var to = Path.Combine(Dir, "glowforge.json");
        if (!File.Exists(from) || File.Exists(to)) return;
        File.Copy(from, to);
        var backups = Path.Combine(OldDir, "backups");
        if (!Directory.Exists(backups)) return;
        Directory.CreateDirectory(Path.Combine(Dir, "backups"));
        foreach (var b in Directory.GetFiles(backups, "glowforge-*.json")) File.Copy(b, Path.Combine(Dir, "backups", Path.GetFileName(b)), true);
    }

    static void RemoveOldInstall()
    {
        foreach (var f in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
            try { File.Delete(Path.Combine(Environment.GetFolderPath(f), AppName + ".lnk")); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey + KeyName, false); } catch { }
        try { if (File.Exists(Path.Combine(OldDir, "GlowForge.exe"))) Directory.Delete(OldDir, true); }
        catch (Exception ex) { Engine.DevLog.Write("setup: couldn't remove the old copy: " + ex.Message); }
    }

    static string Install(bool desktop, bool autostart, bool fans)
    {
        try
        {
            // an update: close the installed copy (and its fan guard) so the files can be replaced
            // (a portable copy that's running would also block the installed one with its single-instance lock)
            if (!Test) MainForm.AskRunningCopyToExit();
            Directory.CreateDirectory(Dir);
            File.Copy(Environment.ProcessPath!, Exe, true);
            File.Copy(Environment.ProcessPath!, Path.Combine(Dir, Engine.FanGuard.ProcessName + ".exe"), true);

            if (!Test) { TakeOldSettings(); RemoveOldInstall(); }

            Shortcut(StartMenuLink, "Free RGB lighting and fan control");
            if (desktop) Shortcut(DesktopLink, "Free RGB lighting and fan control");
            else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

            using (var k = Root.CreateSubKey(UninstallKey + KeyName))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayIcon", Exe);
                k.SetValue("DisplayVersion", Application.ProductVersion.Split('+')[0]);
                k.SetValue("InstallLocation", Dir);
                k.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
            }

            if (!Test)
                using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    run.DeleteValue("GlowForge", false);

            if (!Test)
            {
                // already administrator here, so no second prompt: the installed copy makes its admin tasks (launch, and
                // start with Windows if ticked), installs PawnIO if fan control is ticked, and starts itself
                Process.Start(new ProcessStartInfo(Exe, "--setup-admin" + (autostart ? " --autostart" : "") + (fans ? " --fans" : "")) { UseShellExecute = false, WorkingDirectory = Dir });
                return null;
            }
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, WorkingDirectory = Dir });
            return null;
        }
        catch (Exception ex) { return "Couldn't install GlowForge: " + ex.Message; }
    }

    // Runs elevated after install: PawnIO, the admin startup task, then GlowForge itself (as admin, through the task).
    public static void SetupAdmin(bool autostart, bool fans)
    {
        string note = null;
        Startup.EnsureLaunchTask();
        if (fans && !PawnIoInstalled) note = InstallPawnIo();
        // off too: a startup task from an older version could still point at the folder that version was in
        var err = Startup.Set(autostart);
        if (err != null) note = (note == null ? "" : note + "\n\n") + err;
        if (note != null) MessageBox.Show(note, "GlowForge setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (Startup.HasTask)
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/Run /TN GlowForge") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(5000);
        }
        else if (!Startup.RunLaunchTask()) Process.Start(new ProcessStartInfo(Exe, "--no-setup") { UseShellExecute = false, WorkingDirectory = Dir });
    }

    // Downloads the official PawnIO setup, checks its signature and runs it. Returns a message on failure, or null.
    public static string InstallPawnIo()
    {
        string file = Path.Combine(Startup.WorkDir, "PawnIO_setup.exe");
        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("GlowForge-setup");
                var bytes = http.GetByteArrayAsync(PawnIoUrl).GetAwaiter().GetResult();
                File.WriteAllBytes(file, bytes);
            }
            if (!SignedByPawnIo(file)) return "The downloaded PawnIO setup isn't signed by its maker, so it wasn't run. Fan control stays off; you can install PawnIO yourself from pawnio.eu.";
            using var p = Process.Start(new ProcessStartInfo(file, "-install") { UseShellExecute = true, Verb = "runas" });
            p?.WaitForExit(180000);
            return PawnIoInstalled ? null : "PawnIO wasn't installed, so fan control stays off. You can install it later from the Cooling page.";
        }
        catch (Exception ex) { return "Couldn't install PawnIO: " + ex.Message; }
        finally { try { File.Delete(file); } catch { } }
    }

    // ---------------- uninstall ----------------

    public static void Uninstall()
    {
        if (!RunningInstalled) { MessageBox.Show("This copy of GlowForge isn't installed, so there's nothing to uninstall.", "GlowForge"); return; }
        // Program Files and the admin tasks can only be changed as admin: ask once, then carry on there
        if (!Test && !Startup.IsAdmin)
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--uninstall") { UseShellExecute = true, Verb = "runas" }); } catch { }
            return;
        }
        if (MessageBox.Show("Remove GlowForge and its settings? The BIOS takes the fans back, and the lights go off.\n\nThe PawnIO driver stays installed (other apps may use it); remove it under Settings > Apps if you want.",
                "Uninstall GlowForge", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        if (!Test) MainForm.AskRunningCopyToExit();
        if (!Test) { Startup.Set(false); Startup.RemoveLaunchTask(); }
        foreach (var l in new[] { StartMenuLink, DesktopLink }) try { File.Delete(l); } catch { }
        try { Root.DeleteSubKeyTree(UninstallKey + KeyName, false); } catch { }
        if (!Test) try { File.Delete(Path.Combine(Startup.LaunchArgsDir, "launch-args.txt")); Directory.Delete(Startup.LaunchArgsDir); } catch { }
        // this exe is in the folder: delete it a few seconds after we've quit
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"{Dir}\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
    }

    // ---------------- helpers ----------------

    static void Shortcut(string path, string description)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell");
        if (t == null) return;
        dynamic shell = Activator.CreateInstance(t);
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = Exe;
            link.WorkingDirectory = Dir;
            link.Description = description;
            link.IconLocation = Exe + ",0";
            link.Save();
            Marshal.FinalReleaseComObject(link);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    // A valid signature alone only says that somebody with a certificate made the file. PawnIO runs as admin and
    // installs a driver, so it must be its author's: every release is signed as "namazso.eu". The name, not one
    // certificate, which is replaced every few years.
    const string PawnIoSigner = "namazso.eu";
    internal static bool SignedByPawnIo(string file) => SignedAndTrusted(file) && Signer(file) == PawnIoSigner;

    static string Signer(string file)
    {
        try
        {
#pragma warning disable SYSLIB0057   // the replacement can't read the certificate out of a signed exe
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch { return null; }
    }

    // Authenticode check with the certificate chain, through WinVerifyTrust (as Explorer does before running a file).
    static bool SignedAndTrusted(string file)
    {
        var fileInfo = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = file };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,              // WTD_UI_NONE
                fdwRevocationChecks = 0,
                dwUnionChoice = 1,           // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x80,          // WTD_REVOCATION_CHECK_NONE: no network wait; the chain is still checked
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        finally { Marshal.FreeHGlobal(pFile); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustFileInfo { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct WinTrustData
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData, pwszURLReference; public uint dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);
}

// The setup window: where it goes, three choices, Install or just run it.
sealed class SetupForm : Form
{
    readonly Check desktop = new("Add a desktop shortcut") { Checked = true };
    readonly Check autostart = new("Start with Windows") { Checked = true };
    readonly Check fans;
    public bool Desktop => desktop.Checked;
    public bool Autostart => autostart.Checked;
    public bool Fans => fans.Checked;

    public SetupForm(bool update, bool pawnIo)
    {
        Text = update ? "Update GlowForge" : "Install GlowForge";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        BackColor = Theme.Panel;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        const int W = 460, X = 22;
        int y = 20;
        // the title bar already names the window: the heading says what GlowForge is
        Controls.Add(new Label { Text = "Free RGB lighting and fan control", Font = Theme.Title, Left = X, Top = y, Width = W - 2 * X, Height = 30 });
        y += 38;
        string msg = (update ? "Replaces the installed copy. Your settings stay.\n\n" : "")
                   + $"Windows asks for your permission once. Installs to:\n{Installer.Dir}";
        int h = TextRenderer.MeasureText(msg, Theme.Body, new Size(W - 2 * X, 0), TextFormatFlags.WordBreak).Height + 4;
        Controls.Add(new Label { Text = msg, Left = X, Top = y, Width = W - 2 * X, Height = h, ForeColor = Theme.Dim, UseMnemonic = false });
        y += h + 14;

        fans = new Check(pawnIo ? "Control fans" : "Control fans: installs the PawnIO driver") { Checked = true };
        foreach (var c in new[] { autostart, desktop, fans })
        {
            c.Left = X; c.Top = y; c.Width = W - 2 * X;
            Controls.Add(c);
            y += 32;
        }
        Controls.Add(new Label
        {
            Text = "Without fan control the BIOS keeps your fans; lighting works either way.",
            Left = X + 30, Top = y - 4, Width = W - 2 * X - 30, Height = 20, ForeColor = Theme.Dim, Font = Theme.Small,
        });
        y += 30;

        var install = new FlatBtn(update ? "Update" : "Install", null, BtnKind.Primary) { DialogResult = DialogResult.OK };
        var justRun = new FlatBtn("Just run it", null, BtnKind.Quiet) { DialogResult = DialogResult.Ignore };
        install.Width = Math.Max(install.Width, 96);
        justRun.Width = Math.Max(justRun.Width, 96);
        install.Location = new Point(W - X - install.Width, y);
        justRun.Location = new Point(install.Left - 8 - justRun.Width, y);
        Controls.AddRange(new Control[] { install, justRun });
        AcceptButton = install;
        ClientSize = new Size(W, y + 28 + 22);
        ActiveControl = install;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(Handle); }
}
