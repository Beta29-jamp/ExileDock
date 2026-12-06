"""Reads text files and data tables out of an installed Path of Exile 2 client. Read-only: nothing in the game
folder is written, no process is touched.

    py -I extract_game_files.py --game "<PoE2 folder>" --ooz "<folder with the pyooz module>" --list  <paths.txt>
    py -I extract_game_files.py --game "<PoE2 folder>" --ooz "<folder with the pyooz module>" --out <folder> --request <request.json>

--list writes every virtual path in the index. --request names the files to copy out:
{"files": ["data/balance/baseitemtypes.datc64"], "patterns": ["^data/statdescriptions/.*\\.csd$"]}
The output folder gets the files under their virtual paths and an extraction.json with the client build and checksums.

Format notes (Bundles2): every .bundle.bin and _.index.bin is a header, a list of chunk sizes and Oodle chunks;
the index maps the MurmurHash64A of a lower-case path to (bundle, offset, size).
Decompression uses the separately installed pyooz module (GPLv3+); it is not part of ExileCore.
"""

import argparse
import hashlib
import json
import os
import re
import struct
import sys

SEED = 0x1337B33F
MASK = 0xFFFFFFFFFFFFFFFF


def murmur64a(data: bytes, seed: int = SEED) -> int:
    m = 0xC6A4A7935BD1E995
    r = 47
    h = (seed ^ (len(data) * m)) & MASK
    whole = len(data) // 8 * 8
    for i in range(0, whole, 8):
        k = int.from_bytes(data[i:i + 8], "little")
        k = (k * m) & MASK
        k ^= k >> r
        k = (k * m) & MASK
        h ^= k
        h = (h * m) & MASK
    tail = data[whole:]
    if tail:
        h ^= int.from_bytes(tail, "little")
        h = (h * m) & MASK
    h ^= h >> r
    h = (h * m) & MASK
    h ^= h >> r
    return h


def decompress_bundle(blob, ooz, wanted=None) -> bytes:
    """The whole bundle, or only the chunks covering the byte range wanted=(start, end) at their real offsets."""
    size = struct.unpack_from("<I", blob, 0)[0]
    chunk_count, granularity = struct.unpack_from("<II", blob, 36)
    if size > 1 << 31 or chunk_count > 1 << 20 or granularity == 0:
        raise ValueError("unexpected bundle header")
    sizes = struct.unpack_from("<%dI" % chunk_count, blob, 60)
    position = 60 + 4 * chunk_count
    out = bytearray(size)
    for index, packed in enumerate(sizes):
        start = index * granularity
        length = granularity if index < chunk_count - 1 else size - start
        if wanted is None or (start < wanted[1] and start + length > wanted[0]):
            out[start:start + length] = ooz.decompress(bytes(blob[position:position + packed]), length)
        position += packed
    return bytes(out)


class Index:
    def __init__(self, game: str, ooz):
        self.root = os.path.join(game, "Bundles2")
        self.ooz = ooz
        path = os.path.join(self.root, "_.index.bin")
        with open(path, "rb") as handle:
            data = decompress_bundle(handle.read(), ooz)
        offset = 0

        def u32():
            nonlocal offset
            value = struct.unpack_from("<I", data, offset)[0]
            offset += 4
            return value

        self.bundles = []
        for _ in range(u32()):
            length = u32()
            name = data[offset:offset + length].decode("utf-8")
            offset += length
            u32()
            self.bundles.append(name)
        count = u32()
        self.files = {}
        for hashed, bundle, start, size in struct.iter_unpack("<QIII", data[offset:offset + count * 20]):
            self.files[hashed] = (bundle, start, size)
        offset += count * 20
        count = u32()
        self.directories = list(struct.iter_unpack("<QIII", data[offset:offset + count * 20]))
        offset += count * 20
        self.path_data = decompress_bundle(data[offset:], ooz)

    def paths(self):
        """Expands the compact path list: indexed prefixes followed by null-terminated suffixes."""
        data = self.path_data
        for _, start, size, _ in self.directories:
            position, end = start, start + size
            building = False
            prefixes = []
            while position + 4 <= end:
                number = struct.unpack_from("<I", data, position)[0]
                position += 4
                if number == 0:
                    building = not building
                    if building:
                        prefixes = []
                    continue
                stop = data.index(0, position)
                text = data[position:stop]
                position = stop + 1
                if number - 1 < len(prefixes):
                    text = prefixes[number - 1] + text
                if building:
                    prefixes.append(text)
                else:
                    yield text.decode("utf-8", "replace")

    def locate(self, path: str):
        return self.files.get(murmur64a(path.lower().encode("utf-8")))

    def read_many(self, paths):
        """Yields (path, bytes), decompressing each bundle only once."""
        by_bundle = {}
        for path in paths:
            record = self.locate(path)
            if record is None:
                yield path, None
                continue
            by_bundle.setdefault(record[0], []).append((path, record[1], record[2]))
        for bundle, entries in sorted(by_bundle.items()):
            file = os.path.join(self.root, self.bundles[bundle] + ".bundle.bin")
            if not os.path.isfile(file):
                for path, _, _ in entries:
                    yield path, None
                continue
            with open(file, "rb") as handle:
                blob = handle.read()
            wanted = (min(e[1] for e in entries), max(e[1] + e[2] for e in entries))
            content = decompress_bundle(blob, self.ooz, wanted)
            for path, start, size in entries:
                yield path, content[start:start + size]


def client_build(game: str):
    """Steam build id of the installed client (steamapps/appmanifest_2694490.acf), when it is a Steam install."""
    manifest = os.path.join(game, "..", "..", "appmanifest_2694490.acf")
    try:
        with open(manifest, encoding="utf-8", errors="replace") as handle:
            match = re.search(r'"buildid"\s+"(\d+)"', handle.read())
        return "steam:" + match.group(1) if match else None
    except OSError:
        return None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--game", required=True)
    parser.add_argument("--ooz", required=True, help="folder that contains the pyooz module (ooz.pyd)")
    parser.add_argument("--list")
    parser.add_argument("--request")
    parser.add_argument("--out")
    args = parser.parse_args()
    sys.path.insert(0, os.path.abspath(args.ooz))
    import ooz  # noqa: E402  (installed separately)

    game = os.path.abspath(args.game)
    index = Index(game, ooz)
    print(f"index: {len(index.bundles)} bundles, {len(index.files)} files", flush=True)
    if args.list:
        with open(args.list, "w", encoding="utf-8", newline="\n") as handle:
            for path in sorted(index.paths()):
                handle.write(path + "\n")
        return 0
    if not args.request or not args.out:
        parser.error("--request and --out are needed to extract")
    with open(args.request, encoding="utf-8-sig") as handle:
        request = json.load(handle)
    wanted = [p.lower() for p in request.get("files", [])]
    patterns = [re.compile(p) for p in request.get("patterns", [])]
    if patterns:
        wanted += [p for p in index.paths() if any(r.search(p.lower()) for r in patterns)]
    wanted = sorted(set(p.lower() for p in wanted))
    out = os.path.abspath(args.out)
    if os.path.normcase(out).startswith(os.path.normcase(game) + os.sep):
        raise SystemExit("the output folder must be outside the game folder")
    written, missing = {}, []
    for path, content in index.read_many(wanted):
        if content is None:
            missing.append(path)
            continue
        target = os.path.abspath(os.path.join(out, *path.split("/")))
        if not target.startswith(out + os.sep):
            raise SystemExit("a path leaves the output folder: " + path)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, "wb") as handle:
            handle.write(content)
        written[path] = {"size": len(content), "sha256": hashlib.sha256(content).hexdigest()}
    index_stat = os.stat(os.path.join(index.root, "_.index.bin"))
    report = {
        "client": client_build(game),
        "indexSize": index_stat.st_size,
        "indexModified": int(index_stat.st_mtime),
        "files": written,
        "missing": sorted(missing),
    }
    os.makedirs(out, exist_ok=True)
    with open(os.path.join(out, "extraction.json"), "w", encoding="utf-8", newline="\n") as handle:
        json.dump(report, handle, ensure_ascii=False, indent=1, sort_keys=True)
    print(f"extracted {len(written)} files, missing {len(missing)}", flush=True)
    return 0 if written else 1


if __name__ == "__main__":
    sys.exit(main())
