"""Rebuild local WebP icons for the IDs in data/stats.json. Requires Pillow."""

import argparse
import io
import json
import re
import time
from pathlib import Path
from urllib.parse import urlsplit
from urllib.request import Request, urlopen

from PIL import Image


ROOT = Path(__file__).resolve().parents[1]
CDN = "https://game.gtimg.cn/images/lol/act/img/"
SIZES = {"heroes": 120, "augments": 64, "items": 64}


def download(url):
    if not url.startswith(CDN) or ".." in urlsplit(url).path.split("/"):
        raise ValueError(f"Unexpected resource URL: {url}")
    request = Request(url, headers={"Referer": "https://101.qq.com/"})
    with urlopen(request, timeout=12) as response:
        if not response.url.startswith(CDN):
            raise ValueError("Unexpected resource redirect")
        body = response.read(2_000_001)
    if len(body) > 2_000_000:
        raise ValueError("Resource exceeds 2 MB")
    return body


def catalogue(category):
    if category == "heroes":
        rows = json.loads(download(CDN + "js/heroList/hero_list.js"))["hero"]
        return {str(r["heroId"]): CDN + "champion/" + r["alias"] + ".png" for r in rows}
    if category == "augments":
        rows = json.loads(download(CDN + "js/kiwi/kiwi_augments.json"))
        return {str(r["augmentID"]): r["small_Icon"] for r in rows if r.get("small_Icon")}
    return {}


def save_icon(category, icon_id, body):
    if not re.fullmatch(r"[0-9]+", icon_id):
        raise ValueError(f"Invalid numeric ID: {icon_id!r}")
    size = SIZES[category]
    path = ROOT / "assets" / category / (icon_id + ".webp")
    path.parent.mkdir(exist_ok=True, parents=True)
    with Image.open(io.BytesIO(body), formats=["PNG", "JPEG", "WEBP"]) as original:
        if min(original.size) < 24 or max(original.size) > 1024:
            raise ValueError(f"Unexpected icon size: {original.size}")
        image = original.convert("RGBA")
        if image.size != (size, size):
            image = image.resize((size, size), Image.Resampling.LANCZOS)
        output = io.BytesIO()
        image.save(output, "WEBP", quality=89, lossless=category == "augments", method=5)
    temporary = path.with_suffix(".tmp")
    temporary.write_bytes(output.getvalue())
    temporary.replace(path)


def refresh(stats, replace):
    errors = []
    for category in SIZES:
        directory = ROOT / "assets" / category
        missing = [key for key in stats[category] if replace or not (directory / f"{key}.webp").is_file()]
        if not missing:
            continue
        urls = catalogue(category)
        for icon_id in missing:
            url = CDN + f"item/{icon_id}.png" if category == "items" else urls.get(icon_id)
            if not url:
                errors.append(f"{category}/{icon_id}: no matching image in catalogue")
                continue
            try:
                time.sleep(0.3)
                save_icon(category, icon_id, download(url))
            except (ValueError, OSError) as error:
                errors.append(f"{category}/{icon_id}: {error}")
        print(f"{category}: checked {len(missing)} icons")
    if errors:
        raise SystemExit("\n".join(errors))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--refresh", action="store_true", help="Replace existing local images too")
    args = parser.parse_args()
    refresh(json.loads((ROOT / "data" / "stats.json").read_bytes()), args.refresh)
