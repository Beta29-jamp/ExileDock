# Known issues (3.2.0)

## Release blockers (not defects of the program)

* **Rights to game material are not confirmed.** The package contains data and images of Grinding Gear Games (passive tree, icons, Path of Building tables).
  See `GAME-DATA-SOURCES.md`. GGG support replied on 2026-12-04 that it cannot provide additional permissions.
* **The Russian game texts cannot be shipped in a public release** until written permission exists. Internal builds carry them; public builds do not, and
  then game names are English. See `LOCALIZATION-SOURCES.md`.
* **Not signed.** `ExileDock.exe` and the installer have no Authenticode signature; Windows SmartScreen will warn. The update publisher key is a test key.
* **Name.** "ExileDock" contains a word of the game's name. Grinding Gear Games has not confirmed it, and a trademark search has not been completed.
* **Trade API.** Public builds do not call the trade API (not documented by GGG); price checks open the official site and use imported listings.

## Limits of the program

* **Public beta: the game names are English** in the Russian interface (items, modifiers, passives, skills). The Russian
  language pack is not included and no pack file is offered for download. Items copied from the Russian game client are
  recognised only in part.
* The whisper panel (continuous reading of `Client.txt`) is on in every build; the player controls it with the log toggle. Public builds only copy chat commands (invite, trade, thanks) for the player to send. GGG's developer rules allow log data once per manual key press, so continuous reading is outside what GGG has confirmed.
* Results created before a language switch keep the game names of their language until they are recalculated.
* The HTML export of diagnostics and accessibility names are not translated.
* In a small window (1000×660) some captions of lists are shortened with an ellipsis.
* Windows display scaling of 125 / 150 / 200 % was checked with equal-size windows, not on a monitor set to that scaling.
* The in-game overlay was not checked against a running English client or on several monitors in this release.
* `base64.lua` says only "LGPL2" in its header (no "or later"): treated as LGPL-2.0, both the 2.0 and 2.1 texts are shipped. A lawyer may still want to confirm this reading.
* A data conflict after the rename keeps both files (the new one stays in use); there is no merge screen.
* The Economy tab stays hidden, as before.
