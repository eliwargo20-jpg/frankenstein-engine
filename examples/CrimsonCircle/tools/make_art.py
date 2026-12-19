"""Draws the two pictures of Crimson Circle: shapes.png (white shapes the game tints) and tiles.png (four biomes).
Run from the project folder:  python tools/make_art.py   (needs numpy and Pillow)"""
import numpy as np
from PIL import Image

SS = 4  # samples per pixel and axis


def grid(n):
    c = (np.arange(n * SS) + 0.5) / (n * SS) * 2 - 1
    return np.meshgrid(c, -c)


def down(a):
    h, w = a.shape[0] // SS, a.shape[1] // SS
    return a.reshape(h, SS, w, SS).mean((1, 3))


def seg(x, y, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = np.clip(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy), 0, 1)
    return np.hypot(x - ax - dx * t, y - ay - dy * t)


def poly(x, y, n, r, turn=0.0):
    a = np.arctan2(y, x) + turn
    s = 2 * np.pi / n
    return np.hypot(x, y) * np.cos((a + s / 2) % s - s / 2) < r * np.cos(s / 2)


def splat(seed, n):
    x, y = grid(n)
    rng = np.random.default_rng(seed)
    a, r = np.arctan2(y, x), np.hypot(x, y)
    edge = 0.45 + sum(rng.uniform(0.02, 0.09) * np.sin(k * a + rng.uniform(0, 6.3)) for k in range(2, 9))
    m = r < edge
    for _ in range(13):
        t, d, s = rng.uniform(0, 6.3), rng.uniform(0.5, 0.86), rng.uniform(0.03, 0.1)
        m |= np.hypot(x - d * np.cos(t), y - d * np.sin(t)) < s
        if rng.random() < 0.5:
            m |= seg(x, y, 0.3 * np.cos(t), 0.3 * np.sin(t), d * np.cos(t), d * np.sin(t)) < s * 0.45
    return down(m.astype(float))


def rune(seed, n, sides):
    x, y = grid(n)
    r, a = np.hypot(x, y), np.arctan2(y, x)
    rng = np.random.default_rng(seed)
    m = (np.abs(r - 0.95) < 0.018) | (np.abs(r - 0.76) < 0.012) | (np.abs(r - 0.36) < 0.012)
    pts = [(0.76 * np.cos(2 * np.pi * i / sides + np.pi / 2), 0.76 * np.sin(2 * np.pi * i / sides + np.pi / 2)) for i in range(sides)]
    step = 2 if sides > 4 else 1
    for i in range(sides):
        p, q = pts[i], pts[(i + step) % sides]
        m |= seg(x, y, *p, *q) < 0.012
        m |= np.hypot(x - p[0], y - p[1]) < 0.045
    for i in range(18):  # letters that belong to no alphabet
        t = 2 * np.pi * i / 18
        u, v = x * np.cos(t) + y * np.sin(t) - 0.855, -x * np.sin(t) + y * np.cos(t)
        ps = rng.uniform(-0.055, 0.055, (4, 2))
        for j in range(3):
            m |= seg(u, v, *ps[j], *ps[j + 1]) < 0.009
    return down(m.astype(float))


def shapes():
    """1024x512. Left half: 4x4 cells of 128. Right half: 2x2 cells of 256. The order is the enum Shape in Scripts/Paint.cs."""
    n = 128
    x, y = grid(n)
    r, a = np.hypot(x, y), np.arctan2(y, x)
    soft = np.clip(1 - r, 0, 1)
    cells = [
        down((r < 0.96) * 1.0),
        down((np.abs(r - 0.9) < 0.05) * 1.0),
        down((np.abs(r - 0.82) < 0.13) * 1.0),
        down((r < 0.68 + 0.27 * (2 * np.abs((a / (2 * np.pi) * 10) % 1 - 0.5)) ** 1.3) * 1.0),
        down(poly(x, y, 6, 0.95) * 1.0),
        down(poly(x - 0.12, y, 3, 0.98) * 1.0),
        down(((np.abs(r - 0.84) < 0.12) & (np.abs(a) < 1.0)) * 1.0),
        down(((np.hypot(x - 0.35, y) < 0.5) | ((x < 0.4) & (x > -0.95) & (np.abs(y) < 0.48 * np.clip((x + 0.95) / 1.25, 0, 1)))) * 1.0),
        down(((r < 0.95) & (np.hypot(x + 0.45, y) > 0.86)) * 1.0),
        down((np.abs(x) + np.abs(y) * 1.3 < 0.95) * 1.0),
        down(soft * soft * (3 - 2 * soft)),
        splat(3, n), splat(8, n), splat(21, n),
        down(((np.abs(r - 0.86) < 0.1) & ((a / (2 * np.pi) * 12) % 1 < 0.55)) * 1.0),
        np.zeros((n, n)),
    ]
    xs, ys = grid(64)
    rs = np.hypot(xs, ys)
    s = np.clip(1 - rs, 0, 1)
    cells[15][:64, :64] = down((rs < 0.94) * 1.0)
    cells[15][:64, 64:] = down(s * s * (3 - 2 * s))
    cells[15][64:, :64] = down((np.abs(rs - 0.82) < 0.12) * 1.0)
    cells[15][64:, 64:] = 1
    out = np.zeros((512, 1024))
    for i, c in enumerate(cells):
        out[i // 4 * 128:i // 4 * 128 + 128, i % 4 * 128:i % 4 * 128 + 128] = c
    x, y = grid(256)
    r = np.hypot(x, y)
    big = [rune(1, 256, 5), rune(2, 256, 7), splat(12, 256), down(np.clip(1 - np.abs(r - 0.82) / 0.16, 0, 1) ** 2)]
    for i, c in enumerate(big):
        out[i // 2 * 256:i // 2 * 256 + 256, 512 + i % 2 * 256:768 + i % 2 * 256] = c
    px = np.full((512, 1024, 4), 255, np.uint8)
    px[..., 3] = np.round(out * 255)
    Image.fromarray(px).save("Assets/Art/shapes.png", optimize=True)


T = 64
OUT = 5.0  # width of the black outline, in pixels
INK = np.array([12, 12, 16], float)


def hexc(h):
    return np.array([int(h[i:i + 2], 16) for i in (1, 3, 5)], float)


BIOMES = [  # ground, wall, hazard, hazard light, accent
    ("#8C3F49", "#C9747B", "#5A0E1B", "#D8293F", "#E9C9B8"),  # blood crypt
    ("#57A86A", "#8A6B45", "#5E7F1E", "#B6E04A", "#2F7D46"),  # corrupted forest
    ("#5D6CAF", "#A3AEDD", "#43279A", "#A77BFF", "#CBB8FF"),  # arcane ruins
    ("#8B6B58", "#57453D", "#C0440C", "#FFC04A", "#3B302C"),  # ashlands
]


def tiles():
    """1024x768, three rows per biome. Row 1: 0-3 ground, 4-15 decoration. Row 2: walls, row 3: hazards; both by which
    sides are open (1 up, 2 right, 4 down, 8 left), so outlines only appear where a wall or pool ends."""
    sheet = np.zeros((12 * T * SS, 16 * T * SS, 4))
    u = (np.arange(T * SS) + 0.5) / SS
    X, Y = np.meshgrid(u, u)
    disc = lambda cx, cy, r: r - np.hypot(X - cx, Y - cy)
    line = lambda ax, ay, bx, by, w: w - seg(X, Y, ax, ay, bx, by)
    box = lambda x0, y0, x1, y1: np.minimum(np.minimum(X - x0, x1 - X), np.minimum(Y - y0, y1 - Y))
    for b, (ground, wall, haz, light, accent) in enumerate(BIOMES):
        rng = np.random.default_rng(50 + b)
        g, w, h, l, acc = map(hexc, (ground, wall, haz, light, accent))

        def put(row, i, parts, base=None):
            """parts: (distance inside the shape, color, outline width)."""
            c = sheet[(b * 3 + row) * T * SS:(b * 3 + row + 1) * T * SS, i * T * SS:(i + 1) * T * SS]
            if base is not None:
                c[..., :3], c[..., 3] = base, 255
            for d, color, out in parts:
                if out:
                    c[d > -out] = [*INK, 255]
                c[d > 0] = [*np.clip(color, 0, 255), 255]

        for i in range(4):  # flat ground with a few soft patches
            put(0, i, [(disc(*rng.uniform(14, 50, 2), rng.uniform(4, 13)), g * (0.965 if k % 2 else 1.035), 0) for k in range(i)], g)

        bone = hexc("#F1E6CF")
        rock = [(disc(30, 34, 15), w * 0.95, 3.5), (disc(43, 43, 8), w * 0.85, 3.5), (disc(27, 30, 6), w * 1.12, 0)]
        small = [(disc(26, 36, 8), w * 0.95, 3), (disc(40, 30, 5), w * 0.85, 3)]
        bush = [(np.maximum.reduce([disc(32 + 12 * np.cos(t), 32 + 12 * np.sin(t), 10) for t in np.arange(7) * 0.9] + [disc(32, 32, 15)]), acc, 4), (disc(28, 28, 8), np.minimum(acc * 1.18, 255), 0)]
        skull = [(np.maximum(disc(32, 28, 13), box(25, 34, 39, 46)), bone, 3.5), (disc(27, 30, 3.6), INK, 0), (disc(37, 30, 3.6), INK, 0)]
        bones = [(np.maximum.reduce([line(16, 42, 47, 24, 3), disc(14, 39, 5), disc(18, 46, 5), disc(46, 19, 5), disc(50, 26, 5)]), bone, 3)]
        grass = [(line(32 + k * 4, 46, 32 + k * 7, 27 + abs(k) * 4, 1.8), g * 0.72, 0) for k in range(-2, 3)]
        crystal = [(8 - np.abs(X - cx) - np.abs(Y - cy) * 8 / hh, c, 3) for cx, cy, hh, c in ((24, 38, 16, l * 0.8), (40, 40, 14, l * 0.9), (32, 30, 24, l))]
        crack = [(line(*p, 1.5), g * 0.72, 0) for p in ((14, 20, 28, 27), (28, 27, 33, 41), (28, 27, 46, 22), (33, 41, 50, 49))]
        dots = [(disc(*rng.uniform(10, 54, 2), rng.uniform(1.5, 3)), g * 0.8, 0) for _ in range(7)]
        flower = [(disc(32 + 8 * np.cos(t), 32 + 8 * np.sin(t), 5), l, 2.5) for t in np.arange(5) * 2 * np.pi / 5] + [(disc(32, 32, 5), bone, 0)]
        sign = [(box(22, 17, 42, 49), w, 3.5), (line(32, 24, 32, 40, 2), INK, 0), (line(27, 29, 37, 29, 2), INK, 0)]
        ring = [(2.5 - np.abs(np.hypot(X - 32, Y - 32) - 20), g * 1.16, 0), (2 - np.abs(np.hypot(X - 32, Y - 32) - 11), g * 1.16, 0)]
        for i, parts in enumerate((rock, small, bush, skull, bones, grass, crystal, crack, dots, flower, sign, ring)):
            put(0, 4 + i, parts)

        for mask in range(16):
            edge = np.full_like(X, 99.0)
            for bit, d in ((1, Y), (2, T - X), (4, T - Y), (8, X)):
                if mask & bit:
                    edge = np.minimum(edge, d)
            lit = np.where(Y < 12, 1.13, 1.0) if mask & 1 else np.ones_like(X)
            c = sheet[(b * 3 + 1) * T * SS:(b * 3 + 2) * T * SS, mask * T * SS:(mask + 1) * T * SS]
            if mask == 15:  # alone: a boulder, stump or barrel on the ground
                d = disc(32, 32, 27)
                put(1, 15, [(d, w, OUT), (disc(32, 32, 17), w * 1.12, 0), (2 - np.abs(np.hypot(X - 32, Y - 32) - 9), w * 0.85, 0)], g)
            else:
                c[..., :3], c[..., 3] = w * lit[..., None], 255
                c[(np.abs(np.hypot(X - 32, Y - 32) - 10) < 1.6) & (edge > 12)] = [*(w * 0.88), 255]
                c[edge < OUT] = [*INK, 255]
            c = sheet[(b * 3 + 2) * T * SS:(b * 3 + 3) * T * SS, mask * T * SS:(mask + 1) * T * SS]
            c[..., :3], c[..., 3] = h, 255
            c[disc(20, 24, 7) > 0] = [*(h * 0.7 + l * 0.3), 255]
            c[np.abs(np.hypot(X - 43, Y - 41) - 5) < 1.6] = [*l, 255]
            c[(edge >= OUT) & (edge < OUT + 4)] = [*l, 255]
            c[edge < OUT] = [*INK, 255]
    alpha = sheet[..., 3:] / 255
    small = (sheet[..., :3] * alpha).reshape(12 * T, SS, 16 * T, SS, 3).mean((1, 3))
    cover = alpha.reshape(12 * T, SS, 16 * T, SS, 1).mean((1, 3))
    out = np.concatenate([small / np.maximum(cover, 1e-6), cover * 255], 2)
    Image.fromarray(np.round(np.clip(out, 0, 255)).astype(np.uint8)).save("Assets/Art/tiles.png", optimize=True)


shapes()
tiles()
