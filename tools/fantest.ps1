param([string]$Dir,[string]$Log)
$exe="$Dir\GlowForge.exe"; $json="$Dir\glowforge.json"; $restore="$Dir\fans.restore.json"; $hdr='/lpc/it8688e/0/control/1'
function Say($t){ "[{0:HH:mm:ss.f}] $t" -f (Get-Date) | Out-File $Log -Append -Encoding utf8 }
function Probe { Start-Process $exe '--probe --fans' -Wait; $l=Get-Content "$Dir\probe.txt"
  $r=@{}; $l|Where-Object{$_ -match '^reg (\w+) = (\w+)'}|ForEach-Object{ if($_ -match '^reg (\w+) = (\w+)'){$r[$matches[1]]=$matches[2]} }
  $rpm=0; foreach($x in $l){ if($x -match '^Fan 1 .*: ([\d.,]+)'){$rpm=[double]($matches[1] -replace ',','.')} }
  [pscustomobject]@{Rpm=$rpm;Regs=$r;Text=(($r.Keys|Sort-Object|ForEach-Object{"$_=$($r[$_])"}) -join ' ');Err=(($l|Where-Object{$_ -match 'error'}) -join ';')} }
function Mode($m){ $c=Get-Content $json -Raw|ConvertFrom-Json; $c.ActiveProfile='Off'; $f=$c.Fans.$hdr; $f.Mode=$m; $f.Fixed=85; [IO.File]::WriteAllText($json,($c|ConvertTo-Json -Depth 20)) }
function Until($sec,[scriptblock]$t){ $w=[Diagnostics.Stopwatch]::StartNew(); while($w.Elapsed.TotalSeconds -lt $sec){ if(& $t){return [math]::Round($w.Elapsed.TotalSeconds,1)}; Start-Sleep -Milliseconds 100 }; return -1 }
function Gone { -not (Get-Process GlowForge,GlowForgeFanGuard -ErrorAction SilentlyContinue) }
# header 1's own control registers decide who drives it: 16 = mode, 6B = software speed
function Same($a,$b){ ($a.Regs['16'] -eq $b.Regs['16']) -and ($a.Regs['6B'] -eq $b.Regs['6B']) -and ($a.Regs['13'] -eq $b.Regs['13']) }
function Take($name){ Mode 'Fixed'; $p=Start-Process $exe '--minimized' -PassThru; $t=Until 60 {Test-Path $restore}; Say "$name : control taken after $t s"
  if($t -lt 0){Say 'FAIL no restore file'; return $p}
  $up=$null; $w=Until 20 { $script:up=Probe; $script:up.Rpm -gt $script:before.Rpm*1.2 }
  Say "$name : under control rpm $($script:up.Rpm) after $w s  $($script:up.Text)"; return $p }
try {
  if(-not (Gone)){ throw 'GlowForge is running' }
  $script:before=Probe; Say "BIOS: rpm $($before.Rpm)  $($before.Text) $($before.Err)"
  if($before.Regs.Count -lt 5 -or $before.Rpm -le 0){ throw 'could not read the fan chip' }
  foreach($case in 'by name','process tree'){
    $p=Take $case
    if($case -eq 'by name'){ taskkill /f /im GlowForge.exe | Out-Null } else { taskkill /f /t /pid $p.Id | Out-Null }
    $t=Until 30 {-not (Test-Path $restore)}; $null=Until 15 {Gone}
    $script:a=$null; $null=Until 20 { $script:a=Probe; $script:a.Rpm -lt $script:before.Rpm*1.15 }
    Say "$case : restored after $t s, rpm $($a.Rpm)  $($a.Text)  => $(if($t -ge 0 -and (Same $before $a)){'PASS'}else{'FAIL'})"
  }
  $p=Take 'clean exit'; Start-Process $exe '--exit' -Wait; $a=Probe
  Say "clean exit : file left $(Test-Path $restore), processes gone $(Gone)  $($a.Text)  => $(if((Same $before $a) -and (Gone) -and -not (Test-Path $restore)){'PASS'}else{'FAIL'})"
  $p=Take 'both killed'; taskkill /f /im GlowForgeFanGuard.exe | Out-Null; taskkill /f /im GlowForge.exe | Out-Null; $null=Until 5 {Gone}
  $stuck=Probe; Say "both killed : stuck state rpm $($stuck.Rpm)  $($stuck.Text)"
  Mode 'BIOS'; $p=Start-Process $exe '--minimized' -PassThru; $t=Until 60 {-not (Test-Path $restore)}; $a=Probe
  Say "both killed : next start restored after $t s  $($a.Text)  => $(if($t -ge 0 -and (Same $before $a)){'PASS'}else{'FAIL'})"
  Start-Process $exe '--exit' -Wait
} catch { Say "ERROR $_" }
finally {
  if(-not (Gone)){ Start-Process $exe '--exit' -Wait }
  if(Test-Path $restore){ Mode 'BIOS'; $p=Start-Process $exe '--minimized' -PassThru; $null=Until 60 {-not (Test-Path $restore)}; Start-Process $exe '--exit' -Wait }
  $z=Probe; Say "final: rpm $($z.Rpm)  $($z.Text)"; Say 'DONE'
}
