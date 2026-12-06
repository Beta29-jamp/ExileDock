# DEVELOPER TOOL. Packs a validated language pack into a signed archive that the program installs from the update centre
# (Updates -> Russian localization -> Install pack from file). A pack that is not cleared can only go to the developer channel.
#   .\Publish-LanguagePack.ps1 -Pack <folder> -PrivateKey <publisher-private.pem> -OutDir <folder> -Version 3.0.0 [-Channel developer|beta|stable]
param(
    [Parameter(Mandatory = $true)][string]$Pack,
    [Parameter(Mandatory = $true)][string]$PrivateKey,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$PublicKey,
    [ValidateSet('developer', 'beta', 'stable')][string]$Channel = 'developer'
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$tools = Join-Path $root 'tools\release\ExileCore.ReleaseTools'
dotnet build $tools -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The release tools did not build.' }
$tool = Join-Path $tools 'bin\Release\net10.0\ExileDock.ReleaseTools.dll'
$manifest = Get-Content -LiteralPath (Join-Path $Pack 'manifest.json') -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$archive = Join-Path $OutDir ('language-pack-ru-RU-' + $manifest.contentVersion + '.zip')
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
Compress-Archive -Path (Join-Path $Pack '*.json') -DestinationPath $archive -CompressionLevel Optimal
$toolArgs = @('pack-manifest', $archive, $Pack, "$archive.manifest.json", '--version', $Version, '--channel', $Channel)
if ($PublicKey) { $toolArgs += @('--key', $PublicKey) }
dotnet $tool @toolArgs
if ($LASTEXITCODE -ne 0) { throw 'The manifest was not created.' }
dotnet $tool sign "$archive.manifest.json" $PrivateKey "$archive.manifest.sig"
if ($LASTEXITCODE -ne 0) { throw 'The manifest was not signed.' }
Write-Host "Published: $archive" -ForegroundColor Green
