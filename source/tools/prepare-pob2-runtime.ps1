param(
    [Parameter(Mandatory)][string]$PoB2Source,
    [Parameter(Mandatory)][string]$LuaJitDirectory,
    [string]$Destination
)
$ErrorActionPreference = 'Stop'
if (!$Destination) { $Destination = Join-Path $PSScriptRoot '..\vendor\pob2' }
$commit = '7d6f530cbdab20389ff8bc6ba97a37ac27f74e41'
$source = (Resolve-Path -LiteralPath $PoB2Source).Path
$head = (Get-Content -LiteralPath (Join-Path $source '.git\HEAD') -Raw).Trim()
if ($head -ne $commit) {
    $actual = (& git -C $source rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $actual -ne $commit) { throw "PoB2 must be checked out at $commit" }
}
$lua = (Resolve-Path -LiteralPath $LuaJitDirectory).Path
$null = New-Item -ItemType Directory -Path $Destination -Force
$target = (Resolve-Path -LiteralPath $Destination).Path
$sourceTarget = Join-Path $target 'src'
$runtime = Join-Path $target 'runtime'
robocopy (Join-Path $source 'src') $sourceTarget /E /XD Export /XF '*.zst' '*.png' '*.jpg' /NFL /NDL /NJH /NJS /NP
if ($LASTEXITCODE -ge 8) { throw 'Copying PoB2 code and calculation data failed.' }
$null = New-Item -ItemType Directory -Path $runtime -Force
Copy-Item -LiteralPath (Join-Path $source 'runtime\lua') -Destination $runtime -Recurse -Force
foreach ($name in @('lua-utf8.dll','msvcr100.dll','vcruntime140.dll','vcruntime140_1.dll','msvcp140.dll','socket.dll')) {
    Copy-Item -LiteralPath (Join-Path $source "runtime\$name") -Destination $runtime -Force
}
foreach ($name in @('luajit.exe','lua51.dll')) {
    Copy-Item -LiteralPath (Join-Path $lua $name) -Destination $runtime -Force
}
foreach ($file in Get-ChildItem -LiteralPath $target -Filter '*.lua' -Recurse -File) {
    $data = [IO.File]::ReadAllText($file.FullName)
    if ($data.StartsWith('#@', [StringComparison]::Ordinal)) {
        # The SimpleGraphic loader interprets this header. LuaJIT expects a Lua comment.
        [IO.File]::WriteAllText($file.FullName, '-- ' + $data, [Text.UTF8Encoding]::new($false))
    }
}
Copy-Item -LiteralPath (Join-Path $source 'LICENSE.md') -Destination (Join-Path $target 'PoB2-LICENSE.md') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'pob2\LuaJIT-COPYRIGHT.txt'),(Join-Path $PSScriptRoot 'pob2\driver.lua'),(Join-Path $PSScriptRoot 'pob2\calcs.lua'),(Join-Path $PSScriptRoot 'pob2\optimizer.lua') -Destination $target -Force
Set-Content -LiteralPath (Join-Path $target 'PoB2-COMMIT.txt') -Value $commit -Encoding ASCII
exit 0
