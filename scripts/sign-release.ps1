param(
    [Parameter(Mandatory = $true)]
    [string]$PublishDirectory,
    [string]$PfxPath = $env:CODESIGN_PFX_PATH,
    [string]$PfxPassword = $env:CODESIGN_PFX_PASSWORD,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($PfxPath) -or -not (Test-Path $PfxPath)) {
    Write-Warning "No code signing certificate configured (CODESIGN_PFX_PATH). Skipping Authenticode signing."
    exit 0
}

$signtool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\x64\\" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $signtool) {
    throw "signtool.exe not found in Windows SDK."
}

$targets = @(
    "MultiPlayer.App.exe",
    "MultiPlayer.App.dll",
    "MultiPlayer.Core.dll",
    "MultiPlayer.Engine.dll"
) | ForEach-Object { Join-Path $PublishDirectory $_ } | Where-Object { Test-Path $_ }

foreach ($file in $targets) {
    Write-Host "Signing $file ..."
    & $signtool sign /fd SHA256 /tr $TimestampUrl /td SHA256 /f $PfxPath /p $PfxPassword $file
    if ($LASTEXITCODE -ne 0) {
        throw "signtool failed for $file (exit code $LASTEXITCODE)"
    }
}

Write-Host "Authenticode signing completed for $($targets.Count) binaries."
