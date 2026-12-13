<#
.SYNOPSIS
  Copies the third-party tools the app bundles into third_party/: 7-Zip and ffmpeg/ffprobe.
#>
param(
    [string]$SevenZipDir = 'C:\Program Files\7-Zip',
    [string]$FfmpegDir
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Copy-Tools([string]$from, [string]$to, [string[]]$required, [string[]]$optional) {
    foreach ($f in $required) {
        if (-not (Test-Path (Join-Path $from $f))) { throw "Missing tool file: $(Join-Path $from $f)" }
    }
    New-Item -ItemType Directory -Force $to | Out-Null
    foreach ($f in $required) { Copy-Item (Join-Path $from $f) $to -Force }
    foreach ($f in $optional) {
        $p = Join-Path $from $f
        if (Test-Path $p) { Copy-Item $p $to -Force }
    }
    Write-Host "Copied tools from $from to $to"
}

Copy-Tools $SevenZipDir (Join-Path $repo 'third_party\7zip') @('7z.exe', '7z.dll', '7zG.exe', '7zFM.exe', 'License.txt') @()

if (-not $FfmpegDir) {
    $cmd = Get-Command ffmpeg -ErrorAction SilentlyContinue
    if (-not $cmd) { throw 'ffmpeg was not found on PATH. Install it (winget install Gyan.FFmpeg.Essentials) or pass -FfmpegDir.' }
    $item = Get-Item $cmd.Source
    $target = $item.ResolveLinkTarget($true)
    $exe = if ($target) { $target.FullName } else { $item.FullName }
    $FfmpegDir = Split-Path -Parent $exe
}
$ffDest = Join-Path $repo 'third_party\ffmpeg'
Copy-Tools $FfmpegDir $ffDest @('ffmpeg.exe', 'ffprobe.exe') @()
$pkgRoot = Split-Path -Parent $FfmpegDir
foreach ($f in 'LICENSE', 'README.txt') {
    $p = Join-Path $pkgRoot $f
    if (Test-Path $p) { Copy-Item $p (Join-Path $ffDest "ffmpeg-$f") -Force }
}
