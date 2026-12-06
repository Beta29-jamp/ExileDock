# Game data sources / Источники игровых данных

Status words: **CONFIRMED** (written permission or a licence that covers it), **REQUIRES PERMISSION**, **UNCLEAR**, **BLOCKED**.
Nothing in this file is a legal opinion. No permission from Grinding Gear Games (GGG) is on file: every row that contains GGG
material is therefore **REQUIRES PERMISSION** for a public release.

**Note for this source snapshot:** the files named in the table below under `hub/`, `Assets/` (icons, catalogues) and `tests/Fixtures/Trade/` are game data. They are not part of this repository, which is why the program cannot be built from it alone.

| Material | What it is in the package | Source and version | Rights holder | Redistribution status |
|---|---|---|---|---|
| Passive skill tree data | `hub/site/poe2-skilltree.json`, `vendor/pob2/src/TreeData/` (data and images of Path of Building) | GGG export `grindinggear/poe2-skilltree-export` (data.json), tree version 0_5; the same tree inside Path of Building 0.23.1 | GGG | The tree export is published by GGG on GitHub for developers (the developer docs list "Data Exports" with the passive tree). The licence terms of that export were not found on the pages read → **UNCLEAR** |
| Game data tables of Path of Building | `vendor/pob2/src/Data/` (bases, mods, gems, uniques as Lua tables) | Path of Building Community 0.23.1, commit 7d6f530c | GGG (content) / PoB contributors (code, MIT) | MIT covers the code, not GGG's data → **REQUIRES PERMISSION** |
| Item icons | `Assets/item-icons.png`, `Assets/item-icons.json` | cut from game art; origin of the cut not recorded in the repository | GGG | **REQUIRES PERMISSION**; provenance must be documented before release |
| Equipment artwork (downloaded at run time) | cached in `%LOCALAPPDATA%\ExileDock\cache\item-artwork` | `https://art.pobredux.com/poe2/` (third-party mirror) | GGG (art); mirror operator | **UNCLEAR / REQUIRES PERMISSION** |
| Crafting data and rules | `hub/site/craft-game-data.json`, `hub/site/craft-rules-v1.json` | derived from game data (archive slice, protected by a checksum) | GGG (game data) | **REQUIRES PERMISSION** |
| Trade catalogues (stats, items; EN and RU) | `tests/Fixtures/Trade/*.json` embedded as a fallback | public data endpoints of the official trade site | GGG | **UNCLEAR**: the trade endpoints are not in GGG's API reference |
| Currency rates | fetched from poe.ninja | https://poe.ninja/poe2/api/economy/ | poe.ninja | **UNCLEAR**: terms of use of the poe.ninja API not confirmed |
| Russian game texts (language pack) | `localization/ru-RU` (internal builds only) | texts of the Russian game client read by the developer tools; game build steam:26744644 | GGG | **BLOCKED** for a public release — see `LOCALIZATION-SOURCES.md` |
| English game texts | names in the same pack and in Path of Building data | same | GGG | **REQUIRES PERMISSION** |

## What the official documentation says (read 2 December 2026)

* The developer documentation (https://www.pathofexile.com/developer/docs) states that GGG "cannot allow our Intellectual Property
  to be used to generate commercial revenue" and that it supports only resources in its API reference and its listed data
  exports. The reference does not list the trade endpoints. It says new applications are currently not processed.
* The Terms of Use (https://www.pathofexile.com/legal/terms-of-use-and-privacy-policy) say GGG owns or licenses the game's
  graphics, text, images and in-game names (clause 4) and give the player a licence for personal, non-commercial use (clause 6).
* Neither page says whether a free third-party program may redistribute game data, icons or texts. Absence of a prohibition is
  not a permission; the questions are in `GGG-PERMISSION-REQUEST-EN.md`.

## Rule for releases

A public package must not contain a GGG material marked above unless a written permission is recorded. The release gate
(`tools/release`) checks the language pack automatically; the other materials are listed in the production readiness report as
open items, because removing the passive tree, icons and PoB data would remove the program's main functions.
