param(
    [switch]$Release = $true
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path $root "bin"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = Join-Path $fw "WPF"

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$exe = Join-Path $outDir "Agents.exe"
if (Test-Path $exe) {
    try {
        $fs = [System.IO.File]::Open($exe, 'Open', 'ReadWrite', 'None')
        $fs.Close()
    } catch {
        Write-Warning "Agents.exe is currently running. Building Agents.new.exe — exit Agents from the tray and rename or re-run build.ps1."
        $exe = Join-Path $outDir "Agents.new.exe"
    }
}
$sources = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }

$manifest = Join-Path $root "src\app.manifest"
$ico = Join-Path $root "src\agents.ico"
$args = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/win32manifest:$manifest",
    "/win32icon:$ico",
    "/out:$exe",
    "/r:$fw\System.dll",
    "/r:$fw\System.Core.dll",
    "/r:$fw\System.Drawing.dll",
    "/r:$fw\System.Net.Http.dll",
    "/r:$fw\System.Security.dll",
    "/r:$fw\System.Web.Extensions.dll",
    "/r:$fw\System.Windows.Forms.dll",
    "/r:$fw\System.Xaml.dll",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\WindowsBase.dll"
) + $sources

& $csc @args
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$sizeKb = [math]::Round((Get-Item $exe).Length / 1024, 1)
Write-Host "Built $exe ($sizeKb KB)"
