# Downloads pinned third-party binaries listed in third_party/versions.json into third_party/bin/win-x64/
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$manifest = Get-Content (Join-Path $root "third_party\versions.json") -Raw | ConvertFrom-Json
$outDir = Join-Path $root "third_party\bin\win-x64"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$mpvTag = $manifest.libmpv.tag
$mpvAsset = $manifest.libmpv.asset
$mpvUrl = "https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/$mpvTag/$mpvAsset"
$mpvArchive = Join-Path $root "third_party\mpv-dev.7z"

Write-Host "Downloading libmpv ($mpvTag)..."
curl.exe -fSL -o $mpvArchive $mpvUrl
tar.exe -xf $mpvArchive -C $outDir libmpv-2.dll
Remove-Item -Force $mpvArchive

$ytTag = $manifest.ytDlp.tag
$ytUrl = "https://github.com/yt-dlp/yt-dlp/releases/download/$ytTag/yt-dlp.exe"
$ytOut = Join-Path $outDir "yt-dlp.exe"

Write-Host "Downloading yt-dlp ($ytTag)..."
curl.exe -fSL -o $ytOut $ytUrl

Write-Host "Done. Binaries ready in $outDir"
