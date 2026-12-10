# Builds MHGU-Overlay.exe with the C# compiler that ships with Windows 10 and 11 (.NET Framework 4). Downloads nothing.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1 [-Out <folder>]
#   The output folder gets MHGU-Overlay.exe, indicador.ico and the "icones" folder (monster icons).
param([string]$Out = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { Write-Output "STOPPED: compiler not found at $csc"; exit 1 }
New-Item -ItemType Directory -Force -Path $Out | Out-Null

$src = Join-Path $PSScriptRoot 'src'
$icons = Join-Path $PSScriptRoot 'icons'
$exe = Join-Path $Out 'MHGU-Overlay.exe'
$sources = @('MhguDiscord.cs', 'Monstros.cs', 'Partes.cs', 'MhguIndicador.cs', 'OverlayApp.cs') | ForEach-Object { Join-Path $src $_ }
$ico = Join-Path $icons 'app.ico'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /unsafe /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll "/win32icon:$ico" `
  /main:MhguOverlay.App "/out:$exe" $sources
if ($LASTEXITCODE -ne 0) { Write-Output "STOPPED: build failed"; exit 1 }
$dest = Join-Path $Out 'icones'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Get-ChildItem -LiteralPath $icons -Filter *.png | Copy-Item -Destination $dest -Force
Copy-Item -LiteralPath $ico -Destination (Join-Path $Out 'indicador.ico') -Force
Write-Output "OK: $exe"
Write-Output ("SHA256 " + (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash)
