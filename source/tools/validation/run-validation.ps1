param(
    [ValidateSet('All','Unit','Integrity','Parity','Integration','Optimization','UI','GPU','Stability','Trade', 'GearOptimizer','Craft','Advisor','Updates','Help','Localization','Security','Release')]
    [string]$Category = 'All',
    [string]$Fixture, [string]$Runtime, [string]$Upstream, [string]$Desktop, [string]$UserFixtures,
    [string]$Output, [string]$ReleaseZip, [string]$PackageSource, [string]$UserBuildStore,
    [string]$RuntimeBundle,
    [string]$ApplicationRollbackZip,
    # A ru-RU language pack built from the installed client (tools/localization); optional.
    [string]$LanguagePack,
    [switch]$GoldenOnly
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if ($ApplicationRollbackZip) { $ApplicationRollbackZip = (Resolve-Path -LiteralPath $ApplicationRollbackZip).Path }
if ($RuntimeBundle) { $RuntimeBundle = (Resolve-Path -LiteralPath $RuntimeBundle).Path }
if ($Desktop) { $Desktop = (Resolve-Path -LiteralPath $Desktop).Path }
if ($Upstream) { $Upstream = (Resolve-Path -LiteralPath $Upstream).Path }
if ($UserFixtures) { $UserFixtures = (Resolve-Path -LiteralPath $UserFixtures).Path }
if ($UserBuildStore) { $UserBuildStore = (Resolve-Path -LiteralPath $UserBuildStore).Path }
if ($ReleaseZip) { $ReleaseZip = (Resolve-Path -LiteralPath $ReleaseZip).Path }
if ($PackageSource) { $PackageSource = (Resolve-Path -LiteralPath $PackageSource).Path }
if ($LanguagePack) { $LanguagePack = (Resolve-Path -LiteralPath $LanguagePack).Path }
if ($Runtime) { $Runtime = (Resolve-Path -LiteralPath $Runtime).Path }
Set-Location $repo
$fixtureRoot = Join-Path $repo 'tests/Fixtures/Builds'
$golden = Join-Path $repo 'tests/Fixtures/ExpectedResults'
if (!$Runtime) { $Runtime = Join-Path $repo 'vendor/pob2' }
$Runtime = (Resolve-Path -LiteralPath $Runtime).Path
$runId = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
if (!$Output) { $Output = Join-Path $repo "artifacts/validation/$runId" }
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Choose a fresh validation output directory.' }
$null = New-Item -ItemType Directory -Path $Output
$previousHome = $env:EXILECORE_DATA_HOME
$previousLanguage = $env:EXILECORE_UI_LANGUAGE
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
$env:TEMP = Join-Path $Output 'temp'
$env:TMP = $env:TEMP
$null = New-Item -ItemType Directory -Path $env:TEMP
$env:EXILECORE_DATA_HOME = Join-Path $Output 'isolated-profile'
# The checks read Russian interface texts; a fresh profile would otherwise take the language of Windows.
if (-not $env:EXILECORE_UI_LANGUAGE) { $env:EXILECORE_UI_LANGUAGE = 'ru-RU' }
$clock = [Diagnostics.Stopwatch]::StartNew()
$steps = [Collections.Generic.List[object]]::new()
$testDll = Join-Path $Output 'bin/ExileDock.Tests.dll'
function Invoke-Step([string]$name,[scriptblock]$body) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $log=Join-Path $Output "$name.log"
    $status='PASS'
    $message=''
    try { & $body *>&1 | Out-File -LiteralPath $log -Encoding utf8 }
    catch { $status='FAIL'; $message=$_.Exception.Message; $_ | Out-File $log -Append -Encoding utf8 }
    Write-Host "$status $name"
    $steps.Add([pscustomobject]@{ Category=$name; Status=$status; DurationMs=$timer.Elapsed.TotalMilliseconds; Reason=$message; Log="$name.log" })
}
function Skip-Step($name,$reason,$status='SKIPPED') {
    $steps.Add([pscustomobject]@{ Category=$name; Status=$status; DurationMs=0; Reason=$reason; Log='' })
    Write-Host "$status $name"
}
function Test-Program {
    & dotnet $testDll @args
    if ($LASTEXITCODE) { throw "Test executable failed (exit $LASTEXITCODE)." }
}
function Wants($name) { return $Category -eq 'All' -or $Category -eq $name }
try {
    if ($Category -notin 'Integrity','Release') {
        Invoke-Step Build {
            $build=@('build','tests/ExileCore.Tests','-c','Release','-m:1','-o',(Join-Path $Output 'bin'),'--nologo')
            if ($PackageSource) { $build+=@('--source',$PackageSource) }
            & dotnet @build
            if ($LASTEXITCODE) { throw 'Test build failed.' }
        }
    }
    if (Wants Integrity) {
        Invoke-Step RuntimeIntegrity {
            $audit=@{Runtime=$Runtime;Output=(Join-Path $Output 'Runtime-Manifest.json')}
            if ($Upstream) { $audit.Upstream=$Upstream }
            else { $audit.Baseline=Join-Path $golden 'runtime-lock.json' }
            & (Join-Path $PSScriptRoot 'runtime-integrity.ps1') @audit
        }
    }
    if ($Category -notin 'Integrity','Release' -and !(Test-Path -LiteralPath $testDll)) {
        Skip-Step Verification 'Test build failed.' 'BLOCKED'
    } else {
        if (Wants Unit) { Invoke-Step UnitAndOffline { Test-Program } }
        if (Wants Integration) {
            Invoke-Step RuntimeIntegration { Test-Program --pob-runtime-test $Runtime }
            Invoke-Step PobCrashRetry { Test-Program --pob-retry-test (Join-Path $Output 'pob-retry') }
            Invoke-Step PassiveAttributes { Test-Program --passive-attributes $Runtime (Join-Path $Output 'attributes') }
            Invoke-Step StateAndRecovery { Test-Program --validation-state $Runtime $fixtureRoot (Join-Path $Output 'state') }
        }
        if (Wants Parity) {
            Invoke-Step CalculationParity {
                $parity = Join-Path $Output 'parity'
                $params=@{Runtime=$Runtime; Desktop=$Desktop; Output=$parity; FixtureRoot=$fixtureRoot; Fixture=$Fixture; TestDll=$testDll; GoldenOnly=$GoldenOnly}
                & (Join-Path $PSScriptRoot 'capture-parity.ps1') @params
                $selected = if ($Fixture) {$Fixture} else {'*'}
                if ($GoldenOnly) { $selected += '|golden-only' }
                Test-Program --parity-compare $parity $golden (Join-Path $fixtureRoot 'catalog.json') $selected
            }
        }
        if (Wants Security) {
            # data migration, safe links, release policy, signed manifests, signed language packs, Zip Slip, XML entities
            Invoke-Step SecurityAndMigration { Test-Program --stage17 $repo (Join-Path $Output 'stage17') }
        }
        if (Wants Optimization) {
            if ($UserFixtures) { Invoke-Step NativeOptimizer { Test-Program --optimizer $Runtime $UserFixtures (Join-Path $Output 'optimizer') core } }
            elseif ($Category -eq 'Optimization') { Invoke-Step OptimizerSynthetic { Test-Program --validation-state $Runtime $fixtureRoot (Join-Path $Output 'state') } }
            else { Skip-Step NativeOptimizer 'Optional prior user fixture directory not supplied.' }
        }
        if (Wants UI) {
            Invoke-Step DesktopState { Test-Program --validation-ui $Runtime $fixtureRoot (Join-Path $Output 'ui') }
            if ($UserFixtures) {
                Invoke-Step OptimizerUI { Test-Program --optimizer $Runtime $UserFixtures (Join-Path $Output 'optimizer-ui') ui }
            } else { Skip-Step ImportedOptimizerUI 'Optional prior user fixture directory not supplied.' }
            if ($UserBuildStore) {
                $storeCopy = Join-Path $Output 'isolated-user-builds.json'
                Copy-Item -LiteralPath $UserBuildStore -Destination $storeCopy
                Invoke-Step ImportedEquipmentUI { Test-Program --equipment-ui-test $storeCopy (Join-Path $Output 'equipment-ui') $Runtime }
                Invoke-Step ImportedOffensiveUI { Test-Program --offensive-ui-test $storeCopy (Join-Path $Output 'offensive-ui') $Runtime }
            } else { Skip-Step ImportedBuildUI 'Optional HubBuild JSON was not supplied.' }
        }
        if (Wants Localization) {
            # The engine on synthetic data; real names, terminology, Russian import and windows when a pack is given.
            if ($LanguagePack) {
                Invoke-Step Localization { Test-Program --localization $repo (Join-Path $Output 'localization') $LanguagePack }
                Invoke-Step LocalizationUI { Test-Program --localization-ui $repo $LanguagePack (Join-Path $Output 'localization-ui') }
            } else {
                Invoke-Step Localization { Test-Program --localization $repo (Join-Path $Output 'localization') }
                Skip-Step LocalizationUI 'A ru-RU language pack was not supplied (-LanguagePack).'
            }
        }
        if (Wants Help) {
            # Interactive help and learning mode: content coverage against the real XAML, then the real window.
            Invoke-Step HelpContent { Test-Program --help-content $repo (Join-Path $Output 'help-content') }
            # Hidden sections (2.17.1): the Trade tabs on screen, the remembered tab, keyboard and lessons.
            Invoke-Step Navigation { Test-Program --navigation $Runtime (Join-Path $Output 'navigation') }
            if ($UserBuildStore) {
                $helpStore = Join-Path $Output 'help-user-builds.json'
                Copy-Item -LiteralPath $UserBuildStore -Destination $helpStore
                Invoke-Step HelpUI { Test-Program --help-ui $Runtime $helpStore (Join-Path $Output 'help-ui') }
            } else { Skip-Step HelpUI 'Optional HubBuild JSON was not supplied.' }
        }
        if (Wants Trade) {
            Invoke-Step SmartTrade { Test-Program --smart-trade $Runtime $fixtureRoot (Join-Path $Output 'smart-trade') }
            # Price Checker 2.0: control tests A–W on the saved trade catalogues, then the real window with saved listings.
            Invoke-Step PriceChecker { Test-Program --smart-price $repo (Join-Path $Output 'price-checker') }
            Invoke-Step PriceCheckerUI { Test-Program --price-ui $repo (Join-Path $Output 'price-ui') offline }
            # 2.16: catalyst quality, query parity and results processing, then the Evaluate overlay with the main window closed.
            Invoke-Step Evaluate { Test-Program --evaluate $repo (Join-Path $Output 'evaluate') }
            Invoke-Step EvaluateUI { Test-Program --evaluate-ui $repo (Join-Path $Output 'evaluate-ui') offline }
            # 2.17: editable item header filters, and the default queries compared with the ones 2.16.0 sent.
            Invoke-Step ItemFilters { Test-Program --refine $repo (Join-Path $Output 'item-filters') }
        }
        if (Wants GearOptimizer) {
            Invoke-Step GearOptimizerLogic { Test-Program --gear-optimizer (Join-Path $Output 'gear-logic') }
            Invoke-Step GearOptimizerRuntime { Test-Program --gear-optimizer-runtime $Runtime $fixtureRoot (Join-Path $Output 'gear-core') core }
            Invoke-Step GearOptimizerUI { Test-Program --gear-optimizer-runtime $Runtime $fixtureRoot (Join-Path $Output 'gear-ui') ui }
            Invoke-Step GearOptimizerParity {
                $work = Join-Path $Output 'gear-parity'
                $cases = Join-Path $Output 'gear-core/parity-fixtures'
                & (Join-Path $PSScriptRoot 'capture-parity.ps1') -Runtime $Runtime -Desktop $Desktop -Output $work -FixtureRoot $cases -TestDll $testDll -GoldenOnly:(!$Desktop)
                Test-Program --gear-optimizer-parity $work (Join-Path $Output 'gear-core/parity-expected.json') (Join-Path $work 'Gear-Parity-Report.md')
            }
        }
        if (Wants Craft) { Invoke-Step SmartCraft { Test-Program --smart-craft $Runtime $fixtureRoot (Join-Path $Output 'craft') } }
        if (Wants Advisor) {
            Invoke-Step AdvisorLogic { Test-Program --advisor (Join-Path $Output 'advisor-logic') }
            Invoke-Step AdvisorRuntime { Test-Program --advisor-runtime $Runtime $fixtureRoot (Join-Path $Output 'advisor-core') core }
            Invoke-Step AdvisorUI { Test-Program --advisor-runtime $Runtime $fixtureRoot (Join-Path $Output 'advisor-ui') ui }
            Invoke-Step AdvisorParity {
                $work = Join-Path $Output 'advisor-parity'
                $cases = Join-Path $Output 'advisor-core/parity-fixtures'
                & (Join-Path $PSScriptRoot 'capture-parity.ps1') -Runtime $Runtime -Desktop $Desktop -Output $work -FixtureRoot $cases -TestDll $testDll -GoldenOnly:(!$Desktop)
                Test-Program --advisor-parity $work (Join-Path $Output 'advisor-core/parity-expected.json') (Join-Path $work 'Advisor-Parity-Report.md')
            }
            if ($UserBuildStore) {
                $advisorStore = Join-Path $Output 'advisor-user-builds.json'
                Copy-Item -LiteralPath $UserBuildStore -Destination $advisorStore
                Invoke-Step AdvisorImported { Test-Program --advisor-runtime $Runtime $advisorStore (Join-Path $Output 'advisor-imported') imported }
            } else { Skip-Step AdvisorImported 'Optional HubBuild JSON was not supplied.' }
        }
        if (Wants Updates) {
            if ($RuntimeBundle) { Invoke-Step RuntimeUpdates {
                $parameters = @('--runtime-updates', $RuntimeBundle, $Runtime, (Join-Path $Output 'updates'))
                if ($ApplicationRollbackZip) { $parameters += $ApplicationRollbackZip }
                Test-Program @parameters
            } }
            else { Skip-Step RuntimeUpdates 'A pinned RuntimeBundle ZIP is required.' 'BLOCKED' }
        }
        if (Wants GPU) { Invoke-Step HardwareGPU { Test-Program --gpu-prototype (Join-Path $Output 'gpu') } }
        if (Wants Stability) { Invoke-Step Stability { Test-Program --validation-stability $Runtime $fixtureRoot (Join-Path $Output 'stability') } }
        if (Wants Release) {
            if ($ReleaseZip) {
                Invoke-Step ReleasePackaging {
                    & (Join-Path $PSScriptRoot 'validate-release.ps1') -Archive $ReleaseZip -Output (Join-Path $Output 'release') -RuntimeManifest (Join-Path $golden 'runtime-lock.json')
                }
            } else { Skip-Step ReleasePackaging 'Release ZIP was not supplied.' 'BLOCKED' }
        }
    }
} finally {
    $env:EXILECORE_DATA_HOME=$previousHome
    $env:EXILECORE_UI_LANGUAGE=$previousLanguage
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
    $commit = if (Test-Path '.git') { & git rev-parse HEAD } elseif (Test-Path 'SOURCE-COMMIT.txt') { (Get-Content 'SOURCE-COMMIT.txt' -Raw).Trim() } else {'unknown'}
    $runtimeCommit=(Get-Content -LiteralPath (Join-Path $Runtime 'PoB2-COMMIT.txt') -Raw).Trim()
    $version=Select-Xml 'src/ExileCore.App/ExileCore.App.csproj' -XPath '//Version'
    $meta=[ordered]@{ RunId=$runId; AppVersion=$version.Node.InnerText; Commit=$commit; Runtime='0.23.1'; RuntimeCommit=$runtimeCommit
        DurationMs=$clock.Elapsed.TotalMilliseconds; Checks=$steps.ToArray(); Parity=if (Test-Path "$Output/parity/parity-summary.json") {
            Get-Content "$Output/parity/parity-summary.json" -Raw | ConvertFrom-Json
        } }
    & (Join-Path $PSScriptRoot 'write-center.ps1') -Metadata $meta -Output $Output
    Write-Host "Validation Center: $Output/Validation-Center.html"
}
if ($steps.Where({$_.Status -in 'FAIL','BLOCKED'}).Count) { exit 1 }
