"""Spotify Launcher logo: a rounded tile (green to indigo), a white play triangle, and an orbit with a "satellite"
for the launch idea (large sizes only). Run from the repository root:  python tools/make_icon.py"""
import io, math, struct
from PIL import Image, ImageDraw, ImageFilter, ImageChops

M = 2048

def lerp(a, b, t): return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))

def gradient(size):
    stops = [(0.0, (40, 232, 118)), (0.5, (18, 172, 176)), (1.0, (84, 62, 214))]
    g = Image.new("RGB", (256, 256))
    px = g.load()
    for y in range(256):
        for x in range(256):
            t = (x + y) / 510
            for (p0, c0), (p1, c1) in zip(stops, stops[1:]):
                if p0 <= t <= p1:
                    px[x, y] = lerp(c0, c1, (t - p0) / (p1 - p0))
    return g.resize((size, size), Image.BICUBIC)

def play(cx, cy, height, radius):
    """Rounded triangle whose centroid sits at (cx, cy)."""
    w = height * 0.88
    pts = [(cx - w / 3, cy - height / 2), (cx - w / 3, cy + height / 2), (cx + 2 * w / 3, cy)]
    def unit(v):
        n = math.hypot(*v); return (v[0] / n, v[1] / n)
    inner = []
    for i, p in enumerate(pts):
        a, b = pts[i - 1], pts[(i + 1) % 3]
        u, v = unit((a[0] - p[0], a[1] - p[1])), unit((b[0] - p[0], b[1] - p[1]))
        bis = unit((u[0] + v[0], u[1] + v[1]))
        k = radius / math.sin(math.acos(u[0] * v[0] + u[1] * v[1]) / 2)
        inner.append((p[0] + bis[0] * k, p[1] + bis[1] * k))
    m = Image.new("L", (M, M), 0)
    d = ImageDraw.Draw(m)
    d.polygon(inner, fill=255)
    for i, a in enumerate(inner):
        d.line([a, inner[(i + 1) % 3]], fill=255, width=int(radius * 2))
        d.ellipse((a[0] - radius, a[1] - radius, a[0] + radius, a[1] + radius), fill=255)
    return m

def master(orbit):
    tile = Image.new("L", (M, M), 0)
    ImageDraw.Draw(tile).rounded_rectangle((64, 64, M - 64, M - 64), radius=int(M * 0.23), fill=255)
    art = gradient(M)
    light = Image.new("L", (M, M), 0)
    ImageDraw.Draw(light).ellipse((-M * 0.2, -M * 0.45, M * 0.85, M * 0.45), fill=70)
    art.paste((255, 255, 255), (0, 0), light.filter(ImageFilter.GaussianBlur(M * 0.08)))
    cx = cy = M / 2
    if orbit:
        r, width = M * 0.315, int(M * 0.028)
        ring = Image.new("L", (M, M), 0)
        d = ImageDraw.Draw(ring)
        start, end = -15, 285                        # the gap at the top right is where the satellite flies
        for a in range(start, end):
            fade = int(40 + 190 * (a - start) / (end - start))
            d.arc((cx - r, cy - r, cx + r, cy + r), a, a + 2, fill=fade, width=width)
        art.paste((255, 255, 255), (0, 0), ring)
        ang = math.radians(-45)
        sx, sy, s = cx + (r - width / 2) * math.cos(ang), cy + (r - width / 2) * math.sin(ang), M * 0.052
        dot = Image.new("L", (M, M), 0)
        ImageDraw.Draw(dot).ellipse((sx - s, sy - s, sx + s, sy + s), fill=255)
        art.paste((255, 255, 255), (0, 0), dot.filter(ImageFilter.GaussianBlur(M * 0.02)))
        art.paste((255, 255, 255), (0, 0), dot)
    tri = play(cx, cy, M * (0.30 if orbit else 0.48), M * (0.028 if orbit else 0.045))
    art.paste((20, 24, 70), (0, int(M * 0.014)), tri.filter(ImageFilter.GaussianBlur(M * 0.018)).point(lambda v: int(v * 0.4)))
    art.paste((255, 255, 255), (0, 0), tri)
    img = art.convert("RGBA")
    img.putalpha(tile)
    return img

large, small = master(True), master(False)

def at(size, threshold=40):
    return (large if size >= threshold else small).resize((size, size), Image.LANCZOS)

def png(im):
    b = io.BytesIO(); im.save(b, "PNG", optimize=True); return b.getvalue()

sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
entries = [(s, png(at(s))) for s in sizes]
offset, dirs, blobs = 6 + 16 * len(entries), b"", b""
for s, data in entries:
    dirs += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(data), offset + len(blobs))
    blobs += data
open("Assets/icon.ico", "wb").write(struct.pack("<HHH", 0, 1, len(entries)) + dirs + blobs)
at(512).save("Assets/icon.png", optimize=True)
large.resize((256, 256), Image.LANCZOS).save("Assets/logo.png", optimize=True)
