"""DeskSlate・CamPane のアイコンを作る(TabSpan と同じ夜の青緑)。Pillow だけで描く。

  python tools/make_icons.py            (リポジトリの直下の名前から DeskSlate か CamPane を決める)

出力(上書き): art/icon-1024.png、art/glyph-1024.png、pc/src/<名前>.App/Assets/<名前>.ico・splash.png・splash-card.png、
  android/app/src/main/res/mipmap-*/ic_launcher.png、android/app/src/main/res/drawable-nodpi/splash_logo.png
"""
import pathlib
import sys
from PIL import Image, ImageDraw, ImageFont

ROOT = pathlib.Path(__file__).resolve().parent.parent
S = 4  # 4 倍で描いて縮める
N = 1024 * S

BG_TOP = (0x15, 0x22, 0x2E)
BG_BOTTOM = (0x0B, 0x12, 0x1A)
TEAL = (0x2E, 0xC4, 0xB6)
TEAL_DEEP = (0x14, 0x3A, 0x40)
TEAL_MID = (0x1F, 0x7A, 0x74)
INK = (0xE6, 0xED, 0xF3)
SURFACE = (0x18, 0x22, 0x2E)
BG = (0x0F, 0x17, 0x20)
LINE = (0x2A, 0x37, 0x46)


def s(v):
    return int(v * S)


def box(x0, y0, x1, y1):
    return (s(x0), s(y0), s(x1), s(y1))


def glyph_deskslate(d):
    # 横向きの端末(白の枠)に、3x2 のボタン。1 つだけ青緑で塗る
    d.rounded_rectangle(box(132, 250, 892, 774), radius=s(64), fill=TEAL_DEEP + (255,), outline=INK + (255,), width=s(40))
    cols, rows = 3, 2
    x0, y0, x1, y1 = 222, 340, 802, 684
    gap = 40
    bw = (x1 - x0 - gap * (cols - 1)) / cols
    bh = (y1 - y0 - gap * (rows - 1)) / rows
    for r in range(rows):
        for c in range(cols):
            bx = x0 + c * (bw + gap)
            by = y0 + r * (bh + gap)
            if (r, c) == (0, 0):
                d.rounded_rectangle(box(bx, by, bx + bw, by + bh), radius=s(28), fill=TEAL + (255,))
            else:
                d.rounded_rectangle(box(bx, by, bx + bw, by + bh), radius=s(28), outline=TEAL + (255,), width=s(22))


def glyph_campane(d):
    # PC のウィンドウ(青緑の枠と題の帯)の中に、カメラのレンズ
    d.rounded_rectangle(box(112, 212, 912, 812), radius=s(60), fill=TEAL_DEEP + (255,), outline=TEAL + (255,), width=s(40))
    d.line([(s(132), s(332)), (s(892), s(332))], fill=TEAL + (255,), width=s(28))
    cx, cy, r = 512, 578, 176
    d.ellipse(box(cx - r, cy - r, cx + r, cy + r), fill=TEAL_MID + (255,), outline=INK + (255,), width=s(40))
    r2 = 72
    d.ellipse(box(cx - r2, cy - r2, cx + r2, cy + r2), fill=BG_BOTTOM + (255,))
    d.ellipse(box(cx - r2 + 22, cy - r2 + 18, cx - r2 + 58, cy - r2 + 54), fill=INK + (200,))


def background():
    img = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    grad = Image.new("RGBA", (N, N))
    gd = ImageDraw.Draw(grad)
    for y in range(N):
        t = y / (N - 1)
        c = tuple(int(BG_TOP[i] * (1 - t) + BG_BOTTOM[i] * t) for i in range(3))
        gd.line((0, y, N, y), fill=c + (255,))
    mask = Image.new("L", (N, N), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, N - 1, N - 1), radius=s(224), fill=255)
    img.paste(grad, (0, 0), mask)
    return img


def splash_card(glyph_img, name):
    """PC の起動画面: 角丸の暗いカードに絵と名前。角の外は透明。"""
    k = 2
    w, h = 560 * k, 340 * k
    card = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    grad = Image.new("RGBA", (w, h))
    gd = ImageDraw.Draw(grad)
    for y in range(h):
        t = y / (h - 1)
        c = tuple(int(SURFACE[i] * (1 - t) + BG[i] * t) for i in range(3))
        gd.line((0, y, w, y), fill=c + (255,))
    mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, w - 1, h - 1), radius=24 * k, fill=255)
    card.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(card)
    d.rounded_rectangle((0, 0, w - 1, h - 1), radius=24 * k, outline=LINE + (255,), width=2 * k)
    art = glyph_img.crop(glyph_img.getbbox())
    gh = 150 * k
    art = art.resize((int(art.width * gh / art.height), gh), Image.LANCZOS)
    card.alpha_composite(art, ((w - art.width) // 2, 52 * k))
    title = ImageFont.truetype(str(pathlib.Path("C:/Windows/Fonts") / "segoeuib.ttf"), 40 * k)
    d.text((w // 2, 252 * k), name, font=title, fill=INK + (255,), anchor="mm")
    d.rounded_rectangle((w // 2 - 20 * k, 290 * k, w // 2 + 20 * k, 293 * k), radius=2 * k, fill=TEAL + (255,))
    return card.resize((560, 340), Image.LANCZOS)


def main():
    root = pathlib.Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else ROOT
    name = "DeskSlate" if "desk" in root.name else "CamPane"
    g = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    (glyph_deskslate if name == "DeskSlate" else glyph_campane)(ImageDraw.Draw(g))
    icon = Image.alpha_composite(background(), g).resize((1024, 1024), Image.LANCZOS)
    glyph_img = g.resize((1024, 1024), Image.LANCZOS)
    app = f"pc/src/{name}.App/Assets"
    out = {
        "art/icon-1024.png": icon,
        "art/glyph-1024.png": glyph_img,
        f"{app}/splash.png": glyph_img.resize((512, 512), Image.LANCZOS),
        f"{app}/splash-card.png": splash_card(glyph_img, name),
        "android/app/src/main/res/drawable-nodpi/splash_logo.png": glyph_img.resize((384, 384), Image.LANCZOS),
    }
    for dpi, px in (("mdpi", 48), ("hdpi", 72), ("xhdpi", 96), ("xxhdpi", 144), ("xxxhdpi", 192)):
        out[f"android/app/src/main/res/mipmap-{dpi}/ic_launcher.png"] = icon.resize((px, px), Image.LANCZOS)
    for rel, im in out.items():
        p = root / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        im.save(p)
        print("書いた:", rel)
    ico = root / app / f"{name}.ico"
    icon.save(ico, sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (256, 256)])
    print("書いた:", ico.relative_to(root))


if __name__ == "__main__":
    main()
