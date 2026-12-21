# Makes a portable release: dist\GlowForge-<version>\ and dist\GlowForge-<version>.zip
# Framework-dependent (needs the .NET 10 Desktop Runtime, x64); add -SelfContained for a ~70 MB build that needs nothing.
# Settings (glowforge.json, backups\, logs) are never copied into the release.
# -Setup makes dist\GlowForge-Setup-<version>.exe instead: one self-contained exe that installs itself when run
# (UI\Installer.cs: installs to Program Files, Start menu, Settings > Apps entry, optional PawnIO + admin startup task).
param([switch]$SelfContained, [switch]$Setup, [string]$Version = (Get-Date -Format 'yyyy.MM.dd'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$numeric = $Version -replace '^(\d+)\.0?(\d+)\.0?(\d+)$','$1.$2.$3'
if ($Setup) {
    $tmp = Join-Path $root "dist\setup-build"
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    dotnet publish "$root\GlowForge.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:Version=$numeric -o $tmp
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
    # Native libraries must not be packed for self-extraction: they'd be unpacked to the user's temp folder and loaded
    # from there as administrator, where any program could swap them. The two Mono helpers are for Linux, never loaded.
    $loose = Get-ChildItem $tmp -File | Where-Object Name -notin 'GlowForge.exe','GlowForgeFanGuard.exe','MonoPosixHelper.dll','libMonoPosixHelper.dll'
    if ($loose) { throw "the single exe would miss: $($loose.Name -join ', ')" }
    $exe = Join-Path $root "dist\GlowForge-Setup-$Version.exe"
    Copy-Item "$tmp\GlowForge.exe" $exe -Force
    Remove-Item $tmp -Recurse -Force
    "{0}  ({1:N1} MB)" -f $exe, ((Get-Item $exe).Length / 1MB)
    return
}
$name = "GlowForge-$Version"
$out = Join-Path $root "dist\$name"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$sc = if ($SelfContained) { 'true' } else { 'false' }
dotnet publish "$root\GlowForge.csproj" -c Release -r win-x64 --self-contained $sc -p:Version=$numeric -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
Get-ChildItem $out -Include glowforge.json, glowforge.*.json, fans.log, fans.restore.json, crash.log, probe.txt -Recurse | Remove-Item -Force
if (Test-Path "$out\backups") { Remove-Item "$out\backups" -Recurse -Force }
Get-ChildItem $out -Filter *.pdb | Remove-Item -Force
@"
GlowForge $Version

1. Unzip anywhere (for example C:\Program Files\GlowForge or your Documents).
2. Run GlowForge.exe. Settings are kept in glowforge.json next to it.
3. For fan control, start it as administrator and install PawnIO (https://pawnio.eu).
4. Close SignalRGB, iCUE, RGB Fusion and OpenRGB first; they fight over the same devices.

Updating: close GlowForge (GlowForge.exe --exit), copy the new files over the old ones; glowforge.json stays.
"@ | Set-Content "$out\README.txt" -Encoding utf8
$zip = "$out.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$out\*" -DestinationPath $zip
"{0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB)
