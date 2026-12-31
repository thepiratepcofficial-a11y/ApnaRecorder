#!/usr/bin/env python3
"""Draws the pictures of the Microsoft Store package (store/Assets) in every size Windows asks for.

Same icon as app.ico, but drawn new for each size, so nothing is blurred. The results are in the repository; run this
again only when the icon changes:  pip install pillow ; python scripts/make-store-logos.py
"""
import pathlib
from PIL import Image, ImageDraw

ROOT = pathlib.Path(__file__).resolve().parent.parent / "store"
DARK, WHITE, RED = (28, 28, 32, 255), (255, 255, 255, 255), (225, 30, 35, 255)


def icon(size):
    """The app icon, size x size pixels. Drawn 8 times larger first, for smooth edges."""
    n = size * 8
    big = Image.new("RGBA", (n, n), DARK[:3] + (0,))
    draw = ImageDraw.Draw(big)
    draw.rounded_rectangle((0, 0, n - 1, n - 1), radius=n * 50 / 256, fill=DARK)
    for radius, colour in ((72 / 256, WHITE), (56 / 256, RED)):
        r = n * radius
        draw.ellipse((n / 2 - r, n / 2 - r, n / 2 + r, n / 2 + r), fill=colour)
    return big.resize((size, size), Image.LANCZOS)


def save(name, width, height, part):
    """A picture with the icon in the middle; part = height of the icon compared with the picture."""
    picture = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    size = max(1, round(height * part))
    size -= (height - size) % 2  # same space above and below
    picture.paste(icon(size), ((width - size) // 2, (height - size) // 2))
    picture.save(name, optimize=True)


def main():
    assets = ROOT / "Assets"
    assets.mkdir(parents=True, exist_ok=True)
    for old in assets.glob("*.png"):
        old.unlink()
    tiles = {"StoreLogo": (50, 50, 1), "Square44x44Logo": (44, 44, 1), "SmallTile": (71, 71, 0.72),
             "Square150x150Logo": (150, 150, 0.5), "Wide310x150Logo": (310, 150, 0.5), "LargeTile": (310, 310, 0.5)}
    for name, (w, h, part) in tiles.items():
        for scale in (100, 125, 150, 200, 400):
            # The names without a scale are the ones in the manifest, they are 100 %.
            end = "" if scale == 100 else f".scale-{scale}"
            save(assets / f"{name}{end}.png", int(w * scale / 100 + 0.5), int(h * scale / 100 + 0.5), part)
    # Task bar, Start menu and Explorer; "unplated" = without a coloured square behind it
    for size in (16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256):
        for end in ("", "_altform-unplated", "_altform-lightunplated"):
            save(assets / f"Square44x44Logo.targetsize-{size}{end}.png", size, size, 1)
    # Not in the package: uploaded by hand in Partner Center
    listing = ROOT / "listing"
    listing.mkdir(exist_ok=True)
    save(listing / "store-icon-300x300.png", 300, 300, 1)
    save(listing / "box-art-1080x1080.png", 1080, 1080, 0.6)


if __name__ == "__main__":
    main()
