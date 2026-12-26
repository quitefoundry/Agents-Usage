param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"

Write-Host "=== 1. Building bin\Agents.exe ===" -ForegroundColor Cyan
& (Join-Path $root "build.ps1")

$exe = Join-Path $root "bin\Agents.exe"
if (-not (Test-Path $exe)) { throw "Expected $exe to exist after build." }

if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Force -Path $dist | Out-Null

# Optional Authenticode signing hook (if SIGN_THUMBPRINT or AZURE_SIGN_DLIB is set)
if ($env:SIGN_THUMBPRINT) {
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($signtool) {
        Write-Host "=== Signing Agents.exe with cert $env:SIGN_THUMBPRINT ===" -ForegroundColor Cyan
        & $signtool.Source sign /fd SHA256 /sha1 $env:SIGN_THUMBPRINT /tr http://timestamp.digicert.com /td SHA256 $exe
        & $signtool.Source verify /pa $exe
    }
}

Write-Host "=== 2. Packaging AgentsUsage-v$Version-win-x64.zip ===" -ForegroundColor Cyan
$zip = Join-Path $dist "AgentsUsage-v$Version-win-x64.zip"
$items = @(
    $exe,
    (Join-Path $root "skills"),
    (Join-Path $root "README.md"),
    (Join-Path $root "ARCHITECTURE.md"),
    (Join-Path $root "SECURITY.md"),
    (Join-Path $root "LICENSE")
)
Compress-Archive -Path $items -DestinationPath $zip -Force
Copy-Item $exe (Join-Path $dist "Agents.exe") -Force

Write-Host "=== 3. Generating SHA256SUMS.txt ===" -ForegroundColor Cyan
$sums = @()
foreach ($f in @((Join-Path $dist "Agents.exe"), $zip)) {
    $h = (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant()
    $sums += "$h  $(Split-Path -Leaf $f)"
}
$sumsPath = Join-Path $dist "SHA256SUMS.txt"
Set-Content -Path $sumsPath -Value $sums -Encoding ASCII

Write-Host "Release artifacts ready in $dist`:" -ForegroundColor Green
Get-Content $sumsPath | ForEach-Object { Write-Host "  $_" }
