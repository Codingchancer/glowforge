# Times window resizes of the running GlowForge (run elevated when GlowForge runs as admin).
# Each step: SetWindowPos (waits for the window to handle the size change and lay out), then a synchronous repaint.
# Usage: resizetime.ps1 -Out <file> [-Steps 30]
param([string]$Out = "resizetime.txt", [int]$Steps = 30, [string]$Exe = "", [string]$Name = "GlowForge")
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class R {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr rc, IntPtr rgn, uint f);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  public struct RECT { public int L, T, R, B; }
}
"@
# -Exe picks one copy when several run (a non-admin script can't resize the admin copy: Windows ignores it)
$p = Get-Process $Name | Where-Object { $_.MainWindowHandle -ne 0 -and (-not $Exe -or $_.Path -eq $Exe) } | Select-Object -First 1
if (-not $p) { throw "no GlowForge window" + $(if ($Exe) { " for $Exe" }) }
$h = $p.MainWindowHandle
[R]::ShowWindow($h, 9) | Out-Null
$r = New-Object R+RECT; [R]::GetWindowRect($h, [ref]$r) | Out-Null
$w0 = $r.R - $r.L; $h0 = $r.B - $r.T
$sw = [Diagnostics.Stopwatch]::new(); $times = @(); $lay = @(); $pnt = @()
[R]::SendMessage($h, 0x0231, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # WM_ENTERSIZEMOVE: a drag starts
for ($i = 0; $i -lt $Steps; $i++) {
  # like a mouse drag: 8 px steps narrower, then back
  $w = $w0 - 8 * $(if ($i -lt $Steps / 2) { $i + 1 } else { $Steps - $i - 1 })
  $sw.Restart()
  [R]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $w, $h0, 0x0002 -bor 0x0004 -bor 0x0010) | Out-Null   # NOMOVE|NOZORDER|NOACTIVATE: size + layout, invalidates what changed
  $t1 = $sw.Elapsed.TotalMilliseconds
  [R]::RedrawWindow($h, [IntPtr]::Zero, [IntPtr]::Zero, 0x80 -bor 0x100) | Out-Null   # paint what is invalid now (all children, update now)
  $t2 = $sw.Elapsed.TotalMilliseconds
  $times += $t2; $lay += $t1; $pnt += $t2 - $t1
}
[R]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, $w0, $h0, 0x0002 -bor 0x0004 -bor 0x0010) | Out-Null
$sw.Restart()
[R]::SendMessage($h, 0x0232, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # WM_EXITSIZEMOVE: the drag ends
$endMs = $sw.Elapsed.TotalMilliseconds
$s = $times | Measure-Object -Average -Maximum -Minimum
$l = ($lay | Measure-Object -Average).Average; $q = ($pnt | Measure-Object -Average).Average
"steps $Steps  avg {0:0.0} ms (layout {3:0.0}, paint {4:0.0})  min {1:0.0}  max {2:0.0}  drag end {5:0.0} ms" -f $s.Average, $s.Minimum, $s.Maximum, $l, $q, $endMs | Set-Content $Out
($times | ForEach-Object { "{0:0.0}" -f $_ }) -join " " | Add-Content $Out
