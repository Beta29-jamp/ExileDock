# Item fixtures

`storm-circle-*.reconstructed.txt` are **reconstructed**, not exported from the game. They were rebuilt from the
values visible in the user's screenshots (item level 80, +20% fire catalyst quality, modifier lines with the ranges
ExileCore 2.15.0 showed). Affix names, tiers and header tags are plausible placeholders. The Russian file's affix
names and tags are the installed client's translations of the English file's words (build 26744644); its layout is
still a reconstruction. The header syntax
(`— tags — N% Increased`) follows the format the open-source Exiled Exchange 2 parser reads
(`renderer/src/parser/advanced-mod-desc.ts`).

`Screens/` holds `maligaro-ru`, `adonia-ru` and `tiara-ru`, rebuilt from the user's screenshots of the Russian client (2026-12-01):
names, bases and modifier lines as shown, roll ranges and layout assumed.

The advanced file keeps base roll values (as the advanced description shows them); the plain file shows the values the
item displays, with quality already applied.
