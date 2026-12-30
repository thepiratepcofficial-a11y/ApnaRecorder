# Local Windows build: publish the app, fetch FFmpeg, make the portable zip.
# Needs: .NET 10 SDK (free, https://dotnet.microsoft.com/download)
$ErrorActionPreference = "Stop"
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
Set-Location $root

dotnet publish src/ApnaRecorder/ApnaRecorder.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -o ./publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

& ./scripts/fetch-ffmpeg.ps1 -Destination ./publish/ffmpeg
Copy-Item LICENSE, THIRD-PARTY-NOTICES.md, README.md ./publish/ -Force
Compress-Archive -Path ./publish/* -DestinationPath ApnaRecorder-windows-x64.zip -Force

Write-Host ""
Write-Host "Done: ApnaRecorder-windows-x64.zip"
Write-Host "Test it: extract the zip anywhere and run ApnaRecorder.exe"
