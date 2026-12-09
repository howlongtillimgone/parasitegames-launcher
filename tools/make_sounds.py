"""The launcher's UI sounds, synthesized here (nothing licensed): a soft tick on hover, a muffled thock on click, a breath of
air between pages, a low bell when something's done, and a dull dissonant hit when something went wrong. Quiet by design:
they sit under the music. Also copies the two games' own music in. Run again after changing anything:
    python tools/make_sounds.py"""
import shutil
import wave
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
OUT = HERE.parent / "src" / "Audio"
OUT.mkdir(parents=True, exist_ok=True)
RATE = 44100
rng = np.random.default_rng(7)


def t(seconds):
    return np.arange(int(RATE * seconds)) / RATE


def env(n, attack, decay_rate):
    a = max(1, int(RATE * attack))
    e = np.exp(-np.arange(n) / RATE * decay_rate)
    e[:a] *= np.linspace(0, 1, a)
    return e


def lowpass(x, cutoff):
    alpha = 1 / (1 + 1 / (2 * np.pi * cutoff / RATE))
    y = np.zeros_like(x)
    for i in range(1, len(x)):
        y[i] = y[i - 1] + alpha * (x[i] - y[i - 1])
    return y


def save(name, x, gain_db):
    x = x / (np.max(np.abs(x)) + 1e-9) * 10 ** (gain_db / 20)
    fade = min(len(x), int(RATE * 0.01))
    x[-fade:] *= np.linspace(1, 0, fade)
    data = (np.clip(x, -1, 1) * 32767).astype(np.int16)
    with wave.open(str(OUT / name), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(data.tobytes())
    print(f"{name:18} {len(x) / RATE * 1000:5.0f} ms  peak {gain_db} dBFS")


# hover: a tiny, soft high tick
x = t(0.045)
tick = np.sin(2 * np.pi * 2900 * x) * env(len(x), 0.001, 160) + 0.3 * lowpass(rng.normal(0, 1, len(x)), 5000) * env(len(x), 0.0005, 400)
save("ui_hover.wav", tick, -30)

# click: a muffled thock (wood, through cloth)
x = t(0.12)
thock = np.sin(2 * np.pi * (170 + 90 * np.exp(-x * 60)) * x) * env(len(x), 0.002, 38) + 0.4 * lowpass(rng.normal(0, 1, len(x)), 1800) * env(len(x), 0.001, 90)
save("ui_click.wav", thock, -18)

# page: a breath of air, rising and falling
x = t(0.42)
air = lowpass(rng.normal(0, 1, len(x)), 900) * np.sin(np.pi * x / x[-1]) ** 2
save("ui_page.wav", air, -26)

# done: a low, soft bell (two partials)
x = t(1.4)
bell = (np.sin(2 * np.pi * 330 * x) + 0.5 * np.sin(2 * np.pi * 495 * x) + 0.25 * np.sin(2 * np.pi * 990 * x)) * env(len(x), 0.004, 3.2)
save("ui_done.wav", bell, -16)

# wrong: a dull dissonant hit (a minor second, low)
x = t(1.1)
hit = (np.sin(2 * np.pi * 98 * x) + np.sin(2 * np.pi * 104 * x) + 0.4 * lowpass(rng.normal(0, 1, len(x)), 400)) * env(len(x), 0.003, 4.5)
save("ui_wrong.wav", hit, -15)

# the games' own music (the studio's: Blackthorn's title theme, RNG Quest's lobby)
shutil.copy2(HERE.parents[1] / "BlackthornUnity" / "Assets" / "Resources" / "Music" / "cue_menu_theme.mp3", OUT / "music_blackthorn.mp3")
shutil.copy2(Path.home() / "Desktop" / "RNG Quest" / "audio" / "music" / "LobbyDay.mp3", OUT / "music_rngquest.mp3")
for p in sorted(OUT.glob("music_*.mp3")):
    print(f"{p.name:22} {p.stat().st_size // 1024} KB")
