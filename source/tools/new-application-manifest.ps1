param(
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Commit
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$' -or $Commit -notmatch '^[0-9a-f]{40}$') { throw 'Invalid build identity.' }
$file = Get-Item -LiteralPath $Zip
$manifest = [ordered]@{
    Schema=1;Application=$Version;Commit=$Commit;Architecture='win-x64'
    ArchiveBytes=$file.Length;ArchiveSha256=(Get-FileHash -LiteralPath $file.FullName).Hash
}
$output = $file.FullName + '.manifest.json'
[IO.File]::WriteAllText($output, ($manifest | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
Get-FileHash -LiteralPath $output
