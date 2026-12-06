# Authenticode signing of ExileDock's own executables and the installer. It never creates a certificate: a self-signed
# certificate would not be a publisher identity, so without a real code-signing certificate this script refuses to run.
#   .\Sign-Release.ps1 -Path <folder or file> (-Pfx <file> -Password <text> | -CertificateBase64 <text> -Password <text> | -Thumbprint <store cert>)
#   Verify only: .\Sign-Release.ps1 -Path <folder or file> -VerifyOnly
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Pfx,
    [string]$CertificateBase64,
    [string]$Password,
    [string]$Thumbprint,
    [string]$TimestampServer = 'http://timestamp.digicert.com',
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
# Only our own binaries: third-party files keep their own (Microsoft's) signatures.
$ours = @('ExileDock.exe', 'ExileDock.Core.dll', 'ExileDock-Setup-x64.exe', 'Updater.exe')
$files = if (Test-Path -LiteralPath $Path -PathType Container) {
    Get-ChildItem -LiteralPath $Path -Recurse -File | Where-Object { $ours -contains $_.Name }
} else { Get-Item -LiteralPath $Path }
if (-not $files) { throw "Nothing to sign in $Path" }

if ($VerifyOnly) {
    $bad = 0
    foreach ($file in $files) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
        Write-Host ("{0,-14} {1}  {2}" -f $signature.Status, $file.Name, $signature.SignerCertificate.Subject)
        if ($signature.Status -ne 'Valid') { $bad++ }
    }
    if ($bad) { exit 1 } else { exit 0 }
}

$certificate = $null
if ($Thumbprint) { $certificate = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My | Where-Object Thumbprint -eq $Thumbprint | Select-Object -First 1 }
elseif ($CertificateBase64 -or $Pfx) {
    $bytes = if ($CertificateBase64) { [Convert]::FromBase64String($CertificateBase64) } else { [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Pfx)) }
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes, $Password)
}
if (-not $certificate) { throw 'No code-signing certificate was given. Production signing is BLOCKED until a certificate is obtained (see docs/code-signing.md).' }
if ($certificate.Subject -eq $certificate.Issuer) { throw 'The certificate is self-signed: it is not a trusted publisher identity and must not be used for a release.' }
if (-not ($certificate.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq '1.3.6.1.5.5.7.3.3' })) { throw 'The certificate has no code-signing purpose.' }

foreach ($file in $files) {
    $result = Set-AuthenticodeSignature -LiteralPath $file.FullName -Certificate $certificate -HashAlgorithm SHA256 -TimestampServer $TimestampServer
    if ($result.Status -ne 'Valid') { throw "Signing failed for $($file.Name): $($result.StatusMessage)" }
    Write-Host "Signed $($file.Name)"
}
