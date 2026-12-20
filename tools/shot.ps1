# Screenshots of a (non-admin) GlowForge window without touching the mouse or keyboard: presses buttons through
# their accessibility action (as a screen reader would) and captures windows with PrintWindow.
# Usage: shot.ps1 -Page Monitoring -Out x.png            press a sidebar page, capture the main window
#        shot.ps1 -Page Cooling -Click "New curve" -Window "Shared curve" -Out x.png   capture the dialog it opens
param([string]$Page = "", [string]$Out = "shot.png", [int]$Wait = 1500, [string]$Click = "", [string]$Window = "")
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies Accessibility @"
using System; using System.Runtime.InteropServices; using System.Threading;
public static class W {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
  public struct RECT { public int L, T, R, B; }
  // the default action runs on a worker thread: a button that opens a modal dialog doesn't return until it closes
  public static void Press(IntPtr h) {
    var t = new Thread(() => {
      Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
      object o;
      if (AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref iid, out o) == 0) ((Accessibility.IAccessible)o).accDoDefaultAction(0);
    });
    t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(1500);
  }
}
"@
$p = Get-Process GlowForge -ErrorAction Stop | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { throw "GlowForge has no visible window" }
$h = $p.MainWindowHandle
[W]::ShowWindow($h, 9) | Out-Null
$root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
function Press([string]$name) {
  $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
  $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
  if (-not $el) { throw "no element named '$name'" }
  $hw = [IntPtr]$el.Current.NativeWindowHandle
  if ($hw -eq [IntPtr]::Zero) { throw "'$name' has no window of its own" }
  [W]::Press($hw)
}
if ($Page) { Press $Page; Start-Sleep -Milliseconds $Wait }
if ($Click) { Press $Click; Start-Sleep -Milliseconds $Wait }
if ($Window) { $h = [W]::FindWindow([NullString]::Value, $Window); if ($h -eq [IntPtr]::Zero) { throw "no window titled $Window" } }
$r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
$bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
$g = [System.Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
[W]::PrintWindow($h, $dc, 2) | Out-Null
$g.ReleaseHdc($dc); $g.Dispose(); $bmp.Save($Out); $bmp.Dispose()
"saved $Out"
