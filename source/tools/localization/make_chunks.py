#!/usr/bin/env python3
"""Splits the catalog of interface texts into numbered chunks for translation, and builds the English resource files back.

  make_chunks.py split <catalog.json> <chunk dir> [size]      writes chunk-NN.txt with lines "id|russian text" (newline = ⏎)
  make_chunks.py build <catalog.json> <chunk dir> <out dir>   reads chunk-NN.en.txt ("id|english"), writes <area>.json files
Texts that already have an English entry in <out dir> are not repeated by `split --skip-done`.
"""
import json
import os
import re
import sys

NL = '⏎'


def area_of(files):
    first = sorted(files)[0]
    parts = first.split('/')
    name = parts[-1]
    base = re.sub(r'\.xaml(\.cs)?$|\.cs$', '', name)
    base = re.sub(r'\.(Actions|Offence|Dashboard|Optimizer|Calcs|Craft|Plan|Build|Rules)$', '', base)
    top = parts[0].replace('ExileCore.', '').lower()
    return f'{top}-{base}'.lower()


def load_done(out_dir):
    done = {}
    if os.path.isdir(out_dir):
        for f in os.listdir(out_dir):
            if f.endswith('.json'):
                done.update(json.load(open(os.path.join(out_dir, f), encoding='utf-8')))
    return done


def split(catalog, chunk_dir, size, out_dir=None):
    items = json.load(open(catalog, encoding='utf-8'))
    done = load_done(out_dir) if out_dir else {}
    items = [it for it in items if it['key'] not in done]
    items.sort(key=lambda it: (sorted(it['files'])[0], min(min(v) for v in it['files'].values())))
    os.makedirs(chunk_dir, exist_ok=True)
    index = {}
    for n, i in enumerate(range(0, len(items), size), 1):
        part = items[i:i + size]
        lines = []
        for it in part:
            index[str(len(index) + 1)] = it['key']
        # ids are global
    index = {}
    gid = 0
    for n, i in enumerate(range(0, len(items), size), 1):
        part = items[i:i + size]
        lines = []
        for it in part:
            gid += 1
            index[str(gid)] = {'key': it['key'], 'area': area_of(it['files'])}
            lines.append(f"{gid}|{it['key'].replace(chr(10), NL)}")
        open(os.path.join(chunk_dir, f'chunk-{n:02d}.txt'), 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
    json.dump(index, open(os.path.join(chunk_dir, 'index.json'), 'w', encoding='utf-8'), ensure_ascii=False, indent=0)
    print(len(items), 'texts in', n, 'chunks')


def build(chunk_dir, out_dir):
    index = json.load(open(os.path.join(chunk_dir, 'index.json'), encoding='utf-8'))
    os.makedirs(out_dir, exist_ok=True)
    by_area = {}
    bad = []
    for f in sorted(os.listdir(chunk_dir)):
        if not f.endswith('.en.txt'):
            continue
        for line in open(os.path.join(chunk_dir, f), encoding='utf-8').read().split('\n'):
            if not line.strip():
                continue
            gid, _, en = line.partition('|')
            if gid not in index:
                bad.append(f'{f}: unknown id {gid}')
                continue
            key = index[gid]['key']
            en = en.replace(NL, '\n')
            holes_ru = sorted(re.findall(r'\{\d+\}', key))
            holes_en = sorted(re.findall(r'\{\d+\}', en))
            if holes_ru != holes_en:
                bad.append(f'{f}: id {gid} placeholders differ: {key!r} -> {en!r}')
                continue
            by_area.setdefault(index[gid]['area'], {})[key] = en
    for area, entries in by_area.items():
        path = os.path.join(out_dir, area + '.json')
        old = json.load(open(path, encoding='utf-8')) if os.path.exists(path) else {}
        old.update(entries)
        json.dump(dict(sorted(old.items())), open(path, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
    print(sum(len(v) for v in by_area.values()), 'entries into', len(by_area), 'files;', len(bad), 'problems')
    for b in bad[:60]:
        print('  ', b)


if __name__ == '__main__':
    cmd = sys.argv[1]
    if cmd == 'split':
        split(sys.argv[2], sys.argv[3], int(sys.argv[4]) if len(sys.argv) > 4 else 220, sys.argv[5] if len(sys.argv) > 5 else None)
    elif cmd == 'build':
        build(sys.argv[2], sys.argv[3])
