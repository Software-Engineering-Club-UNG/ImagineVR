"""
The icon, drawn like the Mac app's own opening: a terminal's prompt before low-poly pines at sunrise. icon.png is the whole square, for a
headset, and mac.png has a Mac's shape. To draw them again, and look.png to look at (not kept):

    uv run --no-project --with pillow python scripts/icons/draw.py scripts/icons
"""
import random, sys
from PIL import Image, ImageDraw, ImageFilter
N, K = 1024, 2; S = N * K
def mix(a, b, t): return tuple(round(x + (y - x) * t) for x, y in zip(a, b))
sky = [(0.0, (16, 18, 46)), (0.38, (58, 34, 84)), (0.62, (176, 78, 92)), (0.74, (246, 150, 92)), (1.0, (252, 196, 128))]
im = Image.new("RGB", (S, S)); d = ImageDraw.Draw(im)
for y in range(S):
    t = y / S * 1.18
    for (a, ca), (b, cb) in zip(sky, sky[1:]):
        if a <= t <= b: d.line([(0, y), (S, y)], fill=mix(ca, cb, (t - a) / (b - a))); break
    else: d.line([(0, y), (S, y)], fill=sky[-1][1])
sun = Image.new("L", (S, S), 0); ImageDraw.Draw(sun).ellipse([S*.5-S*.15, S*.60-S*.15, S*.5+S*.15, S*.60+S*.15], fill=255)
glow = sun.filter(ImageFilter.GaussianBlur(S * .07)).point(lambda v: v * .75)
im.paste((255, 206, 140), mask=glow); im.paste((255, 226, 170), mask=sun); d = ImageDraw.Draw(im)
R = random.Random(4)
def hill(y0, amp, c, seed):
    r = random.Random(seed); p = [(0, S)] + [(S * i / 7, S * (y0 + r.uniform(-amp, amp))) for i in range(8)] + [(S, S)]; d.polygon(p, fill=c)
hill(.69, .02, (120, 62, 88), 1); hill(.75, .02, (62, 44, 74), 2)
def pine(x, foot, h, light, dark):
    w = h * .27
    d.rectangle([x - h*.022, foot - h*.12, x + h*.022, foot], fill=(38, 26, 34))
    for k, (top, low, wide) in enumerate([(0, .42, .62), (.22, .68, .82), (.46, .92, 1.0)]):
        yt, yl, ww = foot - h + h*top, foot - h + h*low, w*wide
        d.polygon([(x, yt), (x - ww, yl), (x - ww*.12, yl + h*.035)], fill=light); d.polygon([(x, yt), (x - ww*.12, yl + h*.035), (x + ww, yl)], fill=dark)
for x, f, h in [(.07,.82,.34),(.21,.80,.26),(.80,.80,.27),(.94,.83,.36),(.33,.785,.17),(.68,.785,.18)]: pine(S*x, S*f, S*h, (44, 78, 74), (24, 46, 54))
d.polygon([(0, S*.80), (S*.3, S*.775), (S*.62, S*.785), (S, S*.80), (S, S), (0, S)], fill=(22, 40, 40))
d.polygon([(0, S*.90), (S*.45, S*.86), (S, S*.91), (S, S), (0, S)], fill=(14, 26, 30))
for x, f, h in [(-.01,.99,.50),(1.0,1.0,.54)]: pine(S*x, S*f, S*h, (28, 54, 54), (14, 30, 38))
def prompt(dr, fill, dx=0, dy=0):
    w = S * .062; x0, y0, x1, y1 = S*.27+dx, S*.27+dy, S*.47+dx, S*.45+dy
    pts = [(x0, y0), (x1, y1), (x0, y1*2-y0)]
    dr.line(pts, fill=fill, width=round(w), joint="curve")
    for p in (pts[0], pts[2]): dr.ellipse([p[0]-w/2, p[1]-w/2, p[0]+w/2, p[1]+w/2], fill=fill)
    dr.rounded_rectangle([S*.56+dx, S*.575+dy, S*.76+dx, S*.655+dy], radius=S*.012, fill=fill)
shade = Image.new("L", (S, S), 0); prompt(ImageDraw.Draw(shade), 255, 0, S*.012); shade = shade.filter(ImageFilter.GaussianBlur(S*.018)).point(lambda v: v*.6)
im.paste((10, 8, 24), mask=shade); d = ImageDraw.Draw(im); prompt(d, (255, 246, 232))
im = im.resize((N, N), Image.LANCZOS); im.save(sys.argv[1] + "/icon.png")
# a Mac's own shape: 824 of 1024, round corners, a soft shadow
body = im.resize((824*2, 824*2), Image.LANCZOS); m = Image.new("L", body.size, 0); ImageDraw.Draw(m).rounded_rectangle([0, 0, 1647, 1647], radius=370, fill=255)
mac = Image.new("RGBA", (2048, 2048)); sh = Image.new("L", (2048, 2048), 0); sh.paste(m, (200, 224)); sh = sh.filter(ImageFilter.GaussianBlur(22)).point(lambda v: v*.35)
mac.paste((0, 0, 0, 255), mask=sh); mac.paste(body, (200, 200), m); mac.resize((1024, 1024), Image.LANCZOS).save(sys.argv[1] + "/mac.png")
z = Image.new("RGB", (1500, 520), (120, 120, 126)); x = 10
for n in (480, 256, 128, 64, 32, 16):
    i = Image.open(sys.argv[1] + "/mac.png").resize((n, n), Image.LANCZOS); z.paste(i, (x, 20), i); x += n + 14
z.paste(im.resize((400, 400)), (1070, 20)); z.save(sys.argv[1] + "/look.png")
