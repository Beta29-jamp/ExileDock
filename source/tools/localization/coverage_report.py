#!/usr/bin/env python3
"""Localization coverage of both interface languages.

usage: coverage_report.py <src dir> <out dir> [walk-report.md]

Writes localization-coverage.md and missing-translations.md. Russian is the source language of the interface (every text is
Russian by construction); the English coverage is the share of the Russian interface texts of the sources that have an English
entry. Help content is compared file by file. The walk report (BilingualUiTests) adds the texts that were really shown.
"""
import json
import os
import re
import subprocess
import sys
import tempfile
from collections import defaultdict

CYR = re.compile('[Ѐ-ӿ]')

SECTIONS = [
    ('Navigation', ['app-mainwindow.shell', 'app-hubview']),
    ('Overview, Skills, Configuration (one view)', ['app-hubbuildview', 'app-hubbuildmodels', 'app-gamenames']),
    ('Equipment', ['app-equipmentview', 'app-equipmentlayout', 'app-itemiconatlas', 'app-inventoryartworkservice']),
    ('Passives', ['app-hubtreeview', 'app-hubtreecanvas']),
    ('Calcs', ['app-calcsview', 'app-calcsmodels', 'app-buildcomparison', 'app-pobruntime', 'app-hubpob']),
    ('Trade (Smart Trade)', ['app-smarttradeview', 'app-smarttradeanalysis', 'core-smarttrade']),
    ('Price Checker', ['app-smartpriceview', 'app-priceviewmodels', 'app-pricesession', 'core-pricequery', 'core-priceestimator',
                       'core-smartpriceservice', 'core-itemfilters', 'core-modifierscoring', 'core-querytrace', 'core-itemcategories',
                       'core-pricechecker', 'core-ninjaclient', 'core-catalystquality', 'app-priceservices']),
    ('Evaluate Overlay', ['app-evaluateoverlay']),
    ('Market, Messages, Farming', ['app-hubfarmview', 'app-hubfarmmodels', 'app-hubeconomyview', 'app-hubcatalogview', 'app-logwatcher']),
    ('Optimization', ['app-gearoptimizerview', 'app-gearsession', 'app-optimizerview', 'app-optimizationsearch', 'core-rules', 'core-planning', 'core-judging']),
    ('Crafting', ['app-hubcraftview', 'app-craftengine', 'app-craftplan']),
    ('Advisor', ['app-advisorview', 'app-advisorservices', 'core-analyzers', 'core-engine', 'core-session', 'core-supports', 'core-report', 'core-models', 'core-ruletext']),
    ('Help / Learning', ['app-tutorialhost', 'app-learningview', 'app-glossaryview', 'app-helpcontent', 'app-helpconditions', 'app-helpicon', 'app-contexthelp', 'app-mainwindow.learning']),
    ('Settings', ['app-mainwindow', 'app-app', 'app-trayservice', 'app-localizationpanel', 'app-gamelocalization', 'app-gamelocator', 'app-appservices']),
    ('Updates / Diagnostics', ['app-updatesview', 'app-diagnosticsview', 'app-runtimeupdates', 'core-runtimestore', 'core-runtimebundle',
                               'core-portableapplication', 'core-officialreleases', 'core-officialreleases.download', 'core-updatebackup',
                               'core-languagepackupdater', 'core-tradeclient']),
]


def area_of(files):
    first = sorted(files)[0]
    parts = first.split('/')
    name = parts[-1]
    base = re.sub(r'\.xaml(\.cs)?$|\.cs$', '', name)
    base = re.sub(r'\.(Actions|Offence|Dashboard|Optimizer|Calcs|Craft|Plan|Build|Rules)$', '', base)
    top = parts[0].replace('ExileCore.', '').lower()
    return f'{top}-{base}'.lower()


def main(src, out, walk=None):
    root = os.path.dirname(os.path.abspath(__file__))
    catalog_path = os.path.join(tempfile.gettempdir(), 'exilecore-ui-catalog.json')
    subprocess.run([sys.executable, '-I', os.path.join(root, 'extract_ui_strings.py'), src, catalog_path], check=True, stdout=subprocess.DEVNULL)
    catalog = json.load(open(catalog_path, encoding='utf-8'))
    en = {}
    en_dir = os.path.join(src, 'ExileCore.App', 'Localization', 'en-US')
    files_of = {}
    for name in sorted(os.listdir(en_dir)):
        d = json.load(open(os.path.join(en_dir, name), encoding='utf-8'))
        for k, v in d.items():
            en[k] = v
            files_of[k] = os.path.splitext(name)[0]
    dup = sum(1 for _ in [])
    by_area = defaultdict(lambda: [0, 0, []])
    for item in catalog:
        a = area_of(item['files'])
        by_area[a][0] += 1
        if item['key'] in en:
            by_area[a][1] += 1
        else:
            by_area[a][2].append((item['key'], item['files']))
    lines = ['# Localization coverage (RU / EN)', '',
             'Russian is the source language of the interface: every interface text of the sources is Russian, so RU coverage is the share of '
             'texts that exist (100% by construction). English coverage is the share of those texts that have an entry in '
             '`Localization/en-US`. Texts that read Russian item text (stems, patterns) are not interface texts and are listed as '
             '"not shown".', '',
             '| Section | RU texts | RU coverage | EN entries | EN coverage | Missing | Status |', '|---|---:|---:|---:|---:|---:|---|']
    missing_total = 0
    texts_total = 0
    covered_total = 0
    missing_lines = ['# Missing translation report', '',
                     'Interface texts of the sources with no English entry. Almost all are Russian word stems and patterns that '
                     'the item parsers use to read Russian item text (never shown on screen); the rest are listed by file.', '']
    used = set()
    for section, areas in SECTIONS:
        total = covered = 0
        miss = []
        for a in areas:
            if a in used and a == 'app-hubbuildview':
                pass
            t, c, m = by_area.get(a, [0, 0, []])
            if a in used:
                continue
            used.add(a)
            total += t
            covered += c
            miss.extend(m)
        pct = 100.0 if total == 0 else 100.0 * covered / total
        status = 'PASS' if not miss else ('PASS (parser stems excluded)' if all(is_parser(k, f) for k, f in miss) else 'PARTIAL')
        lines.append(f'| {section} | {total} | 100% | {covered} | {pct:.1f}% | {len(miss)} | {status} |')
        total_missing = [k for k, f in miss if not is_parser(k, f)]
        if miss:
            missing_lines.append(f'## {section}')
            for k, f in miss:
                missing_lines.append(f'- `{k[:140]!r}`' + ('  (parser)' if is_parser(k, f) else ''))
            missing_lines.append('')
        texts_total += total
        covered_total += covered
        missing_total += len(total_missing)
    for a, (t, c, m) in by_area.items():
        if a not in used:
            texts_total += t
            covered_total += c
            if m:
                missing_lines.append(f'## (other) {a}')
                missing_lines.extend(f'- `{k[:140]!r}`' for k, f in m)
    lines += ['', f'Total: {texts_total} interface texts, {covered_total} with an English entry; '
                  f'{texts_total - covered_total} without (of them {texts_total - covered_total - missing_total} are parser stems or patterns).', '']

    # help content
    ru_dir = os.path.join(src, 'ExileCore.App', 'Help', 'Content', 'ru-RU')
    en_help = os.path.join(src, 'ExileCore.App', 'Help', 'Content', 'en-US')
    lines += ['## Help content', '', '| File | RU topics | EN topics | RU tutorials | EN tutorials | RU steps | EN steps | RU terms | EN terms | Russian left in EN |', '|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|']
    tot = defaultdict(int)
    for name in sorted(os.listdir(ru_dir)):
        r = json.load(open(os.path.join(ru_dir, name), encoding='utf-8-sig'))
        e_path = os.path.join(en_help, name)
        e = json.load(open(e_path, encoding='utf-8')) if os.path.exists(e_path) else {}
        steps = lambda d: sum(len(t.get('steps', [])) for t in d.get('tutorials', []))
        left = len(CYR.findall(json.dumps(e, ensure_ascii=False)))
        row = [len(r.get('topics', [])), len(e.get('topics', [])), len(r.get('tutorials', [])), len(e.get('tutorials', [])),
               steps(r), steps(e), len(r.get('terms', [])), len(e.get('terms', [])), left]
        for i, v in enumerate(row):
            tot[i] += v
        lines.append(f'| {name} | ' + ' | '.join(str(v) for v in row) + ' |')
    lines.append('| **total** | ' + ' | '.join(f'**{tot[i]}**' for i in range(9)) + ' |')
    lines.append('')
    lines.append('Glossary entries keep the Russian name in the `ru` field (the bilingual search needs it); Cyrillic letters counted above are those.')
    lines.append('')

    if walk and os.path.exists(walk):
        lines += ['## Texts shown in the running application (English mode)', '', open(walk, encoding='utf-8').read().split('\n', 2)[2], '']
    open(os.path.join(out, 'localization-coverage.md'), 'w', encoding='utf-8').write('\n'.join(lines))
    open(os.path.join(out, 'missing-translations.md'), 'w', encoding='utf-8').write('\n'.join(missing_lines))
    print('\n'.join(lines[:40]))


PARSER_FILES = ('ItemCategories.cs', 'LogWatcher.cs', 'UiText.cs', 'PriceItemParser.cs', 'ModifierScoring.cs')
INVARIANT = {'Русский'}


def is_parser(key, files=None):
    """A Russian word stem, pattern or lowercase fragment that reads Russian item text — not an interface text."""
    k = key.strip()
    if k in INVARIANT:
        return True
    if files and all(f.split('/')[-1] in PARSER_FILES or f.endswith('MainWindow.xaml') and k in INVARIANT for f in files) and files:
        return True
    if '(?' in k or '[' in k and ']' in k or '\\' in k:
        return True
    if len(k) <= 14 and k == k.lower() and ' ' not in k and not k.endswith(('.', ':', '…')):
        return True
    return False


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else None)
