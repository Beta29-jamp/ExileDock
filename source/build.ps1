param(
    [switch]$SkipTests,
    [switch]$FrameworkDependent,
    [string]$BuildCommit,
    [string]$Output,
    [string]$UpdatePublisherKey,
    # Developer | InternalTest | PublicBeta | PublicStable (see ReleasePolicy). A public profile switches off the live trade API,
    # the chat automation and the extraction tools, and refuses a Russian pack whose distribution is not cleared.
    [ValidateSet('Developer', 'InternalTest', 'PublicBeta', 'PublicStable')][string]$Profile = 'Developer',
    # A ready language pack folder (ru-RU) built by the developer tools (tools\localization\Build-Localization.ps1).
    [string]$LanguagePack,
    # Release step: gate, manifest, SBOM and checksums. -SigningKey is the private key (PEM) of the publisher.
    [switch]$Release,
    [string]$SigningKey,
    [string]$Channel = 'stable'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Write-Host '== ExileDock build ==' -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host 'Building and running offline tests...' -ForegroundColor Yellow
    $testsDir = Join-Path $root 'tests\ExileCore.Tests'
    dotnet build (Join-Path $testsDir 'ExileCore.Tests.csproj') -c Release -m:1 --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Offline test build failed' }
    # The tests never touch the user's real profile (%LOCALAPPDATA%\ExileDock): they get a throw-away one.
    $previousHome = $env:EXILECORE_DATA_HOME
    $testHome = Join-Path ([IO.Path]::GetTempPath()) ("exilecore-build-tests-" + [guid]::NewGuid().ToString('N'))
    $env:EXILECORE_DATA_HOME = $testHome
    try {
        dotnet (Join-Path $testsDir 'bin\Release\net10.0-windows\ExileDock.Tests.dll')
        $testExit = $LASTEXITCODE
    }
    finally {
        $env:EXILECORE_DATA_HOME = $previousHome
        Remove-Item -LiteralPath $testHome -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($testExit -ne 0) { throw 'Offline tests failed' }
}

$dist = if ($Output) { [IO.Path]::GetFullPath($Output) } else { Join-Path $root 'dist' }
$appOut = Join-Path $dist 'ExileDock'
if (Test-Path -LiteralPath $appOut) {
    $existing = Get-Item -LiteralPath $appOut -Force
    if (!$existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $existing.FullName -ne [IO.Path]::GetFullPath($appOut)) { throw "Invalid application output directory: $appOut" }
    Remove-Item -LiteralPath $existing.FullName -Recurse -Force
}
New-Item -ItemType Directory -Path $appOut -Force | Out-Null

$publishArgs = @(
    'publish', "$root\src\ExileCore.App\ExileCore.App.csproj",
    '-c', 'Release',
    '-r', 'win-x64',
    '-o', $appOut,
    '-m:1',
    '--nologo',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    "-p:DistributionProfile=$Profile"
)

if (!$BuildCommit -and (Test-Path -LiteralPath (Join-Path $root '.git'))) { $BuildCommit = git rev-parse HEAD }
if (!$BuildCommit -and (Test-Path -LiteralPath (Join-Path $root 'SOURCE-COMMIT.txt'))) {
    $BuildCommit = (Get-Content -LiteralPath (Join-Path $root 'SOURCE-COMMIT.txt') -Raw).Trim()
}
if ($BuildCommit -match '^[0-9a-f]{40}$') { $publishArgs += "-p:GitCommit=$BuildCommit" }
if ($UpdatePublisherKey) {
    $resolvedKey = (Resolve-Path -LiteralPath $UpdatePublisherKey).Path
    if ((Get-Content -LiteralPath $resolvedKey -Raw) -notmatch '\A-----BEGIN PUBLIC KEY-----[\s\S]+-----END PUBLIC KEY-----\s*\z') {
        throw 'Provide a PEM SubjectPublicKeyInfo public key only.'
    }
    $publishArgs += "-p:UpdatePublisherKey=$resolvedKey"
}

if (-not $FrameworkDependent) {
    $publishArgs += @(
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=false',
        '-p:EnableCompressionInSingleFile=true'
    )
} else {
    $publishArgs += @('--self-contained', 'false')
}

Write-Host 'Publishing...' -ForegroundColor Yellow
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Get-ChildItem -LiteralPath $appOut -Filter '*.pdb' -File | Remove-Item -Force

Copy-Item "$root\README.md" (Join-Path $appOut 'README.md') -Force
Copy-Item "$root\LICENSE" (Join-Path $appOut 'LICENSE') -Force
if ($Profile -notin 'PublicBeta', 'PublicStable') {
    New-Item -ItemType Directory -Path (Join-Path $appOut 'samples') -Force | Out-Null
    Copy-Item "$root\samples\*" (Join-Path $appOut 'samples') -Force
}
New-Item -ItemType Directory -Path (Join-Path $appOut 'docs') -Force | Out-Null
Copy-Item "$root\docs\equipment-artwork.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\gear-optimizer.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\smart-craft.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\build-advisor.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\runtime-updates.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\help-system.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\price-checker.md" (Join-Path $appOut 'docs') -Force
Copy-Item "$root\docs\localization.md" (Join-Path $appOut 'docs') -Force
# Development screenshots, notes and item samples stay out of public packages.
if ($Profile -notin 'PublicBeta', 'PublicStable') {
    Copy-Item "$root\docs\*.png" (Join-Path $appOut 'docs') -Force
    Copy-Item "$root\docs\native-gpu-prototype.txt" (Join-Path $appOut 'docs') -Force
    Copy-Item "$root\docs\gpu-approved-baseline.txt" (Join-Path $appOut 'docs') -Force
    Copy-Item "$root\docs\d3d11-release.txt" (Join-Path $appOut 'docs') -Force
    Copy-Item "$root\docs\ui-design-system.md" (Join-Path $appOut 'docs') -Force
}
Copy-Item "$root\docs\licenses" (Join-Path $appOut 'docs') -Recurse -Force

$pobRuntime = Join-Path $root 'vendor\pob2'
if (Test-Path -LiteralPath (Join-Path $pobRuntime 'runtime\luajit.exe')) {
    $vendorOut = New-Item -ItemType Directory -Path (Join-Path $appOut 'vendor') -Force
    Copy-Item -LiteralPath $pobRuntime -Destination $vendorOut.FullName -Recurse -Force
} else {
    Write-Warning 'PoB2 runtime is missing. Live character calculations will be unavailable.'
}

# The Russian game texts. A developer build reads the pack from the user's folder; every other build carries the pack
# it is given. A public build takes it only when its distribution is cleared (distribution.json: status "cleared" and
# a reference to the written permission); otherwise the package has no Russian game texts and the gate says BLOCKED.
$packIncluded = $false
if ($LanguagePack -and $Profile -ne 'Developer') {
    $packSource = (Resolve-Path -LiteralPath $LanguagePack).Path
    $status = $null
    $distributionFile = Join-Path $packSource 'distribution.json'
    if (Test-Path -LiteralPath $distributionFile) { $status = Get-Content -LiteralPath $distributionFile -Raw | ConvertFrom-Json }
    $isPublic = $Profile -in @('PublicBeta', 'PublicStable')
    if ($isPublic -and (-not $status -or $status.status -ne 'cleared' -or -not $status.reference)) {
        Write-Warning "The language pack is not cleared for distribution; it is NOT included in the $Profile package."
    } else {
        $packTarget = Join-Path $appOut 'localization\ru-RU'
        New-Item -ItemType Directory -Path $packTarget -Force | Out-Null
        Copy-Item -Path (Join-Path $packSource '*') -Destination $packTarget -Recurse -Force
        $packIncluded = $true
    }
}

# legal and support documents
foreach ($name in 'THIRD-PARTY-NOTICES.md', 'ATTRIBUTIONS.md', 'PRIVACY-POLICY-EN.md', 'PRIVACY-POLICY-RU.md', 'TERMS-OF-USE-EN.md', 'TERMS-OF-USE-RU.md', 'SECURITY.md', 'SUPPORT.md', 'KNOWN-ISSUES.md', 'BUG-REPORT-TEMPLATE.md', 'FEATURE-REQUEST-TEMPLATE.md') {
    $source = Join-Path $root $name
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $appOut $name) -Force }
}
if ($Profile -ne 'Developer') {
    # nothing for a developer reaches a package for users
    foreach ($leftover in 'localization-tools') {
        $path = Join-Path $appOut $leftover
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
}

$gateExit = 0
$version = ([xml](Get-Content -LiteralPath "$root\src\ExileCore.App\ExileCore.App.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($Release) {
    $tools = Join-Path $root 'tools\release\ExileCore.ReleaseTools'
    dotnet build $tools -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The release tools did not build.' }
    $releaseTool = Join-Path $tools 'bin\Release\net10.0\ExileDock.ReleaseTools.dll'
    $assembly = Get-ChildItem -Path "$root\src\ExileCore.App\obj\Release" -Filter 'ExileDock.dll' -Recurse -File |
        Where-Object { $_.FullName -match 'win-x64' -and $_.FullName -notmatch '[\\/]ref(int)?[\\/]' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    # 1. the gate: the package must be what its profile claims (0 PASS, 1 FAIL, 2 BLOCKED)
    $gateArgs = @('gate', $appOut, $Profile, '--report', (Join-Path $dist 'localization-gate.json'))
    if ($assembly) { $gateArgs += @('--assembly', $assembly.FullName) }
    dotnet $releaseTool @gateArgs
    $gateExit = $LASTEXITCODE
    if ($gateExit -eq 1) { throw 'The release gate failed: the package is not what its profile claims.' }
    # 2. the manifest of every file (signed when a key is given)
    $manifestArgs = @('manifest', $appOut, (Join-Path $appOut 'release-manifest.json'), '--version', $version, '--commit', "$BuildCommit",
        '--channel', $Channel, '--profile', $Profile, '--pob2', '0.23.1')
    if ($UpdatePublisherKey) { $manifestArgs += @('--key', $UpdatePublisherKey) }
    dotnet $releaseTool @manifestArgs
    if ($SigningKey) {
        dotnet $releaseTool sign (Join-Path $appOut 'release-manifest.json') $SigningKey (Join-Path $appOut 'release-manifest.sig')
        if ($LASTEXITCODE -ne 0) { throw 'The manifest was not signed.' }
    } else {
        Write-Warning 'No -SigningKey: release-manifest.sig is NOT produced (production signing is not set up).'
    }
    # 3. the bill of materials
    dotnet $releaseTool sbom $root $appOut (Join-Path $dist 'ExileDock-SBOM.json') --version $version
}

$zip = Join-Path $dist 'ExileDock-win-x64-portable.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
Write-Host 'Creating archive...' -ForegroundColor Yellow
Compress-Archive -Path (Join-Path $appOut '*') -DestinationPath $zip -CompressionLevel Optimal

$exe = Join-Path $appOut 'ExileDock.exe'
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
$zipSize = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host ''
Write-Host "EXE: $exe ($size MB)" -ForegroundColor Green
Write-Host "ZIP: $zip ($zipSize MB)" -ForegroundColor Green

if ($Release) {
    Copy-Item -LiteralPath (Join-Path $appOut 'release-manifest.json') -Destination $dist -Force
    if (Test-Path -LiteralPath (Join-Path $appOut 'release-manifest.sig')) { Copy-Item -LiteralPath (Join-Path $appOut 'release-manifest.sig') -Destination $dist -Force }
    dotnet $releaseTool sums $dist (Join-Path $dist 'SHA256SUMS.txt')
    if ($gateExit -eq 2) {
        Write-Warning "RELEASE GATE: BLOCKED. This $Profile package must not be announced as fully localized (see localization-gate.json)."
    }
}
Write-Host "Profile: $Profile; Russian pack in the package: $packIncluded" -ForegroundColor Cyan
