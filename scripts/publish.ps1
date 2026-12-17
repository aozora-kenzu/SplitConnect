# Publish portable SplitConnect (win-x64 single-file self-contained) + SHA256
# Compatible with PowerShell 5.1 and PowerShell 7+ (ASCII-only)
param(
    [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$slnPath = Join-Path $root "SplitConnect.slnx"
$csprojPath = Join-Path $root "src\SplitConnect.App\SplitConnect.App.csproj"
$outDir = Join-Path $root "dist\win-x64"

Write-Host "============================================="
Write-Host "  SplitConnect Portable Build & Publish (x64)"
Write-Host "============================================="

Write-Host "[1/4] Restoring packages..."
& dotnet restore $slnPath
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore failed with exit code $LASTEXITCODE"
}

if (-not $SkipTests) {
    Write-Host "[2/4] Building Release & running unit tests..."
    & dotnet build $slnPath -c Release --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }

    & dotnet test $slnPath -c Release --no-build --verbosity normal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE"
    }
}
else {
    Write-Host "[2/4] Skipping unit tests as requested."
}

Write-Host "[3/4] Publishing single-file portable executable to dist\win-x64..."
if (Test-Path $outDir) {
    Remove-Item -Path $outDir -Recurse -Force
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

& dotnet publish $csprojPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $outDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Get-ChildItem -Path $outDir -Filter "*.pdb" -ErrorAction SilentlyContinue | Remove-Item -Force

$exePath = Join-Path $outDir "SplitConnect.exe"
if (-not (Test-Path $exePath)) {
    throw "Expected executable not found at $exePath"
}

Write-Host "[4/4] Generating SHA256 checksum..."
$sha256 = [System.Security.Cryptography.SHA256]::Create()
try {
    $stream = [System.IO.File]::OpenRead($exePath)
    try {
        $hashBytes = $sha256.ComputeHash($stream)
    }
    finally {
        $stream.Dispose()
    }
}
finally {
    $sha256.Dispose()
}
$hash = [System.BitConverter]::ToString($hashBytes).Replace("-", "").ToLowerInvariant()
$shaPath = Join-Path $outDir "SplitConnect.exe.sha256"
Set-Content -Path $shaPath -Value "$hash  SplitConnect.exe" -Encoding ASCII

$sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 2)
Write-Host ""
Write-Host "Build & Publish succeeded!"
Write-Host "  Output : $exePath ($sizeMb MB)"
Write-Host "  SHA256 : $hash"
Write-Host "  File   : $shaPath"
