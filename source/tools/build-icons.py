#!/usr/bin/env python3
"""Build the offline item-icon atlas used by ExileCore.

Source: PoE2DB base-item pages. Icons are downloaded once, trimmed, fitted into
40x40 cells and packed into one PNG atlas. The app only ships the atlas + JSON,
so runtime does not depend on PoE2DB or on WebP codecs.
"""
from __future__ import annotations

import json
import math
import os
import re
import sys
import urllib.request
from concurrent.futures import ThreadPoolExecutor, as_completed
from io import BytesIO
from pathlib import Path

from lxml import html
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "src" / "ExileCore.App" / "Assets"
CACHE = ROOT / ".cache" / "icons"
PAGE_CACHE = CACHE / "pages"
ICON_CACHE = CACHE / "webp"
ASSETS.mkdir(parents=True, exist_ok=True)
PAGE_CACHE.mkdir(parents=True, exist_ok=True)
ICON_CACHE.mkdir(parents=True, exist_ok=True)

HEADERS = {
    "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
                  "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36"
}

PAGES = [
    "Bows", "Claws", "Daggers", "Wands", "One_Hand_Swords", "One_Hand_Axes",
    "One_Hand_Maces", "Sceptres", "Spears", "Flails", "Staves", "Two_Hand_Swords",
    "Two_Hand_Axes", "Two_Hand_Maces", "Quarterstaves", "Crossbows", "Traps",
    "Talismans", "Quivers", "Shields", "Bucklers", "Foci", "Gloves", "Boots",
    "Body_Armours", "Helmets", "Amulets", "Rings", "Belts", "Life_Flasks",
    "Mana_Flasks", "Charms", "Flasks", "Stackable_Currency", "Omen", "Incubators",
    "Liquid_Emotions", "Essence", "Splinter", "Catalysts", "Waystones",
    "Map_Fragments", "Misc_Map_Items", "Inscribed_Ultimatum", "Tablet",
    "Trial_Coins", "Pinnacle_Keys", "Jewels", "Vault_Keys", "Relics", "Runes",
    "Soul_Core", "Augment", "Idols", "Breachstone", "Expedition_Logbook", "Wombgift",
]

CURRENCY_PAGES = {
    "Stackable_Currency", "Omen", "Incubators", "Liquid_Emotions", "Essence",
    "Splinter", "Catalysts", "Runes", "Soul_Core", "Augment",
    "Life_Flasks", "Mana_Flasks", "Charms", "Flasks", "Waystones", "Map_Fragments",
    "Inscribed_Ultimatum", "Tablet", "Trial_Coins", "Pinnacle_Keys", "Relics",
    "Vault_Keys", "Jewels", "Idols", "Breachstone", "Expedition_Logbook",
}

# These pages render their cards with the "item_currency" CSS class. Other
# pages (runes, omens, flasks, fragments, ...) use the normal "whiteitem"
# class, even though their items are currency-like.
ITEM_CURRENCY_PAGES = {
    "Stackable_Currency", "Liquid_Emotions", "Essence", "Catalysts",
}

CELL = 40
PADDING = 3
COLUMNS = 64


def fetch(url: str, path: Path, timeout: int = 50) -> bytes:
    if path.exists() and path.stat().st_size > 100:
        return path.read_bytes()
    req = urllib.request.Request(url, headers=HEADERS)
    with urllib.request.urlopen(req, timeout=timeout) as response:
        data = response.read()
    path.write_bytes(data)
    return data


def load_page(page: str):
    path = PAGE_CACHE / f"{page}.html"
    try:
        data = fetch(f"https://poe2db.tw/us/{page}", path)
    except Exception as exc:
        print(f"page {page}: {exc}", file=sys.stderr)
        return []
    if len(data) < 10_000:
        return []
    tree = html.fromstring(data)
    # Only look inside item cards, never inside the page sidebar. Otherwise a
    # Bows page would assign its sidebar currency entries to category "Bows".
    page_class = "item_currency" if page in ITEM_CURRENCY_PAGES else "whiteitem"
    anchors = tree.xpath(
        f'//div[contains(concat(" ", normalize-space(@class), " "), " col ")]'
        f'//a[contains(@class,"{page_class}")]'
    )
    if not anchors:
        anchors = tree.xpath(
            '//div[contains(concat(" ", normalize-space(@class), " "), " col ")]'
            '//a[contains(@class,"item_currency")]'
        )
    by_href: dict[str, dict] = {}
    for anchor in anchors:
        href = anchor.get("href") or ""
        text = " ".join(anchor.text_content().split())
        images = anchor.xpath(".//img")
        if images:
            src = images[0].get("src") or ""
            if href and src:
                by_href.setdefault(href, {})["icon"] = src
        if text and href:
            by_href.setdefault(href, {})["name"] = text
    result = []
    for href, item in by_href.items():
        if item.get("name") and item.get("icon"):
            result.append({
                "name": item["name"],
                "icon": item["icon"],
                "href": href,
                "page": page,
            })
    return result


def load_trade_types() -> set[str]:
    path = CACHE / "trade-items.json"
    try:
        data = fetch("https://www.pathofexile.com/api/trade2/data/items", path)
        root = json.loads(data)
        types = set()
        for group in root.get("result", []):
            for entry in group.get("entries", []):
                item_type = entry.get("type")
                if item_type:
                    types.add(item_type)
        return types
    except Exception as exc:
        print(f"trade items: {exc}", file=sys.stderr)
        return set()


def fetch_icon(item: dict) -> tuple[str, bytes] | None:
    url = item["icon"]
    name = re.sub(r"[^A-Za-z0-9_.-]+", "_", item["name"])[:80]
    path = ICON_CACHE / f"{name}.webp"
    try:
        return item["name"], fetch(url, path)
    except Exception as exc:
        print(f"icon {item['name']}: {exc}", file=sys.stderr)
        return None


def fit_icon(data: bytes) -> Image.Image | None:
    try:
        image = Image.open(BytesIO(data)).convert("RGBA")
    except Exception:
        return None
    bbox = image.getbbox()
    if bbox:
        image = image.crop(bbox)
    image.thumbnail((CELL - PADDING * 2, CELL - PADDING * 2), Image.Resampling.LANCZOS)
    cell = Image.new("RGBA", (CELL, CELL), (0, 0, 0, 0))
    x = (CELL - image.width) // 2
    y = (CELL - image.height) // 2
    cell.alpha_composite(image, (x, y))
    return cell


def main() -> int:
    scraped: dict[str, dict] = {}
    for page in PAGES:
        items = load_page(page)
        for item in items:
            scraped.setdefault(item["name"].casefold(), item)
        print(f"{page}: {len(items)}")

    trade_types = load_trade_types()
    wanted: dict[str, dict] = {}
    for name, item in scraped.items():
        if item["page"] in CURRENCY_PAGES:
            wanted[name] = item
    for name in trade_types:
        key = name.casefold()
        if key in scraped:
            wanted[key] = scraped[key]

    # Keep stable ordering by page/name so rebuilds produce a similar atlas.
    selected = sorted(wanted.values(), key=lambda i: (i["page"].casefold(), i["name"].casefold()))
    print(f"selected icons: {len(selected)}")

    results: list[tuple[dict, Image.Image]] = []
    with ThreadPoolExecutor(max_workers=16) as pool:
        futures = {pool.submit(fetch_icon, item): item for item in selected}
        done = 0
        for future in as_completed(futures):
            item = futures[future]
            done += 1
            payload = future.result()
            if payload is None:
                continue
            cell = fit_icon(payload[1])
            if cell is not None:
                results.append((item, cell))
            if done % 200 == 0:
                print(f"  downloaded {done}/{len(selected)}")

    # Re-sort after concurrent download for deterministic packing.
    results.sort(key=lambda pair: (pair[0]["page"].casefold(), pair[0]["name"].casefold()))
    rows = math.ceil(len(results) / COLUMNS)
    atlas = Image.new("RGBA", (COLUMNS * CELL, max(1, rows) * CELL), (0, 0, 0, 0))
    manifest: dict[str, dict] = {}
    for index, (item, cell) in enumerate(results):
        x = (index % COLUMNS) * CELL
        y = (index // COLUMNS) * CELL
        atlas.alpha_composite(cell, (x, y))
        manifest[item["name"].casefold()] = {
            "name": item["name"],
            "page": item["page"],
            "index": index,
        }

    atlas_path = ASSETS / "item-icons.png"
    atlas.save(atlas_path, optimize=True)
    payload = {
        "cell": CELL,
        "columns": COLUMNS,
        "count": len(results),
        "items": manifest,
    }
    (ASSETS / "item-icons.json").write_text(
        json.dumps(payload, ensure_ascii=False, indent=0),
        encoding="utf-8",
    )
    print(f"atlas: {atlas.width}x{atlas.height}  icons={len(results)}  "
          f"png={atlas_path.stat().st_size / 1024 / 1024:.1f} MB")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
