# DEVELOPER TOOL. Checks a language pack (checksums, format version, completeness) and writes the coverage report.
#   .\Validate-Localization.ps1 -Pack <pack folder> [-Report <folder>]
param(
    [Parameter(Mandatory = $true)][string]$Pack,
    [string]$Report = (Join-Path ([IO.Path]::GetTempPath()) 'exilecore-coverage')
)
$ErrorActionPreference = 'Stop'
$bin = Join-Path ([IO.Path]::GetTempPath()) ('exilecore-pack-tool-' + [Guid]::NewGuid().ToString('N'))
try {
    dotnet build (Join-Path $PSScriptRoot 'ExileCore.LanguagePack') -c Release -o $bin --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The language pack tool did not build.' }
    $dll = Join-Path $bin 'ExileDock.LanguagePack.dll'
    dotnet $dll validate $Pack
    if ($LASTEXITCODE -ne 0) { throw 'The pack did not pass validation.' }
    New-Item -ItemType Directory -Path $Report -Force | Out-Null
    dotnet $dll coverage $Pack $Report
}
finally { Remove-Item -LiteralPath $bin -Recurse -Force -ErrorAction SilentlyContinue }
