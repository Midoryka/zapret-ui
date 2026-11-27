param(
    [switch]$FrameworkDependent = $false
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$RootDir = Split-Path -Parent $PSScriptRoot
$DistRoot = Join-Path $RootDir "dist\windows"
$PortableDir = Join-Path $DistRoot "ZapretUI-Portable"
$PayloadZip = Join-Path $RootDir "src\ZapretUI.Installer\Payload\payload.zip"

$canAccessAppData = $false
try { if ($env:APPDATA -and (Test-Path $env:APPDATA)) { $canAccessAppData = $true } } catch { $canAccessAppData = $false }
if (-not $canAccessAppData) {
    $env:DOTNET_CLI_HOME = Join-Path (Split-Path -Parent $RootDir) ".dotnet_home"
    $env:APPDATA = Join-Path (Split-Path -Parent $RootDir) ".appdata"
    $env:LOCALAPPDATA = Join-Path (Split-Path -Parent $RootDir) ".localappdata"
}

Write-Host "[1/4] Cleaning output folders..." -ForegroundColor Cyan
if (Test-Path $PortableDir) {
    try {
        Remove-Item $PortableDir -Recurse -Force -ErrorAction Stop
    } catch {
        Write-Warning "Existing ZapretUI-Portable is in use; building to ZapretUI-Portable-0.4.0 instead."
        $PortableDir = Join-Path $DistRoot "ZapretUI-Portable-0.4.0"
        if (Test-Path $PortableDir) { Remove-Item $PortableDir -Recurse -Force }
    }
}
New-Item -ItemType Directory -Path $PortableDir -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path -Parent $PayloadZip) -Force | Out-Null

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "[2/4] Publishing ZapretUI.Desktop (win-x64, self-contained=$selfContained)..." -ForegroundColor Cyan

dotnet publish (Join-Path $RootDir "src\ZapretUI.Desktop\ZapretUI.Desktop.csproj") `
    -c Release `
    -r win-x64 `
    --no-restore `
    -m:1 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $PortableDir

if ($LASTEXITCODE -ne 0) { throw "Publish ZapretUI.Desktop failed." }

Write-Host "[3/4] Copying original zapret core files & tg-ws-proxy into portable bundle..." -ForegroundColor Cyan
foreach ($folder in @("bin", "lists", "utils", ".service", "tg-ws-proxy")) {
    $src = Join-Path $RootDir $folder
    if (Test-Path $src) {
        Copy-Item $src (Join-Path $PortableDir $folder) -Recurse -Force
    }
}
Get-ChildItem -Path (Join-Path $PortableDir "tg-ws-proxy") -Recurse -Directory -Filter "__pycache__" | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $RootDir "*.bat") $PortableDir -Force
Copy-Item (Join-Path $RootDir "LICENSE.txt") $PortableDir -Force
Copy-Item (Join-Path $RootDir "README.md") $PortableDir -Force

# Remove volatile test results from payload if any
$testRes = Join-Path $PortableDir "utils\test results"
if (Test-Path $testRes) { Remove-Item $testRes -Recurse -Force }

Write-Host "[4/4] Packing payload.zip and building ZapretUI-Setup-0.4.0.exe..." -ForegroundColor Cyan
if (Test-Path $PayloadZip) { Remove-Item $PayloadZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($PortableDir, $PayloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

dotnet publish (Join-Path $RootDir "src\ZapretUI.Installer\ZapretUI.Installer.csproj") `
    -c Release `
    -r win-x64 `
    --no-restore `
    -m:1 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $DistRoot

if ($LASTEXITCODE -ne 0) { throw "Publish ZapretUI.Installer failed." }

$SetupOut = Join-Path $DistRoot "ZapretUI-Setup-0.4.0.exe"
$BuiltSetup = Join-Path $DistRoot "ZapretUI-Setup.exe"
if (Test-Path $BuiltSetup) {
    Move-Item $BuiltSetup $SetupOut -Force
}

Write-Host ""
Write-Host "BUILD COMPLETE!" -ForegroundColor Green
Write-Host "  Portable EXE : $(Join-Path $PortableDir 'ZapretUI.exe')" -ForegroundColor Gray
Write-Host "  Setup EXE    : $SetupOut" -ForegroundColor Gray
