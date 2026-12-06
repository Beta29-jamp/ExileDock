# Code signing

## State

**BLOCKED.** No code-signing certificate exists, so `ExileDock.exe` and the installer are not Authenticode-signed. No self-signed
certificate is used: it would not identify a publisher and would only train users to ignore warnings.

## What is ready

* `tools/release/Sign-Release.ps1` signs our own binaries only (`ExileDock.exe`, `ExileDock.Core.dll`, the installer, `Updater.exe`) with
  SHA-256 and an RFC 3161 timestamp; third-party files keep their signatures. It refuses a self-signed certificate or a certificate
  without the code-signing purpose, and has `-VerifyOnly`.
* The CI workflow signs when the secrets `SIGNING_CERT_BASE64` and `SIGNING_CERT_PASSWORD` exist, and warns otherwise.
* The release manifest has its own signature (ECDSA P-256) that the program checks before an update; it is independent of Authenticode.

## How to get a certificate

1. Choose a publisher identity (a person or a company): the name in the certificate is the name Windows shows.
2. Buy an OV or EV code-signing certificate from a certificate authority, or use a cloud signing service (Azure Artifact Signing, a CA's
   cloud HSM). Since 2023 new certificates are issued on hardware tokens or in an HSM; a plain `.pfx` file is no longer sold.
3. Put the credentials in the protected secret store of the build system. Never in the repository.
4. Run `Sign-Release.ps1`, then `Sign-Release.ps1 -VerifyOnly`.

A signature does not remove the Windows SmartScreen warning at once: reputation builds with downloads, and EV certificates start with
more of it. Do not promise users that there will be no warning.
