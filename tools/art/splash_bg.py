"""Gera o fundo da splash (src/ModStudio.App/Assets/splash-fundo.jpg).

Diagrama de rede industrial em traço fino (CLPs, switch, IHM, válvula, barramento com
pacotes e trilhas de circuito) sobre grafite escuro com grade, nas cores da marca.
O lado esquerdo fica livre para o nome do produto. Determinístico.

    python3 tools/art/splash_bg.py
"""
import math
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

W, H = 1440, 820          # 2x da janela (720 x 410)
S = 2                     # superamostragem
OUT = Path(__file__).resolve().parents[2] / "src/ModStudio.App/Assets/splash-fundo.jpg"

LINE = (125, 152, 166)    # traço dos equipamentos e trilhas
TEAL = (88, 196, 214)     # trechos "ativos"
ORANGE = (245, 130, 31)
GRAY_SQ = (92, 104, 114)

def radial(center, radius, color, alpha):
    w, h = W // 4, H // 4
    yy, xx = np.mgrid[0:h, 0:w]
    dist = np.hypot(xx - center[0] / 4, yy - center[1] / 4) / (radius / 4)
    a = (255 * alpha * np.clip(1 - dist, 0, 1) ** 2).astype(np.uint8)
    layer = Image.new("RGBA", (w, h), color + (0,))
    layer.putalpha(Image.fromarray(a))
    return layer.resize((W, H), Image.BILINEAR)

# 1. Base grafite com leve degradê e brilhos.
yy, xx = np.mgrid[0:H, 0:W]
t = (xx / W) * 0.5 + (yy / H) * 0.5
base = np.stack([24 + 8 * t, 30 + 10 * t, 36 + 12 * t], axis=-1).astype(np.uint8)
img = Image.fromarray(base).convert("RGBA")
img.alpha_composite(radial((W * 0.35, H * 0.48), 700, (52, 64, 74), 0.35))
img.alpha_composite(radial((W * 0.80, H * 0.55), 760, (40, 110, 130), 0.14))

lines = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
d = ImageDraw.Draw(lines)
glow = Image.new("RGBA", (W, H), (0, 0, 0, 0))
g = ImageDraw.Draw(glow)

def P(x, y): return (x * S, y * S)
def col(c, a): return c + (int(a),)

# 2. Grade: fraca em tudo, mais visível à direita.
step = 32
for x in range(0, W + 1, step):
    a = 10 + 22 * max(0.0, (x - 700) / 740)
    d.line([P(x, 0), P(x, H)], fill=col(LINE, a), width=2)
for y in range(0, H + 1, step):
    for x0 in range(0, W, step):
        a = 10 + 22 * max(0.0, (x0 - 700) / 740)
        d.line([P(x0, y), P(x0 + step, y)], fill=col(LINE, a), width=2)

def rounded(points, r=14):
    """Polilinha ortogonal com cantos arredondados."""
    out = [points[0]]
    for i in range(1, len(points) - 1):
        (x0, y0), (x1, y1), (x2, y2) = points[i - 1], points[i], points[i + 1]
        v1 = ((x0 - x1), (y0 - y1)); v2 = ((x2 - x1), (y2 - y1))
        l1 = math.hypot(*v1); l2 = math.hypot(*v2)
        rr = min(r, l1 / 2, l2 / 2)
        a = (x1 + v1[0] / l1 * rr, y1 + v1[1] / l1 * rr)
        b = (x1 + v2[0] / l2 * rr, y1 + v2[1] / l2 * rr)
        for k in range(9):          # Bézier quadrática a -> canto -> b
            s = k / 8
            out.append(((1 - s) ** 2 * a[0] + 2 * (1 - s) * s * x1 + s * s * b[0],
                        (1 - s) ** 2 * a[1] + 2 * (1 - s) * s * y1 + s * s * b[1]))
    out.append(points[-1])
    return out

def wire(points, color=LINE, alpha=150, width=2.2, r=14, glow_alpha=0):
    pts = rounded(points, r)
    d.line([P(*p) for p in pts], fill=col(color, alpha), width=int(width * S), joint="curve")
    if glow_alpha:
        g.line(pts, fill=col(color, glow_alpha), width=8)

def dot(x, y, r, color, alpha=255, glow_r=0):
    d.ellipse([*P(x - r, y - r), *P(x + r, y + r)], fill=col(color, alpha))
    if glow_r:
        g.ellipse([x - glow_r, y - glow_r, x + glow_r, y + glow_r], fill=col(color, 120))

def ring(x, y, r, color, alpha=170):
    d.ellipse([*P(x - r, y - r), *P(x + r, y + r)], outline=col(color, alpha), width=int(2 * S))

def square(x, y, s, color, alpha=255, glow_r=0):
    d.rectangle([*P(x - s, y - s), *P(x + s, y + s)], fill=col(color, alpha))
    if glow_r:
        g.rectangle([x - glow_r, y - glow_r, x + glow_r, y + glow_r], fill=col(color, 140))

def arrow(x0, y0, x1, y1, color=LINE, alpha=150):
    d.line([P(x0, y0), P(x1, y1)], fill=col(color, alpha), width=int(2 * S))
    ang = math.atan2(y1 - y0, x1 - x0)
    for side in (-1, 1):
        a = ang + math.pi + side * 0.45
        d.polygon([P(x1, y1), P(x1 + 9 * math.cos(a), y1 + 9 * math.sin(a)),
                   P(x1 + 4 * math.cos(ang + math.pi), y1 + 4 * math.sin(ang + math.pi))], fill=col(color, alpha))

def packets(x, y, n, orange_at=(), horizontal=True, alpha=200):
    for i in range(n):
        c = ORANGE if i in orange_at else GRAY_SQ
        cx, cy = (x + i * 9, y) if horizontal else (x, y + i * 9)
        square(cx, cy, 2.6, c, alpha if c == ORANGE else 160)

def rrect(box, r=5, alpha=170, width=2.2, fill=None):
    x0, y0, x1, y1 = box
    d.rounded_rectangle([*P(x0, y0), *P(x1, y1)], radius=r * S, outline=col(LINE, alpha),
                        width=int(width * S), fill=fill)

PANEL = (30, 38, 46, 255)

def plc(x0, y0, w, h, slots=4):
    """Rack de CLP: fonte/CPU à esquerda e módulos de E/S."""
    rrect((x0, y0, x0 + w, y0 + h), r=4, fill=PANEL)
    cpu_w = w * 0.32
    d.line([P(x0 + cpu_w, y0), P(x0 + cpu_w, y0 + h)], fill=col(LINE, 160), width=int(2 * S))
    d.line([P(x0, y0 + h * 0.45), P(x0 + cpu_w, y0 + h * 0.45)], fill=col(LINE, 120), width=int(1.5 * S))
    for k in range(3):
        square(x0 + 8, y0 + 14 + k * 9, 1.6, LINE, 170)
    sw = (w - cpu_w) / slots
    for i in range(slots):
        sx = x0 + cpu_w + i * sw
        if i: d.line([P(sx, y0), P(sx, y0 + h)], fill=col(LINE, 140), width=int(1.6 * S))
        top = ORANGE if i == 0 else LINE
        d.rectangle([*P(sx + 4, y0 + 5), *P(sx + sw - 4, y0 + 8)], fill=col(top, 220 if i == 0 else 140))
        d.rectangle([*P(sx + sw * 0.28, y0 + 16), *P(sx + sw * 0.72, y0 + h - 10)],
                    outline=col(LINE, 120), width=int(1.4 * S))

def switch(x0, y0, w, h):
    rrect((x0, y0, x0 + w, y0 + h), r=6, fill=PANEL)
    d.line([P(x0 + 6, y0 + 9), P(x0 + w - 6, y0 + 9)], fill=col(LINE, 110), width=int(1.4 * S))
    for i in range(5):
        px = x0 + 10 + i * 13
        d.rectangle([*P(px, y0 + 17), *P(px + 10, y0 + 28)], outline=col(LINE, 170), width=int(1.5 * S))
    for r_ in range(2):
        for c_ in range(2):
            square(x0 + w - 14 + c_ * 6, y0 + 19 + r_ * 6, 1.3, LINE, 170)

def hmi(x0, y0, w, h):
    rrect((x0, y0, x0 + w, y0 + h), r=6, fill=PANEL)
    sx1 = x0 + w * 0.76
    d.rectangle([*P(x0 + 12, y0 + 12), *P(sx1 - 6, y0 + h - 12)], outline=col(LINE, 180), width=int(2 * S))
    d.line([P(x0 + 30, y0 + h - 16), P(sx1 - 10, y0 + 20)], fill=col(LINE, 60), width=int(6 * S))
    for k in range(5):
        d.rectangle([*P(sx1 + 4, y0 + 16 + k * 11), *P(sx1 + 13, y0 + 22 + k * 11)], fill=col(LINE, 150))

def valve(cx, top):
    d.line([P(cx, top), P(cx, top + 22)], fill=col(LINE, 170), width=int(2.2 * S))
    d.line([P(cx - 16, top + 3), P(cx + 16, top + 3)], fill=col(LINE, 170), width=int(2.4 * S))
    d.rounded_rectangle([*P(cx - 10, top + 22), *P(cx + 10, top + 34)], radius=3 * S, outline=col(LINE, 170), width=int(2 * S))
    body = [(cx - 30, top + 36), (cx - 14, top + 36), (cx - 8, top + 30), (cx + 8, top + 30), (cx + 14, top + 36),
            (cx + 30, top + 36), (cx + 30, top + 66), (cx + 14, top + 66), (cx + 8, top + 72), (cx - 8, top + 72),
            (cx - 14, top + 66), (cx - 30, top + 66)]
    d.polygon([P(*p) for p in body], outline=col(LINE, 170), fill=PANEL, width=int(2 * S))
    for xx_ in (cx - 30, cx + 30):
        d.line([P(xx_, top + 30), P(xx_, top + 72)], fill=col(LINE, 170), width=int(3 * S))

# 3. Barramento principal (acima do título) e ramo do CLP superior.
bus_y = 211
wire([(104, bus_y), (838, bus_y), (838, 372)], alpha=165, r=16, glow_alpha=0)
d.line([P(104, bus_y), P(330, bus_y)], fill=col(TEAL, 200), width=int(2.4 * S))
g.line([(104, bus_y), (330, bus_y)], fill=col(TEAL, 70), width=10)
d.line([P(690, bus_y), P(800, bus_y)], fill=col(TEAL, 140), width=int(2.4 * S))
dot(104, bus_y, 5.5, TEAL, 255, glow_r=12)
dot(320, bus_y, 5, LINE, 230)
arrow(166, 225, 230, 225, TEAL, 170)
arrow(680, 225, 748, 225, TEAL, 150)
packets(472, 225, 9, orange_at=(7,))

plc(253, 85, 134, 75)
wire([(320, 160), (320, 207)], alpha=170)
square(320, 173, 4.2, ORANGE, glow_r=9)
square(400, 122, 4.2, TEAL, glow_r=8)
wire([(404, 122), (504, 122), (612, -10)], alpha=120, r=10)
wire([(530, 106), (628, -10)], alpha=60)
packets(447, 106, 3, orange_at=(1,))

# 4. Switch e ramos.
switch(814, 384, 106, 44)
for px in (850, 884):
    square(px, 374, 4, TEAL, glow_r=7)
    square(px, 441, 4, TEAL, glow_r=7)
square(931, 409, 4, TEAL, glow_r=7)

# IHM
wire([(884, 370), (884, 289), (1098, 289)], alpha=165, r=16)
square(1104, 289, 4.4, ORANGE, glow_r=10)
hmi(1116, 246, 118, 86)
arrow(899, 346, 899, 312, LINE, 160)
packets(962, 271, 12, orange_at=(5, 9))

# CLP inferior
wire([(935, 409), (1090, 409), (1100, 420), (1100, 477)], alpha=165, r=14)
arrow(979, 423, 1032, 423, TEAL, 160)
packets(976, 394, 8, orange_at=(7,))
wire([(884, 445), (884, 509), (1036, 509)], alpha=165, r=16)
square(1040, 509, 4.4, ORANGE, glow_r=10)
plc(1053, 477, 94, 62, slots=4)
wire([(1100, 539), (1100, 584)], alpha=170)
valve(1100, 584)

# Ramo para baixo/esquerda que vira trilha.
wire([(850, 445), (850, 570), (835, 570), (720, 570), (690, 592), (602, 592)], alpha=150, r=14)
ring(601, 592, 4.5, LINE)
arrow(834, 468, 834, 520, LINE, 150)
packets(636, 577, 3, orange_at=(1,))
packets(760, 585, 3, orange_at=(1,))
packets(835, 265, 6, orange_at=(4,), horizontal=False)

# 5. Trilhas de circuito no canto inferior esquerdo (com um trecho em destaque).
def trace(pts, alpha=110, end="ring", color=LINE):
    d.line([P(*p) for p in pts], fill=col(color, alpha), width=int(1.8 * S), joint="curve")
    x, y = pts[-1]
    if end == "ring": ring(x, y, 4, color, alpha)
    elif end == "dot": dot(x, y, 3.2, color, alpha)

trace([(0, 532), (40, 532), (80, 568), (150, 568)], end=None)
trace([(0, 548), (36, 548), (76, 586), (150, 586)], end="ring")
trace([(0, 610), (175, 610), (215, 574), (300, 554)], end="dot")
trace([(0, 628), (190, 628), (225, 594), (440, 581)], end="ring")
trace([(240, 580), (330, 580), (375, 625), (510, 625)], end="ring")
d.line([P(396, 598), P(536, 598)], fill=col(TEAL, 230), width=int(2.4 * S))
g.line([(396, 598), (536, 598)], fill=col(TEAL, 110), width=10)
dot(536, 598, 5, TEAL, 255, glow_r=12)
ring(396, 598, 4, LINE)
trace([(507, 620), (660, 620), (700, 588)], alpha=90, end=None)
trace([(520, 637), (690, 637)], alpha=80, end="ring")
trace([(586, 637), (650, 637), (690, 600), (790, 600)], alpha=70, end=None)
packets(105, 568, 3, orange_at=(1,))
packets(240, 597, 4)
packets(105, 628, 3, orange_at=(1,))

# Trilhas na borda direita.
trace([(1332, 302), (1372, 302), (1396, 320), (1440, 320)], alpha=110, end=None)
trace([(1340, 356), (1372, 356), (1404, 334), (1440, 334)], alpha=100, end=None)
trace([(1324, 378), (1356, 378), (1384, 348), (1440, 348)], alpha=100, end=None)
trace([(1324, 394), (1366, 394), (1392, 362), (1440, 362)], alpha=90, end=None)
for x, y in ((1332, 302), (1340, 356), (1324, 378), (1324, 394)):
    dot(x, y, 3.2, LINE, 160)
packets(1290, 378, 3, orange_at=(2,))

# 6. Composição.
glow = glow.filter(ImageFilter.GaussianBlur(6))
img.alpha_composite(glow)
img.alpha_composite(lines.resize((W, H), Image.LANCZOS))
# Atenua a área do título para dar contraste.
img.alpha_composite(radial((W * 0.26, H * 0.52), 520, (20, 25, 30), 0.45))

arr = np.asarray(img.convert("RGB"), dtype=np.int16)
arr += np.random.default_rng(7).integers(-2, 3, size=(H, W, 1), dtype=np.int16)
Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8)).save(OUT, quality=92, subsampling=0)
print(OUT, OUT.stat().st_size // 1024, "KB")
