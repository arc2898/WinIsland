<#
.SYNOPSIS
    Builds, tests and publishes WinIsland. Run it on Windows with the .NET 8 SDK installed.

.EXAMPLE
    ./build.ps1                  # build + test + publish to artifacts/WinIsland (needs the .NET 8 Desktop Runtime to run)
.EXAMPLE
    ./build.ps1 -Standalone      # also a self-contained single-file exe that needs no .NET install
.EXAMPLE
    ./build.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$Standalone,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Step([string]$text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Run {
    & $args[0] $args[1..($args.Length - 1)]
    if ($LASTEXITCODE -ne 0) { throw "'$($args -join ' ')' failed with exit code $LASTEXITCODE" }
}

Step 'Restore and build'
Run dotnet build WinIsland.sln -c $Configuration

if (-not $SkipTests) {
    Step 'Tests'
    Run dotnet test WinIsland.Tests -c $Configuration --no-build
}

Step 'Publish: framework-dependent (small; needs the .NET 8 Desktop Runtime)'
$out = Join-Path $PSScriptRoot 'artifacts/WinIsland'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Run dotnet publish WinIsland.App -c $Configuration -r win-x64 --self-contained false -o $out
Compress-Archive -Path "$out/*" -DestinationPath (Join-Path $PSScriptRoot 'artifacts/WinIsland-x64.zip') -Force
Write-Host "exe: $out\WinIsland.exe" -ForegroundColor Green

if ($Standalone) {
    Step 'Publish: self-contained single file (large; runs on a machine without .NET)'
    $out2 = Join-Path $PSScriptRoot 'artifacts/WinIsland-standalone'
    if (Test-Path $out2) { Remove-Item $out2 -Recurse -Force }
    Run dotnet publish WinIsland.App -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $out2
    Write-Host "exe: $out2\WinIsland.exe" -ForegroundColor Green
}
