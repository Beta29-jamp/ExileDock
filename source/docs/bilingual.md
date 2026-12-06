# Two interface languages (2.19)

ExileDock is one program with two interface languages, **Русский** (ru-RU) and **English** (en-US). The choice is in
*Settings → Application Language* (Настройки → Язык приложения), changes the whole program at once and needs no restart. The
choice is saved in `settings.json` (`ApplicationLanguage`). An existing installation stays Russian; a new installation takes
the display language of Windows when it is Russian or English, otherwise English. The language of the program is independent of
the language of the Path of Exile 2 client: items copied from a Russian or an English client import the same way.

## What the language changes

Only what is shown: captions, messages, names of game things (items, currencies, skills, passives, modifiers), the help and the
tutorials, the format of numbers and dates (27 454 · 162,3 ↔ 27,454 · 162.3). Not changed: the calculation (PoB2), trade queries and
stat ids, the price estimate, the crafting rules and results for a given seed, saved builds, notes and names written by the user.
`tests` prove it: `ExileCore.Tests --bilingual-parity` runs the same inputs in both languages and compares the results.

## How it is built

| Part | Where |
|---|---|
| Language state, culture, new-install choice | `ExileCore.Core/Localization/UiText.cs` (`UiLanguage`) |
| English interface texts (≈2 900 entries, one file per area) | `ExileCore.App/Localization/en-US/*.json` (embedded) |
| Matching of a Russian text to its English entry | `UiText`: exact, case-folded, templates with `{0}…`, parts joined by `·`, `;`, `,`, `:`, `—`, line by line |
| Showing the texts in the windows | `Services/UiLocalizer.cs`: an inherited scope property on every window attaches an observer to every text; a text set later is translated at once, and the walk on a switch restores or translates what is open |
| The switch | `Services/AppLanguage.cs`; views that build texts from data implement `ILanguageAware` and draw again from what they already have (no calculation, no search, no import) |
| Game names and descriptions | `GameLocalization.SetLanguage`: the original English texts, or the Russian language pack built from the user's own client |
| Help and tutorials | `Help/Content/ru-RU` and `Help/Content/en-US`: the same ids, anchors and tutorial ids, different texts |

The interface is authored in Russian and the English file is keyed by the Russian text, so a new Russian caption needs one new entry in
`Localization/en-US`; `tools/localization/coverage_report.py` lists the texts that have none, and `ExileCore.Tests --ui-text` checks the
files. `ExileCore.Tests --bilingual-ui` opens the real window, walks all sections in Russian, switches to English, looks for Russian
text left, switches back and compares with the first walk.

## English game names

English names are the original game texts (no back-translation of the Russian ones). The Russian language pack stays local to
the computer where it was built from the client (game texts belong to Grinding Gear Games and are not distributed).
