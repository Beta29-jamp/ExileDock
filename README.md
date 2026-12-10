# ExileDock 3.5.0 (beta)

[English](#english) · [Русский](#русский) · [Download / Скачать](../../releases) · [Bugs / Ошибки](../../issues)

> This product isn't affiliated with or endorsed by Grinding Gear Games in any way.

## English

ExileDock is a Windows companion for Path of Exile 2.

* build analysis on the bundled Path of Building 2 engine (version 0.24.0, no separate PoB 2 installation needed);
* passive skill tree;
* item price check on a hotkey with search filters (the search itself opens on the official trade site);
* crafting, upgrade search and a build advisor;
* interface, help and learning mode in Russian and English.

**This is a beta.** Expect bugs. Keep a copy of your builds before the first start.

### What's new since 3.2.0

**Path of Building 2 engine 0.24.0**

* The calculation engine is updated from 0.23.1 to 0.24.0. Numbers for the same build may differ from earlier versions.
* Skills tied to one weapon set are marked "Weapon set 1 only" or "Weapon set 2 only" and calculated with that set. The set
  comes from the build; ExileDock cannot change it yet.
* New combat settings, including minion rage and Runic Ward conditions.
* A BuildPlanner file (`.build`) for the planner built into the game can be exported from "My Builds": one loadout, the one
  open now. Loading such a file in the game has not been tested yet.
* The previous engine, 0.23.1, comes with the program and can be restored in "Updates".

**New interface**

* A new look and a rearranged layout in most sections: key figures on the overview, resistance rings, a side panel for the
  selected item, cards instead of long tables where that is easier to read.
* The window stays usable at small sizes (down to 1000×660).

**Sections**

* **Skills:** every gem shows its level and quality; support gems and disabled gems look different.
* **Calcs:** a new "Charts" view: average hit by damage type, what skills add to Full DPS, the largest survivable hit and
  reserved pools. All numbers come from the same PoB2 calculation.
* **Equipment:** a "Price check" button for the selected item.
* **Price check:** rarely used conditions fold away, with a summary of what is set.
* **Gear optimizer:** one "Add candidates" button and counters by item type.
* **Passive tree:** zoom controls sit above the node counters.
* **Import and export:** two separate cards; importing creates a new build.

**Crafting**

* 28 item classes instead of 8, grouped and searchable.
* Jewels, flasks, charms, relics, tablets and waystones have their own modifier limits.
* Wands, staves, foci and jewels can be crafted with random orbs.
* Probabilities are approximate: the game files hold no real modifier weights.

### Screenshots

Sample builds are shown.

**Build overview**

![Build overview](en-1-overview.png)

**Skills with their own weapon sets**

![Skills with weapon sets](en-2-skills.png)

**Passive skill tree**

![Passive skill tree](en-3-passives.png)

**Calcs: charts**

![Calcs charts](en-6-calcs.png)

**Crafting**

![Crafting](en-4-craft.png)

**Item price check** (sample item)

<img src="en-5-price-check.png" width="360" alt="Item price check window">

### Before you install

* The engine contains the data of game version 0.5.x. Compatibility with Path of Exile 2 1.0 is not claimed.
* The league list comes from poe.ninja. After a new league starts, restart the program and choose it in Settings.
* The program is not signed with a Windows certificate, so SmartScreen may show a warning.
* You need 64-bit Windows 10 (build 17763 or newer) or Windows 11; tested only on Windows 11. No .NET or Python needed.
* The price check over the running game has not been tested enough yet — feedback on it is especially welcome.

### Download

Open [Releases](../../releases), take the installer `ExileDock-Setup-x64.exe` or the archive without installation
`ExileDock-win-x64-portable.zip`, and check the checksum against `SHA256SUMS.txt`. Updates are installed by hand from the same page.
The installer updates an earlier version in place; your builds and settings are kept.

### What the program does with your data

* No telemetry, no accounts, no server of ours.
* On a hotkey it sends the game one Ctrl+C and reads the clipboard.
* While log following is on, it reads `Client.txt` to show whispers. You can switch this off.
* It does not read game memory, change game files or inject code. Trade chat commands are only copied.
* It connects to poe.ninja (currency rates and league list) and art.pobredux.com (item pictures), and on your request to GitHub
  (passive tree and Path of Building updates).

Details are in the privacy policy and terms of use inside the program folder.

### Bugs and questions

Open an [Issue](../../issues). **Issues are public:** do not attach passwords, tokens, account names, clipboard contents, or a log
you have not checked. Do not report vulnerabilities publicly — the address for them is in `SECURITY.md` inside the program folder.

### Source code and rights

The source code is in the [source](source/) folder under the GNU GPL version 3 (`LICENSE`). The repository is meant for reading
and checking the code: **the program cannot be built from it out of the box**, because it does not contain the game's data and
images or the Path of Building 2 calculation engine (see "Сборка из исходников" in [source/README.md](source/README.md)).
The licence does not cover game names, data and images, which belong to Grinding Gear Games, and does not replace the licences of
third-party components (`THIRD-PARTY-NOTICES.md` inside the program).

---

## Русский

ExileDock — помощник для Path of Exile 2 под Windows.

* разбор билда на встроенном движке Path of Building 2 (версия 0.24.0, ставить PoB 2 отдельно не нужно);
* дерево пассивных умений;
* оценка предмета по горячей клавише и подбор фильтров поиска (сам поиск открывается на официальном сайте торговли);
* крафт, подбор улучшений, советник;
* интерфейс, справка и обучение на русском и английском.

**Это бета.** Возможны ошибки. Перед первым запуском сохраните копию своих билдов.

### Что нового после 3.2.0

**Движок Path of Building 2 0.24.0**

* Расчётный движок обновлён с 0.23.1 до 0.24.0. Числа для того же билда могут отличаться от прежних версий.
* Умения, привязанные к одному набору оружия, помечены «Только набор оружия 1» или «Только набор оружия 2» и считаются
  с этим набором. Набор берётся из билда; менять его в ExileDock пока нельзя.
* Новые настройки боя, в том числе свирепость приспешника и условия Runic Ward (подписи Runic Ward — на английском).
* Из раздела «Мои билды» можно выгрузить файл BuildPlanner (`.build`) для встроенного в игру планировщика: один набор,
  открытый сейчас. Загрузка такого файла в игре ещё не проверялась.
* Прежний движок 0.23.1 поставляется вместе с программой, вернуть его можно в разделе «Обновления».

**Новый интерфейс**

* Новый вид и другая компоновка в большинстве разделов: ключевые показатели на обзоре, кольца сопротивлений, боковая панель
  выбранного предмета, карточки вместо длинных таблиц там, где так читать проще.
* Окном можно пользоваться и в небольшом размере (до 1000×660).

**Разделы**

* **Умения:** у каждого камня видны уровень и качество; камни поддержки и отключённые камни выглядят иначе.
* **Расчёты:** новый вид «Диаграммы»: средний удар по типам урона, вклад умений в Full DPS, наибольший выдерживаемый удар
  и занятые запасы. Все числа — из того же расчёта PoB2.
* **Экипировка:** кнопка «Оценить цену» для выбранного предмета.
* **Прайс-чек:** редко нужные условия сворачиваются, а заданное видно в краткой сводке.
* **Оптимизация экипировки:** одна кнопка «Добавить кандидатов» и счётчики по типам предметов.
* **Дерево пассивов:** кнопки масштаба стоят над счётчиками узлов.
* **Импорт и экспорт:** две отдельные карточки; импорт создаёт новый билд.

**Крафт**

* 28 классов предметов вместо 8, по группам и с поиском.
* У самоцветов, флаконов, оберегов, реликвий, плиток и путевых камней свои лимиты свойств.
* Жезлы, посохи, фокусы и самоцветы можно крафтить случайными сферами.
* Вероятности приблизительные: настоящих весов модификаторов в файлах игры нет.

### Как это выглядит

Показаны примеры билдов.

**Обзор билда**

![Обзор билда](ru-1-overview.png)

**Умения со своими наборами оружия**

![Умения с наборами оружия](ru-2-skills.png)

**Дерево пассивных умений**

![Дерево пассивных умений](ru-3-passives.png)

**Расчёты: диаграммы**

![Диаграммы расчётов](ru-6-calcs.png)

**Крафт**

![Крафт](ru-4-craft.png)

**Оценка предмета** (пример предмета)

<img src="ru-5-price-check.png" width="360" alt="Окно оценки предмета">

### Что важно знать до установки

* В движке — данные игры версии 0.5.x. Совместимость с Path of Exile 2 1.0 не заявляется.
* Список лиг берётся с poe.ninja. После начала новой лиги перезапустите программу и выберите её в настройках.
* Программа не подписана сертификатом Windows, поэтому SmartScreen может показать предупреждение.
* Нужна 64-разрядная Windows 10 (сборка 17763 и новее) или Windows 11; проверялась только на Windows 11. .NET и Python не нужны.
* Оценка предмета поверх игры пока проверена недостаточно — особенно ждём отзывы о ней.

### Скачать

Откройте [релизы](../../releases), возьмите установщик `ExileDock-Setup-x64.exe` или архив без установки
`ExileDock-win-x64-portable.zip` и сверьте контрольную сумму с `SHA256SUMS.txt`. Обновления ставятся вручную из того же раздела.
Установщик обновляет прежнюю версию на месте; билды и настройки сохраняются.

### Что программа делает с вашими данными

* Телеметрии, учётных записей и своего сервера нет.
* По горячей клавише посылает игре одно Ctrl+C и читает буфер обмена.
* Пока включено слежение, читает `Client.txt`, чтобы показывать личные сообщения. Это можно выключить.
* Память игры не читает, файлы игры не меняет, код не внедряет. Команды торгового чата только копирует.
* Обращается к poe.ninja (курсы валют и список лиг) и art.pobredux.com (картинки предметов), а по вашей просьбе — к GitHub
  (обновления дерева и Path of Building).

Подробности — в политике конфиденциальности и условиях использования внутри папки программы.

### Ошибки и вопросы

Создайте [Issue](../../issues). **Issue видны всем:** не прикладывайте пароли, токены, имена учётных записей, содержимое буфера
и журнал без проверки. Об уязвимостях не пишите публично — адрес для них указан в `SECURITY.md` внутри папки программы.

### Исходный код и права

Исходный код программы — в папке [source](source/) под лицензией GNU GPL версии 3 (`LICENSE`). Репозиторий нужен, чтобы
прочитать и проверить код: **собрать программу из него «из коробки» нельзя**, потому что в него не входят данные и изображения
игры и расчётный движок Path of Building 2 (подробности в [source/README.md](source/README.md), раздел «Сборка из исходников»).
Лицензия не распространяется на названия, данные и изображения игры, принадлежащие Grinding Gear Games, и не заменяет
лицензии сторонних компонентов (`THIRD-PARTY-NOTICES.md` внутри программы).
