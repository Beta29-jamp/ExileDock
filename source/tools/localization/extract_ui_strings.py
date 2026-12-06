#!/usr/bin/env python3
"""Extracts the Russian interface texts of ExileCore (XAML attributes/text and C# string literals) into a catalog.

The interface is authored in Russian; the English resources are keyed by that source text. A text with values (an
interpolated string, or a literal joined with `+`) becomes a template with {0}, {1} ... for the values.

usage: extract_ui_strings.py <src dir> <catalog.json>
"""
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

CYR = re.compile('[Ѐ-ӿ]')
SKIP_DIRS = {'obj', 'bin', 'Content'}
# files that read Russian game or item text (parsers), not interface text
SKIP_FILES = {
    'RussianItemText.cs', 'ItemTextLocalizer.cs', 'PriceItemParser.cs', 'TradeSchema.cs', 'StatTranslator.cs',
    'StatDescriber.cs', 'GameText.cs', 'LanguagePack.cs', 'LanguagePackBuilder.cs', 'GameMarkup.cs',
}
XAML_ATTRS_SKIP = {'x:Name', 'Name', 'x:Key', 'Tag', 'Source', 'Uid', 'Style', 'Property', 'Path', 'FontFamily'}


def norm(text):
    return text.replace('\r\n', '\n').strip()


# ---------------------------------------------------------------- XAML
def xaml_strings(path):
    out = []
    try:
        tree = ET.parse(path)
    except ET.ParseError:
        return out

    def visit(el):
        for name, value in el.attrib.items():
            short = name.split('}')[-1]
            if short in XAML_ATTRS_SKIP or not CYR.search(value):
                continue
            if value.startswith('{') and not value.startswith('{}'):
                # a markup extension: only a Russian StringFormat/FallbackValue literal is of interest
                for m in re.finditer(r"(?:StringFormat|FallbackValue|TargetNullValue)=([^,}]+)", value):
                    if CYR.search(m.group(1)):
                        out.append(norm(m.group(1).strip("'")))
                continue
            out.append(norm(value[2:] if value.startswith('{}') else value))
        if el.text and CYR.search(el.text) and norm(el.text):
            out.append(norm(el.text))
        for child in el:
            visit(child)
            if child.tail and CYR.search(child.tail) and norm(child.tail):
                out.append(norm(child.tail))

    visit(tree.getroot())
    return out


# ---------------------------------------------------------------- C#
ESC = {'n': '\n', 'r': '\r', 't': '\t', '\\': '\\', '"': '"', "'": "'", '0': '\0'}


def unescape(raw):
    out, i = [], 0
    while i < len(raw):
        c = raw[i]
        if c == '\\' and i + 1 < len(raw):
            n = raw[i + 1]
            if n == 'u' and i + 5 < len(raw) + 1:
                out.append(chr(int(raw[i + 2:i + 6], 16)))
                i += 6
                continue
            out.append(ESC.get(n, n))
            i += 2
            continue
        out.append(c)
        i += 1
    return ''.join(out)


class Tok:
    __slots__ = ('kind', 'text', 'value', 'holes', 'pos')

    def __init__(self, kind, text, value=None, holes=0, pos=0):
        self.kind, self.text, self.value, self.holes, self.pos = kind, text, value, holes, pos


def tokenize(src):
    toks, i, n = [], 0, len(src)
    while i < n:
        c = src[i]
        if c.isspace():
            i += 1
        elif src.startswith('//', i):
            j = src.find('\n', i)
            i = n if j < 0 else j
        elif src.startswith('/*', i):
            j = src.find('*/', i + 2)
            i = n if j < 0 else j + 2
        elif c in '"$@' and re.match(r'(\$@|@\$|\$|@)?"', src[i:i + 3]):
            m = re.match(r'(\$@|@\$|\$|@)?"', src[i:])
            prefix = m.group(1) or ''
            verbatim = '@' in prefix
            interp = '$' in prefix
            j = i + m.end()
            start = i
            if src.startswith('""', j - 1) and src.startswith('"""', i + len(prefix)):
                # raw string literal: rare; skip it
                end = src.find('"""', j + 2)
                i = n if end < 0 else end + 3
                toks.append(Tok('other', 'RAW', pos=start))
                continue
            text, holes, k = [], 0, 0
            while j < n:
                ch = src[j]
                if verbatim and ch == '"':
                    if src.startswith('""', j):
                        text.append('"')
                        j += 2
                        continue
                    break
                if not verbatim and ch == '"':
                    break
                if not verbatim and ch == '\\' and j + 1 < n:
                    text.append(src[j:j + 6] if src[j + 1] == 'u' else src[j:j + 2])
                    j += 6 if src[j + 1] == 'u' else 2
                    continue
                if interp and ch == '{':
                    if src.startswith('{{', j):
                        text.append('\u0002')
                        j += 2
                        continue
                    depth, j2 = 1, j + 1
                    while j2 < n and depth:
                        d = src[j2]
                        if d == '"':
                            j2 += 1
                            while j2 < n and src[j2] != '"':
                                j2 += 2 if src[j2] == '\\' else 1
                        elif d == '{':
                            depth += 1
                        elif d == '}':
                            depth -= 1
                        j2 += 1
                    inner = src[j + 1:j2 - 1]
                    fmt = ''
                    # the format after the last top-level ':' (not inside a conditional or a string)
                    mm = re.match(r'^(.*?)(?<!:):([^:?"]*)$', inner, re.S)
                    if mm and '?' not in inner.split(':')[0] and "'" not in mm.group(2) and '"' not in inner:
                        fmt = ':' + mm.group(2)
                    text.append('{%d%s}' % (holes, fmt))
                    holes += 1
                    j = j2
                    continue
                if interp and ch == '}' and src.startswith('}}', j):
                    text.append('\u0003')
                    j += 2
                    continue
                text.append(ch)
                j += 1
            raw = ''.join(text)
            value = raw if verbatim else unescape(raw)
            value = value.replace('\u0002', '{{').replace('\u0003', '}}') if interp else value
            toks.append(Tok('str', src[start:j + 1], value, holes, start))
            i = j + 1
        elif c == "'":
            j = i + 1
            while j < n and src[j] != "'":
                j += 2 if src[j] == '\\' else 1
            toks.append(Tok('char', src[i:j + 1], pos=i))
            i = j + 1
        elif c.isalpha() or c == '_':
            m = re.match(r'[A-Za-z_][A-Za-z_0-9]*', src[i:])
            toks.append(Tok('id', m.group(0), pos=i))
            i += m.end()
        elif c.isdigit():
            m = re.match(r'[0-9][0-9A-Za-z_.]*', src[i:])
            toks.append(Tok('num', m.group(0), pos=i))
            i += m.end()
        else:
            toks.append(Tok('p', c, pos=i))
            i += 1
    return toks


def operand_end(toks, i):
    """Index after the primary expression that starts at toks[i]."""
    n = len(toks)
    if i >= n:
        return i
    t = toks[i]
    if t.kind in ('str', 'num', 'char'):
        i += 1
    elif t.kind == 'id' or t.text in '(':
        if t.text == '(':
            i = skip_group(toks, i)
        else:
            i += 1
    elif t.text == '-':
        return operand_end(toks, i + 1)
    else:
        return i
    while i < n:
        t = toks[i]
        if t.text == '.' and i + 1 < n and toks[i + 1].kind == 'id':
            i += 2
        elif t.text in '([':
            i = skip_group(toks, i)
        elif t.text == '?' and i + 1 < n and toks[i + 1].text == '.':
            i += 2
        else:
            break
    return i


def skip_group(toks, i):
    pairs = {'(': ')', '[': ']', '{': '}'}
    close = pairs[toks[i].text]
    depth = 0
    n = len(toks)
    while i < n:
        if toks[i].kind == 'p':
            if toks[i].text in pairs and pairs[toks[i].text] == close:
                depth += 1
            elif toks[i].text == close:
                depth -= 1
                if depth == 0:
                    return i + 1
        i += 1
    return n


def operand_start(toks, j):
    """Start index of the operand that ends at toks[j] (inclusive); scanning back over calls and member access."""
    i = j
    while i >= 0:
        t = toks[i]
        if t.kind == 'p' and t.text in ')]':
            open_ = '(' if t.text == ')' else '['
            depth = 0
            while i >= 0:
                if toks[i].kind == 'p' and toks[i].text == t.text:
                    depth += 1
                elif toks[i].kind == 'p' and toks[i].text == open_:
                    depth -= 1
                    if depth == 0:
                        break
                i -= 1
            i -= 1
            continue
        if t.kind in ('id', 'num', 'str', 'char'):
            if i > 0 and toks[i - 1].text == '.':
                i -= 2
                continue
            return i
        return i + 1
    return 0


def cs_strings(path):
    src = open(path, encoding='utf-8-sig').read()
    toks = tokenize(src)
    used, out = set(), []
    n = len(toks)
    # skip log calls: AppPaths.Log( ... )
    skip = set()
    for i in range(n - 3):
        if toks[i].text in ('Log', 'LogWarning', 'Trace') and toks[i + 1].text == '(' and i > 0 and toks[i - 1].text == '.':
            end = skip_group(toks, i + 1)
            skip.update(range(i + 1, end))
    for i, t in enumerate(toks):
        if t.kind != 'str' or i in used or i in skip:
            continue
        # a chain a + b + c that contains this literal
        a = i
        while a >= 2 and toks[a - 1].text == '+' and toks[a - 1].kind == 'p':
            s = operand_start(toks, a - 2)
            if s == a:
                break
            a = s
        b = i
        parts = []
        k = a
        while True:
            e = operand_end(toks, k)
            if e == k:
                break
            parts.append((k, e))
            if e < n and toks[e].text == '+' and toks[e].kind == 'p':
                k = e + 1
                continue
            break
        pieces, holes = [], 0
        if len(parts) > 1 and any(toks[s].kind == 'str' for s, e in parts):
            for s, e in parts:
                if e - s == 1 and toks[s].kind == 'str':
                    v = toks[s].value
                    if toks[s].holes:
                        v = re.sub(r'\{(\d+)([^}]*)\}', lambda m: '{%d}' % (holes + int(m.group(1))), v)
                        holes += toks[s].holes
                    pieces.append(v)
                    used.add(next(x for x in range(s, e)))
                else:
                    pieces.append('{%d}' % holes)
                    holes += 1
            value = ''.join(pieces)
            if CYR.search(value):
                out.append((value, src.count('\n', 0, toks[a].pos) + 1))
            continue
        v = t.value
        if t.holes:
            v = re.sub(r'\{(\d+)[^}]*\}', lambda m: '{%s}' % m.group(1), v)
        if CYR.search(v):
            out.append((v, src.count('\n', 0, t.pos) + 1))
    return out


def main(src_dir, catalog_path):
    catalog = {}
    for root, dirs, files in os.walk(src_dir):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for f in files:
            path = os.path.join(root, f)
            rel = os.path.relpath(path, src_dir).replace('\\', '/')
            if f in SKIP_FILES:
                continue
            if f.endswith('.xaml'):
                found = [(s, 0) for s in xaml_strings(path)]
                kind = 'xaml'
            elif f.endswith('.cs'):
                found = cs_strings(path)
                kind = 'cs'
            else:
                continue
            for text, line in found:
                key = norm(text)
                if not key or not CYR.search(key):
                    continue
                entry = catalog.setdefault(key, {'files': {}, 'kind': kind})
                entry['files'].setdefault(rel, []).append(line)
    items = [{'key': k, 'files': v['files'], 'kind': v['kind']} for k, v in sorted(catalog.items())]
    with open(catalog_path, 'w', encoding='utf-8') as fh:
        json.dump(items, fh, ensure_ascii=False, indent=1)
    print(len(items), 'texts from', len({f for it in items for f in it['files']}), 'files')


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
