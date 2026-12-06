param([string]$Output)

$ErrorActionPreference = 'Stop'
if (!$Output) { $Output = Join-Path $PSScriptRoot '..\dist\tree-benchmark' }
$project = Join-Path $PSScriptRoot '..\tests\ExileCore.Tests\ExileCore.Tests.csproj'
$results = [IO.Path]::GetFullPath($Output)
$testBuild = Join-Path $results 'test-build'
dotnet build $project -c Release -m:1 -o $testBuild
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet (Join-Path $testBuild 'ExileDock.Tests.dll') --gpu-prototype $results
exit $LASTEXITCODE
