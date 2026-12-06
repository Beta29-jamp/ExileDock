# Проверка ExileDock на Windows

Для запуска нужны Windows x64, .NET 10 SDK и папка `vendor/pob2` из исходного архива. Для живой сверки нужен распакованный оригинальный PoB2 Desktop 0.23.1. Для проверки GPU и WPF нужна интерактивная сессия Windows. Административные права тестам не требуются. Каждый прогон создаёт отдельный каталог; `EXILECORE_DATA_HOME` направляет запись настроек, кэша и журналов в тестовый профиль.

## Команды

В PowerShell из корня исходников:

```powershell
.\tools\validation\run-validation.ps1 -Category Unit
.\tools\validation\run-validation.ps1 -Category Integration
.\tools\validation\run-validation.ps1 -Category Parity -Desktop 'C:\QA\PoB2-0.23.1'
.\tools\validation\run-validation.ps1 -Category Parity -Fixture O-regen -GoldenOnly
.\tools\validation\run-validation.ps1 -Category Integrity
.\tools\validation\run-validation.ps1 -Category Integrity -Upstream 'C:\QA\pinned-pob2-source'
.\tools\validation\run-validation.ps1 -Category Optimization
.\tools\validation\run-validation.ps1 -Category UI
.\tools\validation\run-validation.ps1 -Category GPU
.\tools\validation\run-validation.ps1 -Category Stability
.\tools\validation\run-validation.ps1 -Category GearOptimizer -Desktop 'C:\QA\PoB2-0.23.1'
.\build.ps1
.\tools\validation\run-validation.ps1 -Category All -Desktop 'C:\QA\PoB2-0.23.1' -ReleaseZip '.\dist\ExileDock-win-x64.zip'
```

По умолчанию отчёт создаётся в `artifacts/validation`. `-Output` позволяет выбрать новый каталог. `-PackageSource` принимает локальный источник NuGet. `-GoldenOnly` сверяет с ранее зафиксированным Desktop-эталоном и явно помечает живую проверку Desktop как SKIPPED. Для расширенного регрессионного прогона `-UserFixtures` принимает каталог копий `A-user-power-siphon.xml` и `K-attribute-strength.xml`. Параметр `-UserBuildStore` принимает путь к JSON, который сценарий копирует для тестов экипировки и пользовательских расчётов. Оригинальные пользовательские XML в репозитории отсутствуют.

HTML-файл `Validation-Center.html` содержит статус каждой категории и ссылки на журналы. `parity/parity-results.jsonl` содержит путь показателя, контекст и допуск. Отдельный `parity-differences.json` оставляет расхождения. В каталоге конкретного прогона лежат входные пути, XML из HubBuild и необработанные ответы обеих эталонных сред. При статусе FAIL или BLOCKED валидатор завершится с ненулевым кодом. Повторите команду с `-Fixture <ID>` для отдельного сценария.

## Эталоны и допуски

`tests/Fixtures/Builds/catalog.json` описывает 20 независимых контрольных XML. `tests/Fixtures/ExpectedResults` хранит оригинальные результаты Desktop, зафиксированные после сравнения с прямым LuaJIT. Живой Desktop запускается из отдельной копии, где к стартовому скрипту добавляется экспорт наблюдений. Headless-зонд загружает исходный PoB2 напрямую, без Lua-адаптеров ExileDock. Тест ExileDock проходит через импорт HubBuild, экспорт и оба штатных расчётных адаптера. WPF-прогон дополнительно проверяет значения Overview и загрузку Calcs в реальном окне.

Сверка проверяет конечные числовые поля MAIN и CALCS, булевы состояния, группы и наборы, полные строки Full DPS, источники атрибутов и выбранные формулы защиты. Числовой допуск составляет max(1e-8, 1e-8 × max(abs(expected), abs(actual))). Идентификаторы расчётного контекста сравниваются в точности. Ноль, отсутствие поля, null и специальные значения различаются.

## Безопасное обновление PoB2

1. Сохраните рабочий Release, исходники и результаты полного проверочного прогона. Зафиксируйте новый PoB2 commit и источник бинарников LuaJIT.
2. Подготовьте runtime в новый каталог через `tools/prepare-pob2-runtime.ps1` с явным `-Destination`. Проверьте ожидаемые адаптации заголовков SimpleGraphic, исходные модули, данные, Lua-библиотеки и архитектуру бинарников.
3. Снимите новые эталоны с оригинального Desktop и прямого LuaJIT для той же версии. Разберите каждую разницу со старым golden. Обновите golden только после объяснения различий, изменений игровых данных и возможных ошибок адаптера.
4. Выполните интеграцию, оптимизацию, WPF, стабильность и аппаратный GPU-прогон. Затем соберите и проверьте распакованный ZIP. До прохождения обязательных проверок сохраните возможность вернуться к предыдущему Release.

Без аппаратной сессии применяйте категории Unit, Integrity, Integration, Optimization и Parity с GoldenOnly. Финальный Windows Release требует отдельного живого Desktop и аппаратного прогона.
