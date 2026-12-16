"""Gera o fundo da splash (src/ModStudio.App/Assets/splash-fundo.jpg).

Rede de nós e trilhas de circuito nas cores da marca (grafite, laranja e um azul-petróleo
de apoio), com o lado esquerdo limpo para o nome do produto. Determinístico (seed fixa).

    python3 tools/art/splash_bg.py
"""
import math, random, sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

W, H = 1440, 820          # 2x do tamanho da janela (720 x 410)
S = 2                     # superamostragem para traços suaves
OUT = Path(__file__).resolve().parents[2] / "src/ModStudio.App/Assets/splash-fundo.jpg"
rnd = random.Random(2026)

def radial(size, center, radius, color, alpha):
    """Camada RGBA com brilho radial suave (calculado em 1/4 e ampliado)."""
    w, h = size[0] // 4, size[1] // 4
    cx, cy, r = center[0] / 4, center[1] / 4, radius / 4
    mask = Image.new("L", (w, h))
    px = mask.load()
    for y in range(h):
        for x in range(w):
            d = math.hypot(x - cx, y - cy) / r
            px[x, y] = int(255 * alpha * max(0.0, 1 - d) ** 2)
    layer = Image.new("RGBA", (w, h), color + (0,))
    layer.putalpha(mask)
    return layer.resize(size, Image.BILINEAR)

# 1. Base: grafite escuro com leve degradê diagonal.
base = Image.new("RGB", (W, H))
bp = base.load()
for y in range(H):
    for x in range(W):
        t = (x / W) * 0.55 + (y / H) * 0.45
        bp[x, y] = (int(27 + 6 * t), int(34 + 9 * t), int(41 + 12 * t))
img = base.convert("RGBA")
img.alpha_composite(radial((W, H), (-60, -80), 720, (245, 130, 31), 0.26))   # laranja, sup. esquerdo
img.alpha_composite(radial((W, H), (W + 80, H + 60), 1050, (38, 132, 156), 0.34))  # petróleo, inf. direito
img.alpha_composite(radial((W, H), (W * 0.78, H * 0.55), 520, (38, 132, 156), 0.10))

# 2. Desenho em alta (S x) para suavizar.
lines = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
glow = Image.new("RGBA", (W // 4, H // 4), (0, 0, 0, 0))
d = ImageDraw.Draw(lines)
g = ImageDraw.Draw(glow)
TEAL = (110, 185, 205)
GRAY = (130, 160, 175)

def P(x, y): return (x * S, y * S)

def dots(x0, y0, x1, y1, step, alpha, r=1.7):
    for y in range(y0, y1, step):
        for x in range(x0, x1, step):
            fade = 1.0
            d.ellipse([*P(x - r, y - r), *P(x + r, y + r)], fill=GRAY + (int(alpha * fade),))

def network(nodes, edges, color, a_line, a_node, rings=()):
    for i, j in edges:
        d.line([P(*nodes[i]), P(*nodes[j])], fill=color + (a_line,), width=2 * S // 2 + 1)
    for k, (x, y) in enumerate(nodes):
        r = 6 if k % 3 else 8
        d.ellipse([*P(x - r, y - r), *P(x + r, y + r)], fill=color + (a_node,))
        g.ellipse([x / 4 - 6, y / 4 - 6, x / 4 + 6, y / 4 + 6], fill=color + (int(a_node * 0.55),))
    for k in rings:
        x, y = nodes[k]
        for rr, aa in ((17, a_node), (11, int(a_node * 0.6))):
            d.ellipse([*P(x - rr, y - rr), *P(x + rr, y + rr)], outline=color + (aa,), width=3 * S // 2)
        g.ellipse([x / 4 - 10, y / 4 - 10, x / 4 + 10, y / 4 + 10], fill=color + (a_node,))

def trace(points, color, alpha, end=True):
    d.line([P(*p) for p in points], fill=color + (alpha,), width=3, joint="curve")
    if end:
        x, y = points[-1]
        d.ellipse([*P(x - 7, y - 7), *P(x + 7, y + 7)], outline=color + (alpha,), width=3)

# Pontilhados (canto sup. direito atrás do logo, inf. esquerdo, inf. direito).
dots(1080, 20, 1440, 300, 26, 34)
dots(0, 560, 330, 760, 22, 40)
dots(1160, 640, 1440, 820, 30, 46)

# Rede do canto superior esquerdo (discreta, fora da área do título).
tl = [(40, 70), (175, 60), (330, 115), (85, 240), (225, 230), (360, 205), (20, 330), (430, 140), (150, 330)]
network(tl, [(0, 1), (1, 2), (1, 3), (3, 4), (4, 2), (2, 5), (0, 3), (3, 6), (2, 7), (4, 8), (1, 4)], GRAY, 46, 80)
trace([(330, 115), (440, 115), (490, 165), (610, 165)], GRAY, 60)
trace([(360, 205), (420, 205), (450, 235), (520, 235)], GRAY, 40)

# Rede da direita / inferior direita (mais presente).
rn = [(1000, 600), (1130, 520), (1210, 680), (1350, 455), (1395, 610), (1300, 760), (1090, 700),
      (1440, 520), (1250, 400), (1160, 820), (1440, 760), (1030, 800)]
network(rn, [(0, 1), (1, 2), (1, 3), (3, 4), (2, 4), (2, 5), (0, 6), (6, 2), (3, 7), (4, 7), (1, 8),
             (8, 3), (6, 9), (5, 10), (4, 10), (6, 11), (2, 9)], TEAL, 70, 130, rings=(1, 4))

# Trilhas de circuito à direita.
trace([(1060, 260), (1060, 340), (1110, 390), (1110, 470), (1130, 520)], GRAY, 55, end=False)
trace([(1140, 250), (1140, 330), (1180, 370), (1180, 430)], GRAY, 45)
trace([(980, 410), (1040, 410), (1070, 380), (1290, 380)], GRAY, 40)
trace([(870, 640), (960, 640), (1000, 600)], GRAY, 50, end=False)
trace([(860, 600), (800, 600)], GRAY, 40)
trace([(1250, 300), (1250, 360), (1220, 390)], GRAY, 38)
# Linhas finas horizontais (placa).
for y, x0, x1, a in ((330, 990, 1300, 26), (480, 960, 1440, 22), (700, 900, 1200, 22)):
    d.line([P(x0, y), P(x1, y)], fill=GRAY + (a,), width=2)

glow = glow.filter(ImageFilter.GaussianBlur(4)).resize((W, H), Image.BILINEAR)
img.alpha_composite(glow)
img.alpha_composite(lines.resize((W, H), Image.LANCZOS))

# 3. Escurece levemente a faixa do texto (esquerda/centro) para dar contraste.
shade = radial((W, H), (W * 0.30, H * 0.55), 640, (16, 21, 26), 0.55)
img.alpha_composite(shade)

# 4. Ruído leve (dither) para o degradê não formar anéis no JPEG.
arr = np.asarray(img.convert("RGB"), dtype=np.int16)
arr += np.random.default_rng(7).integers(-2, 3, size=(H, W, 1), dtype=np.int16)
Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8)).save(OUT, quality=92, subsampling=0)
print(OUT, OUT.stat().st_size // 1024, "KB")
