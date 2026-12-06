param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$RuntimeManifest
)
$ErrorActionPreference='Stop'
$Archive=(Resolve-Path -LiteralPath $Archive).Path
$RuntimeManifest=(Resolve-Path -LiteralPath $RuntimeManifest).Path
$staging=[IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $staging) { throw 'Choose a fresh release verification directory.' }
$null=New-Item -ItemType Directory -Path $staging
$expanded=Join-Path $staging 'expanded'
Expand-Archive -LiteralPath $Archive -DestinationPath $expanded
$required=@('ExileDock.exe','D3DCompiler_47_cor3.dll','wpfgfx_cor3.dll','libSkiaSharp.dll',
    'vendor/pob2/runtime/luajit.exe','vendor/pob2/runtime/lua51.dll','vendor/pob2/driver.lua',
    'vendor/pob2/calcs.lua','vendor/pob2/optimizer.lua','vendor/pob2/src/Modules/Calcs.lua',
    'vendor/pob2/src/Modules/ConfigOptions.lua','hub/site/tree','hub/site/craft-rules-v1.json','docs/smart-craft.md','docs/runtime-updates.md')
foreach ($relative in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $expanded $relative))) { throw "Missing package entry $relative." }
}
$tree=@(Get-ChildItem -LiteralPath (Join-Path $expanded 'hub/site/tree') -Recurse -File)
if (!$tree.Count) { throw 'Passive tree assets were not packaged.' }
$runtime=Join-Path $expanded 'vendor/pob2'
$packageRuntime=Join-Path $staging 'Runtime-Manifest.json'
& (Join-Path $PSScriptRoot 'runtime-integrity.ps1') -Runtime $runtime -Output $packageRuntime -Baseline $RuntimeManifest
$exe=Get-Item -LiteralPath (Join-Path $expanded 'ExileDock.exe')
$version=$exe.VersionInfo.ProductVersion
if ($version -notmatch '^(?<App>[^+]+)\+(?<Commit>[a-f0-9]{40})$') { throw "Missing build version or full commit: $version" }
$app=$Matches.App
$commit=$Matches.Commit
$checkout=Join-Path $PSScriptRoot '../..'
if (Test-Path -LiteralPath (Join-Path $checkout '.git')) {
    $expected=(& git -C $checkout rev-parse HEAD).Trim()
    if ($commit -cne $expected) { throw "Package commit $commit differs from checkout $expected." }
}
$prior=$env:EXILECORE_DATA_HOME
$env:EXILECORE_DATA_HOME=Join-Path $staging 'isolated-profile'
$watch=[Diagnostics.Stopwatch]::StartNew()
$run=Start-Process -FilePath $exe.FullName -WorkingDirectory $expanded -WindowStyle Hidden -PassThru
try {
    $deadline=(Get-Date).AddSeconds(25)
    do { Start-Sleep -Milliseconds 100; $run.Refresh() }
    until (($run.MainWindowHandle -ne 0 -and $run.Responding) -or $run.HasExited -or (Get-Date) -gt $deadline)
    if ($run.HasExited -or $run.MainWindowHandle -eq 0 -or !$run.Responding) { throw 'Packaged ExileDock did not open a responsive window.' }
    $startup=$watch.Elapsed.TotalMilliseconds
    $buildUtc=(Get-Item -LiteralPath $Archive).LastWriteTimeUtc.ToString('o')
    "Package window responsive after $([Math]::Round($startup)) ms."
} finally {
    $env:EXILECORE_DATA_HOME=$prior
    if (!$run.HasExited -and (!$run.CloseMainWindow() -or !$run.WaitForExit(4500))) {
        Stop-Process -Id $run.Id
        $null=$run.WaitForExit(5000)
    }
    $run.Dispose()
}
$files=foreach($file in Get-ChildItem -LiteralPath $expanded -File -Recurse | Sort-Object FullName) {
    [pscustomobject]@{ Path=$file.FullName.Substring($expanded.Length+1).Replace('\','/'); Bytes=$file.Length
        SHA256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
}
$meta=[ordered]@{ ApplicationVersion=$app; GitCommit=$commit; Configuration='Release'; Architecture='win-x64';
    Runtime='0.23.1'; RuntimeManifestSHA256=(Get-FileHash -LiteralPath $packageRuntime -Algorithm SHA256).Hash;
    ArchiveSHA256=(Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash; ArchiveDateUtc=$buildUtc;
    StartupToResponsiveWindowMs=$startup; Files=$files }
$meta | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $staging 'Build-Manifest.json') -Encoding utf8
"Verified $(@($files).Count) files in Release archive."
