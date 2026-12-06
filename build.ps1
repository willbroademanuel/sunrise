<#
.SYNOPSIS
  Builds the Sunrise installer: dist\Sunrise-Setup-<version>.exe

.DESCRIPTION
  1. Renders the icon and installer artwork from vectors (installer\make-art.mjs, needs Node.js).
  2. Publishes Sunrise as a self-contained x64 app, so users don't need .NET installed.
  3. Compiles installer\sunrise.nsi with NSIS (winget install NSIS.NSIS).

.EXAMPLE
  .\build.ps1             # everything
  .\build.ps1 -SkipArt    # reuse the rendered artwork
#>
param(
    [switch]$SkipArt,
    [switch]$SkipPublish
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'Sunrise\Sunrise.csproj'
$publish = Join-Path $root 'artifacts\publish'
$dist = Join-Path $root 'dist'

$version = ([xml](Get-Content $proj)).Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $proj" }
Write-Host "Sunrise $version" -ForegroundColor Yellow

# ---- 1. artwork ---------------------------------------------------------------------------------------------
if (-not $SkipArt) {
    Write-Host "`n[1/3] Rendering icon and installer art" -ForegroundColor Cyan
    Push-Location (Join-Path $root 'installer')
    try {
        if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund; if ($LASTEXITCODE) { throw 'npm install failed' } }
        node make-art.mjs
        if ($LASTEXITCODE) { throw 'make-art.mjs failed' }
    } finally { Pop-Location }
}

# ---- 2. app -------------------------------------------------------------------------------------------------
if (-not $SkipPublish) {
    Write-Host "`n[2/3] Publishing the app (self-contained, win-x64)" -ForegroundColor Cyan
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    & $dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $publish
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }
}

# ---- 3. installer -------------------------------------------------------------------------------------------
Write-Host "`n[3/3] Building the installer" -ForegroundColor Cyan
$candidates = @(
    (Get-Command makensis -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\NSIS\makensis.exe",
    "$env:ProgramFiles\NSIS\makensis.exe"
)
# electron-builder's NSIS works too, if it's on this machine
$eb = Join-Path $env:LOCALAPPDATA 'electron-builder\Cache'
if (Test-Path $eb) { $candidates += Get-ChildItem $eb -Recurse -Filter makensis.exe -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Name -ne 'Bin' } | ForEach-Object FullName }
$makensis = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $makensis) { throw 'NSIS not found. Install it with:  winget install NSIS.NSIS' }

New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist "Sunrise-Setup-$version.exe"
& $makensis /V2 /INPUTCHARSET UTF8 "/DVERSION=$version" "/DPUBLISH_DIR=$publish" "/DOUT_FILE=$out" (Join-Path $root 'installer\sunrise.nsi')
if ($LASTEXITCODE) { throw 'makensis failed' }

$mb = [math]::Round((Get-Item $out).Length / 1MB, 1)
Write-Host "`nDone: $out ($mb MB)" -ForegroundColor Green
