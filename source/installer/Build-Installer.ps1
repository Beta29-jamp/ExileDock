# Builds ExileDock-Setup-x64.exe from a published package folder (build.ps1 output, dist\ExileDock).
#   .\Build-Installer.ps1 -Package <dist\ExileDock> -Output <folder> [-Version 3.0.0] [-InnoSetup <folder with ISCC.exe>]
param(
    [Parameter(Mandatory = $true)][string]$Package,
    [Parameter(Mandatory = $true)][string]$Output,
    [string]$Version,
    [string]$InnoSetup = $env:INNO_SETUP
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$iscc = if ($InnoSetup) { Join-Path $InnoSetup 'ISCC.exe' } else { (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $iscc -or -not (Test-Path -LiteralPath $iscc)) { throw 'ISCC.exe (Inno Setup 6) was not found: pass -InnoSetup or set INNO_SETUP.' }
if (-not $Version) { $Version = (Get-Item (Join-Path $Package 'ExileDock.exe')).VersionInfo.ProductVersion.Split('+')[0] }
New-Item -ItemType Directory -Path $Output -Force | Out-Null
& $iscc "/DAppVersion=$Version" "/DSourceDir=$((Resolve-Path $Package).Path)" "/DOutputDir=$((Resolve-Path $Output).Path)" (Join-Path $PSScriptRoot 'ExileDock.iss')
if ($LASTEXITCODE -ne 0) { throw 'The installer was not built.' }
$setup = Join-Path $Output 'ExileDock-Setup-x64.exe'
Write-Host ("{0}  {1:N1} MB  SHA-256 {2}" -f $setup, ((Get-Item $setup).Length / 1MB), (Get-FileHash $setup -Algorithm SHA256).Hash) -ForegroundColor Green
