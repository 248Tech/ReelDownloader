<#
.SYNOPSIS
    Builds ReelDownloader.exe - a self-contained single-file Windows executable.

.DESCRIPTION
    Requires the .NET 8 SDK. If not installed, the script prints the download URL.
    Output lands in the dist\ folder next to this script.

.EXAMPLE
    .\build.ps1          # self-contained (~63 MB, runs anywhere)
    .\build.ps1 -Lite    # framework-dependent (~270 KB, needs the .NET 8 Desktop Runtime)
    .\build.ps1 -Debug
#>
param([switch]$Debug, [switch]$Lite)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# --- Check .NET SDK -----------------------------------------------------------
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    Write-Host ""
    Write-Host "[ERROR] .NET SDK not found on PATH." -ForegroundColor Red
    Write-Host "        Download .NET 8 SDK from:"   -ForegroundColor Yellow
    Write-Host "        https://dotnet.microsoft.com/download/dotnet/8.0" -ForegroundColor Cyan
    Write-Host ""
    exit 1
}

$sdkVersion = (dotnet --version 2>&1).ToString()
Write-Host "[INFO]  .NET SDK $sdkVersion" -ForegroundColor Cyan

if ($sdkVersion -notmatch '^[89]\.') {
    Write-Host "[WARN]  .NET 8+ recommended (detected $sdkVersion)." -ForegroundColor Yellow
}

# --- Build --------------------------------------------------------------------
$config  = if ($Debug) { "Debug" } else { "Release" }
$distDir = Join-Path $ScriptDir "dist"
$project = Join-Path $ScriptDir "src\ReelDownloader.csproj"

Write-Host ""
Write-Host "=== Building ReelDownloader ($config) ===" -ForegroundColor Magenta
Write-Host ""

$publishArgs = @(
    "publish", $project,
    "-c", $config,
    "-r", "win-x64",
    "-p:PublishSingleFile=true",
    "-o", $distDir
)
if ($Lite) {
    $publishArgs += @("--self-contained", "false")
} else {
    $publishArgs += @("--self-contained", "true",
                      "-p:EnableCompressionInSingleFile=true",
                      "-p:IncludeNativeLibrariesForSelfExtract=true")
}

& dotnet @publishArgs

if ($LASTEXITCODE -ne 0) {
    Write-Host ""
    Write-Host "[ERROR] Build failed (exit $LASTEXITCODE)." -ForegroundColor Red
    exit 1
}

# --- Report -------------------------------------------------------------------
$exe = Get-Item (Join-Path $distDir "ReelDownloader.exe") -ErrorAction SilentlyContinue
Write-Host ""
if ($exe) {
    $mb = [Math]::Round($exe.Length / 1MB, 1)
    Write-Host "[OK]    dist\ReelDownloader.exe  ($mb MB)" -ForegroundColor Green
    if ($Lite) { Write-Host "        Lite build - requires the .NET 8 Desktop Runtime." -ForegroundColor Gray }
    else       { Write-Host "        Self-contained - drop it anywhere and run." -ForegroundColor Gray }
} else {
    Write-Host "[OK]    Build complete. Check the dist folder." -ForegroundColor Green
}
Write-Host ""
