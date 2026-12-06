# Builds a Russian language pack from the installed Path of Exile 2 client (read-only) without the application.
#   .\build_language_pack.ps1 -Tools <folder with pyooz and dat-schema> [-Game <PoE2 folder>] [-Output <pack folder>]
param(
    [Parameter(Mandatory = $true)][string]$Tools,
    [string]$Game,
    [string]$Output = (Join-Path $env:LOCALAPPDATA 'ExileDock\localization\ru-RU'),
    [string]$Python = 'py'
)
$ErrorActionPreference = 'Stop'
if (-not $Game) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steam) {
        $libraries = @($steam)
        $list = Join-Path $steam 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $list) {
            $libraries += Select-String -LiteralPath $list -Pattern '"path"\s+"([^"]+)"' | ForEach-Object { $_.Matches[0].Groups[1].Value -replace '\\\\', '\' }
        }
        $Game = $libraries | ForEach-Object { Join-Path $_ 'steamapps\common\Path of Exile 2' } |
            Where-Object { Test-Path -LiteralPath (Join-Path $_ 'Bundles2\_.index.bin') } | Select-Object -First 1
    }
}
if (-not $Game -or -not (Test-Path -LiteralPath (Join-Path $Game 'Bundles2\_.index.bin'))) { throw 'Path of Exile 2 was not found; pass -Game.' }
$ooz = Join-Path $Tools 'pyooz'
$schema = Join-Path $Tools 'dat-schema\schema.min.json'
if (-not (Test-Path -LiteralPath $ooz) -or -not (Test-Path -LiteralPath $schema)) { throw "The tools folder needs pyooz\ and dat-schema\schema.min.json: $Tools" }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$work = Join-Path ([IO.Path]::GetTempPath()) ('exilecore-pack-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $tool = Join-Path $PSScriptRoot 'ExileCore.LanguagePack'
    $bin = Join-Path $work 'tool'
    dotnet build $tool -c Release -o $bin --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The language pack tool did not build.' }
    $dll = Join-Path $bin 'ExileDock.LanguagePack.dll'
    dotnet $dll request (Join-Path $work 'request.json')
    & $Python -I (Join-Path $PSScriptRoot 'extract_game_files.py') --game $Game --ooz $ooz --request (Join-Path $work 'request.json') --out (Join-Path $work 'extraction')
    if ($LASTEXITCODE -ne 0) { throw 'The extraction failed.' }
    dotnet $dll build (Join-Path $work 'extraction') $schema $Output 0_5
    if ($LASTEXITCODE -ne 0) { throw 'The pack was not built.' }
    Write-Host "Language pack: $Output" -ForegroundColor Green
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
