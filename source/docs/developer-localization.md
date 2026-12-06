# Developer guide: game language packs

Python, pyooz and dat-schema are **developer tools**. They are never needed by a user and are not in a user package (the release
gate fails a package that contains them).

## Pipeline

```
installed PoE 2 client (ru + en rows)
   -> Build-Localization.ps1   extract (Python + pyooz), pair rows by table row id, build the pack, coverage
   -> Validate-Localization.ps1   checksums, format version, completeness, coverage report
   -> distribution.json        status: internal-only | cleared (+ reference to the written permission)
   -> Publish-LanguagePack.ps1    zip + signed manifest (ECDSA P-256)         [developer / beta / stable channel]
   -> build.ps1 -Profile ... -LanguagePack <pack>    the package; the release gate checks it
```

All scripts are in `tools/localization/`. The extraction step is `extract_game_files.py`; the build and checks are the C# tool
`tools/localization/ExileCore.LanguagePack` (commands `request`, `build`, `validate`, `coverage`, `compare`, `audit-trade`, `audit-tree`).

## Pinned tools

| Tool | Version used for the pack of 2 December 2026 |
|---|---|
| Python | 3.14 (any 3.10+ works; the script is run with `-I`) |
| pyooz | 0.0.8 (`pyooz-0.0.8-cp38-abi3-win_amd64.whl`, GPL-3.0-or-later) |
| dat-schema | `schema.min.json`, createdAt 1795950938 |
| .NET SDK | 10.0.404 |

Put pyooz (unpacked) and `dat-schema\schema.min.json` in one folder and pass it as `-Tools`.

## Build

```powershell
.\tools\localization\Build-Localization.ps1 -Tools <tools folder> -Output <pack folder>      # -Game <PoE2 folder> if it is not found
.\tools\localization\Validate-Localization.ps1 -Pack <pack folder> -Report <folder>
```

The build is reproducible: the same game build gives the same `contentVersion` (checked on 2 December 2026: `817ac91dfb5bda1c`
twice, 13 seconds for the rebuild).

## After a new game patch

1. Update the game, run `Build-Localization.ps1`, then `Validate-Localization.ps1`.
2. `ExileCore.LanguagePack compare <old> <new> <report.md>` lists new, removed and changed texts; check the passive tree version in the
   manifest against the program (`PassiveAttributes.TreeVersion`); a different tree needs the new tree data first.
3. `audit-trade` and `audit-tree` compare with the official Russian trade catalogue and the tree.
4. Record the rights status in `distribution.json` (see below).
5. `Publish-LanguagePack.ps1 -Channel developer|beta|stable ...` makes the signed archive. The tool refuses the beta and stable channels
   for a pack that is not cleared.
6. Build the package with `build.ps1 -Profile PublicStable -LanguagePack <pack> -Release`. The gate says PASS, FAIL or BLOCKED.

## Rights status

`distribution.json` next to the pack:

```json
{ "language": "ru-RU", "status": "internal-only", "basis": "...", "reference": null, "contentVersion": "..." }
```

`status` becomes `cleared` only with a `reference` to a written permission from the rights holder. A public package takes the pack only
when it is cleared. Do not change the format, compress or encrypt the texts, or put them in a DLL to get around this.

## Release gate

`ExileCore.ReleaseTools gate <package> <profile> [--assembly ExileDock.dll --report file]`; exit code 0 PASS, 1 FAIL, 2 BLOCKED.
It checks: the executable, no developer tools or private keys, the English and help resources inside the assembly, that the program
was built for the claimed profile, and the Russian pack (present, verified, matching tree version, rights status).
