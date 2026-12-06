# DEVELOPER TOOL. Builds the Russian language pack from an installed Path of Exile 2 client (read-only) and records that the
# pack is NOT cleared for distribution. Needs Python 3, pyooz and dat-schema (see DEVELOPER-TOOLS.md). Users never run this.
#   .\Build-Localization.ps1 -Tools <folder with pyooz and dat-schema> -Output <pack folder> [-Game <PoE2 folder>]
param(
    [Parameter(Mandatory = $true)][string]$Tools,
    [Parameter(Mandatory = $true)][string]$Output,
    [string]$Game,
    [string]$Python = 'py'
)
$ErrorActionPreference = 'Stop'
$arguments = @{ Tools = $Tools; Output = $Output; Python = $Python }
if ($Game) { $arguments.Game = $Game }
& (Join-Path $PSScriptRoot 'build_language_pack.ps1') @arguments
$resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$manifest = Get-Content -LiteralPath (Join-Path $resolved 'manifest.json') -Raw | ConvertFrom-Json
$distribution = [ordered]@{
    language       = 'ru-RU'
    status         = 'internal-only'
    basis          = 'Texts of Grinding Gear Games taken from the installed client. No written permission to redistribute them is on file.'
    reference      = $null
    contentVersion = $manifest.contentVersion
}
$distribution | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $resolved 'distribution.json') -Encoding UTF8
Write-Host "Pack $($manifest.contentVersion) built; distribution status: internal-only." -ForegroundColor Yellow
