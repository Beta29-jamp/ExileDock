"""
Builds the help coverage reports from the content repository, the XAML and the test results.
Usage: python help_report.py <repo> <help-content test output> <help-ui test output> <report folder>
"""
import json
import pathlib
import re
import sys
from collections import Counter, defaultdict

sys.stdout.reconfigure(encoding='utf-8')
repo, content_out, ui_out, out = map(pathlib.Path, sys.argv[1:5])
out.mkdir(parents=True, exist_ok=True)
app = repo / 'src' / 'ExileCore.App'
folder = app / 'Help' / 'Content' / 'ru-RU'
files = {p.stem: json.loads(p.read_text(encoding='utf-8')) for p in sorted(folder.glob('*.json'))}
topics = {t['id']: t | {'_file': name} for name, f in files.items() for t in f.get('topics', [])}
tutorials = {t['id']: t | {'_file': name} for name, f in files.items() for t in f.get('tutorials', [])}
terms = [t for f in files.values() for t in f.get('terms', [])]

xaml = {p: p.read_text(encoding='utf-8') for p in app.rglob('*.xaml') if 'obj' not in p.parts and 'bin' not in p.parts}
icons = defaultdict(list)
anchors = defaultdict(list)
for path, text in xaml.items():
    rel = path.relative_to(app).as_posix()
    for m in re.finditer(r'<help:HelpIcon\b[^>]*?Topic="([^"{]+)"', text):
        icons[rel].append(m.group(1))
    for m in re.finditer(r'help:Help\.Anchor="([^"]+)"', text):
        anchors[rel].append(m.group(1))
hints = {p.relative_to(app).as_posix(): re.findall(r'<help:LearningHint Topic="([^"]+)"', t) for p, t in xaml.items()}
coverage = json.loads((content_out / 'help-coverage.json').read_text(encoding='utf-8'))
walk = json.loads((ui_out / 'tutorial-walkthrough.json').read_text(encoding='utf-8')) if (ui_out / 'tutorial-walkthrough.json').exists() else []
checks_c = json.loads((content_out / 'help-content.json').read_text(encoding='utf-8'))
checks_u = json.loads((ui_out / 'help-ui.json').read_text(encoding='utf-8')) if (ui_out / 'help-ui.json').exists() else []

titles = {
    'build:overview': 'Обзор', 'build:gear': 'Экипировка', 'build:skills': 'Умения', 'build:passives': 'Пассивки',
    'build:configuration': 'Configuration', 'build:calcs': 'Calcs', 'build:smart-trade': 'Торговля → Smart Trade',
    'page:price': 'Торговля → Прайс-чек', 'page:market': 'Торговля → Рынок и валюта', 'page:whispers': 'Торговля → Сообщения',
    'tool:economy': 'Торговля → Экономика', 'tool:farm': 'Торговля → Фарм', 'build:gear-optimizer': 'Оптимизация → Экипировка',
    'build:optimizer': 'Оптимизация → Пассивки и атрибуты', 'tool:craft': 'Крафт', 'build:advisor': 'Советник',
    'build:library': 'Мои билды → Сохранённые', 'build:import': 'Мои билды → Импорт и экспорт', 'tool:catalog': 'Мои билды → Каталог билдов',
    'page:settings': 'Настройки → Общие', 'page:learning': 'Настройки → Обучение', 'page:glossary': 'Настройки → Справочник терминов',
    'page:diagnostics': 'Настройки → Диагностика', 'page:updates': 'Обновления'}

def md_table(header, rows):
    lines = ['| ' + ' | '.join(header) + ' |', '|' + '---|' * len(header)]
    lines += ['| ' + ' | '.join(str(c).replace('|', '\\|').replace('\n', ' ') for c in r) + ' |' for r in rows]
    return '\n'.join(lines)

# 1. Coverage inventory per section
by_section = defaultdict(list)
for t in topics.values():
    by_section[t['section']].append(t)
rows = []
for c in coverage:
    target = c['target']
    sec = by_section.get(target, [])
    rows.append([titles.get(target, target), f'`{target}`', 'да' if c['section'] else 'нет', c['welcome'], len(c['tours']),
                 ', '.join(c['tours']), len(sec), c['withExamples'], c['results'], c['mistakes'], 'да' if c['replay'] else 'нет'])
inventory = ['# Help Coverage Inventory', '',
             'Собрано скриптом `tools/help/help_report.py` из `Help/Content/ru-RU/*.json`, XAML и результатов тестов.',
             'Navigation ID — цель навигации оболочки (`MainWindow.Shell.cs`).', '',
             md_table(['Раздел', 'Navigation ID', 'Описание раздела', 'Слайдов', 'Сценариев', 'Сценарии', 'Подсказок', 'С примером',
                       'С результатом', 'Ошибки/важно', 'Повтор'], rows), '',
             '## Якоря и значки «?» по файлам интерфейса', '',
             md_table(['Файл', 'Якорей (Help.Anchor)', 'Значков «?»', 'Встроенных подсказок'],
                      [[f, len(anchors.get(f, [])), len(icons.get(f, [])), len(hints.get(f, []))]
                       for f in sorted(set(anchors) | set(icons))]), '',
             f'Всего: {sum(map(len, anchors.values()))} якорей, {sum(map(len, icons.values()))} значков «?» в XAML '
             f'(плюс «?» на карточках «Обзора» и на строках Configuration с проверенным пояснением), '
             f'{sum(map(len, hints.values()))} встроенных подсказок режима обучения.', '',
             '## Найденные в коде элементы по разделам', '']
for f in sorted(anchors):
    inventory.append(f'**{f}**: ' + ', '.join(f'`{a}`' for a in sorted(set(anchors[f]))))
    inventory.append('')
(out / '02-Help-Coverage-Inventory.md').write_text('\n'.join(inventory), encoding='utf-8')

# 2. Topic list
lines = ['# Список контекстных подсказок', '', f'Всего подсказок: {len(topics)}. Поля: что это / что сделать / пример / результат / важно / частые ошибки.', '']
for target in [c['target'] for c in coverage] + ['app']:
    sec = sorted(by_section.get(target, []), key=lambda t: t['id'])
    if not sec:
        continue
    lines += [f'## {titles.get(target, target)} (`{target}`)', '',
              md_table(['Help ID', 'Заголовок', 'Что это', 'Пример', 'Результат', 'Важно/ошибки', 'Сценарий'],
                       [[f"`{t['id']}`", t['title'], (t['what'][:110] + '…') if len(t['what']) > 110 else t['what'],
                         'да' if t.get('example') else '', 'да' if t.get('result') else '',
                         'да' if t.get('warning') or t.get('mistakes') else '', t.get('tutorial', '')] for t in sec]), '']
(out / '09-Contextual-Help-List.md').write_text('\n'.join(lines), encoding='utf-8')

# 3. Tutorial list and walkthrough results
walk_by = defaultdict(list)
for w in walk:
    walk_by[w['tutorial']].append(w)
rows = []
for t in sorted(tutorials.values(), key=lambda t: (t['group'], t['kind'], t['id'])):
    steps = t['steps']
    shown = walk_by.get(t['id'], [])
    anchored = [w for w in shown if w.get('anchor')]
    lit = [w for w in anchored if w.get('highlighted')]
    types = Counter(s.get('type', 'Slide' if t['kind'] == 'Welcome' else 'Info') for s in steps)
    rows.append([t['group'], f"`{t['id']}`", t['title'], 'слайды' if t['kind'] == 'Welcome' else 'на экране', len(steps),
                 ', '.join(f'{k}×{v}' for k, v in sorted(types.items())), t.get('requires', ''),
                 f'{len(lit)}/{len(anchored)}' if anchored else '—', 'да' if shown else 'нет'])
tlines = ['# Полный список обучающих сценариев', '',
          f'Всего сценариев: {len(tutorials)} ({sum(1 for t in tutorials.values() if t["kind"] == "Welcome")} приветственных презентаций, '
          f'{sum(1 for t in tutorials.values() if t["kind"] == "Tour")} пошаговых руководств на экране).', '',
          'Колонка «Подсветка» — результат автоматического прохода `--help-ui`: сколько шагов с якорем нашли видимый элемент и обвели его.',
          'Шаг без подсветки показывает пояснение «элемент недоступен/скрыт» и кнопку «Пропустить шаг» (обычно нужен результат расчёта или раскрытая секция).', '',
          md_table(['Группа', 'ID', 'Название', 'Вид', 'Шагов', 'Типы шагов', 'Требует', 'Подсветка', 'Пройден автотестом'], rows), '']
missed = [w for w in walk if w.get('anchor') and not w.get('highlighted')]
tlines += ['## Шаги без подсветки в автоматическом проходе', '',
           md_table(['Сценарий', 'Шаг', 'Якорь', 'Причина'],
                    [[w['tutorial'], w['step'], w['anchor'], 'элемент скрыт или требует данных (показано пояснение и «Пропустить шаг»)'] for w in missed]) if missed else 'Нет.', '']
(out / '08-Tutorial-List.md').write_text('\n'.join(tlines), encoding='utf-8')

# 4. Test results
def checks_table(checks):
    return md_table(['Группа', 'Проверка', 'Итог', 'Подробности'],
                    [[c['Group'], c['Name'], 'PASS' if c['Passed'] else 'FAIL', (c['Detail'] or '')[:160]] for c in checks])
(out / 'help-tests.md').write_text('\n'.join([
    '# Автоматические тесты системы подсказок', '',
    f"`--help-content`: {sum(c['Passed'] for c in checks_c)}/{len(checks_c)} PASS", '', checks_table(checks_c), '',
    f"`--help-ui`: {sum(c['Passed'] for c in checks_u)}/{len(checks_u)} PASS", '', checks_table(checks_u), '']), encoding='utf-8')

# 5. Russian content documentation (full text)
doc = ['# Русскоязычное содержимое обучения', '', 'Полный текст всех подсказок, слайдов и шагов — так, как его видит пользователь.', '']
for name, f in files.items():
    doc += [f'## Файл `{name}.json`', '']
    for t in f.get('topics', []):
        doc.append(f"### {t['title']} · `{t['id']}`")
        for key, label in [('what', 'Что это?'), ('do', 'Что нужно сделать?'), ('example', 'Пример'), ('result', 'Результат'),
                           ('warning', 'Важно'), ('mistakes', 'Частые ошибки'), ('otherwise', 'Если недоступно')]:
            if t.get(key):
                doc.append(f'- **{label}** {t[key]}')
        doc.append('')
    for t in f.get('tutorials', []):
        doc += [f"### Сценарий «{t['title']}» · `{t['id']}`", '']
        if t.get('requiresText'):
            doc.append(f"_Требование:_ {t['requiresText']}")
        for i, s in enumerate(t['steps'], 1):
            doc.append(f"{i}. **{s['title']}** — {s['text']}" + (f" _Пример:_ {s['example']}" if s.get('example') else '') +
                       (f" _Что произойдёт:_ {s['result']}" if s.get('result') else '') + (f" 💡 {s['tip']}" if s.get('tip') else ''))
        doc.append('')
    for t in f.get('terms', []):
        doc.append(f"- **{t['ru']}** ({t['en']}): {t['text']}")
    doc.append('')
(out / '10-Russian-Help-Content.md').write_text('\n'.join(doc), encoding='utf-8')
print(len(topics), 'topics', len(tutorials), 'tutorials', len(terms), 'terms',
      sum(map(len, anchors.values())), 'anchors', sum(map(len, icons.values())), 'icons')
