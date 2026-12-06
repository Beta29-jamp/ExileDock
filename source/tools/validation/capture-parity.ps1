param(
    [Parameter(Mandatory)][string]$Runtime, [string]$Desktop, [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$FixtureRoot, [string]$Fixture, [Parameter(Mandatory)][string]$TestDll,
    [switch]$GoldenOnly
)
$ErrorActionPreference='Stop'
if (!$Desktop -and !$GoldenOnly) { throw 'Provide portable PoB2 0.23.1 Desktop or explicitly select -GoldenOnly.' }
$Output=[IO.Path]::GetFullPath($Output)
$files=@(Get-ChildItem -LiteralPath $FixtureRoot -File -Filter '*.xml' | Sort-Object Name |
    Where-Object { !$Fixture -or $_.BaseName -ceq $Fixture })
if (!$files.Count) { throw "No fixture matches $Fixture." }
$probe=Join-Path $PSScriptRoot 'reference.lua'
function New-Batch([string]$mode) {
    $folder=Join-Path $Output $mode
    $null=New-Item -ItemType Directory -Path $folder -Force
    $batch=Join-Path $Output "$mode.tsv"
    $lines=foreach ($file in $files) { $file.FullName + [char]9 + (Join-Path $folder ($file.BaseName + '.json')) }
    [IO.File]::WriteAllLines($batch,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    return $batch
}
if (!$GoldenOnly) {
    $batch=New-Batch desktop
    $verified=Select-Xml -LiteralPath (Join-Path $Desktop 'manifest.xml') -XPath '/PoBVersion/Version'
    if ($verified.Node.number -ne '0.23.1') { throw 'Expected portable PoB2 Desktop 0.23.1.' }
    $clone=Join-Path $Output 'reference-desktop'
    $null=New-Item -ItemType Directory -Path $clone
    robocopy $Desktop $clone /E /XD Builds /XF imgui.ini /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'Could not stage the Desktop reference.' }
    Copy-Item -LiteralPath $probe -Destination (Join-Path $clone 'exilecore-reference.lua')
    Copy-Item -LiteralPath $batch -Destination (Join-Path $clone 'exilecore-cases.tsv')
    $launcher=Join-Path $clone 'Launch.lua'
    if ([IO.File]::ReadAllText($launcher) -match '(?m)^(STAGE11_DESKTOP_CASES|OPTIMIZER_DESKTOP_CASES|CALCS_DESKTOP_CASES)') {
        throw 'Use a clean portable PoB2 reference without earlier validation hooks.'
    }
    $patch=@('',"STAGE11_DESKTOP_CASES = 'exilecore-cases.tsv'","dofile('exilecore-reference.lua')",'') -join [Environment]::NewLine
    [IO.File]::AppendAllText($launcher,$patch,[Text.UTF8Encoding]::new($false))
    $exe=@(Get-ChildItem -LiteralPath $clone -File -Filter '*Building-PoE2.exe')
    if ($exe.Count -ne 1) { throw 'Expected exactly one PoB2 Desktop executable.' }
    $process=Start-Process -FilePath $exe[0].FullName -WorkingDirectory $clone -WindowStyle Hidden -PassThru
    try {
        $deadline=(Get-Date).AddMinutes(3)
        do {
            Start-Sleep -Milliseconds 350
            $complete=@(Get-ChildItem -LiteralPath (Join-Path $Output 'desktop') -File -Filter '*.json' |
                Where-Object { $_.Length -gt 10 }).Count
        } until ($complete -eq $files.Count -or $process.HasExited -or (Get-Date) -gt $deadline)
        if ($complete -ne $files.Count) { throw "PoB2 Desktop returned $complete of $($files.Count) records." }
    } finally {
        if (!$process.HasExited) { Stop-Process -Id $process.Id; $null=$process.WaitForExit(5000) }
        $process.Dispose()
    }
}
$batch=New-Batch direct
$prior=@{ POB_RUNTIME_DIR=$env:POB_RUNTIME_DIR; LUA_PATH=$env:LUA_PATH; LUA_CPATH=$env:LUA_CPATH; CI=$env:CI }
$env:POB_RUNTIME_DIR=Join-Path $Runtime 'runtime'
$env:LUA_PATH='../runtime/lua/?.lua;../runtime/lua/?/init.lua;./?.lua'
$env:LUA_CPATH='../runtime/?.dll;../runtime/lua/?.dll'
$env:CI=$null
Push-Location (Join-Path $Runtime 'src')
try {
    & (Join-Path $env:POB_RUNTIME_DIR 'luajit.exe') -joff $probe $batch | Out-File (Join-Path $Output 'direct.log') -Encoding utf8
    if ($LASTEXITCODE) { throw "Direct LuaJIT failed (exit $LASTEXITCODE)." }
} finally {
    Pop-Location
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name]) }
}
$batch=New-Batch subject
& dotnet $TestDll --parity-subject $Runtime $batch
if ($LASTEXITCODE) { Write-Warning 'Subject had failures. The comparison report will classify affected fixtures.' }
