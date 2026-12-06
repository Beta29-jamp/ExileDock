#!/usr/bin/env python3
"""Extracts the translatable texts of the help content (Help/Content/ru-RU/*.json) into numbered chunks and builds the
English content (Help/Content/en-US/*.json) with the same ids, anchors, targets and structure.

  help_strings.py extract <ru dir> <chunk dir> [size]
  help_strings.py build   <ru dir> <chunk dir> <en dir>
Translated chunks are chunk-NN.en.txt with lines "id|english" (newline written as ⏎).
"""
import json
import os
import re
import sys

NL = '⏎'
TOPIC_FIELDS = ['title', 'what', 'do', 'example', 'result', 'mistakes', 'warning', 'otherwise']
STEP_FIELDS = ['title', 'text', 'example', 'result', 'tip', 'otherwise']
TUTORIAL_FIELDS = ['title', 'group', 'requiresText']
TERM_FIELDS = ['text']
CYR = re.compile('[Ѐ-ӿ]')


def walk(data):
    """Yields (container, field) pairs of translatable strings."""
    for topic in data.get('topics', []):
        for f in TOPIC_FIELDS:
            if isinstance(topic.get(f), str):
                yield topic, f
    for tut in data.get('tutorials', []):
        for f in TUTORIAL_FIELDS:
            if isinstance(tut.get(f), str):
                yield tut, f
        for step in tut.get('steps', []):
            for f in STEP_FIELDS:
                if isinstance(step.get(f), str):
                    yield step, f
    for term in data.get('terms', []):
        for f in TERM_FIELDS:
            if isinstance(term.get(f), str):
                yield term, f


def extract(ru_dir, chunk_dir, size):
    os.makedirs(chunk_dir, exist_ok=True)
    index, seen, lines = {}, {}, []
    for name in sorted(os.listdir(ru_dir)):
        if not name.endswith('.json'):
            continue
        data = json.load(open(os.path.join(ru_dir, name), encoding='utf-8-sig'))
        for container, field in walk(data):
            text = container[field]
            if not CYR.search(text) or text in seen:
                continue
            seen[text] = len(seen) + 1
            index[str(seen[text])] = text
            lines.append(f'{seen[text]}|{text.replace(chr(10), NL)}')
    for n, i in enumerate(range(0, len(lines), size), 1):
        open(os.path.join(chunk_dir, f'chunk-{n:02d}.txt'), 'w', encoding='utf-8').write('\n'.join(lines[i:i + size]) + '\n')
    json.dump(index, open(os.path.join(chunk_dir, 'index.json'), 'w', encoding='utf-8'), ensure_ascii=False)
    print(len(lines), 'texts,', sum(len(l) for l in lines), 'chars,', n, 'chunks')


def build(ru_dir, chunk_dir, en_dir):
    index = json.load(open(os.path.join(chunk_dir, 'index.json'), encoding='utf-8'))
    en_by_ru = {}
    for f in sorted(os.listdir(chunk_dir)):
        if not f.endswith('.en.txt'):
            continue
        for line in open(os.path.join(chunk_dir, f), encoding='utf-8').read().split('\n'):
            if not line.strip():
                continue
            gid, _, en = line.partition('|')
            if gid in index:
                en_by_ru[index[gid]] = en.replace(NL, '\n')
    os.makedirs(en_dir, exist_ok=True)
    missing = 0
    for name in sorted(os.listdir(ru_dir)):
        if not name.endswith('.json'):
            continue
        data = json.load(open(os.path.join(ru_dir, name), encoding='utf-8-sig'))
        for container, field in walk(data):
            text = container[field]
            if CYR.search(text):
                if text in en_by_ru:
                    container[field] = en_by_ru[text]
                else:
                    missing += 1
        json.dump(data, open(os.path.join(en_dir, name), 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
    print('built', len(os.listdir(en_dir)), 'files; untranslated texts:', missing)


if __name__ == '__main__':
    if sys.argv[1] == 'extract':
        extract(sys.argv[2], sys.argv[3], int(sys.argv[4]) if len(sys.argv) > 4 else 60)
    else:
        build(sys.argv[2], sys.argv[3], sys.argv[4])
