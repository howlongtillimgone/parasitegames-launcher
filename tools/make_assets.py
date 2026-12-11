"""Makes the launcher's pictures and fonts (src/Assets, src/Fonts) from the studio's own art. Run again after the art changes:
    python tools/make_assets.py
The Roblox games' icons and pictures come from Roblox's API at run time; these are only the fallbacks (and the PC game's)."""
import random
import shutil
from pathlib import Path

from PIL import Image, ImageChops, ImageFilter, ImageFont

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]                         # Desktop\New folder
SRC = HERE.parent / "src"
ASSETS, FONTS = SRC / "Assets", SRC / "Fonts"
BOT = ROOT / "BlackthornUnity" / "Tools" / "discord" / "bot"
THUMBS = ROOT / "HollowVeil" / "art" / "thumbnails"

ASSETS.mkdir(parents=True, exist_ok=True)
FONTS.mkdir(parents=True, exist_ok=True)


def hero(src, out, crop_x=0.5, width=1600):
    im = Image.open(src).convert("RGB")
    w, h = im.size
    target = 16 / 9
    if w / h > target:   # crop to 16:9 around crop_x
        nw = int(h * target)
        x = int((w - nw) * crop_x)
        im = im.crop((x, 0, x + nw, h))
    im = im.resize((width, width * 9 // 16), Image.LANCZOS)
    im.save(ASSETS / out, quality=86, optimize=True, progressive=True)


def square(src, out, size=160, pad=0.0):
    im = Image.open(src).convert("RGBA")
    w, h = im.size
    s = min(w, h)
    im = im.crop(((w - s) // 2, (h - s) // 2, (w + s) // 2, (h + s) // 2))
    if pad:
        p = int(s * pad)
        im = im.crop((p, p, s - p, s - p))
    im.resize((size, size), Image.LANCZOS).save(ASSETS / out, optimize=True)


# the studio's emblem: the sidebar mark and the program's icon
emblem = BOT / "branding" / "out" / "icon_tight.png"
square(emblem, "emblem.png", 128, pad=0.1)
ico = Image.open(emblem).convert("RGBA")
ico.save(ASSETS / "app.ico", sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
square(emblem, "icon_default.png", 128, pad=0.04)

# heroes (the big picture behind each game). 1.8: Blackthorn's key art, the same as the website's heroes (the loading
# screen's 2560 x 1440 pictures: the hospital's front for the PC and Xbox builds, the gate for every page without a game),
# kept at 2400 wide so they stay sharp on a big screen.
LOADING = ROOT / "BlackthornUnity" / "Assets" / "Resources" / "Loading"
hero(LOADING / "chapter1_2.png", "hero_blackthorn-pc.jpg", 0.5, 2400)
hero(THUMBS / "thumb2_eastwing.png", "hero_blackthorn-roblox.jpg", 0.5)
hero(LOADING / "chapter1_1.png", "hero_default.jpg", 0.5, 2400)
hero(BOT / "branding" / "out" / "banner.png", "hero_rngquest.jpg", 0.5)

# 1.8: Blackthorn's showcase tabs (features, chapters) and the coming-soon cards: the website's own pictures, small
SHOW = ["bt_note", "bt_dorm", "bt_records", "bt_east_wing", "bt_stair_torch", "bt_reception", "bt_lobby", "bt_stair_lights", "bt_plant",
        "bt_gatehouse", "bt_ch2a", "bt_ch3a", "bt_lower", "rq_monsters", "pg_pill"]
for name in SHOW:
    im = Image.open(BOT / "site" / "assets" / "pf" / f"{name}.jpg").convert("RGB")
    im = im.resize((560, round(im.height * 560 / im.width)), Image.LANCZOS)
    im.save(ASSETS / f"show_{name}.jpg", quality=84, optimize=True, progressive=True)

# library icons
square(THUMBS / "icon_512.png", "icon_blackthorn-pc.png", 128)
square(THUMBS / "icon_512.png", "icon_blackthorn-roblox.png", 128)
square(BOT / "branding" / "expressions" / "stickers" / "rng_quest.png", "icon_rngquest.png", 128)

# (1.8: no film grain any more: the website's calmer look)

# ---- the cinematic layers (1.1): smoke, veins, a big emblem for the start-up reveal ----------------------------------
def value_noise(w, h, octaves, seed):
    """Soft fractal noise in 0..1 (bicubic-upscaled random grids, summed)."""
    rnd = random.Random(seed)
    acc = [0.0] * (w * h)
    amp, total = 1.0, 0.0
    for o in range(octaves):
        cw, chh = max(2, w // (2 ** (octaves - o + 1))), max(2, h // (2 ** (octaves - o + 1)))
        small = Image.new("L", (cw, chh))
        small.putdata([rnd.randint(0, 255) for _ in range(cw * chh)])
        layer = list(small.resize((w, h), Image.BICUBIC).get_flattened_data())
        acc = [a + amp * b / 255.0 for a, b in zip(acc, layer)]
        total += amp
        amp *= 0.5
    lo, hi = min(acc), max(acc)
    return [(v - lo) / (hi - lo) for v in acc]


def tileable_x(img):
    """Cross-fades the right edge into the left so the layer can scroll forever."""
    w, h = img.size
    band = w // 6
    out = img.copy()
    left = img.crop((0, 0, band, h))
    right = img.crop((w - band, 0, w, h))
    ramp = Image.linear_gradient("L").rotate(90, expand=True).resize((band, h)).transpose(Image.FLIP_LEFT_RIGHT)
    out.paste(Image.composite(left, right, ramp), (w - band, 0))
    return out


def smoke(name, w, h, seed, threshold, strength):
    n = value_noise(w, h, 5, seed)
    a = Image.new("L", (w, h))
    a.putdata([int(255 * strength * min(1.0, max(0.0, (v - threshold) / (1 - threshold))) ** 0.8) for v in n])
    a = a.filter(ImageFilter.GaussianBlur(10))
    fade = Image.linear_gradient("L").resize((w, h)).point(lambda v: min(255, int(v * 1.5)))   # hangs low, thins out upwards
    a = Image.composite(a, Image.new("L", (w, h), 0), fade)
    a = tileable_x(a)
    Image.merge("RGBA", (Image.new("L", (w, h), 222), Image.new("L", (w, h), 214), Image.new("L", (w, h), 208), a)).save(ASSETS / name, optimize=True)


smoke("smoke_back.png", 1280, 520, 11, 0.30, 0.85)
smoke("smoke_front.png", 1280, 520, 29, 0.42, 0.75)


def veins(name, w, h, origins, seed):
    import math
    from PIL import ImageDraw
    rnd = random.Random(seed)
    lines = Image.new("L", (w, h), 0)
    d = ImageDraw.Draw(lines)

    def grow(x, y, ang, steps, width, depth):
        base = ang
        for _ in range(int(steps)):
            ang += rnd.uniform(-0.32, 0.32) + (base - ang) * 0.12   # wanders, but keeps its heading
            nx, ny = x + math.cos(ang) * 7, y + math.sin(ang) * 7
            d.line((x, y, nx, ny), fill=255, width=max(1, round(width)))
            x, y = nx, ny
            width = max(0.8, width * 0.982)
            if depth < 5 and rnd.random() < 0.11:
                grow(x, y, ang + rnd.choice((-1, 1)) * rnd.uniform(0.45, 1.0), steps * rnd.uniform(0.3, 0.55), width * 0.72, depth + 1)
            if not (-30 < x < w + 30 and -30 < y < h + 30):
                return

    for (x, y, ang, steps, width) in origins:
        grow(x, y, ang, steps, width, 0)
    core = lines.filter(ImageFilter.GaussianBlur(0.7))
    glow = lines.filter(ImageFilter.GaussianBlur(9)).point(lambda v: min(255, v * 3))
    a = ImageChops.lighter(core, glow.point(lambda v: v * 0.55))
    r = Image.new("L", (w, h), 205)
    g2 = core.point(lambda v: 22 + v // 5)
    b = core.point(lambda v: 20 + v // 6)
    Image.merge("RGBA", (r, g2, b, a)).save(ASSETS / name, optimize=True)


veins("veins_left.png", 900, 900, [(-10, 720, -0.30, 110, 7), (-10, 380, 0.20, 80, 5), (140, 910, -1.25, 70, 5)], 5)
veins("veins_right.png", 900, 900, [(910, 150, 3.35, 105, 6.5), (910, 560, 2.95, 75, 5), (690, -10, 1.95, 60, 4.5)], 17)
big = Image.open(emblem).convert("RGBA")
s = min(big.size)
big = big.crop(((big.width - s) // 2, (big.height - s) // 2, (big.width + s) // 2, (big.height + s) // 2)).resize((512, 512), Image.LANCZOS)
big.save(ASSETS / "emblem_large.png", optimize=True)

# The Blackthorn PC test build's gallery: Unity screenshots, for the private repo's media/ folder (tools/media/...)
shots = ROOT / "BlackthornUnity" / "Screenshots"
gal = HERE / "media" / "blackthorn-pc"
gal.mkdir(parents=True, exist_ok=True)
for i, p in enumerate(sorted(shots.glob("*.png")), 1):
    out = gal / f"{i:02}_{p.stem.split('_', 1)[-1]}.jpg"
    im = Image.open(p).convert("RGB")
    im.thumbnail((1600, 900), Image.LANCZOS)
    im.save(out, quality=86, optimize=True, progressive=True)
print("gallery:", ", ".join(x.name for x in sorted(gal.iterdir())))

# fonts (Oswald and Special Elite, both under the SIL Open Font License)
for f in ("Oswald-Regular.ttf", "Oswald-Bold.ttf", "SpecialElite-Regular.ttf"):
    shutil.copy2(BOT / "assets" / f, FONTS / f)
    print(f, "->", ImageFont.truetype(str(FONTS / f), 12).getname())
for p in sorted(ASSETS.iterdir()):
    print(f"{p.name:32} {p.stat().st_size // 1024:6} KB")
