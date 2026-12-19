"""Makes every sound of the game from scratch (needs numpy). Run from the project folder: python tools/make_sounds.py"""
import json
import os
import wave

import numpy as np

RATE = 22050
rng = np.random.default_rng(4)


def time(seconds):
    return np.arange(int(RATE * seconds)) / RATE


def tone(t, start, end, shape="sine"):
    phase = 2 * np.pi * np.cumsum(start * (end / start) ** (t / t[-1])) / RATE
    s = np.sin(phase)
    return np.sign(s) * 0.6 if shape == "square" else 2 / np.pi * np.arcsin(s) if shape == "triangle" else s


def noise(t, smooth=1):
    n = rng.uniform(-1, 1, len(t) + smooth)
    return np.convolve(n, np.ones(smooth) / smooth, "valid")[:len(t)] * smooth ** 0.5


def fade(t, speed):
    return np.exp(-t * speed) * np.minimum(1, t * 400)


def save(name, s, loud=0.8):
    s = s * np.minimum(1, np.arange(len(s))[::-1] / 200)
    s = np.round(s / np.abs(s).max() * loud * 32767).astype("<i2")
    path = f"Assets/Audio/{name}.wav"
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(s.tobytes())
    with open(path + ".meta", "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps({"formatVersion": 1, "id": "snd-" + name, "type": "Audio"}, indent=2) + "\n")


os.makedirs("Assets/Audio", exist_ok=True)
t = time(0.14); save("shot", tone(t, 520, 120, "triangle") * fade(t, 28) + noise(t, 2) * fade(t, 60) * 0.7, 0.6)
t = time(0.22); save("magic", tone(t, 420, 980) * fade(t, 16) + tone(t, 845, 1960) * fade(t, 22) * 0.4, 0.5)
t = time(0.30); save("fire", noise(t, 9) * fade(t, 11) + tone(t, 180, 60) * fade(t, 14) * 0.7, 0.7)
t = time(0.20); save("zap", tone(t, 1500, 180, "square") * fade(t, 20) * (0.6 + 0.4 * np.sign(np.sin(t * 900))) + noise(t) * fade(t, 35) * 0.5, 0.45)
t = time(0.50); save("void", tone(t, 70, 210) * fade(t, 6) + noise(t, 24) * fade(t, 8) * 0.6, 0.8)
t = time(0.08); save("hit", noise(t, 5) * fade(t, 55) + tone(t, 210, 90) * fade(t, 45), 0.6)
t = time(0.18); save("die", noise(t, 12) * fade(t, 22) + tone(t, 260, 55, "triangle") * fade(t, 20), 0.7)
t = time(0.55); save("explode", noise(t, 22) * fade(t, 8) + tone(t, 110, 32) * fade(t, 7), 0.9)
t = time(0.22); save("hurt", tone(t, 240, 90, "square") * fade(t, 16) * 0.5 + noise(t, 6) * fade(t, 24), 0.75)
t = time(0.20); save("dash", noise(t, 7) * np.sin(np.pi * t / t[-1]) ** 2, 0.5)
t = time(0.60); save("level", sum(tone(t, f, f) * fade(np.maximum(t - i * 0.08, 0), 7) * (t >= i * 0.08) for i, f in enumerate((523, 659, 784, 1047))), 0.6)
t = time(0.12); save("pick", tone(t, 620, 930) * fade(t, 24), 0.5)
t = time(0.07); save("orb", tone(t, 1050, 1500) * fade(t, 45), 0.4)
t = time(1.10); save("boss", tone(t, 62, 44, "triangle") * fade(t, 2.4) + tone(t, 93, 66, "square") * fade(t, 3.2) * 0.35 + noise(t, 40) * fade(t, 4) * 0.4, 0.9)
