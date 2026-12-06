param(
    [Parameter(Mandatory)][string]$BaselineTests, [Parameter(Mandatory)][string]$BaselineRuntime,
    [Parameter(Mandatory)][string]$CandidateTests, [Parameter(Mandatory)][string]$CandidateRuntime,
    [Parameter(Mandatory)][string]$Output,
    [ValidateRange(1,10)][int]$Repeats = 3
)
$ErrorActionPreference='Stop'
$BaselineTests=(Resolve-Path -LiteralPath $BaselineTests).Path
$BaselineRuntime=(Resolve-Path -LiteralPath $BaselineRuntime).Path
$CandidateTests=(Resolve-Path -LiteralPath $CandidateTests).Path
$CandidateRuntime=(Resolve-Path -LiteralPath $CandidateRuntime).Path
$Output=[IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Choose a fresh performance output directory.' }
$null=New-Item -ItemType Directory -Path $Output
$culture=[Globalization.CultureInfo]::InvariantCulture
function Number($text) { [double]::Parse($text.Replace(',','.'),$culture) }
function Extract($text,$regex) {
    $result=[regex]::Match($text,$regex)
    if (!$result.Success) { throw "Measurement missing: $regex" }
    Number $result.Groups[1].Value
}
$rows=[Collections.Generic.List[object]]::new()
for ($index=1; $index -le $Repeats; $index++) {
    $order=if ($index % 2) { 'Baseline','Candidate' } else { 'Candidate','Baseline' }
    foreach ($label in $order) {
        $tests=if ($label -eq 'Baseline') { $BaselineTests } else { $CandidateTests }
        $runtime=if ($label -eq 'Baseline') { $BaselineRuntime } else { $CandidateRuntime }
        $location=Join-Path $Output "$label-$index"
        $null=New-Item -ItemType Directory -Path $location
        $prior=$env:EXILECORE_DATA_HOME
        $env:EXILECORE_DATA_HOME=Join-Path $location 'isolated-profile'
        try {
            & dotnet $tests --gpu-prototype $location | Out-File (Join-Path $location 'gpu.log') -Encoding utf8
            if ($LASTEXITCODE) { throw "$label GPU test failed." }
            & dotnet $tests --pob-runtime-test $runtime | Out-File (Join-Path $location 'main.log') -Encoding utf8
            if ($LASTEXITCODE) { throw "$label runtime test failed." }
        } finally { $env:EXILECORE_DATA_HOME=$prior }
        $gpu=Get-Content (Join-Path $location 'prototype-benchmark.txt') -Raw
        $main=Get-Content (Join-Path $location 'main.log') -Raw
        $rows.Add([pscustomobject]@{ Build=$label; Trial=$index
            PresentsPerSecond=Extract $gpu 'accepted: \d+ in [\d.,]+ s, ([\d.,]+)/s'
            MedianSubmissionMs=Extract $gpu 'Present duration: median=([\d.,]+)'
            P95SubmissionMs=Extract $gpu 'Present duration: median=[\d.,]+ ms; p95=([\d.,]+)'
            P99SubmissionMs=Extract $gpu 'Present duration: median=[\d.,]+ ms; p95=[\d.,]+ ms; p99=([\d.,]+)'
            FirstGpuFrameMs=Extract $gpu 'first accepted Present \(tree JSON already cached\): ([\d.,]+)'
            ThreeNativeCalculationsMs=Extract $main '([\d.,]+) ms for 3 calculations' })
        Write-Host "$label trial $index completed."
    }
}
$rows | Export-Csv -NoTypeInformation -Encoding utf8 (Join-Path $Output 'performance-trials.csv')
function Median($list) {
    $sorted=@($list | Sort-Object)
    $mid=[int][math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$mid] }
    return ($sorted[$mid - 1] + $sorted[$mid]) / 2
}
$budgets=@{MedianSubmissionMs=5;P95SubmissionMs=10;ThreeNativeCalculationsMs=10}
$report=foreach($field in 'PresentsPerSecond','MedianSubmissionMs','P95SubmissionMs','P99SubmissionMs','FirstGpuFrameMs','ThreeNativeCalculationsMs') {
    $a=Median ($rows | Where-Object Build -eq Baseline | ForEach-Object { $_.$field })
    $b=Median ($rows | Where-Object Build -eq Candidate | ForEach-Object { $_.$field })
    $difference=($b/$a-1)*100
    $limit=$budgets[$field]
    [pscustomobject]@{ Metric=$field; Baseline=$a; Candidate=$b; DifferencePercent=$difference
        MaximumIncreasePercent=$limit; Status=if ($null -eq $limit) {'MEASURED'} elseif ($difference -le $limit) {'PASS'} else {'FAIL'} }
}
$report | Export-Csv -NoTypeInformation -Encoding utf8 (Join-Path $Output 'performance-comparison.csv')
$report | Format-Table -AutoSize
if ($report.Status -contains 'FAIL') { exit 1 }
