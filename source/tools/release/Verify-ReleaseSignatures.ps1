# Verifies the Authenticode signatures of the program's own binaries. Exit code 1 when any of them is not valid.
#   .\Verify-ReleaseSignatures.ps1 -Path <package folder or installer>
param([Parameter(Mandatory = $true)][string]$Path)
& (Join-Path $PSScriptRoot 'Sign-Release.ps1') -Path $Path -VerifyOnly
exit $LASTEXITCODE
