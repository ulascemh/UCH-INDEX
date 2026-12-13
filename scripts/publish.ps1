<#
.SYNOPSIS
  Builds the portable release folder: publish\UchArchiver (copy this folder anywhere and run UchArchiver.exe).
#>
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$out = Join-Path $repo 'publish\UchArchiver'

if (-not (Test-Path (Join-Path $repo 'third_party\7zip\7z.exe')) -or -not (Test-Path (Join-Path $repo 'third_party\ffmpeg\ffmpeg.exe'))) {
    & (Join-Path $PSScriptRoot 'fetch-tools.ps1')
}

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish (Join-Path $repo 'src\UchArchiver.App\UchArchiver.App.csproj') `
    -c Release -r win-x64 --self-contained -p:PublishSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

foreach ($f in 'UchArchiver.exe', 'tools\7z.exe', 'tools\7z.dll', 'tools\7zG.exe', 'tools\7zFM.exe', 'tools\ffmpeg.exe', 'tools\ffprobe.exe') {
    if (-not (Test-Path (Join-Path $out $f))) { throw "Publish output is missing $f." }
}
Write-Host "Portable build ready: $out"
