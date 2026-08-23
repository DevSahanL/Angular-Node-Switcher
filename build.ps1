# Builds the single-file, self-contained exe and repacks the distribution ZIP.
# Usage:  .\build.ps1

$ErrorActionPreference = 'Stop'
$root    = $PSScriptRoot
$proj    = Join-Path $root 'AngularNodeSwitcher\AngularNodeSwitcher.csproj'
$outDir  = Join-Path $root 'release\AngularNodeSwitcher'
$version = '1.0.0'
$zip     = Join-Path $root "AngularNodeSwitcher-$version-win-x64.zip"

Write-Host 'Testing...' -ForegroundColor Cyan
dotnet run --project (Join-Path $root 'tests\SmokeTest\SmokeTest.csproj') -v q
if ($LASTEXITCODE -ne 0) { throw 'tests failed' }

Write-Host 'Publishing...' -ForegroundColor Cyan
dotnet publish $proj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o $outDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

# Keep only what the user needs.
Get-ChildItem $outDir -Include *.pdb, *.xml -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# The two hand-written files that ship next to the exe.
Copy-Item (Join-Path $root 'dist\README.txt') $outDir -Force
Copy-Item (Join-Path $root 'dist\Create Desktop Shortcut.cmd') $outDir -Force

Write-Host 'Packing...' -ForegroundColor Cyan
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $outDir -DestinationPath $zip -CompressionLevel Optimal

$mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Done: $zip ($mb MB)" -ForegroundColor Green
