param([string]$Dir)
Add-Type @"
using System;using System.Runtime.InteropServices;
public static class W{[StructLayout(LayoutKind.Sequential)]public struct C{public ulong ro,wo,oo,rb,wb,ob;}
[DllImport("kernel32.dll")]public static extern bool GetProcessIoCounters(IntPtr h,out C c);
[DllImport("user32.dll")]public static extern void keybd_event(byte vk,byte sc,uint f,UIntPtr x);}
"@
$exe="$Dir\GlowForge.exe";$json="$Dir\glowforge.json"
$c=Get-Content $json -Raw|ConvertFrom-Json
$p=$c.Profiles|Where-Object Name -eq 'Rainbow + Ripples'; $p.Layers[0].Values.speed='0'
[IO.File]::WriteAllText($json,($c|ConvertTo-Json -Depth 20))
$pr=Start-Process $exe '--minimized' -PassThru;$h=$pr.Handle
function N{$x=New-Object W+C;[void][W]::GetProcessIoCounters($h,[ref]$x);$x.wo}
Start-Sleep 8
$a=N;Start-Sleep 2;$b=N;"idle: $($b-$a) keyboard packets in 2 s"
[W]::keybd_event(0x87,0,0,[UIntPtr]::Zero);[W]::keybd_event(0x87,0,2,[UIntPtr]::Zero)
$w=[Diagnostics.Stopwatch]::StartNew(); while((N) -eq $b -and $w.ElapsedMilliseconds -lt 2000){}; "first packet $($w.ElapsedMilliseconds) ms after the key press"
Start-Sleep -Milliseconds 1500;$d=N;"ripple: $($d-$b) packets (about $([math]::Round(($d-$b)/12)) frames)"
$e=N;Start-Sleep 2;"idle again: $((N)-$e) packets in 2 s"
& $exe --exit|Out-Null
