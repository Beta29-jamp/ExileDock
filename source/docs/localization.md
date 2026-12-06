# Language and game texts / Язык и игровые тексты

ExileDock speaks **Russian and English**. Choose the language at the first start (the program suggests the language of Windows) or
later in Settings → Application language. The change applies at once, without a restart, and is remembered.

## What changes with the language

* The interface, the help and the learning mode.
* The names and descriptions of items, currencies, modifiers, passives, ascendancies, skill and support gems.
* Numbers (27,454 / 27 454) and decimal separators.

**Public builds (beta included) do not contain the Russian game texts**: there is no permission for them. In those builds
the interface, help and learning mode are Russian or English, and the game names stay English. The sections below about the
language pack describe internal builds.

Not changed: calculations, builds, trade queries, technical ids, saved files. Switching the language never changes a build.

## Where the texts come from

| Text | Source | Works offline |
|---|---|---|
| ExileDock interface and help (Russian and English) | built into `ExileDock.exe` | yes |
| English game names | Path of Building data and the language pack | yes |
| Russian game names and descriptions | the Russian language pack (`localization\ru-RU` next to the program, or in your data folder) | yes |

You do **not** need Python, pyooz, dat-schema, the game client or any other tool, and the program never extracts anything from your game.
The pack is made by the developer, checked by checksums, and delivered with the program or as a signed file.

If the Russian pack is not present in your copy, the interface is still Russian or English, but game names stay in English.
The Updates tab shows whether the pack is installed, its version, and whether it matches the passive tree version of the program.

## Updating the pack

* Normally it arrives with an ExileDock update.
* A signed pack file can be installed under Updates → Russian localization → *Install pack from file*. The signature, the checksum of
  every file, the format version and the passive tree version are checked first; the old pack is kept for a rollback.
* The pack only replaces game names; it does not change calculations.

## For developers

How the pack is built, validated and published: `docs/developer-localization.md` (not part of the user package).
