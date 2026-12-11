# 產生 src/Theme 的 teacher.ico / student.ico（馬卡龍配色）。用法：python build/make_icons.py 輸出資料夾（需 Pillow）
# 每個尺寸各自以 4 倍解析度繪製再縮小，小尺寸也清楚。
import sys
from PIL import Image, ImageDraw

INK = (0x4A, 0x4A, 0x4A, 255)
WHITE = (255, 255, 255, 255)
CREAM = (0xFF, 0xF8, 0xF0, 255)
PINK = (0xF8, 0xC8, 0xDC, 255)
DEEP_PINK = (0xE0, 0x45, 0x7B, 255)
MINT = (0xBD, 0xE7, 0xD6, 255)
LAVENDER = (0x9B, 0x7F, 0xD1, 255)
PEACH = (0xFF, 0xB0, 0x8A, 255)
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def draw(kind, size):
    S = size * 4
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    small = size <= 24

    def P(*v):
        return [round(x * S) for x in v]

    def W(w):
        return max(round(w * S), 4)  # 至少約 1 像素（縮小 4 倍後）

    bg = PINK if kind == "teacher" else MINT
    d.rounded_rectangle(P(0.03, 0.03, 0.97, 0.97), radius=round(0.22 * S), fill=bg, outline=INK, width=W(0.035))

    if kind == "teacher":
        # 螢幕
        d.rounded_rectangle(P(0.14, 0.34, 0.72, 0.74), radius=round(0.06 * S), fill=WHITE, outline=INK, width=W(0.05))
        if not small:
            # 螢幕中的播放符號
            d.polygon(P(0.36, 0.44, 0.36, 0.64, 0.53, 0.54), fill=DEEP_PINK)
        # 腳座
        d.rectangle(P(0.39, 0.74, 0.47, 0.81), fill=INK)
        d.rounded_rectangle(P(0.27, 0.80, 0.59, 0.87), radius=round(0.03 * S), fill=INK)
        # 廣播波紋（右上）
        cx, cy = 0.66, 0.36
        radii = [0.12, 0.21] if small else [0.09, 0.15, 0.21]
        for r in radii:
            d.arc(P(cx - r, cy - r, cx + r, cy + r), start=270, end=360, fill=DEEP_PINK, width=W(0.055))
        d.ellipse(P(cx - 0.035, cy - 0.035, cx + 0.035, cy + 0.035), fill=DEEP_PINK)
    else:
        # 螢幕
        d.rounded_rectangle(P(0.15, 0.17, 0.85, 0.67), radius=round(0.06 * S), fill=WHITE, outline=INK, width=W(0.05))
        # 螢幕中的學生（頭與肩膀）
        d.ellipse(P(0.42, 0.25, 0.58, 0.41), fill=LAVENDER)
        d.pieslice(P(0.32, 0.44, 0.68, 0.80), start=180, end=360, fill=LAVENDER)
        # 腳座
        d.rectangle(P(0.46, 0.67, 0.54, 0.75), fill=INK)
        d.rounded_rectangle(P(0.32, 0.74, 0.68, 0.81), radius=round(0.03 * S), fill=INK)

    return im.resize((size, size), Image.LANCZOS)


def main(out_dir):
    for kind in ("teacher", "student"):
        imgs = [draw(kind, s) for s in SIZES]
        big = imgs[-1]
        big.save(f"{out_dir}/{kind}.ico", format="ICO", sizes=[(s, s) for s in SIZES], append_images=imgs[:-1])
        big.save(f"{out_dir}/{kind}-256.png")
    # 預覽：各尺寸並排（放大顯示小尺寸以便檢查）
    prev = Image.new("RGBA", (1100, 300), CREAM)
    x = 10
    for kind, y in (("teacher", 10), ("student", 155)):
        for s in [16, 24, 32, 48, 64, 128]:
            im = draw(kind, s)
            prev.alpha_composite(im, (x if kind == "teacher" else x, y))
            x += s + 20
        x = 10
    prev.save(f"{out_dir}/preview.png")
    # 放大檢查 16 px 的樣子
    z = Image.new("RGBA", (300, 150), CREAM)
    z.alpha_composite(draw("teacher", 16).resize((128, 128), Image.NEAREST), (10, 10))
    z.alpha_composite(draw("student", 16).resize((128, 128), Image.NEAREST), (160, 10))
    z.save(f"{out_dir}/preview16.png")


main(sys.argv[1])
