# -*- coding: utf-8 -*-
"""Build the animated tray icon set for Netor.Saynextor.App.

Output: src/Host/Netor.Saynextor.App/Assets/Tray/*.ico (one multi-size ICO per key frame).

Geometry and colors are transcribed 1:1 from resources/Saynextor.svg (viewBox 0 0 100 100);
the shipped Assets/Saynextor.ico draws the same artwork ~1.9% larger with an outward stroke,
which FIT compensates so the idle frame overlays the shipped icon.
Pose per state follows src/Animations/Blink/EyeLayer.cs:
  listen : eyes widen + mint "ear" arcs pulse   (phase 3, Ear 2.55)
  think  : eyes squint + three mint dots beat   (phase 4)
  speak  : eyes nod + mint caption pill         (phase 5 plate)
Run from the repository root:  python scripts/Build-TrayIcons.py
"""
import os
import struct
from io import BytesIO
from PIL import Image, ImageDraw

MASTER = 1024
FIT = 1.019
_S = int(round(MASTER / FIT))
U = MASTER / 100.0

WHITE = (252, 254, 255, 255)   # #fcfeff capsule body
RIM   = (14, 156, 126, 255)    # #0E9C7E capsule outline
DARK  = (17, 25, 35, 255)      # #111923 pupil
LASH  = (129, 225, 205, 255)   # #81E1CD lashes
MINT  = (18, 190, 153, 255)    # #12be99 accent (EyeLayer Brow / Ear)

SIZES = (16, 24, 32, 48, 64)
OUT = os.path.join("src", "Host", "Netor.Saynextor.App", "Assets", "Tray")

L_X, L_Y, L_W, L_H, L_R, L_SW = 8.0, 15.0, 36.0, 74.0, 18.0, 3.8
PUPIL = (26.0, 54.0, 13.5)
SPARK = (21.9, 49.4, 3.5)
LASHES = [(19.7, 42.1, 12.0, 33.3), (26.0, 40.5, 25.4, 29.5), (31.9, 41.9, 37.93, 33.33)]


def P(v):
    return v * U


def canvas():
    img = Image.new("RGBA", (_S, _S), (0, 0, 0, 0))
    return img, ImageDraw.Draw(img)


def master(img):
    out = Image.new("RGBA", (MASTER, MASTER), (0, 0, 0, 0))
    out.paste(img, (0, 0))
    return out


def rrect(d, x, y, w, h, r, fill=None, outline=None, stroke=0.0):
    """Rounded rect, stroke painted outward (outer shape then inner shape)."""
    r = min(r, w / 2.0, h / 2.0)
    if outline is not None and stroke > 0:
        r = min(r + stroke / 2.0, (w + stroke) / 2.0, (h + stroke) / 2.0)
        o = stroke / 2.0
        d.rounded_rectangle([P(x - o), P(y - o), P(x + w + o), P(y + h + o)],
                            radius=P(r), fill=outline)
        d.rounded_rectangle([P(x + o), P(y + o), P(x + w - o), P(y + h - o)],
                            radius=P(max(0.01, r - stroke)), fill=fill)
    else:
        d.rounded_rectangle([P(x), P(y), P(x + w), P(y + h)], radius=P(r), fill=fill)


def disc(d, cx, cy, r, fill):
    d.ellipse([P(cx - r), P(cy - r), P(cx + r), P(cy + r)], fill=fill)


def ell(d, cx, cy, rx, ry, fill):
    d.ellipse([P(cx - rx), P(cy - ry), P(cx + rx), P(cy + ry)], fill=fill)


def bar(d, x0, y0, x1, y1, w, color):
    d.line([P(x0), P(y0), P(x1), P(y1)], fill=color, width=max(1, int(round(P(w)))))
    for (x, y) in ((x0, y0), (x1, y1)):
        disc(d, x, y, w / 2.0, color)


def quad(d, p0, p1, p2, w, color, steps=64):
    pts = []
    for i in range(steps + 1):
        t = i / steps
        a, b, c = (1 - t) ** 2, 2 * (1 - t) * t, t * t
        pts.append((P(a * p0[0] + b * p1[0] + c * p2[0]),
                    P(a * p0[1] + b * p1[1] + c * p2[1])))
    d.line(pts, fill=color, width=max(1, int(round(P(w)))), joint="curve")
    for (x, y) in (pts[0], pts[-1]):
        r = P(w) / 2.0
        d.ellipse([x - r, y - r, x + r, y + r], fill=color)


def eye_pair(d, scale=1.0, cx=50.0, cy=52.0, squash=1.0, gaze=(0.0, 0.0), lashes=True, gap=0.0):
    """Both capsules, scaled about (cx, cy); `gap` spreads them apart (in units)."""
    def X(v, side):
        vv = v if side < 0 else 100.0 - v
        return cx + (vv - cx) * scale + side * gap / 2.0

    def Y(v):
        return cy + (v - cy) * scale * squash

    for side in (-1, 1):
        left = L_X if side < 0 else 100.0 - (L_X + L_W)
        rrect(d, cx + (left - cx) * scale + side * gap / 2.0, Y(L_Y), L_W * scale,
              L_H * scale * squash, L_R * scale, fill=WHITE, outline=RIM, stroke=L_SW * scale)
    for side in (-1, 1):
        ell(d, X(PUPIL[0], side) + gaze[0], Y(PUPIL[1]) + gaze[1],
            PUPIL[2] * scale, PUPIL[2] * scale * squash, DARK)
        ell(d, X(SPARK[0], side) + gaze[0], Y(SPARK[1]) + gaze[1],
            SPARK[2] * scale, SPARK[2] * scale * squash, WHITE)
    if lashes:
        for (x0, y0, x1, y1) in LASHES:
            for side in (-1, 1):
                bar(d, X(x0, side), Y(y0), X(x1, side), Y(y1), 3.4 * scale, LASH)


def f_idle():
    img, d = canvas()
    eye_pair(d)
    return img


def f_listen(a):
    """a 0..1 : ear expansion."""
    img, d = canvas()
    eye_pair(d, scale=0.80, cy=52, squash=1.04, gaze=(0.0, 0.6), lashes=False)
    bulge = 5.5 + 4.5 * a
    half = 8.0 + 3.5 * a
    for sign in (-1, 1):
        x0 = 50 + sign * 33.0
        quad(d, (x0, 52 - half), (x0 + sign * 2 * bulge, 52), (x0, 52 + half), 6.0, MINT)
    return img


def f_think(beat):
    img, d = canvas()
    eye_pair(d, scale=0.86, cy=65, squash=0.56, lashes=False)
    for i in range(3):
        gain = 1.0 if i == beat else 0.0
        rad = 7.0 + 1.8 * gain
        disc(d, 27 + i * 23, 25 - 1.4 * gain, rad, MINT)
    return img


def f_speak(a):
    """a 0..1 : mouth opening; eyes hold still so only the mint pill pulses."""
    img, d = canvas()
    eye_pair(d, scale=0.78, cy=38, squash=1.04, lashes=False)
    h = 9.0 + 6.0 * a
    w = 34.0 + 16.0 * a
    rrect(d, 50 - w / 2.0, 74.0, w, h, h / 2.0, fill=MINT)
    return img


FRAMES = {
    "idle": f_idle,
    "listen-1": lambda: f_listen(0.0), "listen-2": lambda: f_listen(1.0),
    "think-1": lambda: f_think(0), "think-2": lambda: f_think(1), "think-3": lambda: f_think(2),
    "speak-1": lambda: f_speak(0.0), "speak-2": lambda: f_speak(1.0),
}


def png_bytes(img, size):
    buf = BytesIO()
    img.resize((size, size), Image.LANCZOS).save(buf, format="PNG")
    return buf.getvalue()


def write_ico(path, blobs):
    """blobs: list of (size, png_bytes); every frame is stored as PNG."""
    header = struct.pack("<HHH", 0, 1, len(blobs))
    offset = 6 + 16 * len(blobs)
    entries = b""
    body = b""
    for size, blob in blobs:
        fit = 0 if size >= 256 else size
        entries += struct.pack("<BBBBHHII", fit, fit, 0, 0, 1, 32, len(blob), offset)
        body += blob
        offset += len(blob)
    with open(path, "wb") as f:
        f.write(header + entries + body)


def main():
    os.makedirs(OUT, exist_ok=True)
    for name, build in FRAMES.items():
        img = master(build())
        write_ico(os.path.join(OUT, name + ".ico"),
                  [(size, png_bytes(img, size)) for size in SIZES])
        print("%-9s %6d bytes" % (name + ".ico", os.path.getsize(os.path.join(OUT, name + ".ico"))))


if __name__ == "__main__":
    main()
