# Localization sources / Источники локализации

## Four kinds of text

| Kind | Where it lives | Author | Distribution status |
|---|---|---|---|
| ExileDock interface (Russian source texts, English translation) | `src/ExileCore.App/Localization/en-US/*.json`, XAML and C# strings | ExileDock contributors | **CONFIRMED** — own texts, GPL-3.0-only |
| Help and learning texts (ru-RU, en-US) | `src/ExileCore.App/Help/Content/` | ExileDock contributors | **CONFIRMED** — own texts, GPL-3.0-only |
| Labels of Path of Building calculations and combat settings in Russian | `Assets/calcs-labels.ru.json`, `config-labels.ru.json` | ExileDock translation of PoB labels; game terms taken from the pack | own translation; the English originals are Path of Building (MIT) |
| **Official game texts in Russian and English** (names of items, currencies, mods, passives, gems, descriptions) | `localization/ru-RU` (the pack), English names inside it | Grinding Gear Games | **BLOCKED** for public distribution until written permission exists |

## How the Russian game pack is produced (developer only)

1. The developer has the Russian and English game client installed.
2. `tools/localization/Build-Localization.ps1` reads the archives of the client (read-only) with pyooz and the table layouts of
   dat-schema, and pairs Russian and English rows by the technical id of the same table row. A name is never translated by
   machine: a text that has no official Russian row stays English and is counted in the coverage report.
3. `Validate-Localization.ps1` checks the format and checksums and writes the coverage report.
4. `distribution.json` is written next to the pack with the status **internal-only** and no reference to a permission.
5. `Publish-LanguagePack.ps1` packs it into a signed archive. A pack that is not cleared can only go to the developer channel.

Reproducibility: the pack built from the game build `steam:26744644` on 2 December 2026 has the content version
`817ac91dfb5bda1c`, the same as the pack built the day before.

## Coverage of the present pack (from the build report)

bases 99.84 %, item classes 100 %, currencies 99.91 %, uniques 99.78 %, rare-name words 100 %, passives 99.38 %, ascendancies
100 %, classes 100 %, skills 99.14 %, gems 99.73 %, gem tags 100 %, buffs 97.85 %, keywords 99.74 %, mod names 99.37 %,
client strings 96.67 %, areas 98.19 %, flavour texts 97.99 %, stat descriptions 99.57 %. Rows that are the same in both
languages are counted separately ("same"); rows with no Russian text are listed in the coverage report.

## Third-party dictionaries

None is embedded. PoE2DB and ExileData were read only to check their terms: PoE2DB shows no data-use terms on its main page
(only "Copyright 2014-2026 PoE2DB"), ExileData states no licence for its data files. Neither is used as a source.

## What is needed to include the pack in a public release

A written permission from GGG that covers the Russian and English game strings, recorded in `distribution.json`
(`status: cleared` and `reference`). Until then the public package has no Russian game texts, the interface stays bilingual
and the release must not be called fully Russian. Encrypting, compressing or embedding the strings in a DLL to avoid this is
not done and not allowed.

**2026-12-04:** GGG support replied that it cannot provide additional permissions. The
developer documentation it points to forbids applications that interact with the game files; the pack is made by reading them.
