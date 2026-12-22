"""Spotify Launcher icon: a green disc with a crisp, optically centred play triangle and a sparkle (large sizes only)."""
import io, math, struct
from PIL import Image, ImageDraw, ImageFilter, ImageChops

M = 2048                      # master canvas (drawn at 2x, then reduced)
def lerp(a, b, t): return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))

def disc_gradient(size, c0, c1):
    g = Image.linear_gradient("L").rotate(45, resample=Image.BICUBIC, expand=False).resize((size, size))
    # build a diagonal blend: top-left c0 -> bottom-right c1
    base = Image.new("RGB", (size, size), c0)
    top = Image.new("RGB", (size, size), c1)
    mask = Image.new("L", (size, size))
    px = mask.load()
    for y in range(size):
        for x in range(size):
            px[x, y] = int(255 * min(1.0, max(0.0, (x + y) / (2.0 * size))))
    return Image.composite(top, base, mask)

def rounded_triangle(size, centroid, height, width, radius):
    """Rounded play triangle (pointing right) whose centroid sits exactly at `centroid`."""
    cx, cy = centroid
    # sharp triangle: left edge vertical, apex on the right; centroid x = (xl + xl + xr) / 3
    xl = cx - width / 3.0
    xr = cx + 2 * width / 3.0
    pts = [(xl, cy - height / 2.0), (xl, cy + height / 2.0), (xr, cy)]
    # shrink towards the centroid by `radius` (inset), then grow back with a disc: exact rounded corners
    def inset(pts, d):
        out = []
        n = len(pts)
        for i in range(n):
            p, a, b = pts[i], pts[(i - 1) % n], pts[(i + 1) % n]
            def unit(v): l = math.hypot(*v); return (v[0] / l, v[1] / l)
            u1 = unit((a[0] - p[0], a[1] - p[1])); u2 = unit((b[0] - p[0], b[1] - p[1]))
            bis = unit((u1[0] + u2[0], u1[1] + u2[1]))
            half = math.acos(max(-1, min(1, u1[0] * u2[0] + u1[1] * u2[1]))) / 2.0
            k = d / math.sin(half)
            out.append((p[0] + bis[0] * k, p[1] + bis[1] * k))
        return out
    inner = inset(pts, radius)
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    d.polygon(inner, fill=255)
    for i in range(3):
        a, b = inner[i], inner[(i + 1) % 3]
        d.line([a, b], fill=255, width=int(radius * 2))
        d.ellipse((a[0] - radius, a[1] - radius, a[0] + radius, a[1] + radius), fill=255)
    return m

def sparkle_mask(size, center, R, p=0.8):
    m = Image.new("L", (size, size), 0)
    pts = []
    n = 360
    e = 2.0 / p
    for i in range(n):
        t = 2 * math.pi * i / n
        c, s = math.cos(t), math.sin(t)
        pts.append((center[0] + R * math.copysign(abs(c) ** e, c), center[1] + R * math.copysign(abs(s) ** e, s)))
    ImageDraw.Draw(m).polygon(pts, fill=255)
    return m

def master(with_sparkle=True, tri_scale=1.0):
    S = M
    c0, c1 = (92, 245, 150), (16, 170, 74)
    disc_r = int(S * 0.47)
    disc = Image.new("L", (S, S), 0)
    ImageDraw.Draw(disc).ellipse((S / 2 - disc_r, S / 2 - disc_r, S / 2 + disc_r, S / 2 + disc_r), fill=255)
    art = disc_gradient(S // 4, c0, c1).resize((S, S), Image.BICUBIC)
    # soft light from the top-left
    glow = Image.new("L", (S, S), 0)
    ImageDraw.Draw(glow).ellipse((S * 0.08, S * 0.02, S * 0.75, S * 0.55), fill=70)
    glow = glow.filter(ImageFilter.GaussianBlur(S * 0.07))
    art.paste((255, 255, 255), (0, 0), glow)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    img.paste(art, (0, 0), disc)
    # play triangle, centroid at the middle of the disc
    h = S * 0.36 * tri_scale
    w = h * 0.88
    tri = rounded_triangle(S, (S / 2, S / 2), h, w, S * 0.035 * tri_scale)
    shadow = tri.filter(ImageFilter.GaussianBlur(S * 0.012))
    img.paste((4, 40, 18), (int(S * 0.004), int(S * 0.012)), shadow.point(lambda v: int(v * 0.35)))
    img.paste((6, 22, 12), (0, 0), tri)
    if with_sparkle:
        sp = sparkle_mask(S, (S * 0.705, S * 0.285), S * 0.105)
        glow2 = sp.filter(ImageFilter.GaussianBlur(S * 0.02)).point(lambda v: int(v * 0.5))
        img.paste((255, 255, 255), (0, 0), glow2)
        img.paste((255, 255, 255), (0, 0), sp)
    # keep everything inside the disc
    a = ImageChops.multiply(img.getchannel("A"), disc)
    img.putalpha(a)
    return img

full, small = master(True), master(False, 1.12)

def at(size):
    src = full if size >= 64 else small
    return src.resize((size, size), Image.LANCZOS)

def png_bytes(im):
    b = io.BytesIO(); im.save(b, "PNG", optimize=True); return b.getvalue()

sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
entries = [(s, png_bytes(at(s))) for s in sizes]
head = struct.pack("<HHH", 0, 1, len(entries))
offset = 6 + 16 * len(entries)
dirs, blobs = b"", b""
for s, data in entries:
    dirs += struct.pack("<BBBBHHII", s if s < 256 else 0, s if s < 256 else 0, 0, 0, 1, 32, len(data), offset + len(blobs))
    blobs += data
open("icon.ico", "wb").write(head + dirs + blobs)
at(512).save("icon.png", optimize=True)
small.resize((256, 256), Image.LANCZOS).save("logo.png", optimize=True)   # sidebar and window: no sparkle, stays crisp when small

# preview sheet: real sizes on the app background, and magnified copies of the small ones
bgc = (14, 16, 21, 255)
sheet = Image.new("RGBA", (1000, 330), bgc)
x = 20
for s_ in (256, 128, 64):
    im = at(s_); sheet.paste(im, (x, 20), im); x += s_ + 20
x = 20
for s_ in (48, 40, 32, 24, 16):
    im = at(s_).resize((s_ * 4, s_ * 4), Image.NEAREST); sheet.paste(im, (x, 150 if s_ < 48 else 120), im); x += s_ * 4 + 16
lg = Image.open("logo.png").resize((40, 40), Image.LANCZOS)
sheet.paste(lg, (880, 20), lg)
sheet.save("icon_sheet.png")
print("done")
