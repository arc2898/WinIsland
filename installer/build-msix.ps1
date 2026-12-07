<#
.SYNOPSIS
    Packs WinIsland as an MSIX. The package is self-contained, so it runs without a separate .NET install.
    Needs Windows, the .NET 8 SDK and the Windows 10/11 SDK (for makeappx.exe and signtool.exe).

.EXAMPLE
    ./installer/build-msix.ps1                 # unsigned package: artifacts/WinIsland.msix
.EXAMPLE
    ./installer/build-msix.ps1 -Sign           # also creates a self-signed test certificate and signs with it
.EXAMPLE
    ./installer/build-msix.ps1 -PfxPath my.pfx -PfxPassword secret -Publisher "CN=My Company"
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0.0',
    [string]$Publisher = 'CN=ARC',
    [switch]$Sign,
    [string]$PfxPath,
    [string]$PfxPassword
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Step([string]$text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Find-SdkTool([string]$name) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $tool = Get-ChildItem $kits -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName | Select-Object -Last 1
    if (-not $tool) { throw "$name not found. Install the Windows 10/11 SDK (the 'Windows SDK Signing Tools for Desktop Apps' and 'MSIX Packaging' components)." }
    $tool.FullName
}

$layout = Join-Path $root 'artifacts/msix-layout'
$msix = Join-Path $root 'artifacts/WinIsland.msix'

Step 'Publish (self-contained, win-x64)'
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
dotnet publish WinIsland.App -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $layout
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Step 'Manifest and assets'
$assets = Join-Path $layout 'Assets'
New-Item $assets -ItemType Directory -Force | Out-Null
foreach ($png in 'StoreLogo.png', 'Square44x44Logo.png', 'Square150x150Logo.png') {
    Copy-Item (Join-Path $PSScriptRoot "Assets/$png") $assets
}
(Get-Content (Join-Path $PSScriptRoot 'AppxManifest.template.xml') -Raw).
    Replace('{{VERSION}}', $Version).Replace('{{PUBLISHER}}', $Publisher) |
    Set-Content (Join-Path $layout 'AppxManifest.xml') -Encoding UTF8

Step 'Pack'
& (Find-SdkTool 'makeappx.exe') pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw 'makeappx failed' }

if ($Sign -or $PfxPath) {
    Step 'Sign'
    $cer = $null
    if (-not $PfxPath) {
        $PfxPassword = 'winisland'
        $PfxPath = Join-Path $root 'artifacts/WinIsland-test.pfx'
        $cer = Join-Path $root 'artifacts/WinIsland-test.cer'
        $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature `
            -FriendlyName 'WinIsland test certificate' -CertStoreLocation 'Cert:\CurrentUser\My' `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
        Export-PfxCertificate -Cert $cert -FilePath $PfxPath -Password (ConvertTo-SecureString $PfxPassword -Force -AsPlainText) | Out-Null
        Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    }
    & (Find-SdkTool 'signtool.exe') sign /fd SHA256 /f $PfxPath /p $PfxPassword $msix
    if ($LASTEXITCODE -ne 0) { throw 'signtool failed' }

    if ($cer) {
        Write-Host "`nTo install the test package, trust its certificate once (elevated PowerShell), then open the .msix:" -ForegroundColor Yellow
        Write-Host "  Import-Certificate -FilePath '$cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
    }
}

Write-Host "`npackage: $msix" -ForegroundColor Green
