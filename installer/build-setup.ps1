<#
.SYNOPSIS
    Builds artifacts\WinIsland-Setup-<version>.exe: a per-user installer with an uninstaller (see installer\WinIsland.iss).
    Run it on Windows with the .NET 8 SDK and Inno Setup 6.3 or newer installed (winget install JRSoftware.InnoSetup).

.EXAMPLE
    ./installer/build-setup.ps1                        # self-contained: the installed app needs no separate .NET install
.EXAMPLE
    ./installer/build-setup.ps1 -FrameworkDependent    # a much smaller installer; the PC needs the .NET 8 Desktop Runtime
.EXAMPLE
    ./installer/build-setup.ps1 -SkipPublish           # package the artifacts\setup-payload left by the last run
.EXAMPLE
    ./installer/build-setup.ps1 -Iscc 'D:\Tools\Inno Setup 6\ISCC.exe'
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$FrameworkDependent,
    [switch]$SkipPublish,
    [string]$Iscc
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Step([string]$text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

function Find-Iscc([string]$given) {
    if ($given) {
        if (-not (Test-Path $given)) { throw "ISCC.exe was not found at '$given'." }
        return (Resolve-Path $given).Path
    }

    $onPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }

    # Where Inno Setup puts itself: for all users (the usual), or for one user (setup run with /CURRENTUSER).
    $roots = @()
    if (${env:ProgramFiles(x86)}) { $roots += ${env:ProgramFiles(x86)} }
    if ($env:ProgramFiles) { $roots += $env:ProgramFiles }
    if ($env:LOCALAPPDATA) { $roots += (Join-Path $env:LOCALAPPDATA 'Programs') }
    foreach ($dir in $roots) {
        $candidate = Join-Path $dir 'Inno Setup 6\ISCC.exe'
        if (Test-Path $candidate) { return $candidate }
    }

    throw ("ISCC.exe (the Inno Setup compiler, version 6.3 or newer) was not found. " +
           "Install it with 'winget install JRSoftware.InnoSetup' or from https://jrsoftware.org/isdl.php, " +
           "or pass its location with -Iscc.")
}

# The version comes from Directory.Build.props, the same place the app's own version comes from.
$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)
$version = [string]($props.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if ($version -notmatch '^\d+(\.\d+){1,3}$') {
    throw "Directory.Build.props has no usable <Version> (found '$version'); expected something like 1.0.0."
}
$parts = $version.Split('.')
while ($parts.Count -lt 4) { $parts += '0' }
$version4 = $parts -join '.'

$payload = [System.IO.Path]::GetFullPath((Join-Path $root 'artifacts/setup-payload'))
$outDir = [System.IO.Path]::GetFullPath((Join-Path $root 'artifacts'))

if (-not $SkipPublish) {
    $kind = 'self-contained, the installed app needs no .NET install'
    $selfContained = 'true'
    if ($FrameworkDependent) {
        $kind = 'framework-dependent, the PC needs the .NET 8 Desktop Runtime'
        $selfContained = 'false'
    }
    Step "Publish win-x64 ($kind)"
    if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
    dotnet publish WinIsland.App -c $Configuration -r win-x64 --self-contained $selfContained -o $payload
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
}

if (-not (Test-Path (Join-Path $payload 'WinIsland.exe'))) {
    throw "There is no published WinIsland.exe in '$payload'. Run this script without -SkipPublish."
}

Step "Build the installer (version $version)"
$compiler = Find-Iscc $Iscc
New-Item $outDir -ItemType Directory -Force | Out-Null
& $compiler "/DAppVersion=$version" "/DAppVersion4=$version4" "/DSourceDir=$payload" "/O$outDir" (Join-Path $PSScriptRoot 'WinIsland.iss')
if ($LASTEXITCODE -ne 0) {
    throw ("Inno Setup failed with exit code $LASTEXITCODE. If the message above says an architecture identifier " +
           "such as 'x64compatible' is unknown, the installed Inno Setup is older than 6.3: update it.")
}

$setup = Join-Path $outDir "WinIsland-Setup-$version.exe"
if (-not (Test-Path $setup)) { throw "Inno Setup reported success but '$setup' does not exist." }

$sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
$sha = (Get-FileHash $setup -Algorithm SHA256).Hash
Write-Host "`nInstaller: $setup ($sizeMb MB)" -ForegroundColor Green
Write-Host "SHA-256:   $sha"
