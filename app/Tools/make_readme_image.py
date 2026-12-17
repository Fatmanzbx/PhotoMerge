#!/usr/bin/env python3
"""Draw docs/images/before-after.png, the README's before/after picture.

    python3 app/Tools/make_readme_image.py

The rows are copied from a real run, not invented: Tests/known_library.py drew the
library, `build/tests known` saved it, and each row is a file and the name the save
gave it (or why it was left out). Re-run it after a change to how files are named.
Needs Pillow.
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parents[2] / "docs" / "images" / "before-after.png"

ROWS = [  # (before, after, note); after None = left out
    ("DCIM/100APPLE/IMG_0001.JPG", "2021/01/20210110_100000.jpg", ""),
    ("Backup/IMG_0001.JPG", None, "the same file again"),
    ("Tokyo/IMG_0002.jpg", "2021/01/20210120_120500.jpg", ""),
    ("Phone export/IMG_0002 small.jpg", None, "a smaller copy"),
    ("Phone export/IMG_0002 q55.jpg", None, "a re-compressed copy"),
    ("Takeout/…/IMG_2001.jpg  + .json", "2021/01/20210120_140000.jpg", "date and place from the .json, written in"),
    ("Live/IMG_3001.JPG  + .MOV", "2021/01/20210110_180000.jpg  + .mov", "a Live Photo stays together"),
    ("Scans/scan_0001.jpg", "Undated/scan_0001.jpg", "no date anywhere: keeps its name"),
]

S = 2                                    # drawn at 2x, shown at half size
W = 1000 * S
PAD, ROW_H, HEAD_H, FOOT_H = 28 * S, 54 * S, 104 * S, 56 * S
H = HEAD_H + ROW_H * len(ROWS) + FOOT_H + PAD
COL = 455 * S                            # where the "after" column starts

BG, CARD, LINE = (246, 247, 249), (255, 255, 255), (222, 225, 230)
INK, MUTED, KEEP, OUT_C, ACCENT = (28, 30, 34), (110, 116, 126), (36, 138, 61), (196, 120, 24), (10, 110, 230)

def font(name, size, index=0):
    return ImageFont.truetype(f"/System/Library/Fonts/{name}", size * S, index=index)

title, sub = font("SFNS.ttf", 22), font("SFNS.ttf", 15)
mono, note = font("Menlo.ttc", 15), font("SFNS.ttf", 13)

im = Image.new("RGB", (W, H), BG)
d = ImageDraw.Draw(im)
d.rounded_rectangle([S, S, W - S, H - S], radius=16 * S, fill=CARD, outline=LINE, width=S)

d.text((PAD, PAD), "Before: your folders", font=title, fill=INK)
d.text((PAD, PAD + 32 * S), "42 files in 16 folders, 4 of them extra copies", font=sub, fill=MUTED)
d.text((COL, PAD), "After: one clean library", font=title, fill=INK)
d.text((COL, PAD + 32 * S), "38 files, one per photo, named by when it was taken", font=sub, fill=MUTED)

y = HEAD_H
for before, after, why in ROWS:
    d.line([PAD, y, W - PAD, y], fill=LINE, width=S)
    cy = y + ROW_H // 2
    d.text((PAD, cy - 10 * S), before, font=mono, fill=INK if after else MUTED)
    ax = COL - 46 * S                                     # the arrow between the columns
    d.line([ax, cy, ax + 30 * S, cy], fill=KEEP if after else OUT_C, width=2 * S)
    d.polygon([(ax + 30 * S, cy - 5 * S), (ax + 38 * S, cy), (ax + 30 * S, cy + 5 * S)], fill=KEEP if after else OUT_C)
    if after:
        d.text((COL, cy - (17 if why else 10) * S), after, font=mono, fill=INK)
        if why: d.text((COL, cy + 5 * S), why, font=note, fill=MUTED)
    else:
        d.text((COL, cy - 17 * S), "left out", font=mono, fill=OUT_C)
        d.text((COL, cy + 5 * S), why, font=note, fill=MUTED)
    y += ROW_H
d.line([PAD, y, W - PAD, y], fill=LINE, width=S)

d.text((PAD, y + 18 * S), "Your folders are left exactly as they were.  Undo removes the clean library again.",
       font=sub, fill=ACCENT)

OUT.parent.mkdir(parents=True, exist_ok=True)
im.save(OUT, optimize=True)
print(OUT, im.size)
