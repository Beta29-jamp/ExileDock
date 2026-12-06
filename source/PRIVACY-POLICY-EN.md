# ExileDock — Privacy Policy (DRAFT)

> **Draft for review by a lawyer.** It describes what the program actually does (checked in the source, 3 December 2026). It is not
> legal advice and does not guarantee GDPR compliance.

**Controller / publisher:** Beta 29 · **Contact:** jamp2341@gmail.com

## 1. Short version

ExileDock works on your computer. It has no account, no analytics, no advertising identifier and no server of ours. We do not
receive your builds, items, clipboard, game log or settings.

## 2. What the program stores on your computer

Folder `%LOCALAPPDATA%\ExileDock` (or the `data` folder next to the program in portable mode):

| Data | Purpose | Leaves your computer? | How to delete |
|---|---|---|---|
| Saved builds, item library, price-check and gear-optimiser history, craft plans, advisor plans | the features that use them | no | delete the files or the folder |
| Settings (language, league, hotkeys, window and overlay positions, paths), tutorial progress | to remember your choices | no | delete `settings.json`, `learning-state.json`, `ui-state.json` |
| Cache of trade catalogues, currency rates, item artwork | speed and offline use | no | the folder `cache` (rebuilt when needed) |
| Log `exiledock.log` | diagnosing errors; contains technical messages (including error texts of the calculation engine) and web addresses that were opened | no, unless you attach it to a report yourself | delete the file |
| Language pack | texts of the Russian game client | no | folder `localization` |

If you used the program under its former names, on the first start it **copies** your data from `%LOCALAPPDATA%\PoE2HUB`,
`%LOCALAPPDATA%\ExileCore` or `%LOCALAPPDATA%\ExileLens`. Those folders are not changed or deleted; delete them yourself when you no longer need them.

## 3. What the program reads and writes

* **Clipboard.** Only when you press the price-check hotkey (after one Ctrl+C is sent to the game), when you press the overlay hotkey,
  or when you press an "import from clipboard" button. The text is parsed locally; it is used only if it looks like a game item.
  The clipboard is not watched in the background and not sent anywhere. Item text you check can be stored in your local history.
  The program puts text into the clipboard when you ask it to copy something (a price, a message, a trade command).
* **Game log (Client.txt).** While the "follow the log" switch is on, the program follows the game log to show whispers (player names and
  messages). This stays on your computer and is not sent anywhere. You can switch it off.
* **Game window.** The program finds the game window and checks whether it is in front. It does not read game memory.

## 4. Network connections

| Address | When | What is sent | Why |
|---|---|---|---|
| www.pathofexile.com, ru.pathofexile.com (trade site) | when you use price search (not in public builds, which open the site in your browser instead) | search filters, league; a User-Agent with the program name and version; your IP address is visible to the server as for any web request | listing search |
| poe.ninja | on start and when you refresh | league name | currency rates |
| raw.githubusercontent.com, api.github.com | only when you ask to update the passive tree or check PoB2 releases | request for a public file | updates |
| art.pobredux.com | when item artwork is needed | request for an image | pictures of equipment |

No cookies, no account names, no POESESSID and no authentication are sent. Each of those services sees your IP address and has its
own privacy policy.

## 5. What we do not do

No telemetry, no crash upload, no advertising, no profiling, no sale of data, no hidden identifiers. If optional diagnostics are
added later they will be off by default, will show you the report before sending and will ask for your consent.

## 6. Your rights

Because we hold no personal data about you, there is nothing to request from us; everything is in the folder above and you can
read, copy or delete it. If you contact us for support, the data you send is used only to answer you.

## 7. Changes

The policy changes with the program; the date and version are shown below. Version 3.2.0 — 4 December 2026.

## Points for the lawyer

Controller identity and address; legal basis for support correspondence; whether processing of other players' names in the game log
(whispers) needs a statement; children; international data transfer by the third-party services of section 4; the cookie/consent
rules (none are used); requirements for distribution through stores.
