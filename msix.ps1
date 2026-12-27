param(
    [string]$Version = "1.0.0.0"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"
$msixDir = Join-Path $root "msix"
$assetsDir = Join-Path $msixDir "Assets"
$manifestPath = Join-Path $msixDir "AppxManifest.xml"
$icoPath = Join-Path $root "src\agents.ico"

# Locate Windows SDK makeappx.exe (x64)
$makeappx = $null
$cmd = Get-Command makeappx.exe -ErrorAction SilentlyContinue
if ($cmd) {
    $makeappx = $cmd.Source
} else {
    $kitsRoot = "C:\Program Files (x86)\Windows Kits\10\bin"
    if (Test-Path $kitsRoot) {
        $makeappx = Get-ChildItem -Path $kitsRoot -Recurse -Filter "makeappx.exe" -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -like "*\x64\*" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
}
if (-not $makeappx) {
    throw "makeappx.exe not found. Install Windows SDK: winget install --id Microsoft.WindowsSDK.10.0.26100 -e"
}

Write-Host "=== 1. Building bin\Agents.exe ===" -ForegroundColor Cyan
& (Join-Path $root "build.ps1")
$exe = Join-Path $root "bin\Agents.exe"
if (-not (Test-Path $exe)) { throw "Expected $exe after build." }

Write-Host "=== 2. Generating Store PNG assets from src\agents.ico ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
Add-Type -AssemblyName System.Drawing

# Extract the largest embedded PNG frame (256x256) from the PNG-in-ICO file
$icoBytes = [System.IO.File]::ReadAllBytes($icoPath)
$count = [BitConverter]::ToUInt16($icoBytes, 4)
$bestOffset = 0
$bestSize = 0
$bestW = 0
for ($i = 0; $i -lt $count; $i++) {
    $entryOff = 6 + ($i * 16)
    $w = [int]$icoBytes[$entryOff]
    if ($w -eq 0) { $w = 256 }
    $size = [BitConverter]::ToInt32($icoBytes, $entryOff + 8)
    $off = [BitConverter]::ToInt32($icoBytes, $entryOff + 12)
    if ($w -ge $bestW) {
        $bestW = $w
        $bestSize = $size
        $bestOffset = $off
    }
}

$ms = New-Object System.IO.MemoryStream($icoBytes, $bestOffset, $bestSize)
$srcImg = [System.Drawing.Image]::FromStream($ms)

function Save-CenteredPng([string]$outFile, [int]$w, [int]$h, [double]$iconFraction, [bool]$transparentBg) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    if ($transparentBg) {
        $g.Clear([System.Drawing.Color]::Transparent)
    } else {
        $g.Clear([System.Drawing.Color]::FromArgb(255, 25, 27, 32))
    }
    $iconSide = [int][Math]::Round([Math]::Min($w, $h) * $iconFraction)
    $x = [int][Math]::Round(($w - $iconSide) / 2.0)
    $y = [int][Math]::Round(($h - $iconSide) / 2.0)
    $g.DrawImage($srcImg, $x, $y, $iconSide, $iconSide)
    $g.Dispose()
    $bmp.Save($outFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host "  Generated $(Split-Path -Leaf $outFile) (${w}x${h})"
}

Save-CenteredPng (Join-Path $assetsDir "StoreLogo.png")       50  50  0.86 $true
Save-CenteredPng (Join-Path $assetsDir "Square44x44Logo.png") 44  44  0.88 $true
Save-CenteredPng (Join-Path $assetsDir "Square150x150Logo.png") 150 150 0.62 $true
Save-CenteredPng (Join-Path $assetsDir "Wide310x150Logo.png") 310 150 0.62 $true
Save-CenteredPng (Join-Path $assetsDir "SplashScreen.png")    620 300 0.45 $false

$srcImg.Dispose()
$ms.Dispose()

Write-Host "=== 3. Staging & packing MSIX ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("AgentsUsage_MSIX_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $stage | Out-Null

try {
    Copy-Item $exe (Join-Path $stage "Agents.exe") -Force
    Copy-Item (Join-Path $root "skills") (Join-Path $stage "skills") -Recurse -Force
    Copy-Item $assetsDir (Join-Path $stage "Assets") -Recurse -Force

    # Sync ONLY the Identity Version attribute (not MinVersion/MaxVersionTested)
    $manifestContent = Get-Content -Path $manifestPath -Raw -Encoding UTF8
    $manifestContent = [regex]::Replace($manifestContent, '(?<=<Identity\b[^>]*\s)Version="[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+"', ('Version="' + $Version + '"'))
    [System.IO.File]::WriteAllText((Join-Path $stage "AppxManifest.xml"), $manifestContent, (New-Object System.Text.UTF8Encoding($false)))

    $msixOut = Join-Path $dist "AgentsUsage-$Version.msix"
    & $makeappx pack /d $stage /p $msixOut /o /v
    if ($LASTEXITCODE -ne 0) {
        throw "makeappx.exe failed with exit code $LASTEXITCODE"
    }

    $sizeKb = [math]::Round((Get-Item $msixOut).Length / 1024, 1)
    $hash = (Get-FileHash $msixOut -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "=== Done ===" -ForegroundColor Green
    Write-Host "  Package: $msixOut ($sizeKb KB)"
    Write-Host "  SHA256:  $hash"
    Write-Host "  Note: Upload unsigned to Microsoft Partner Center - Microsoft signs it automatically."
} finally {
    if (Test-Path $stage) {
        Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
    }
}
