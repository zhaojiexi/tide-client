"""Compile the existing local icons to a compact GDI+ sprite sheet (Pillow)."""
from pathlib import Path
import json
from PIL import Image

assets = Path(__file__).resolve().parents[1] / "assets"
icons = [(f"{group}/{p.stem}", p) for group in ("heroes", "augments", "items", "spells")
         for p in sorted((assets / group).glob("*")) if p.suffix in (".webp", ".png")]
cell, columns = 52, 24
sheet = Image.new("RGBA", (columns * cell, ((len(icons) + columns - 1)//columns) * cell))
for i, (key, path) in enumerate(icons):
    with Image.open(path) as image:
        icon = image.convert("RGBA").resize((cell-2, cell-2), Image.Resampling.LANCZOS)
        sheet.paste(icon, (i % columns * cell + 1, i // columns * cell + 1))
sheet.save(assets / "overlay.png", optimize=True)
(assets / "overlay.json").write_text(json.dumps({key: i for i, (key, _) in enumerate(icons)},
                                              separators=(",", ":")), encoding="utf-8")
print(len(icons), "icons in overlay.png")
