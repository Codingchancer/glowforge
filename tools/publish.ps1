# Makes a portable release: dist\GlowForge-<version>\ and dist\GlowForge-<version>.zip
# Framework-dependent (needs the .NET 10 Desktop Runtime, x64); add -SelfContained for a ~70 MB build that needs nothing.
# Settings (glowforge.json, backups\, logs) are never copied into the release.
param([switch]$SelfContained, [string]$Version = (Get-Date -Format 'yyyy.MM.dd'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$name = "GlowForge-$Version"
$out = Join-Path $root "dist\$name"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$sc = if ($SelfContained) { 'true' } else { 'false' }
dotnet publish "$root\GlowForge.csproj" -c Release -r win-x64 --self-contained $sc -p:Version=$($Version -replace '^(\d+)\.0?(\d+)\.0?(\d+)$','$1.$2.$3') -o $out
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
