param([Parameter(Mandatory)]$Metadata,[Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
function Encode-Html($data) { [Net.WebUtility]::HtmlEncode([string]$data) }
$Metadata | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath (Join-Path $Output 'validation-run.json') -Encoding utf8
$rows=foreach($test in $Metadata.Checks) {
    $log=if ($test.Log) { '<a href="' + (Encode-Html $test.Log) + '">log</a>' } else { '' }
    '<tr><td>'+ (Encode-Html $test.Category) +'</td><td class="' + (Encode-Html $test.Status) +'">'+ (Encode-Html $test.Status) +'</td><td>'+ (Encode-Html ('{0:N2} s' -f ($test.DurationMs/1000))) +'</td><td>'+ (Encode-Html $test.Reason) +'</td><td>'+ $log +'</td></tr>'
}
$span=foreach($group in ($Metadata.Checks | Group-Object Status)) {
    '<span class="' + (Encode-Html $group.Name) + '">' + (Encode-Html "$($group.Name) $($group.Count)") + '</span>'
}
$parity=''
if ($Metadata.Parity) {
    $p=$Metadata.Parity
    $coverage=($p.Counts.PSObject.Properties | ForEach-Object { "$($_.Name) $($_.Value)" }) -join ', '
    $parity='<h2>Calculation parity</h2><p>' + (Encode-Html "$($p.Fixtures) fixtures | $($p.Results) compared values | $coverage") +
        '</p><p><a href="parity/parity-differences.json">Differences and expected values</a> | <a href="parity/parity-results.jsonl">All comparisons</a></p>'
}
$view=@"
<!doctype html><html lang="en"><head><meta charset="utf-8"><title>ExileDock Validation Center</title>
<style>
body{background:#101722;color:#dee5ed;font:16px system-ui;max-width:1060px;margin:48px auto;padding:0 22px}
h1{letter-spacing:-.03em;font-size:34px} h2{margin-top:32px} p{color:#b6c4d4} a{color:#94cfff}
table{border-collapse:collapse;width:100%;background:#172232} td,th{padding:11px;text-align:left;border-bottom:1px solid #314054}
span{padding:6px 10px;background:#223146;border-radius:4px;margin-right:6px} .PASS{color:#8fe6ac}
.FAIL,.ERROR{color:#ff9a90}.BLOCKED,.SKIPPED,.UNSUPPORTED,.WARNING{color:#ffe09a}
code{overflow-wrap:anywhere}
</style></head><body>
<h1>ExileDock Validation Center</h1>
<p>ExileDock $(Encode-Html $Metadata.AppVersion) | PoB2 $(Encode-Html $Metadata.Runtime) | Run $(Encode-Html $Metadata.RunId)<br>
Commit <code>$(Encode-Html $Metadata.Commit)</code><br>Elapsed $(Encode-Html ('{0:N2} s' -f ($Metadata.DurationMs/1000)))</p>
<p>$($span -join '')</p>
<h2>Validation categories</h2>
<table><thead><tr><th>Check</th><th>Status</th><th>Duration</th><th>Reason</th><th>Evidence</th></tr></thead>
<tbody>$($rows -join '')</tbody></table>
$parity
<p><a href="validation-run.json">Run metadata</a></p>
</body></html>
"@
[IO.File]::WriteAllText((Join-Path $Output 'Validation-Center.html'),$view,[Text.UTF8Encoding]::new($false))
