# For local builds only. The released app uses the much smaller ffmpeg.exe from
# scripts/build-ffmpeg-min.sh, which also has the precise capture timing patch.
#
# Downloads the LGPL FFmpeg build (BtbN) into .\ffmpeg next to the app.
# LGPL build on purpose: it keeps NVENC / Quick Sync / AMF / Media Foundation
# hardware encoders and the OpenH264 software encoder, without GPL-only
# libx264/libx265, so this MIT app can be shared freely.
param(
    [string]$Destination = (Join-Path $PSScriptRoot "..\ffmpeg")
)

$ErrorActionPreference = "Stop"
$Destination = [System.IO.Path]::GetFullPath($Destination)

if (Test-Path (Join-Path $Destination "ffmpeg.exe")) {
    Write-Host "FFmpeg already present in $Destination"
    exit 0
}

Write-Host "Finding latest BtbN FFmpeg LGPL static build (single ffmpeg.exe, small download)..."
$headers = @{ "User-Agent" = "ApnaRecorder-build" }
$release = Invoke-RestMethod -Headers $headers `
    -Uri "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/tags/latest"

$asset = $release.assets |
    Where-Object { $_.name -match "^ffmpeg-n9\.\d+-latest-win64-lgpl-9\.\d+\.zip$" } |
    Sort-Object name -Descending | Select-Object -First 1 # stable 9.x, not the daily development version
if (-not $asset) { throw "No win64-lgpl (static) asset found in the latest BtbN release." }

$zip = Join-Path $env:TEMP $asset.name
Write-Host "Downloading $($asset.name) ..."
Invoke-WebRequest -Headers $headers -Uri $asset.browser_download_url -OutFile $zip

$extract = Join-Path $env:TEMP "apna-ffmpeg-extract"
if (Test-Path $extract) { Remove-Item $extract -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $extract -Force

$bin = Get-ChildItem $extract -Recurse -Filter "ffmpeg.exe" | Select-Object -First 1
if (-not $bin) { throw "ffmpeg.exe not found inside $($asset.name)" }

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
# Only ffmpeg.exe is needed (not ffplay/ffprobe): keeps the download small.
Copy-Item $bin.FullName $Destination -Force

# Keep FFmpeg's licence file with the binaries, as LGPL requires.
$licence = Get-ChildItem $extract -Recurse -Filter "LICENSE*" | Select-Object -First 1
if ($licence) { Copy-Item $licence.FullName (Join-Path $Destination "FFMPEG-LICENSE.txt") -Force }

Write-Host "FFmpeg ready in $Destination"
& (Join-Path $Destination "ffmpeg.exe") -hide_banner -version | Select-Object -First 1
