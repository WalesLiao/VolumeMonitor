# -*- coding: utf-8 -*-
"""绘制应用图标：深色圆角底 + 青→橙渐变的声波。

生成：
    assets/icon.ico         多尺寸图标（16/24/32/48/64/128/256）
    assets/icon.png         512px 预览
    assets/icon-256.png     256px 预览
    assets/icon-small.png   64px 预览（检查小尺寸可辨识度）
    assets/icon-preview.png 多种尺寸并排对比图

配色与程序界面一致（theme.py 的 ENERGY_STOPS）。
"""

from __future__ import annotations

import math
import os

from PIL import Image, ImageChops, ImageDraw, ImageFilter

OUT_DIR = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "assets")
SUPER = 4                       # 超采样倍数，边缘更平滑
BASE = 512                      # 逻辑画布尺寸
S = BASE * SUPER

BG_TOP = (13, 22, 40)
BG_BOTTOM = (4, 7, 14)
GRID_COL = (24, 36, 58)

# 与 theme.ENERGY_STOPS 对应：青 → 绿 → 琥珀 → 橙 → 红
STOPS = (
    (0.00, (60, 198, 245)),
    (0.32, (46, 230, 168)),
    (0.58, (247, 201, 72)),
    (0.82, (251, 146, 60)),
    (1.00, (255, 92, 138)),
)


def lerp(c1, c2, t):
    return tuple(round(a + (b - a) * t) for a, b in zip(c1, c2))


def gradient_color(t: float):
    t = max(0.0, min(1.0, t))
    for i in range(len(STOPS) - 1):
        t0, c0 = STOPS[i]
        t1, c1 = STOPS[i + 1]
        if t <= t1:
            k = 0.0 if t1 <= t0 else (t - t0) / (t1 - t0)
            return lerp(c0, c1, k)
    return STOPS[-1][1]


def rounded_mask(size: int, radius: float) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, size - 1, size - 1),
                                           radius=radius, fill=255)
    return mask


def vertical_gradient(size: int, top, bottom) -> Image.Image:
    strip = Image.new("RGB", (1, size))
    px = strip.load()
    for y in range(size):
        px[0, y] = lerp(top, bottom, y / max(1, size - 1))
    return strip.resize((size, size), Image.NEAREST)


def horizontal_gradient(width: int, height: int) -> Image.Image:
    strip = Image.new("RGB", (width, 1))
    px = strip.load()
    for x in range(width):
        px[x, 0] = gradient_color(x / max(1, width - 1))
    return strip.resize((width, height), Image.NEAREST)


def wave_points(width: float, height: float, phase: float):
    """带包络的合成声波折线（与界面 wave_view 的波形同源）。"""
    pts = []
    n = 400
    for i in range(n):
        u = i / (n - 1)
        env = math.sin(math.pi * u) ** 0.62
        v = (0.60 * math.sin(u * 2.60 * math.pi + phase)
             + 0.26 * math.sin(u * 4.90 * math.pi - phase * 1.25 + 0.6)
             + 0.11 * math.sin(u * 8.10 * math.pi + phase * 2.1))
        pts.append((i / (n - 1) * width, height / 2 + height * env * v))
    return pts


def colorize(mask: Image.Image, color_img: Image.Image) -> Image.Image:
    """用灰度蒙版给横向渐变图着色，得到带 alpha 的彩色图。"""
    out = color_img.convert("RGBA").copy()
    out.putalpha(mask)
    return out


def draw_icon() -> Image.Image:
    # ---- 背景 ----
    canvas = Image.new("RGB", (S, S), BG_BOTTOM)
    mask = rounded_mask(S, S * 0.235)
    canvas.paste(vertical_gradient(S, BG_TOP, BG_BOTTOM), (0, 0), mask)

    # 网格
    grid = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grid)
    step = S // 7
    for i in range(1, 7):
        gd.line((i * step, 0, i * step, S), fill=GRID_COL + (120,), width=SUPER)
        gd.line((0, i * step, S, i * step), fill=GRID_COL + (120,), width=SUPER)
    canvas.paste(grid, (0, 0), grid)

    # ---- 中央柔光 ----
    glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    gld = ImageDraw.Draw(glow)
    cx, cy = S / 2, S * 0.47
    gr = S * 0.34
    for i in range(14, 0, -1):
        k = i / 14
        r = gr * k
        alpha = int(38 * (1 - k) ** 1.2 + 4)
        gld.ellipse((cx - r, cy - r * 0.70, cx + r, cy + r * 0.70),
                    fill=gradient_color(0.40) + (alpha,))
    glow = glow.filter(ImageFilter.GaussianBlur(S * 0.03))
    canvas.paste(glow, (0, 0), glow)

    # ---- 声波：先画到蒙版，再整体着色（避免逐段着色产生接缝）----
    w = S * 0.74
    h = S * 0.42
    x0 = (S - w) / 2
    y0 = S * 0.47
    pts = [(x0 + px, y0 + (py - h / 2)) for px, py in wave_points(w, h, 1.05)]

    core_w = int(S * 0.030)
    wave_mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(wave_mask).line(pts, fill=255, width=core_w, joint="curve")
    # 两端圆头
    for x, y in (pts[0], pts[-1]):
        rr = core_w / 2
        ImageDraw.Draw(wave_mask).ellipse((x - rr, y - rr, x + rr, y + rr), fill=255)

    colored = colorize(wave_mask, horizontal_gradient(S, S))

    # 柔光层：模糊后叠加
    for blur_ratio, alpha in ((0.055, 0.55), (0.028, 0.75), (0.012, 0.9)):
        layer = colored.copy()
        if alpha < 1.0:
            layer.putalpha(layer.split()[3].point(lambda v, a=alpha: int(v * a)))
        layer = layer.filter(ImageFilter.GaussianBlur(S * blur_ratio))
        canvas.paste(layer, (0, 0), layer)
    canvas.paste(colored, (0, 0), colored)

    # 波形中间的一层高光，让线条更像霓虹灯管（用模糊代替腐蚀，避免出现虚线感）
    hi_mask = wave_mask.filter(ImageFilter.GaussianBlur(core_w * 0.22))
    hi_mask = hi_mask.point(lambda v: int(max(0, v - 70) * 1.6))
    hi = Image.new("RGBA", (S, S), (255, 255, 255, 0))
    hi.putalpha(hi_mask.point(lambda v: int(v * 0.34)))
    canvas.paste(hi, (0, 0), hi)

    # ---- 两端亮点 ----
    dot = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    dd = ImageDraw.Draw(dot)
    for x, y in (pts[0], pts[-1]):
        r = S * 0.022
        dd.ellipse((x - r * 2.6, y - r * 2.6, x + r * 2.6, y + r * 2.6),
                   outline=(255, 255, 255, 70), width=max(2, SUPER * 2))
        dd.ellipse((x - r, y - r, x + r, y + r), fill=(255, 255, 255, 240))
    canvas.paste(dot, (0, 0), dot)

    # ---- 底部三条递增刻度（暗示“越大越好”）----
    bar = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    bd = ImageDraw.Draw(bar)
    bw = S * 0.028
    gap = S * 0.016
    heights = (0.026, 0.044, 0.064)
    total = bw * len(heights) + gap * (len(heights) - 1)
    bx = (S - total) / 2
    base_y = S * 0.795
    for i, hh in enumerate(heights):
        x = bx + i * (bw + gap)
        col = gradient_color(0.30 + i * 0.26)
        bd.rounded_rectangle((x, base_y - S * hh, x + bw, base_y),
                             radius=bw / 2, fill=col + (240,))
    canvas.paste(bar, (0, 0), bar)

    # ---- 顶部玻璃高光 ----
    sheen = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(sheen).polygon(
        [(0, 0), (S, 0), (S, int(S * 0.26)), (0, int(S * 0.42))],
        fill=(255, 255, 255, 12))
    sheen = sheen.filter(ImageFilter.GaussianBlur(S * 0.025))
    sheen.putalpha(ImageChops.multiply(sheen.split()[3], mask))
    canvas.paste(sheen, (0, 0), sheen)

    # 圆角外透明
    out = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    out.paste(canvas, (0, 0), mask)
    return out.resize((BASE, BASE), Image.LANCZOS)


def make_preview(icon: Image.Image) -> None:
    """多尺寸并排预览，方便检查小图标是否可辨识。"""
    sizes = (256, 128, 64, 48, 32, 24, 16)
    pad = 20
    width = sum(sizes) + pad * (len(sizes) + 1)
    height = max(sizes) + pad * 2
    sheet = Image.new("RGB", (width, height), (18, 18, 22))
    d = ImageDraw.Draw(sheet)
    x = pad
    for s in sizes:
        small = icon.resize((s, s), Image.LANCZOS)
        y = (height - s) // 2
        sheet.paste(small, (x, y), small)
        d.text((x, height - 14), str(s), fill=(150, 150, 160))
        x += s + pad
    sheet.save(os.path.join(OUT_DIR, "icon-preview.png"))
    print("wrote", os.path.join(OUT_DIR, "icon-preview.png"))


def main() -> None:
    os.makedirs(OUT_DIR, exist_ok=True)
    icon = draw_icon()
    sizes = (16, 24, 32, 48, 64, 128, 256)

    ico = os.path.join(OUT_DIR, "icon.ico")
    icon.save(ico, format="ICO", sizes=[(s, s) for s in sizes])
    icon.save(os.path.join(OUT_DIR, "icon.png"))
    icon.resize((256, 256), Image.LANCZOS).save(os.path.join(OUT_DIR, "icon-256.png"))
    icon.resize((64, 64), Image.LANCZOS).save(os.path.join(OUT_DIR, "icon-small.png"))
    icon.resize((32, 32), Image.LANCZOS).save(os.path.join(OUT_DIR, "png-32.png"))
    make_preview(icon)
    print("wrote", ico, "sizes", sizes)


if __name__ == "__main__":
    main()
