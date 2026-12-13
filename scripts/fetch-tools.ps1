<#
.SYNOPSIS
  Copies the 7-Zip binaries the app bundles into third_party/7zip.
#>
param(
    [string]$SevenZipDir = 'C:\Program Files\7-Zip'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $repo 'third_party\7zip'
$files = '7z.exe', '7z.dll', '7zG.exe', '7zFM.exe', 'License.txt'

foreach ($f in $files) {
    $src = Join-Path $SevenZipDir $f
    if (-not (Test-Path $src)) { throw "Missing 7-Zip file: $src. Install 7-Zip or pass -SevenZipDir." }
}
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($f in $files) { Copy-Item (Join-Path $SevenZipDir $f) $dest -Force }
Write-Host "7-Zip copied to $dest"
