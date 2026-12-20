param([string]$SrcBin,[string]$Work,[string]$Out,[int]$Warm=10,[int]$Secs=30,[string]$Only="")
$ErrorActionPreference='Stop'
Add-Type @"
using System;using System.Runtime.InteropServices;
public static class Io{[StructLayout(LayoutKind.Sequential)]public struct C{public ulong ro,wo,oo,rb,wb,ob;}
[DllImport("kernel32.dll")]public static extern bool GetProcessIoCounters(IntPtr h,out C c);}
"@
if(Test-Path $Work){throw "work folder exists: $Work"}
Copy-Item $SrcBin $Work -Recurse
$exe=Join-Path $Work 'GlowForge.exe'; $json=Join-Path $Work 'glowforge.json'
$base=Get-Content (Join-Path $SrcBin 'glowforge.json') -Raw
$rows=@()
$sc=@(@('tray, static colour','Static','--minimized'),@('tray, rainbow + ripple','Rainbow + Ripples','--minimized'),@('window, static colour','Static',''),@('window, rainbow + ripple','Rainbow + Ripples',''))
foreach($s in $sc){
  if($Only -and $s[0] -notmatch $Only){continue}
  if(Get-Process GlowForge -ErrorAction SilentlyContinue){throw 'another GlowForge is running'}
  $c=$base|ConvertFrom-Json
  $off=$c.Profiles|Where-Object Name -eq 'Off'|ConvertTo-Json -Depth 9|ConvertFrom-Json
  $off.Name='Static'; $off.Layers[0].Values.color='#783CFF'; $c.Profiles=@($c.Profiles)+$off; $c.ActiveProfile=$s[1]
  [IO.File]::WriteAllText($json,($c|ConvertTo-Json -Depth 20))
  $p=if($s[2]){Start-Process $exe $s[2] -PassThru}else{Start-Process $exe -PassThru}
  $h=$p.Handle
  Start-Sleep $Warm
  $a=New-Object Io+C;$b=New-Object Io+C
  $p.Refresh();$t0=$p.TotalProcessorTime;[void][Io]::GetProcessIoCounters($h,[ref]$a);$w=[Diagnostics.Stopwatch]::StartNew()
  Start-Sleep $Secs
  $p.Refresh();$el=$w.Elapsed.TotalSeconds;$t1=$p.TotalProcessorTime;[void][Io]::GetProcessIoCounters($h,[ref]$b)
  $cpu=($t1-$t0).TotalSeconds/$el
  $rows+=[pscustomobject]@{Scenario=$s[0];CpuOneCorePct=[math]::Round($cpu*100,2);CpuTotalPct=[math]::Round($cpu*100/[Environment]::ProcessorCount,3);PrivateMB=[math]::Round($p.PrivateMemorySize64/1MB,1);WorkingSetMB=[math]::Round($p.WorkingSet64/1MB,1);WritesPerSec=[math]::Round(($b.wo-$a.wo)/$el,1);IoctlPerSec=[math]::Round(($b.oo-$a.oo)/$el,1);Handles=$p.HandleCount;Threads=$p.Threads.Count}
  & $exe --exit | Out-Null
  if(-not $p.WaitForExit(20000)){throw 'did not exit'}
}
$rows|ConvertTo-Json|Out-File $Out -Encoding utf8
$rows|Format-Table -AutoSize|Out-String -Width 220
