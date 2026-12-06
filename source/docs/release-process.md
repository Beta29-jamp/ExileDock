# Release process

## Profiles

| Profile | For | Live trade API | Extraction tools | Russian pack |
|---|---|---|---|---|
| Developer | the developer's own machine | on | on (script is in the package) | read from the user folder |
| InternalTest | verification by the owner | on | off | **required** in the package (internal-only is allowed) |
| PublicBeta | public preview | **off** | off | only if `distribution.json` is *cleared* |
| PublicStable | public release | **off** | off | only if cleared |

The Client.txt whisper panel is available in every profile. Chat commands are typed into the game only by Developer and InternalTest
builds; public builds copy them (the owner's decision of 2026-12-03).

The profile is compiled into the program (`AssemblyMetadata("DistributionProfile")`, `ReleasePolicy`). There is no setting, file or
switch for a user to change it. The three restrictions of the public profiles stay until Grinding Gear Games confirm the use
(see `GGG-PERMISSION-REQUEST-EN.md`); the code is kept, so a later release only changes the profile rules.

## Steps (also `.github/workflows/release.yml`, started by hand, production needs approval)

1. Clean checkout; delete `src/ExileCore.App/obj/Release` (an incremental build keeps an old commit stamp).
2. Restore and build with the .NET 10 SDK; `dotnet package list --vulnerable --include-transitive` must be clean.
3. Offline tests, `--stage17`, then the validation suite (`tools/validation/run-validation.ps1 -Category All`).
4. Secret scan of the files and the Git history (`ExileCore.ReleaseTools scan`).
5. `build.ps1 -Profile <profile> -Channel <channel> -LanguagePack <pack> -Release -UpdatePublisherKey <public.pem> -SigningKey <private.pem>`:
   publish (self-contained, single file), copy legal documents, gate, `release-manifest.json` (+ `.sig`), SBOM, portable ZIP, `SHA256SUMS.txt`.
6. `installer/Build-Installer.ps1` builds `ExileDock-Setup-x64.exe`.
7. `tools/release/Sign-Release.ps1` signs `ExileDock.exe` and the installer with a real code-signing certificate (not available yet).
8. The gate result decides: **PASS** release; **BLOCKED** the package is sound but must not be announced as fully localized; **FAIL** do not ship.
9. Publication is a separate decision of the owner. Nothing is published by the pipeline on its own.

## Files of a release

`ExileDock-Setup-x64.exe`, `ExileDock-win-x64-portable.zip`, `ExileDock-Source.zip`, `ExileDock-SBOM.json`, `SHA256SUMS.txt`,
`release-manifest.json`, `release-manifest.sig`, `localization-gate.json`.

## Keys

The private publisher key signs manifests. It is kept in the protected secret store of the build system, never in the repository, the
package, the documentation or a user's configuration. The public key is embedded into the program (`-UpdatePublisherKey`). The keys used
so far are **test keys**; production signing is not set up (see `docs/code-signing.md`).
