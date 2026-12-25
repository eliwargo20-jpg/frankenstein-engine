"""Makes the letters and sounds of this game. All of it is made here, nothing is taken from another font or song.
Run from the project folder:  python tools/make_assets.py   (needs only Python itself)"""
import json
import math
import os
import random
import struct
import wave

# Every letter on 5 columns. The first 7 rows stand on the line, the last 2 are below it.
LETTERS = {
    "A": ".###. #...# #...# ##### #...# #...# #...#", "B": "####. #...# #...# ####. #...# #...# ####.",
    "C": ".###. #...# #.... #.... #.... #...# .###.", "D": "####. #...# #...# #...# #...# #...# ####.",
    "E": "##### #.... #.... ####. #.... #.... #####", "F": "##### #.... #.... ####. #.... #.... #....",
    "G": ".###. #...# #.... #.### #...# #...# .###.", "H": "#...# #...# #...# ##### #...# #...# #...#",
    "I": "###.. .#... .#... .#... .#... .#... ###..", "J": "..### ...#. ...#. ...#. ...#. #..#. .##..",
    "K": "#...# #..#. #.#.. ##... #.#.. #..#. #...#", "L": "#.... #.... #.... #.... #.... #.... #####",
    "M": "#...# ##.## #.#.# #.#.# #...# #...# #...#", "N": "#...# ##..# ##..# #.#.# #..## #..## #...#",
    "O": ".###. #...# #...# #...# #...# #...# .###.", "P": "####. #...# #...# ####. #.... #.... #....",
    "Q": ".###. #...# #...# #...# #.#.# #..#. .##.#", "R": "####. #...# #...# ####. #.#.. #..#. #...#",
    "S": ".#### #.... #.... .###. ....# ....# ####.", "T": "##### ..#.. ..#.. ..#.. ..#.. ..#.. ..#..",
    "U": "#...# #...# #...# #...# #...# #...# .###.", "V": "#...# #...# #...# #...# #...# .#.#. ..#..",
    "W": "#...# #...# #...# #.#.# #.#.# ##.## #...#", "X": "#...# #...# .#.#. ..#.. .#.#. #...# #...#",
    "Y": "#...# #...# .#.#. ..#.. ..#.. ..#.. ..#..", "Z": "##### ....# ...#. ..#.. .#... #.... #####",
    "a": "..... ..... .###. ....# .#### #...# .####", "b": "#.... #.... ####. #...# #...# #...# ####.",
    "c": "..... ..... .#### #.... #.... #.... .####", "d": "....# ....# .#### #...# #...# #...# .####",
    "e": "..... ..... .###. #...# ##### #.... .###.", "f": "..##. .#... ####. .#... .#... .#... .#...",
    "g": "..... ..... .#### #...# #...# #...# .#### ....# .###.", "h": "#.... #.... ####. #...# #...# #...# #...#",
    "i": ".#... ..... ##... .#... .#... .#... ###..", "j": "..#.. ..... .##.. ..#.. ..#.. ..#.. ..#.. ..#.. ##...",
    "k": "#.... #.... #..#. #.#.. ##... #.#.. #..#.", "l": "##... .#... .#... .#... .#... .#... ###..",
    "m": "..... ..... ##.#. #.#.# #.#.# #.#.# #.#.#", "n": "..... ..... ####. #...# #...# #...# #...#",
    "o": "..... ..... .###. #...# #...# #...# .###.", "p": "..... ..... ####. #...# #...# #...# ####. #.... #....",
    "q": "..... ..... .#### #...# #...# #...# .#### ....# ....#", "r": "..... ..... #.##. ##... #.... #.... #....",
    "s": "..... ..... .#### #.... .###. ....# ####.", "t": ".#... .#... ####. .#... .#... .#... ..##.",
    "u": "..... ..... #...# #...# #...# #...# .####", "v": "..... ..... #...# #...# #...# .#.#. ..#..",
    "w": "..... ..... #.#.# #.#.# #.#.# #.#.# .#.#.", "x": "..... ..... #...# .#.#. ..#.. .#.#. #...#",
    "y": "..... ..... #...# #...# #...# #...# .#### ....# .###.", "z": "..... ..... ##### ...#. ..#.. .#... #####",
    "0": ".###. #...# #..## #.#.# ##..# #...# .###.", "1": ".#... ##... .#... .#... .#... .#... ###..",
    "2": ".###. #...# ....# ..##. .#... #.... #####", "3": "####. ....# ....# .###. ....# ....# ####.",
    "4": "#..#. #..#. #..#. ##### ...#. ...#. ...#.", "5": "##### #.... ####. ....# ....# #...# .###.",
    "6": ".###. #.... #.... ####. #...# #...# .###.", "7": "##### ....# ...#. ...#. ..#.. ..#.. ..#..",
    "8": ".###. #...# #...# .###. #...# #...# .###.", "9": ".###. #...# #...# .#### ....# ....# .###.",
    " ": "", ".": "..... ..... ..... ..... ..... ..... #....", ",": "..... ..... ..... ..... ..... .#... .#... #....",
    ":": "..... ..... #.... ..... ..... ..... #....", "!": "#.... #.... #.... #.... #.... ..... #....",
    "?": ".###. #...# ....# ..##. ..#.. ..... ..#..", "'": "#.... #....", "-": "..... ..... ..... ####.",
    "+": "..... ..#.. ..#.. ##### ..#.. ..#..", "/": "....# ...#. ...#. ..#.. .#... .#... #....",
    "(": ".#... #.... #.... #.... #.... #.... .#...", ")": "#.... .#... .#... .#... .#... .#... #....",
}
CELL, CUT = 100, 32  # size of a square, and how much of each corner is cut off, as on a crystal


def rings(rows):
    """The outline around the squares of a letter: clockwise, holes the other way round."""
    full = {(x, 6 - r) for r, row in enumerate(rows) for x, c in enumerate(row) if c == "#"}
    after = {}
    for x, y in full:
        for beside, a, b in [((x - 1, y), (x, y), (x, y + 1)), ((x, y + 1), (x, y + 1), (x + 1, y + 1)),
                             ((x + 1, y), (x + 1, y + 1), (x + 1, y)), ((x, y - 1), (x + 1, y), (x, y))]:
            if beside not in full:
                after.setdefault(a, []).append(b)
    found = []
    while after:
        start = min(after)
        ring, at, way = [], start, None
        while True:
            # Where two squares touch only with a corner, the left turn keeps the line around both of them, so they stay together.
            nexts = after[at]
            if way is None or len(nexts) == 1:
                to = nexts[0]
            else:
                to = max(nexts, key=lambda n: way[0] * (n[1] - at[1]) - way[1] * (n[0] - at[0]))
            nexts.remove(to)
            if not nexts:
                del after[at]
            new = (to[0] - at[0], to[1] - at[1])
            if new != way:
                ring.append(at)
            at, way = to, new
            if at == start:
                break
        first = (ring[1][0] - ring[0][0], ring[1][1] - ring[0][1])
        if way[0] * first[1] - way[1] * first[0] == 0:
            ring.pop(0)
        cut = []
        for i, (x, y) in enumerate(ring):
            for ox, oy in (ring[i - 1], ring[(i + 1) % len(ring)]):
                far = abs(ox - x) + abs(oy - y)
                cut.append((x * CELL + round((ox - x) / far * CUT), y * CELL + round((oy - y) / far * CUT)))
        found.append(cut)
    return found


def make_font(path):
    order = sorted(LETTERS)
    glyphs, widths = [b""], [600]
    for c in order:
        rows = LETTERS[c].split()
        shape = rings(rows)
        widths.append(((max(row.rfind("#") for row in rows) + 2) if rows else 3) * CELL)
        if not shape:
            glyphs.append(b"")
            continue
        points = [p for ring in shape for p in ring]
        xs, ys = [p[0] for p in points], [p[1] for p in points]
        data = struct.pack(">hhhhh", len(shape), min(xs), min(ys), max(xs), max(ys))
        end = -1
        for ring in shape:
            end += len(ring)
            data += struct.pack(">H", end)
        data += struct.pack(">H", 0) + b"\1" * len(points)
        for values in (xs, ys):
            data += b"".join(struct.pack(">h", v - (values[i - 1] if i else 0)) for i, v in enumerate(values))
        glyphs.append(data + b"\0" * (-len(data) % 4))
    n, places = len(glyphs), [0]
    for g in glyphs:
        places.append(places[-1] + len(g))
    codes = [ord(c) for c in order]
    # One segment for each character, and the last one that the format asks for.
    ends, count = codes + [0xFFFF], len(codes) + 1
    power = 2 ** int(math.log2(count))
    cmap = struct.pack(">HHHHHHH", 4, 16 + 8 * count, 0, 2 * count, 2 * power, int(math.log2(power)), 2 * (count - power))
    cmap += struct.pack(f">{count}H", *ends) + b"\0\0" + struct.pack(f">{count}H", *ends)
    cmap += struct.pack(f">{count}H", *[(i + 1 - c) & 0xFFFF for i, c in enumerate(codes)], 1) + b"\0\0" * count
    name = "Crystal Yard".encode("utf-16-be")
    names = [(1, name), (2, "Regular".encode("utf-16-be")), (4, name), (6, "CrystalYard-Regular".encode("utf-16-be"))]
    records, text = b"", b""
    for key, value in names:
        records += struct.pack(">HHHHHH", 3, 1, 0x409, key, len(value), len(text))
        text += value
    tables = {
        "OS/2": struct.pack(">HhHHH", 4, 500, 400, 5, 0) + struct.pack(">10hh", *[0] * 11) + b"\0" * 10 + b"\0" * 16 + b"FRNK"
                + struct.pack(">HHHhhhHH", 0x40, min(codes), max(codes), 800, -200, 100, 900, 300) + b"\0" * 8 + struct.pack(">hhHHH", 500, 700, 0, 32, 1),
        "cmap": struct.pack(">HHHHL", 0, 1, 3, 1, 12) + cmap,
        "glyf": b"".join(glyphs),
        "head": struct.pack(">LLLLHHQQhhhhHHhhh", 0x10000, 0x10000, 0, 0x5F0F3CF5, 3, 1000, 0, 0, 0, -200, 600, 700, 0, 8, 2, 1, 0),
        "hhea": struct.pack(">Lhhh", 0x10000, 800, -200, 100) + struct.pack(">H", max(widths)) + b"\0" * 22 + struct.pack(">H", n),
        "hmtx": b"".join(struct.pack(">Hh", w, 0) for w in widths),
        "loca": struct.pack(f">{n + 1}L", *places),
        "maxp": struct.pack(">LHHH", 0x10000, n, 200, 10) + struct.pack(">11H", 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0),
        "name": struct.pack(">HHH", 0, len(names), 6 + 12 * len(names)) + records + text,
        "post": struct.pack(">LLhhL", 0x30000, 0, -150, 50, 0) + b"\0" * 16,
    }

    def total(b):
        b += b"\0" * (-len(b) % 4)
        return sum(struct.unpack(f">{len(b) // 4}L", b)) & 0xFFFFFFFF

    power = 2 ** int(math.log2(len(tables)))
    head = struct.pack(">LHHHH", 0x10000, len(tables), power * 16, int(math.log2(power)), len(tables) * 16 - power * 16)
    at, body = 12 + 16 * len(tables), b""
    for tag in sorted(tables):
        data = tables[tag]
        head += tag.encode() + struct.pack(">LLL", total(data), at + len(body), len(data))
        body += data + b"\0" * (-len(data) % 4)
    file = bytearray(head + body)
    spot = file.index(tables["head"]) + 8
    file[spot:spot + 4] = struct.pack(">L", (0xB1B0AFBA - total(bytes(file))) & 0xFFFFFFFF)
    with open(path, "wb") as f:
        f.write(file)


RATE = 22050


def note(sound, at, hz, length, loud, bright=0.35, loop=False):
    """A bell: a few overtones that fade away. In a loop, what is left at the end goes on at the start."""
    for i in range(int(length * RATE)):
        t, spot = i / RATE, int(at * RATE) + i
        if spot >= len(sound):
            if not loop:
                break
            spot %= len(sound)
        fade = min(t * 200, 1) * math.exp(-t * 5 / length) * min((length - t) * 20, 1)
        sound[spot] += loud * fade * (math.sin(math.tau * hz * t) + bright * math.sin(math.tau * hz * 2 * t) * math.exp(-t * 3) + bright * 0.5 * math.sin(math.tau * hz * 3.01 * t) * math.exp(-t * 6))


def pitch(n):
    return 440 * 2 ** ((n - 69) / 12)


def save(path, sound, loudest):
    peak = max(abs(v) for v in sound)
    with wave.open(path, "wb") as w:
        w.setparams((1, 2, RATE, 0, "NONE", ""))
        w.writeframes(struct.pack(f"<{len(sound)}h", *[round(v / peak * loudest * 32767) for v in sound]))


def make_sounds(folder):
    random.seed(7)
    beat, sound = 0.4, [0.0] * int(32 * 0.4 * RATE)
    for bar, (root, chord) in enumerate([(45, [57, 60, 64, 71]), (41, [57, 60, 65, 72]), (48, [55, 60, 64, 71]), (43, [55, 59, 62, 69])]):
        note(sound, bar * 8 * beat, pitch(root), 3.0, 0.9, 0.2, loop=True)
        note(sound, (bar * 8 + 4) * beat, pitch(root + 7), 1.6, 0.4, 0.2, loop=True)
        for step in range(8):
            note(sound, (bar * 8 + step) * beat, pitch(chord[[0, 1, 2, 3, 2, 1, 2, 1][step]] + 12), 1.4, 0.45 if step % 4 == 0 else 0.3, loop=True)
        note(sound, (bar * 8 + random.choice([2, 3, 5])) * beat, pitch(chord[3] + 24), 2.0, 0.16, loop=True)
    save(folder + "/yard.wav", sound, 0.6)
    crystal = [0.0] * int(0.9 * RATE)
    for i, n in enumerate([84, 88, 91, 96]):
        note(crystal, i * 0.06, pitch(n), 0.6, 0.6)
    save(folder + "/crystal.wav", crystal, 0.7)
    button = [0.0] * int(0.25 * RATE)
    note(button, 0, 180, 0.12, 1, 0.8)
    note(button, 0.08, 240, 0.12, 0.7, 0.8)
    save(folder + "/button.wav", button, 0.7)
    won = [0.0] * int(2.6 * RATE)
    for i, n in enumerate([72, 76, 79, 84, 79, 84, 88]):
        note(won, i * 0.14, pitch(n), 1.6 if i == 6 else 0.5, 0.6)
    save(folder + "/won.wav", won, 0.8)


if __name__ == "__main__":
    os.makedirs("Assets/Audio", exist_ok=True)
    make_font("Assets/CrystalYard.ttf")
    make_sounds("Assets/Audio")
    for path, key, kind in [("Assets/CrystalYard.ttf", "yard-font", "Font")] + [(f"Assets/Audio/{n}.wav", "yard-" + n, "Audio") for n in ("yard", "crystal", "button", "won")]:
        if not os.path.exists(path + ".meta"):
            with open(path + ".meta", "w", encoding="utf-8", newline="\n") as f:
                f.write(json.dumps({"formatVersion": 1, "id": key, "type": kind}, indent=2) + "\n")
