"""Builds the engine's built-in font atlas from a TrueType font.

    python -I tools/make_font_atlas.py <font.ttf> src/Engine/Tessera.Engine/Rendering2D/Fonts

Needs Pillow and NumPy. Writes default-font.png (a signed distance field: 128 = glyph edge, so text stays sharp at any
size) and default-font.txt (metrics in atlas pixels). The current files were made from Inter SemiBold 3.019
(SIL Open Font License, see default-font-LICENSE.txt). Only needed to change the font or its characters.
"""
import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

EM = 48        # font size in the atlas, in pixels
SPREAD = 6     # distance stored on each side of the edge, in atlas pixels
SCALE = 8      # glyphs are drawn this much larger before measuring distances
WIDTH = 1024

CHARACTERS = [
    (0x20, 0x7E), (0xA0, 0x17F), (0x218, 0x21B), (0x370, 0x3FF), (0x400, 0x45F), (0x490, 0x491), (0x2010, 0x2027), (0x2030, 0x203A),
    (0x20A0, 0x20BF), (0x2116, 0x2122), (0x2190, 0x2199), (0x2212, 0x2265), (0x25A0, 0x25CF), (0x2605, 0x2606), (0x2660, 0x2667),
    (0x2713, 0x2717),
]


def cmap(data):
    """Code points the font has a glyph for (cmap formats 4 and 12)."""
    tables = {data[12 + i * 16:16 + i * 16]: struct.unpack(">I", data[20 + i * 16:24 + i * 16])[0]
              for i in range(struct.unpack(">H", data[4:6])[0])}
    base = tables[b"cmap"]
    found = set()
    for i in range(struct.unpack(">H", data[base + 2:base + 4])[0]):
        sub = base + struct.unpack(">I", data[base + 8 + i * 8:base + 12 + i * 8])[0]
        fmt = struct.unpack(">H", data[sub:sub + 2])[0]
        if fmt == 4:
            n = struct.unpack(">H", data[sub + 6:sub + 8])[0] // 2
            ends = struct.unpack(f">{n}H", data[sub + 14:sub + 14 + n * 2])
            starts = struct.unpack(f">{n}H", data[sub + 16 + n * 2:sub + 16 + n * 4])
            for a, b in zip(starts, ends):
                found.update(range(a, min(b, 0xFFFE) + 1))
        elif fmt == 12:
            for g in range(struct.unpack(">I", data[sub + 12:sub + 16])[0]):
                a, b, _ = struct.unpack(">III", data[sub + 16 + g * 12:sub + 28 + g * 12])
                found.update(range(a, b + 1))
    return found


def distance_1d(f):
    """Squared distance transform along axis 1 (brute force within the spread, which is all that is stored)."""
    reach = SPREAD * SCALE + SCALE
    best = f.copy()
    for d in range(1, reach + 1):
        cost = d * d
        best[:, d:] = np.minimum(best[:, d:], f[:, :-d] + cost)
        best[:, :-d] = np.minimum(best[:, :-d], f[:, d:] + cost)
    return best


def sdf(mask):
    """Signed distance field of a large boolean mask, reduced to atlas resolution."""
    far = 1e9
    def outside(inside):
        f = np.where(inside, 0.0, far)
        return np.sqrt(distance_1d(distance_1d(f).T).T)
    signed = (outside(mask) - outside(~mask)) / SCALE      # > 0 outside, in atlas pixels
    h, w = signed.shape[0] // SCALE, signed.shape[1] // SCALE
    small = signed[:h * SCALE, :w * SCALE].reshape(h, SCALE, w, SCALE).mean(axis=(1, 3))
    return np.clip(128 - small / SPREAD * 127, 0, 255).astype(np.uint8)


def main(font_path, out):
    font = ImageFont.truetype(font_path, EM * SCALE, layout_engine=ImageFont.Layout.BASIC)
    ascent, descent = (v / SCALE for v in font.getmetrics())
    available = cmap(Path(font_path).read_bytes())
    codes = [c for a, b in CHARACTERS for c in range(a, b + 1) if c in available and c != 0xAD]
    cells = []
    for c in codes + [0]:  # 0 = the box shown for characters the font doesn't have
        if c == 0:
            adv, (x0, y0, x1, y1) = 0.62 * EM * SCALE, (0.06 * EM * SCALE, (ascent - 0.72 * EM) * SCALE, 0.56 * EM * SCALE, ascent * SCALE)
        else:
            ch = chr(c)
            adv, (x0, y0, x1, y1) = font.getlength(ch), font.getbbox(ch)
        if x1 <= x0 or y1 <= y0:
            cells.append((c, adv / SCALE, 0, 0, None))
            continue
        left, top = int(np.floor(x0 / SCALE)) - SPREAD, int(np.floor(y0 / SCALE)) - SPREAD
        w = int(np.ceil(x1 / SCALE)) + SPREAD - left
        h = int(np.ceil(y1 / SCALE)) + SPREAD - top
        big = Image.new("L", (w * SCALE, h * SCALE))
        draw = ImageDraw.Draw(big)
        if c == 0:
            draw.rectangle((x0 - left * SCALE, y0 - top * SCALE, x1 - left * SCALE, y1 - top * SCALE), outline=255, width=int(0.06 * EM * SCALE))
        else:
            draw.text((-left * SCALE, -top * SCALE), chr(c), font=font, fill=255)
        cells.append((c, adv / SCALE, left, top, sdf(np.asarray(big) > 127)))
    # Code point 1: a filled circle, cut into quarters for rounded panels and speech bubbles.
    r = 18
    size = (r + SPREAD) * 2
    yy, xx = np.mgrid[0:size * SCALE, 0:size * SCALE]
    centre = size * SCALE / 2 - 0.5
    cells.append((1, 0, 0, 0, sdf((xx - centre) ** 2 + (yy - centre) ** 2 <= (r * SCALE) ** 2)))

    x = y = row = 0
    placed, lines = [], []
    for c, adv, left, top, img in sorted(cells, key=lambda g: (0 if g[4] is None else -g[4].shape[0], g[0])):
        h, w = (0, 0) if img is None else img.shape
        if x + w > WIDTH:
            x, y, row = 0, y + row + 1, 0
        placed.append((x, y, img))
        lines.append((c, f"{c} {x} {y} {w} {h} {left} {top} {adv:.3f}"))
        x, row = x + w + 1 if w else x, max(row, h)
    height = y + row
    atlas = np.zeros((height, WIDTH), np.uint8)
    for px, py, img in placed:
        if img is not None:
            atlas[py:py + img.shape[0], px:px + img.shape[1]] = img
    out = Path(out)
    out.mkdir(parents=True, exist_ok=True)
    Image.fromarray(atlas).save(out / "default-font.png", optimize=True)
    header = f"font em={EM} spread={SPREAD} ascent={ascent:.3f} descent={descent:.3f} radius={r} width={WIDTH} height={height}"
    text = "\n".join([header] + [line for _, line in sorted(lines)]) + "\n"
    (out / "default-font.txt").write_text(text, encoding="ascii", newline="\n")
    print(f"{len(codes)} characters, {WIDTH}x{height}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
