param(
    [Parameter(Mandatory)][string]$Runtime,
    [Parameter(Mandatory)][string]$Output,
    [string]$Upstream,
    [string]$Baseline
)
$ErrorActionPreference = 'Stop'
$Runtime = (Resolve-Path -LiteralPath $Runtime).Path
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$expectedCommit = '7d6f530cbdab20389ff8bc6ba97a37ac27f74e41'
$commit = (Get-Content -LiteralPath (Join-Path $Runtime 'PoB2-COMMIT.txt') -Raw).Trim()
$version = '0.23.1'
if ($Upstream) {
    $upManifest = Join-Path $Upstream 'manifest.xml'
    $release = Select-Xml -LiteralPath $upManifest -XPath '/PoBVersion/Version'
    if ($release.Node.number -cne $version) { throw "Upstream manifest does not publish $version." }
}
$rows = [Collections.Generic.List[object]]::new()
$rootSource = if ($Upstream) { (Resolve-Path -LiteralPath $Upstream).Path } else { $null }
function Hash($path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant() }
function Record($relative,$actual,$reference,$kind,$result,$reason) {
    $rows.Add([pscustomobject]@{
        RelativePath=$relative; Bytes=if ($actual) { (Get-Item -LiteralPath $actual).Length } else { $null }
        SHA256=if ($actual) { Hash $actual } else { $null }
        UpstreamSHA256=if ($reference) { Hash $reference } else { $null }
        SourceVersion=$version; SourceCommit=$commit; Classification=$kind; Status=$result; Reason=$reason
    })
}
if ($commit -cne $expectedCommit) { throw "PoB2 checkout stamp $commit does not equal $expectedCommit" }
$localLock = @{}
if ($Baseline) { foreach ($row in (Get-Content -LiteralPath $Baseline -Raw | ConvertFrom-Json).Files) { $localLock[$row.RelativePath] = $row } }
$seen = @{}
foreach ($file in Get-ChildItem -LiteralPath $Runtime -Recurse -File | Sort-Object FullName) {
    $relative = $file.FullName.Substring($Runtime.Length + 1).Replace('\','/')
    $seen[$relative] = $true
    $name = $file.Name
    $expected = if ($relative -in @('driver.lua','calcs.lua','optimizer.lua','LuaJIT-COPYRIGHT.txt')) {
        Join-Path $repo "tools/pob2/$relative"
    } elseif ($rootSource -and $relative -notin @('runtime/luajit.exe','runtime/lua51.dll')) {
        if ($relative -eq 'PoB2-LICENSE.md') { Join-Path $rootSource 'LICENSE.md' }
        else { Join-Path $rootSource $relative }
    }
    $reference = if ($expected -and (Test-Path -LiteralPath $expected -PathType Leaf)) { $expected }
    $kind = if ($relative -in @('driver.lua','calcs.lua','optimizer.lua')) { 'Adapter' }
        elseif ($relative -in @('runtime/luajit.exe','runtime/lua51.dll','LuaJIT-COPYRIGHT.txt')) { 'LuaJIT distribution' }
        elseif ($relative -eq 'PoB2-COMMIT.txt') { 'Version stamp' } else { 'Original' }
    $reason = $null
    if ($reference -and (Hash $reference) -eq (Hash $file.FullName)) { $status='PASS' }
    elseif ($reference -and (($kind -in 'Original','Adapter' -and $file.Extension -in '.lua','.md') -or $relative -eq 'LuaJIT-COPYRIGHT.txt')) {
        $left=[IO.File]::ReadAllText($reference).Replace([string][char]13,'')
        $right=[IO.File]::ReadAllText($file.FullName).Replace([string][char]13,'')
        if ($left -ceq $right) { $status='PASS'; $reason='Identical text; line endings/encoding differ.' }
        elseif ($kind -eq 'Original' -and $left.StartsWith('#@') -and ('-- ' + $left) -ceq $right) {
            $status='PASS'; $kind='Modified'; $reason='SimpleGraphic header commented for LuaJIT; Lua body identical.'
        } else { $status='FAIL'; $kind='Modified'; $reason='Unexpected text difference from the pinned reference.' }
    }
    elseif ($reference) { $status='FAIL'; $reason='SHA-256 differs from source.' }
    elseif ($kind -eq 'Version stamp') { $status='PASS'; $reason='Matches the locked commit.' }
    elseif ($localLock.ContainsKey($relative) -and $localLock[$relative].SHA256 -ceq (Hash $file.FullName)) {
        $status='PASS'; $reason='Matches the previously audited runtime manifest.'
        $kind=$localLock[$relative].Classification
    }
    elseif ($kind -eq 'LuaJIT distribution') { $status='WARNING'; $reason='Distribution file fingerprinted; not certified against upstream PoB2 source.' }
    else { $status=if ($rootSource -or $Baseline) {'FAIL'} else {'BLOCKED'}; $reason='No independently pinned comparison file.' }
    Record $relative $file.FullName $reference $kind $status $reason
}
if ($rootSource) {
    $expected = foreach ($file in Get-ChildItem -LiteralPath (Join-Path $rootSource 'src') -File -Recurse) {
        $relative = $file.FullName.Substring($rootSource.Length + 1).Replace('\','/')
        if ($file.Extension -notin '.zst','.png','.jpg' -and !$relative.StartsWith('src/Export/')) { $relative }
    }
    foreach ($relative in $expected) {
        if (!$seen.ContainsKey($relative)) { Record $relative $null (Join-Path $rootSource $relative) 'Original' 'FAIL' 'Missing packaged source or data.' }
    }
}
if ($Baseline) {
    foreach ($relative in $localLock.Keys) {
        if (!$seen.ContainsKey($relative)) { Record $relative $null $null 'Baseline' 'FAIL' 'File present in the pinned manifest is missing.' }
    }
}
$exe = Join-Path $Runtime 'runtime/luajit.exe'
$architecture = 'missing'
$lua = ''
if (Test-Path -LiteralPath $exe) {
    $pe = [IO.File]::ReadAllBytes($exe)
    $machine = [BitConverter]::ToUInt16($pe, [BitConverter]::ToInt32($pe,0x3c) + 4)
    $architecture = switch ($machine) { 34404 {'x64'} 332 {'x86'} default {"0x{0:X4}" -f $machine} }
    $reported = & $exe -e 'print(jit.version); print(jit.arch)'
    $lua = ($reported -join ' ').Trim()
    if ($LASTEXITCODE -ne 0) { throw 'LuaJIT did not report its version.' }
}
if ($architecture -ne 'x64' -or $lua -notmatch ' x64$') {
    Record 'runtime/luajit.exe#architecture' $null $null 'Native architecture' 'FAIL' "PE $architecture, runtime $lua; x64 required."
}
$manifest = [ordered]@{
    Runtime=$version; Commit=$commit; LuaJit=$lua; Architecture=$architecture
    Source='https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2'
    ExcludedUpstreamAssets='The packager excludes src/Export and *.png, *.jpg, *.zst; ExileDock provides the tree renderer assets separately.'
    Files=$rows.ToArray()
}
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Output),($manifest | ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
$rows | Group-Object Status | Select-Object Name,Count | Format-Table -AutoSize
if ($rows.Where({$_.Status -in 'FAIL','BLOCKED'}).Count) { throw "Runtime integrity gate failed. See $Output." }
