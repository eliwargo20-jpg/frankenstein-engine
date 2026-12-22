"""Draws the pictures of this game: creatures, player, shots, pickups, shapes and icons. All made here, nothing taken from another game.
Run from the project folder:  python tools/make_art.py [names]   (needs numpy and Pillow; tiles.png comes from ../CrimsonCircle/tools)"""
import json
import sys
import numpy as np
from PIL import Image

SS = 4
INK = np.array([12, 12, 16], float) / 255


def rgb(h):
    return np.array([int(h[i:i + 2], 16) for i in (1, 3, 5)], float) / 255


class Cell:
    """A square picture. Coordinates go from -span to span, y up. Every shape is a distance: above 0 is inside."""
    def __init__(self, n, span, height=None):
        self.n, self.span, self.h = n, span, height or n
        u = (np.arange(n * SS) + 0.5) / (n * SS) * 2 - 1
        v = (np.arange(self.h * SS) + 0.5) / (self.h * SS) * 2 - 1
        self.x, self.y = np.meshgrid(u * span, -v * span * self.h / n)
        self.c = np.zeros((self.h * SS, n * SS, 4))

    def paint(self, inside, color, alpha=1.0):
        a = (np.asarray(inside, float) * alpha)[..., None]
        old = self.c[..., 3:]
        new = a + old * (1 - a)
        self.c[..., :3] = (color * a + self.c[..., :3] * old * (1 - a)) / np.maximum(new, 1e-9)
        self.c[..., 3:] = new

    def body(self, d, color, line=0.17, ink=INK):
        self.paint(d > 0, ink)
        self.paint(d > line, color)

    def disc(self, x, y, r): return r - np.hypot(self.x - x, self.y - y)

    def line(self, ax, ay, bx, by, w):
        dx, dy = bx - ax, by - ay
        t = np.clip(((self.x - ax) * dx + (self.y - ay) * dy) / max(dx * dx + dy * dy, 1e-9), 0, 1)
        return w - np.hypot(self.x - ax - dx * t, self.y - ay - dy * t)

    def poly(self, n, r, turn=0.0, x=0.0, y=0.0):
        a = np.arctan2(self.y - y, self.x - x) + turn
        s = 2 * np.pi / n
        return r * np.cos(s / 2) - np.hypot(self.x - x, self.y - y) * np.cos((a + s / 2) % s - s / 2)

    def spikes(self, n, inner, outer, turn=0.0):
        a = np.arctan2(self.y, self.x) + turn
        return inner + (outer - inner) * (2 * np.abs((a / (2 * np.pi) * n) % 1 - 0.5)) ** 1.3 - np.hypot(self.x, self.y)

    def diamond(self, x, y, w, h): return (1 - np.abs(self.x - x) / w - np.abs(self.y - y) / h) * min(w, h) * 0.8

    def drop(self, x, y, s):  # round in front (right), thin behind
        a, b = (self.x - x) / s, (self.y - y) / s
        tail = np.minimum(np.minimum(0.48 * np.clip((a + 0.95) / 1.25, 0, 1) - np.abs(b), 0.4 - a), a + 0.95)
        return np.maximum(0.5 - np.hypot(a - 0.35, b), tail) * s

    def crescent(self, x, y, r): return np.minimum(self.disc(x, y, r), np.hypot(self.x - x + 0.47 * r, self.y - y) - 0.9 * r)

    def small(self):
        a = self.c[..., 3:]
        mean = lambda v: v.reshape(self.h, SS, self.n, SS, v.shape[-1]).mean((1, 3))
        cover = mean(a)
        return np.concatenate([mean(self.c[..., :3] * a) / np.maximum(cover, 1e-6), cover], 2)


def sheet(name, cells, columns, cell_id, per_unit):
    h, w = cells[0].shape[:2]
    rows = -(-len(cells) // columns)
    out = np.zeros((rows * h, columns * w, 4))
    out[..., :3] = 1
    for i, c in enumerate(cells):
        out[i // columns * h:(i // columns + 1) * h, i % columns * w:(i % columns + 1) * w] = c
    save(name, out)
    meta(name, cell_id, per_unit, w, h)


def save(name, out):
    Image.fromarray(np.round(np.clip(out, 0, 1) * 255).astype(np.uint8)).save(f"Assets/Art/{name}.png", optimize=True)


def meta(name, asset, per_unit, w=None, h=None):
    m = {"formatVersion": 1, "id": asset, "type": "Texture", "filter": "Linear", "pixelsPerUnit": per_unit}
    if w:
        m["slice"] = {"width": w, "height": h}
    with open(f"Assets/Art/{name}.png.meta", "w", newline="\n") as f:
        json.dump(m, f, indent=2)


WHITE, BONE, GOLD, GREY = np.ones(3), rgb("#F1E6CF"), rgb("#FFC93C"), rgb("#9AA3B5")
KINDS = [  # body, color, hands, detail; one row of six pictures each: four steps, white, warning
    ("disc", "#D6455E", True, ""), ("disc", "#F08A5D", True, ""), ("disc", "#8E5BB5", True, "fists"), ("disc", "#A8E63C", True, "mouth"),
    ("hexagon", "#6FD3FF", True, "eye"), ("spikes", "#FF7A2A", False, "fuse"), ("disc", "#C9B79C", True, "shield"), ("drop", "#8E0F2B", False, ""),
    ("diamond", "#B9C4E8", False, ""), ("disc", "#5E9A1E", True, "eggs"), ("hexagon", "#C2D04A", True, "spots"),
]


def creature(kind, frame):
    body, color, hands, detail = kind
    c = Cell(128, 1.75)
    color = rgb(color)
    if frame == 4:
        color = color * 0.25 + 0.75
    if frame == 5:
        color = color * 0.55 + 0.45
    swing = [0, 0.13, 0, -0.13][frame] if frame < 4 else (0.25 if frame == 5 else 0)
    shape = {"disc": lambda: c.disc(0, 0, 1), "hexagon": lambda: c.poly(6, 1.08), "spikes": lambda: c.spikes(10, 0.86, 1.32, frame * 0.15),
             "drop": lambda: c.drop(0, 0, 1.25), "diamond": lambda: c.diamond(0, 0, 1.15 + swing * 0.5, 0.95 - swing * 0.4)}[body]()
    c.body(shape, color)
    if detail == "mouth":
        c.paint(c.disc(0.5, 0, 0.36) > 0, INK)
    if detail == "eye":
        c.paint(c.diamond(0.1, 0, 0.55, 0.5) > 0, INK)
    if detail == "fuse":
        c.paint(c.disc(0, 0, 0.42 + swing) > 0, GOLD)
    if detail == "eggs":
        for a in range(5):
            c.body(c.disc(-0.25 + 0.42 * np.cos(a * 1.26), 0.42 * np.sin(a * 1.26), 0.23), np.minimum(color * 1.5, 1), 0.07)
    if detail == "spots":
        for x, y, r in ((-0.3, 0.3, 0.2), (0.15, -0.35, 0.26), (-0.45, -0.25, 0.13), (0.3, 0.3, 0.14)):
            c.paint(c.disc(x, y, r) > 0, color * 0.62)
    if hands:
        size = 0.5 if detail == "fists" else 0.37
        reach = 0.95 if frame != 5 else 1.05
        c.body(c.disc(reach + swing, 0.62, size), color, 0.13)
        c.body(c.disc(reach - (swing if frame != 5 else -swing), -0.62, size), color, 0.13)
    if detail == "shield":
        a, r = np.arctan2(c.y, c.x), np.hypot(c.x, c.y)
        c.paint((np.abs(r - 1.36) < 0.2) & (np.abs(a) < 1.05), INK)
        c.paint((np.abs(r - 1.36) < 0.11) & (np.abs(a) < 0.98), GREY)
    return c.small()


def boss(star, frame):
    c = Cell(256, 1.6)
    color = rgb("#A56BFF" if star else "#E8274B")
    main = color * 0.25 + 0.75 if frame == 4 else color * 0.55 + 0.45 if frame == 5 else color
    turn = frame * 0.157 if frame < 4 else 0
    c.body(c.spikes(10, 1.12, 1.55, -turn), color * 0.55 + INK * 0.45, 0.1)
    c.body(c.poly(6, 1.08, turn * 0.6) if star else c.disc(0, 0, 1), main, 0.1)
    if star:
        c.paint(c.disc(0, 0, 0.66) > 0, INK)
        for k in range(5):
            a, b = (k * 4 * np.pi / 5 + turn for turn in (0.3 + turn, 0.3 + turn + 4 * np.pi / 5))
            c.paint(c.line(0.6 * np.cos(a), 0.6 * np.sin(a), 0.6 * np.cos(b), 0.6 * np.sin(b), 0.035) > 0, main)
        c.body(c.disc(0.2, 0, 0.24), BONE, 0.06)
    else:
        for y in (0.33, -0.33):
            c.body(c.disc(0.46, y, 0.22), GOLD, 0.07)
        for k in (-1, 0, 1):  # crown
            c.body(c.poly(3, 0.27, np.pi, -0.36, 0.44 * k), BONE, 0.06)
    return c.small()


SKIN = rgb("#FFC890")
HELD = [("fists", None), ("left", None), ("right", None), ("rifle", "#E8274B"), ("orb", "#E8274B"), ("staff", "#A56BFF"), ("orb", "#A56BFF"), ("cannon", "#FF7A2A"),
        ("staff", "#6FD3FF"), ("orb", "#8C5BD8"), ("down", None)]


def hero(held, back):
    """In units of the world: the body has a radius of 0.42. The second row is the moment of the shot: the weapon jumps back."""
    kind, color = held
    c = Cell(160, 1.6)
    r, line = 0.42, 0.072
    color = rgb(color) if color else SKIN
    if kind == "down":
        c.paint(c.spikes(13, 0.5, 0.85) > 0, rgb("#B3122B"))
        c.paint(np.maximum(c.disc(0.7, 0.5, 0.14), c.disc(-0.75, -0.3, 0.1)) > 0, rgb("#B3122B"))
        return c.small()
    if kind in ("fists", "left", "right"):
        c.body(c.disc(0, 0, r), SKIN, line)
        for side, hit in ((1, kind == "left"), (-1, kind == "right")):
            c.body(c.disc(0.41 + hit * (0.55 - back * 0.3), side * (0.26 - hit * 0.17), 0.155), SKIN, 0.06)
        return c.small()
    b = 0.13 * back
    grip = r * 0.75 - b
    if kind == "rifle":
        tip = 1.25 - b
        c.body(c.line(grip + 0.4, 0, tip, 0, 0.085), rgb("#3A3F4D"), 0.055)
        c.body(c.line(grip, 0, grip + 0.55, 0, 0.12), rgb("#7A4630"), 0.055)
        c.paint(c.line(grip + 0.1, 0, grip + 0.45, 0, 0.024) > 0, color)
    elif kind == "staff":
        tip = 1.2 - b
        c.body(c.line(grip - 0.15, 0, tip - 0.1, 0, 0.1), rgb("#6B4A34"), 0.055)
        c.body(c.diamond(tip, 0, 0.27, 0.21), color, 0.045)
    elif kind == "cannon":
        tip = 1.05 - b
        c.body(c.line(grip, 0, tip - 0.1, 0, 0.18), rgb("#4A4E5C"), 0.055)
        c.body(c.line(tip - 0.13, 0, tip, 0, 0.22), color, 0.055)
    else:
        tip = 0.8 - b
        c.body(c.disc(tip - 0.1, 0, 0.21), color, 0.05)
        c.paint(c.disc(tip - 0.15, 0.06, 0.05) > 0, WHITE, 0.8)
    c.body(c.disc(0, 0, r), SKIN, line)
    c.body(c.disc(grip + 0.06, -0.07 if kind != "orb" else -0.27, 0.147), SKIN, 0.06)
    c.body(c.disc(grip + (0.06 if kind == "orb" else 0.42), 0.32 if kind == "orb" else 0.1, 0.147), SKIN, 0.06)
    return c.small()


def shots():
    """White, so every weapon can color them. The size of a cell is 5 times the radius of the shot."""
    out = []
    for look in ("orb", "bolt", "dart", "crescent", "enemy", "blade"):
        c = Cell(128, 2.5)
        r = np.hypot(c.x, c.y)
        if look == "orb":
            c.paint(np.ones_like(r), WHITE, 0.45 * np.clip(1 - r / 2.5, 0, 1) ** 1.5)
        if look in ("orb", "enemy"):
            c.body(c.disc(0, 0, 1.08), WHITE * (0.86 if look == "orb" else 1), 0.27)
            c.paint(c.disc(-0.25, 0.25, 0.34) > 0, WHITE)
        elif look == "bolt":
            c.paint(np.minimum(c.line(-2.4, 0, 0.5, 0, 0.7), c.x + 2.4) > 0, WHITE, 0.6 * np.clip((c.x + 2.4) / 3, 0, 1))
            c.paint(c.diamond(0.4, 0, 2, 1) > 0, WHITE)
        elif look == "dart":
            c.body(c.drop(0, 0, 2.2), WHITE, 0.3)
        elif look == "crescent":
            c.body(c.crescent(0, 0, 1.32), WHITE, 0.13)
        else:
            c.body(c.crescent(0, 0, 1.5), WHITE, 0.2)
        out.append(c.small())
    return out


def pickups():
    """0-2 experience, 3 heart, 4 magnet, 5 chest, 6 locked chest, 7 shrine, 8 aim, 9 pointer. A cell is 2 units wide."""
    out = []
    for i in range(10):
        c = Cell(128, 1.0)
        r = np.hypot(c.x, c.y)
        if i < 3:
            size = (0.16, 0.2, 0.25)[i]
            c.body(c.diamond(0, 0, size * 1.25, size * 1.25), rgb(("#6FD3FF", "#A56BFF", "#FFC93C")[i]), 0.035)
        elif i == 3:
            c.body(c.disc(0, 0, 0.29), BONE, 0.06)
            c.paint(np.maximum(c.line(-0.11, 0, 0.11, 0, 0.05), c.line(0, -0.11, 0, 0.11, 0.05)) > 0, rgb("#E8274B"))
        elif i == 4:
            c.body(c.disc(0, 0, 0.31), rgb("#6FD3FF"), 0.06)
            c.paint(np.abs(r - 0.42) < 0.03, rgb("#6FD3FF"))
        elif i < 7:
            c.paint(np.ones_like(r), GOLD, 0.35 * np.clip(1 - r, 0, 1))
            box = lambda x0, y0, x1, y1: np.minimum(np.minimum(c.x - x0, x1 - c.x), np.minimum(c.y - y0, y1 - c.y))
            c.body(box(-0.5, -0.36, 0.5, 0.36), rgb("#8A5A2E" if i == 5 else "#5A4638"), 0.07)
            c.paint(np.abs(c.y - 0.05) < 0.03, INK, (np.abs(c.x) < 0.45).astype(float))
            for x in (-0.27, 0.27):
                c.paint(box(x - 0.05, -0.3, x + 0.05, 0.3) > 0, GOLD * (1 if i == 5 else 0.6))
            c.body(box(-0.12, -0.1, 0.12, 0.17), GOLD if i == 5 else rgb("#E8274B"), 0.04)
        elif i == 7:
            c.paint((np.abs(r - 0.9) < 0.05) & ((np.arctan2(c.y, c.x) / (2 * np.pi) * 12) % 1 < 0.55), rgb("#A8E63C"), 0.8)
            c.body(c.disc(0, 0, 0.55), GREY, 0.08)
            x, c.x = c.x, c.y
            c.y = x
            c.body(c.drop(0, 0, 0.3), rgb("#A8E63C"), 0.05)
        elif i == 8:
            c.paint(np.abs(r - 0.25) < 0.075, INK, 0.8)
            c.paint(np.abs(r - 0.25) < 0.04, WHITE)
            c.paint(r < 0.055, WHITE)
        else:
            c.body(c.poly(3, 0.14, 0, 0.3, 0), BONE, 0.035)
        out.append(c.small())
    return out


def alpha(a):
    n = a.shape[0] // SS
    a = a.reshape(n, SS, n, SS).mean((1, 3))
    return np.dstack([np.ones((n, n, 3)), a])


def shapes():
    """White shapes of 256 pixels that the game colors: 0-3 splashes, 4 ring, 5 thick ring, 6 glow, 7 halo, 8 star, 9 wheel, 10 dashes, 11 disc,
    12 pool, 13 warning."""
    n = 256
    c = Cell(n, 1)
    x, y, r = c.x, c.y, np.hypot(c.x, c.y)
    a = np.arctan2(y, x)
    soft = np.clip(1 - r, 0, 1)
    out = []
    for seed in (3, 8, 21, 12):
        rng = np.random.default_rng(seed)
        edge = 0.45 + sum(rng.uniform(0.02, 0.09) * np.sin(k * a + rng.uniform(0, 6.3)) for k in range(2, 9))
        m = r < edge
        for _ in range(13):
            t, d, s = rng.uniform(0, 6.3), rng.uniform(0.5, 0.86), rng.uniform(0.03, 0.1)
            m = m | (c.disc(d * np.cos(t), d * np.sin(t), s) > 0)
            if rng.random() < 0.5:
                m = m | (c.line(0.3 * np.cos(t), 0.3 * np.sin(t), d * np.cos(t), d * np.sin(t), s * 0.45) > 0)
        out.append(m * 1.0)
    pool = out[3]
    out += [(np.abs(r - 0.93) < 0.03) * 1.0, (np.abs(r - 0.85) < 0.1) * 1.0, soft * soft * (3 - 2 * soft), np.clip(1 - np.abs(r - 0.82) / 0.16, 0, 1) ** 2]
    for seed, sides in ((1, 5), (2, 7)):
        rng = np.random.default_rng(seed)
        m = (np.abs(r - 0.95) < 0.018) | (np.abs(r - 0.76) < 0.012) | (np.abs(r - 0.36) < 0.012)
        p = [(0.76 * np.cos(2 * np.pi * i / sides + np.pi / 2), 0.76 * np.sin(2 * np.pi * i / sides + np.pi / 2)) for i in range(sides)]
        for i in range(sides):
            m |= (c.line(*p[i], *p[(i + 2) % sides], 0.012) > 0) | (c.disc(*p[i], 0.045) > 0)
        for i in range(18):  # letters that belong to no alphabet
            t = 2 * np.pi * i / 18
            q = [(0.855 + u, v) for u, v in rng.uniform(-0.055, 0.055, (4, 2))]
            q = [(u * np.cos(t) - v * np.sin(t), u * np.sin(t) + v * np.cos(t)) for u, v in q]
            for j in range(3):
                m |= c.line(*q[j], *q[j + 1], 0.009) > 0
        out.append(m * 1.0)
    out += [((np.abs(r - 0.94) < 0.035) & ((a / (2 * np.pi) * 18) % 1 < 0.55)) * 1.0, (r < 0.97) * 1.0]
    cells = [alpha(v) for v in out]
    p = Cell(n, 1)
    p.paint(pool, INK, 0.8)
    inner = Cell(n, 1.09)  # the same splash, a little smaller, on top of the dark one
    big = np.array(Image.fromarray((pool * 255).astype(np.uint8)).resize((int(n * SS / 1.1),) * 2), float) / 255
    top = np.zeros((n * SS, n * SS))
    o = (n * SS - big.shape[0]) // 2
    top[o:o + big.shape[0], o:o + big.shape[0]] = big
    p.paint(top, WHITE, 0.85)
    cells.append(p.small())
    w = Cell(n, 1)
    w.paint(r < 0.95, WHITE, 0.32)
    w.paint(np.abs(r - 0.95) < 0.025, INK, 0.7)
    cells.append(w.small())
    return cells


ICONS = ["Disc", "Ring", "ThickRing", "Spikes", "Hexagon", "Triangle", "Shield", "Drop", "Crescent", "Diamond", "Glow", "Splat1", "Splat2", "Splat3", "DashedRing",
         "RuneStar", "RuneWheel", "BigSplat", "Halo"]


def icons():
    """White symbols with a dark outline for menus, in the order of ICONS."""
    out = []
    for name in ICONS:
        c = Cell(128, 1.15)
        r, a = np.hypot(c.x, c.y), np.arctan2(c.y, c.x)
        ring = lambda at, w, on=1: np.where(on, w - np.abs(r - at), -1)
        d = {"Disc": lambda: c.disc(0, 0, 1), "Ring": lambda: ring(0.85, 0.17), "ThickRing": lambda: ring(0.72, 0.3), "Spikes": lambda: c.spikes(10, 0.68, 1.08),
             "Hexagon": lambda: c.poly(6, 1.05), "Triangle": lambda: c.poly(3, 1.12, np.pi / 6 + np.pi), "Shield": lambda: np.minimum(np.minimum(0.8 - np.abs(c.x), 0.85 - c.y), (c.y + 1.05 - np.abs(c.x) * 0.95) * 0.7),
             "Crescent": lambda: c.crescent(-0.1, 0, 1.05), "Diamond": lambda: c.diamond(0, 0, 0.85, 1.12), "Glow": lambda: c.spikes(6, 0.62, 1.08, 0.5),
             "DashedRing": lambda: ring(0.82, 0.24, (a / (2 * np.pi) * 8) % 1 < 0.68), "RuneStar": lambda: c.spikes(5, 0.42, 1.15, np.pi / 10), "RuneWheel": lambda: np.maximum(ring(0.85, 0.17), np.maximum(c.line(-0.8, 0, 0.8, 0, 0.13), c.line(0, -0.8, 0, 0.8, 0.13))),
             "Halo": lambda: np.maximum(ring(0.85, 0.15), ring(0.42, 0.18))}.get(name)
        if name == "Drop":
            c.x, c.y = -c.y, c.x
            d = lambda: c.drop(0, 0, 1.12)
        if name in ("Splat1", "Splat2", "Splat3", "BigSplat"):
            rng = np.random.default_rng(len(name) + ord(name[-1]))
            blobs = [c.disc(0, 0, 0.55)] + [c.disc(0.75 * np.cos(t), 0.75 * np.sin(t), rng.uniform(0.18, 0.33)) for t in np.arange(6) * 1.05 + rng.uniform(0, 1)]
            joins = [c.line(0, 0, 0.7 * np.cos(t), 0.7 * np.sin(t), 0.2) for t in np.arange(6) * 1.05 + rng.uniform(0, 1)]
            d = lambda: np.maximum.reduce(blobs + joins)
        c.body(d(), WHITE, 0.12)
        out.append(c.small())
    return out


def strips():
    """Lightning and light rays, stretched by the game between two places."""
    rng = np.random.default_rng(5)
    rows = []
    for k in range(4):  # four different bolts
        c = Cell(256, 4, 64)
        x = np.linspace(-4, 4, 9)
        y = np.concatenate([[0], rng.uniform(-0.62, 0.62, 7), [0]])
        d = np.maximum.reduce([c.line(x[i], y[i], x[i + 1], y[i + 1], 0.17) for i in range(8)])
        c.paint(d > 0, INK, 0.55)
        c.paint(d > 0.085, WHITE)
        rows.append(c.small())
    sheet("bolts", rows, 1, "tex-bolts", 64)
    c = Cell(128, 1, 32)
    c.paint(np.abs(c.y) < 0.24, INK, 0.75)
    c.paint(np.abs(c.y) < 0.18, WHITE * 0.8)
    c.paint(np.abs(c.y) < 0.08, WHITE)
    save("beam", c.small())
    meta("beam", "tex-beam", 32)
    c = Cell(256, 1, 16)
    c.paint(np.abs(c.y) < 0.045, WHITE, np.clip((c.x + 1) / 2, 0, 1) ** 1.5)
    c.paint(np.hypot((c.x - 0.93), c.y) < 0.06, WHITE)
    save("tracer", c.small())
    meta("tracer", "tex-tracer", 32)


ALL = {
    "creatures": lambda: sheet("creatures", [creature(k, f) for k in KINDS for f in range(6)], 6, "tex-creatures", 36.5),
    "bosses": lambda: sheet("bosses", [boss(s, f) for s in (False, True) for f in range(6)], 6, "tex-bosses", 80),
    "hero": lambda: sheet("hero", [hero(h, b) for b in (0, 1) for h in HELD], len(HELD), "tex-hero", 50),
    "shots": lambda: sheet("shots", shots(), 6, "tex-shots", 25.6),
    "pickups": lambda: sheet("pickups", pickups(), 5, "tex-pickups", 64),
    "shapes": lambda: sheet("shapes", shapes(), 5, "tex-shapes", 256),
    "icons": lambda: sheet("icons", icons(), 8, "tex-icons", 128),
    "strips": strips,
}

if __name__ == "__main__":  # all pictures, or only the ones named: python tools/make_art.py hero shots
    for name in sys.argv[1:] or ALL:
        ALL[name]()
