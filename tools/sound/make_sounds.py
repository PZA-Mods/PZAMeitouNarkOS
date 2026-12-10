# PZA's NarkOS: make the terminal's sounds by synthesis (no recordings, no samples: PZA's own, GPLv3 or later like the mod).
# Run: python tools/sound/make_sounds.py   (needs numpy). Writes 16-bit PCM mono 44.1 kHz .wav files into mod/sounds/ (Meitou's loose-sound
# format: ModContext.PostInterfaceSound with a .wav under the mod's folder). Deterministic: a fixed seed, so the files are the same every run.
import os
import wave

import numpy as np

RATE = 44100
OUT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "mod", "sounds")
rng = np.random.default_rng(1032)


def t(seconds):
    return np.arange(int(seconds * RATE)) / RATE


def env(n, attack, release):
    e = np.ones(n)
    a, r = int(attack * RATE), int(release * RATE)
    if a > 0:
        e[:a] = np.linspace(0, 1, a)
    if r > 0:
        e[-r:] *= np.linspace(1, 0, r)
    return e


def lowpass(x, cutoff):
    a = np.exp(-2 * np.pi * cutoff / RATE)
    y = np.empty_like(x)
    acc = 0.0
    for i, v in enumerate(x):
        acc = (1 - a) * v + a * acc
        y[i] = acc
    return y


# the whole set's level (user 2026-12-05: "NarkOS is VERY loud on bootup"): a quarter, about -12 dB, under the game's own interface sounds
GAIN = 0.25


def write(name, x, peak=0.8):
    x = np.asarray(x, dtype=np.float64)
    m = np.max(np.abs(x)) or 1.0
    x = np.clip(x / m * peak * GAIN, -1, 1)
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, name)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes((x * 32767).astype("<i2").tobytes())
    print(f"{path}: {len(x) / RATE:.2f} s")


# power: the relay's clack and the tube's degauss thump (a low falling sine with a buzz on top)
tt = t(0.9)
clack = rng.standard_normal(len(tt)) * np.exp(-tt * 140)
thump = np.sin(2 * np.pi * (70 - 40 * tt) * tt) * np.exp(-tt * 5)
buzz = np.sign(np.sin(2 * np.pi * 50 * tt)) * 0.25 * np.exp(-tt * 3) * (tt > 0.05)
write("power.wav", lowpass(clack * 0.6 + thump + lowpass(buzz, 900), 4000))

# hum: the flyback whine rising in, a 60 Hz hum under it, settling (3.5 s)
tt = t(3.5)
whine_f = 15000 - 3000 * np.exp(-tt * 3)
whine = np.sin(2 * np.pi * np.cumsum(whine_f) / RATE) * 0.05
hum = (np.sin(2 * np.pi * 60 * tt) + 0.4 * np.sin(2 * np.pi * 120 * tt) + 0.15 * np.sin(2 * np.pi * 180 * tt)) * 0.35
hiss = lowpass(rng.standard_normal(len(tt)), 3000) * 0.04
write("hum.wav", (hum + whine + hiss) * env(len(tt), 0.4, 1.4), 0.5)

# beep: the POST's single beep, a square wave softened
tt = t(0.22)
beep = np.sign(np.sin(2 * np.pi * 880 * tt)) * env(len(tt), 0.004, 0.03)
write("beep.wav", lowpass(beep, 3500), 0.45)

# key: a mechanical key, a short click and the case's knock
tt = t(0.06)
click = rng.standard_normal(len(tt)) * np.exp(-tt * 400)
knock = np.sin(2 * np.pi * 180 * tt) * np.exp(-tt * 90) * 0.6
write("key.wav", lowpass(click, 6000) + knock, 0.5)

# enter: a heavier key
tt = t(0.09)
click = rng.standard_normal(len(tt)) * np.exp(-tt * 260)
knock = np.sin(2 * np.pi * 120 * tt) * np.exp(-tt * 55)
write("enter.wav", lowpass(click, 4500) + knock, 0.6)

# off: the picture collapsing, a falling whine and a soft pop
tt = t(0.6)
fall = np.sin(2 * np.pi * np.cumsum(9000 * np.exp(-tt * 6) + 200) / RATE) * np.exp(-tt * 5) * 0.3
pop = np.sin(2 * np.pi * 90 * tt) * np.exp(-((tt - 0.42) ** 2) / 0.0008) * 0.8
write("off.wav", fall + pop, 0.5)
