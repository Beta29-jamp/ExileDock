# ExileDock (beta)

[Русский](#русский) · [English](#english) · [Download / Скачать](../../releases) · [Bugs / Ошибки](../../issues)

> This product isn't affiliated with or endorsed by Grinding Gear Games in any way.

## Русский

ExileDock — помощник для Path of Exile 2 под Windows.

* разбор билда на встроенном движке Path of Building 2 (версия 0.23.1, ставить PoB 2 отдельно не нужно);
* дерево пассивных умений;
* оценка предмета по горячей клавише и подбор фильтров поиска (сам поиск открывается на официальном сайте торговли);
* крафт, подбор улучшений, советник;
* интерфейс, справка и обучение на русском и английском.

**Это бета.** Возможны ошибки. Перед первым запуском сохраните копию своих билдов.

### Как это выглядит

**Обзор билда**

![Обзор билда]([screenshots/ru-1-overview.png](https://github.com/Beta29-jamp/ExileDock/blob/129d105d8f1c5fd04afba6753c8f359c6318105d/en-1-overview.png))

**Дерево пассивных умений**

![Дерево пассивных умений](screenshots/ru-3-passives.png)

**Экипировка**

![Экипировка](screenshots/ru-2-equipment.png)

**Оценка предмета** (пример предмета)

<img src="screenshots/ru-4-price-check.png" width="360" alt="Окно оценки предмета">

### Что важно знать до установки

* **Названия предметов, свойства, умения и пассивы — на английском.** Русского языкового пакета в сборке нет.
* Предметы лучше копировать из английского клиента игры: из русского они распознаются частично.
* Программа не подписана сертификатом Windows, поэтому SmartScreen может показать предупреждение.
* Нужна 64-разрядная Windows 10 (сборка 17763 и новее) или Windows 11; проверялась только на Windows 11. .NET и Python не нужны.
* Оценка предмета поверх игры пока проверена недостаточно — особенно ждём отзывы о ней.

### Скачать

Откройте [релизы](../../releases), возьмите установщик `ExileDock-Setup-x64.exe` или архив без установки
`ExileDock-win-x64-portable.zip` и сверьте контрольную сумму с `SHA256SUMS.txt`. Обновления ставятся вручную из того же раздела.

### Что программа делает с вашими данными

* Телеметрии, учётных записей и своего сервера нет.
* По горячей клавише посылает игре одно Ctrl+C и читает буфер обмена.
* Пока включено слежение, читает `Client.txt`, чтобы показывать личные сообщения. Это можно выключить.
* Память игры не читает, файлы игры не меняет, код не внедряет. Команды торгового чата только копирует.
* Обращается к poe.ninja (курсы валют) и art.pobredux.com (картинки предметов), а по вашей просьбе — к GitHub (обновления дерева
  и Path of Building).

Подробности — в политике конфиденциальности и условиях использования внутри папки программы.

### Ошибки и вопросы

Создайте [Issue](../../issues). **Issue видны всем:** не прикладывайте пароли, токены, имена учётных записей, содержимое буфера
и журнал без проверки. Об уязвимостях не пишите публично — адрес для них указан в `SECURITY.md` внутри папки программы.

### Исходный код и права

Исходный код в этом репозитории не публикуется. Лицензия программы и уведомления сторонних компонентов — в файлах `LICENSE` и
`THIRD-PARTY-NOTICES.md` внутри программы. Названия, данные и изображения игры принадлежат Grinding Gear Games.

---

## English

ExileDock is a Windows companion for Path of Exile 2.

* build analysis on the bundled Path of Building 2 engine (version 0.23.1, no separate PoB 2 installation needed);
* passive skill tree;
* item price check on a hotkey with search filters (the search itself opens on the official trade site);
* crafting, upgrade search and a build advisor;
* interface, help and learning mode in Russian and English.

**This is a beta.** Expect bugs. Keep a copy of your builds before the first start.

### Screenshots

**Build overview**

![Build overview](screenshots/en-1-overview.png)

**Passive skill tree**

![Passive skill tree](screenshots/en-3-passives.png)

**Equipment**

![Equipment](screenshots/en-2-equipment.png)

**Item price check** (sample item)

<img src="screenshots/en-4-price-check.png" width="360" alt="Item price check window">

### Before you install

* **Names of items, their properties, skills and passives are in English** in both interface languages.
* Copy items from the English game client: items from the Russian client are recognised only in part.
* The program is not signed with a Windows certificate, so SmartScreen may show a warning.
* You need 64-bit Windows 10 (build 17763 or newer) or Windows 11; tested only on Windows 11. No .NET or Python needed.
* The price check over the running game has not been tested enough yet — feedback on it is especially welcome.

### Download

Open [Releases](../../releases), take the installer `ExileDock-Setup-x64.exe` or the archive without installation
`ExileDock-win-x64-portable.zip`, and check the checksum against `SHA256SUMS.txt`. Updates are installed by hand from the same page.

### What the program does with your data

* No telemetry, no accounts, no server of ours.
* On a hotkey it sends the game one Ctrl+C and reads the clipboard.
* While log following is on, it reads `Client.txt` to show whispers. You can switch this off.
* It does not read game memory, change game files or inject code. Trade chat commands are only copied.
* It connects to poe.ninja (currency rates) and art.pobredux.com (item pictures), and on your request to GitHub (passive tree and
  Path of Building updates).

Details are in the privacy policy and terms of use inside the program folder.

### Bugs and questions

Open an [Issue](../../issues). **Issues are public:** do not attach passwords, tokens, account names, clipboard contents, or a log
you have not checked. Do not report vulnerabilities publicly — the address for them is in `SECURITY.md` inside the program folder.

### Source code and rights

The source code is not published in this repository. The program's licence and third-party notices are in `LICENSE` and
`THIRD-PARTY-NOTICES.md` inside the program. Game names, data and images belong to Grinding Gear Games.
