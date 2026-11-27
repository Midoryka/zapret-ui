param(
    [string]$VenvPath = "",
    [switch]$Force = $false
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$RootDir = Split-Path -Parent $PSScriptRoot
$OutBin = Join-Path $RootDir "bin\tg-ws-proxy.exe"
$EntryPy = Join-Path $RootDir "tg-ws-proxy\run_proxy.py"

if ((Test-Path $OutBin) -and -not $Force) {
    Write-Host "[tg-ws-proxy] Binary already exists at $OutBin (use -Force to rebuild)." -ForegroundColor Gray
    exit 0
}

if (-not (Test-Path $EntryPy)) {
    throw "Entry script not found: $EntryPy"
}

if ([string]::IsNullOrWhiteSpace($VenvPath)) {
    $VenvPath = Join-Path (Split-Path -Parent $RootDir) ".venv-tgproxy"
}

$PythonExe = Join-Path $VenvPath "Scripts\python.exe"
if (-not (Test-Path $PythonExe)) {
    $PythonExe = (Get-Command python -ErrorAction SilentlyContinue | Select-Object -First 1).Source
}
if (-not $PythonExe) {
    throw "Python executable not found to build tg-ws-proxy.exe"
}

$BuildTmp = Join-Path (Split-Path -Parent $RootDir) ".build-tgproxy"
if (Test-Path $BuildTmp) { Remove-Item $BuildTmp -Recurse -Force }
New-Item -ItemType Directory -Path $BuildTmp -Force | Out-Null

Write-Host "[tg-ws-proxy] Building standalone bin\tg-ws-proxy.exe using $PythonExe..." -ForegroundColor Cyan

& $PythonExe -m PyInstaller `
    --noconfirm `
    --clean `
    --onefile `
    --console `
    --name tg-ws-proxy `
    --distpath (Join-Path $RootDir "bin") `
    --workpath (Join-Path $BuildTmp "work") `
    --specpath $BuildTmp `
    --paths (Join-Path $RootDir "tg-ws-proxy") `
    --hidden-import h2 `
    --collect-submodules proxy `
    --collect-submodules httpx `
    --collect-submodules h2 `
    --collect-submodules certifi `
    --collect-submodules cryptography `
    $EntryPy

if ($LASTEXITCODE -ne 0) {
    throw "PyInstaller build for tg-ws-proxy.exe failed."
}

Remove-Item $BuildTmp -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "[tg-ws-proxy] Built: $OutBin" -ForegroundColor Green
