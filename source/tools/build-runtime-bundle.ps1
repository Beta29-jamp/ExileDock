param(
    [Parameter(Mandatory)][string]$Output,
    [string]$Runtime,
    [string]$Signature
)
$ErrorActionPreference = 'Stop'
$here = Split-Path $PSScriptRoot -Parent
if (!$Runtime) { $Runtime = Join-Path $here 'vendor/pob2' }
$Runtime = (Resolve-Path -LiteralPath $Runtime).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Choose a fresh archive path.' }
$commit = (Get-Content -LiteralPath (Join-Path $Runtime 'PoB2-COMMIT.txt') -Raw).Trim()
if ($commit -cne '7d6f530cbdab20389ff8bc6ba97a37ac27f74e41') { throw 'This integration matrix requires the pinned PoB2 revision.' }
$audit = Join-Path (Split-Path $Output -Parent) 'Runtime-Bundle-Audit.json'
& (Join-Path $PSScriptRoot 'validation/runtime-integrity.ps1') -Runtime $Runtime -Output $audit -Baseline (Join-Path $here 'tests/Fixtures/ExpectedResults/runtime-lock.json')
$all = Get-ChildItem -LiteralPath $Runtime -File -Recurse | Sort-Object FullName
$files = @($all | ForEach-Object {
    [ordered]@{Path=$_.FullName.Substring($Runtime.Length+1).Replace('\','/');Bytes=$_.Length;Sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
})
$manifest = [ordered]@{
    Schema=1;Runtime='0.23.1';Source='https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2'
    SourceCommit=$commit;LuaJit='LuaJIT 2.1.1793275035';Platform='win-x64';Adapter='exilelens-pob2-v3'
    Tree='0_5';CraftData='0.5.5.10';CraftSchema=1;Channel='Stable';Licenses=@('PoB2-LICENSE.md','LuaJIT-COPYRIGHT.txt');Files=$files
}
$manifestPath = Join-Path (Split-Path $Output -Parent) 'Runtime-Version-Manifest.json'
[IO.File]::WriteAllText($manifestPath,($manifest | ConvertTo-Json -Depth 7 -Compress),[Text.UTF8Encoding]::new($false))
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($Output,[IO.Compression.ZipArchiveMode]::Create)
try {
    $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$manifestPath,'runtime-manifest.json')
    if ($Signature) {
        $sig = (Resolve-Path -LiteralPath $Signature).Path
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$sig,'runtime-manifest.sig')
    }
    foreach ($file in $files) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $Runtime $file.Path),$file.Path)
    }
} finally { $zip.Dispose() }
Get-FileHash -LiteralPath $manifestPath,$Output
