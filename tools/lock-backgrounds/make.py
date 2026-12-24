"""Draws the lock screen backgrounds shipped in the teacher program (assets/lock/*.jpg, 1920x1080).

Own artwork (same licence as the program): SVG drawn here, turned into pictures by Chrome, saved as JPEG by Pillow.
The middle stays calm: the teacher's text is shown there in white.

    python tools/lock-backgrounds/make.py [name ...]
"""
import math
import os
import random
import shutil
import subprocess
import sys
import tempfile

from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, "assets", "lock")
W, H = 1920, 1080


def grad(id, stops, vertical=True):
    s = "".join(f'<stop offset="{o}" stop-color="{c}"/>' for o, c in stops)
    return f'<linearGradient id="{id}" x1="0" y1="0" x2="{0 if vertical else 1}" y2="{1 if vertical else 0}">{s}</linearGradient>'


def ridge(rnd, base, amp, step, smooth=True):
    """A line of hills from left to right, closed at the bottom."""
    pts = [(x, base + rnd.uniform(-amp, amp)) for x in range(-step, W + 2 * step, step)]
    if not smooth:
        return "M" + " L".join(f"{x:.0f},{y:.0f}" for x, y in pts) + f" L{W + step},{H} L{-step},{H} Z"
    d = f"M{pts[0][0]},{pts[0][1]:.0f}"
    for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
        m = (x0 + x1) / 2
        d += f" C{m:.0f},{y0:.0f} {m:.0f},{y1:.0f} {x1},{y1:.0f}"
    return d + f" L{W + step},{H} L{-step},{H} Z"


def blackboard():
    rnd = random.Random(4)
    dust = "".join(f'<ellipse cx="{rnd.randint(100, 1820)}" cy="{rnd.randint(100, 900)}" rx="{rnd.randint(120, 380)}" ry="{rnd.randint(20, 70)}" '
                   f'transform="rotate({rnd.randint(-25, 25)} 960 540)" fill="#fff" opacity="{rnd.uniform(.012, .035):.3f}"/>' for _ in range(40))
    chalk = 'fill="none" stroke="#F4F1E6" stroke-width="6" stroke-linecap="round" stroke-linejoin="round" opacity=".62"'
    return f"""<defs>{grad('b', [(0, '#2B5D4B'), (1, '#1C4035')])}{grad('w', [(0, '#B9824C'), (1, '#8A5A2E')])}
    <filter id="s"><feGaussianBlur stdDeviation="30"/></filter></defs>
    <rect width="{W}" height="{H}" fill="url(#w)"/><rect x="46" y="46" width="{W - 92}" height="{H - 150}" rx="6" fill="#163229"/>
    <rect x="54" y="54" width="{W - 108}" height="{H - 166}" rx="4" fill="url(#b)"/><g filter="url(#s)">{dust}</g>
    <g {chalk}>
      <path d="M150,330 L150,130 M150,330 L400,330 M150,330 C210,330 230,170 290,170 S360,300 400,300" />
      <path d="M1560,300 L1760,300 L1760,150 Z M1732,300 v-28 h28"/>
      <circle cx="240" cy="780" r="86"/><path d="M240,780 L301,719 M240,780 h86"/>
      <path d="M1540,700 h130 v130 h-130 Z M1540,700 l50,-44 h130 l-50,44 M1670,830 l50,-44 v-130"/>
      <path d="M470,150 h70 M505,115 v70 M1330,150 h70 M1450,125 l50,50 M1500,125 l-50,50"/>
      <path d="M460,850 q30,-40 60,0 t60,0 t60,0 M1290,850 h90 M1290,826 h90"/>
    </g>
    <rect x="0" y="{H - 92}" width="{W}" height="26" fill="#6E4522"/><rect x="0" y="{H - 104}" width="{W}" height="14" fill="#D29A60"/>
    <rect x="300" y="{H - 122}" width="96" height="18" rx="6" fill="#FFF"/><rect x="420" y="{H - 122}" width="70" height="18" rx="6" fill="#F7D774"/>
    <rect x="512" y="{H - 122}" width="58" height="18" rx="6" fill="#8FC6E8"/>
    <rect x="1480" y="{H - 150}" width="170" height="46" rx="8" fill="#3E4C59"/><rect x="1480" y="{H - 122}" width="170" height="18" fill="#D8D2C4"/>"""


def notebook():
    lines = "".join(f'<path d="M0,{y} H{W}" stroke="#7FA9D8" stroke-width="2" opacity=".55"/>' for y in range(150, H, 60))
    rings = "".join(f'<circle cx="{x}" cy="58" r="15" fill="#1E3550"/><path d="M{x},58 C{x - 26},10 {x + 26},-14 {x + 6},50" fill="none" stroke="#C9D3DE" stroke-width="9" stroke-linecap="round"/>'
                    for x in range(60, W, 90))
    pencil = """<g transform="translate(1500 770) rotate(-32)"><rect x="0" y="0" width="420" height="22" fill="#F2B632"/><rect x="0" y="22" width="420" height="20" fill="#E09A1C"/>
    <rect x="420" y="0" width="34" height="42" fill="#B8C1CB"/><rect x="454" y="0" width="46" height="42" rx="10" fill="#E4717A"/>
    <path d="M0,0 L-66,21 L0,42 Z" fill="#EBCB9B"/><path d="M-44,14 L-66,21 L-44,28 Z" fill="#2B2B2B"/></g>"""
    ruler = '<g transform="translate(110 1010) rotate(-14)"><rect width="640" height="74" rx="6" fill="#7CC4B4" opacity=".92"/>' + "".join(
        f'<path d="M{x},0 v{34 if i % 5 == 0 else 20}" stroke="#1F5F52" stroke-width="3"/>' for i, x in enumerate(range(20, 630, 15))) + "</g>"
    return f"""<defs>{grad('p', [(0, '#3E6C9E'), (1, '#27496F')])}</defs><rect width="{W}" height="{H}" fill="url(#p)"/>
    <g opacity=".7">{lines}</g><path d="M1700,100 V{H}" stroke="#E98A8A" stroke-width="4" opacity=".7"/>{rings}
    <g transform="translate(14 18)" opacity=".25"><g transform="translate(1500 770) rotate(-32)"><path d="M-66,21 L0,0 H500 V42 H0 Z" fill="#000"/></g></g>{pencil}{ruler}"""


def books():
    rnd = random.Random(11)
    colors = ["#C8553D", "#E09F3E", "#3D7EA6", "#5B8E7D", "#8E5572", "#F2CC8F", "#2F5D8A", "#A44A3F", "#6C8EAD", "#7A9E7E"]

    def shelf(y, h_max):
        x, out = 30, ""
        while x < W - 60:
            w, h = rnd.randint(34, 78), rnd.randint(int(h_max * .68), h_max)
            c = rnd.choice(colors)
            if rnd.random() < .08:
                x += rnd.randint(40, 110)
                continue
            out += f'<rect x="{x}" y="{y - h}" width="{w}" height="{h}" rx="4" fill="{c}"/><rect x="{x}" y="{y - h}" width="7" height="{h}" fill="#000" opacity=".14"/>'
            out += f'<rect x="{x + 8}" y="{y - h + 26}" width="{w - 16}" height="7" fill="#fff" opacity=".55"/><rect x="{x + 8}" y="{y - 46}" width="{w - 16}" height="16" fill="#fff" opacity=".35"/>'
            x += w + 3
        return out + f'<rect x="0" y="{y}" width="{W}" height="26" fill="#7B4F2C"/><rect x="0" y="{y + 26}" width="{W}" height="14" fill="#000" opacity=".25"/>'
    return f"""<defs>{grad('k', [(0, '#4A3222'), (1, '#33221A')])}<radialGradient id="v" cx=".5" cy=".5" r=".62"><stop offset="0" stop-color="#1B120D" stop-opacity=".78"/>
    <stop offset=".55" stop-color="#1B120D" stop-opacity=".45"/><stop offset="1" stop-color="#1B120D" stop-opacity=".08"/></radialGradient></defs>
    <rect width="{W}" height="{H}" fill="url(#k)"/>{shelf(250, 215)}{shelf(530, 220)}{shelf(810, 220)}{shelf(1056, 190)}<rect width="{W}" height="{H}" fill="url(#v)"/>"""


def computer():
    rnd = random.Random(8)
    out = ""
    for side in (0, 1):
        for i in range(17):
            y = 40 + i * 62
            a, b = rnd.randint(110, 300), rnd.randint(60, 190)
            dy = rnd.choice([-62, 62, 0]) * (1 if 60 < y < 1000 else 0)
            x = lambda v: v if side == 0 else W - v
            end = a + abs(dy) + b
            out += f'<path d="M{x(-5)},{y} H{x(a)} L{x(a + abs(dy))},{y + dy} H{x(end)}" fill="none" stroke="#55D6E8" stroke-width="4" opacity=".55"/>'
            out += f'<circle cx="{x(end + 10)}" cy="{y + dy}" r="10" fill="none" stroke="#9CF0FA" stroke-width="4" opacity=".8"/>'
    dots = "".join(f'<circle cx="{x}" cy="{y}" r="2" fill="#7FD8EA" opacity=".16"/>' for x in range(20, W, 48) for y in range(20, H, 48))
    return f"""<defs><radialGradient id="c" cx=".5" cy=".5" r=".8"><stop offset="0" stop-color="#155A86"/><stop offset="1" stop-color="#07233E"/></radialGradient></defs>
    <rect width="{W}" height="{H}" fill="url(#c)"/>{dots}{out}"""


def mountains():
    rnd = random.Random(21)
    layers = "".join(f'<path d="{ridge(rnd, b, a, s, False)}" fill="{c}"/>' for b, a, s, c in
                     [(620, 110, 190, "#8C6BA8"), (730, 90, 150, "#694F8E"), (840, 70, 130, "#473A73")])
    trees = "".join(f'<path d="M{x},{y} l{-w},{h} h{2 * w} Z" fill="#231F47"/>' for x, y, w, h in
                    ((x, rnd.randint(850, 910), rnd.randint(22, 36), 260) for x in range(0, W + 40, 38)))
    return f"""<defs>{grad('s', [(0, '#2D4A86'), (.45, '#A8658F'), (.75, '#F2A272')])}<radialGradient id="u"><stop offset="0" stop-color="#FFF1C9"/><stop offset=".3" stop-color="#FFD58F" stop-opacity=".8"/>
    <stop offset="1" stop-color="#FFB37A" stop-opacity="0"/></radialGradient></defs><rect width="{W}" height="{H}" fill="url(#s)"/>
    <circle cx="1450" cy="520" r="330" fill="url(#u)"/>{layers}{trees}<path d="{ridge(rnd, 1040, 14, 200)}" fill="#1B1838"/>"""


def desert():
    rnd = random.Random(5)
    dunes = [("#E9B06B", 690, 60, 420), ("#D8924D", 800, 60, 380), ("#BE7438", 910, 45, 460), ("#94552A", 1010, 26, 360)]
    body = "".join(f'<path d="{ridge(rnd, b, a, s)}" fill="{c}"/>' for c, b, a, s in dunes)

    def palm(x, y, k):
        leaves = "".join(f'<path d="M0,0 Q{70 * math.cos(t) - 6:.0f},{-60 + 50 * math.sin(t):.0f} {150 * math.cos(t):.0f},{20 + 60 * math.sin(t):.0f} Q{66 * math.cos(t):.0f},{-28 + 50 * math.sin(t):.0f} 0,0 Z"/>'
                         for t in [math.radians(d) for d in (-150, -115, -65, -30, 0, 28, 152, 180)])
        return f'<g transform="translate({x} {y}) scale({k})" fill="#3F2A1D"><path d="M-9,0 Q-26,150 -14,330 H16 Q2,150 9,0 Z"/>{leaves}</g>'
    return f"""<defs>{grad('s', [(0, '#1F5E8C'), (.4, '#5FA3BF'), (.66, '#F6D9A2')])}</defs><rect width="{W}" height="{H}" fill="url(#s)"/>
    <circle cx="430" cy="300" r="84" fill="#FFF3CF" opacity=".95"/><circle cx="430" cy="300" r="140" fill="#FFF3CF" opacity=".18"/>{body}
    {palm(1600, 640, 1.05)}{palm(1740, 720, .8)}{palm(170, 760, .8)}"""


def night():
    rnd = random.Random(3)
    stars = "".join(f'<circle cx="{rnd.randint(0, W)}" cy="{rnd.randint(0, 800)}" r="{rnd.choice([1.2, 1.6, 2, 2.8, 3.6])}" fill="#fff" opacity="{rnd.uniform(.35, 1):.2f}"/>' for _ in range(330))
    return f"""<defs>{grad('s', [(0, '#0A1233'), (.6, '#1E2F6B'), (1, '#4A5CA0')])}<mask id="m"><rect width="{W}" height="{H}" fill="#fff"/><circle cx="1610" cy="190" r="92" fill="#000"/></mask>
    <filter id="g"><feGaussianBlur stdDeviation="60"/></filter></defs><rect width="{W}" height="{H}" fill="url(#s)"/>
    <ellipse cx="800" cy="380" rx="820" ry="90" transform="rotate(-18 800 380)" fill="#8FA2E8" opacity=".22" filter="url(#g)"/>{stars}
    <circle cx="1560" cy="220" r="105" fill="#FBF3D0" mask="url(#m)"/>
    <path d="{ridge(rnd, 890, 50, 260)}" fill="#15224F"/><path d="{ridge(rnd, 980, 40, 220)}" fill="#0B1433"/>"""


def pattern():
    """Eight-pointed stars, as on zellige tiles."""
    size, cells = 160, ""
    for r in range(-1, H // size + 2):
        for c in range(-1, W // size + 2):
            x, y = c * size + 80, r * size + 60
            d = math.hypot(x - W / 2, (y - H / 2) * 1.5) / 1000
            o = max(.10, min(.75, d))
            star = " ".join(f"{x + q * math.cos(math.pi * k / 8):.1f},{y + q * math.sin(math.pi * k / 8):.1f}"
                            for k in range(16) for q in [74 if k % 2 == 0 else 56.6])
            inner = " ".join(f"{x + q * math.cos(math.pi * k / 8 + math.pi / 8):.1f},{y + q * math.sin(math.pi * k / 8 + math.pi / 8):.1f}"
                             for k in range(16) for q in [38 if k % 2 == 0 else 25])
            cells += f'<g opacity="{o:.2f}" fill="none" stroke="#E7C77B" stroke-width="3.5"><polygon points="{star}"/><polygon points="{inner}" fill="#E7C77B" fill-opacity=".35"/>'
            cells += f'<path d="M{x + 74},{y} h{size - 148} M{x},{y + 74} v{size - 148} M{x + 52},{y + 52} l56,56 M{x + 108},{y + 52} l-56,56"/></g>'
    return f"""<defs><radialGradient id="c" cx=".5" cy=".5" r=".75"><stop offset="0" stop-color="#137066"/><stop offset="1" stop-color="#073B3A"/></radialGradient></defs>
    <rect width="{W}" height="{H}" fill="url(#c)"/>{cells}"""


ALL = [blackboard, notebook, books, computer, mountains, desert, night, pattern]


def chrome():
    for base in (os.environ.get("ProgramFiles", ""), os.environ.get("ProgramFiles(x86)", "")):
        p = os.path.join(base, "Google", "Chrome", "Application", "chrome.exe")
        if os.path.exists(p):
            return p
    sys.exit("Chrome not found")


def main():
    os.makedirs(OUT, exist_ok=True)
    wanted = sys.argv[1:]
    tmp = tempfile.mkdtemp()
    try:
        for f in ALL:
            if wanted and f.__name__ not in wanted:
                continue
            html, png = os.path.join(tmp, "a.html"), os.path.join(tmp, f.__name__ + ".png")
            with open(html, "w", encoding="utf-8") as h:
                h.write(f'<body style="margin:0;overflow:hidden"><svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" style="display:block">{f()}</svg>')
            subprocess.run([chrome(), "--headless", "--disable-gpu", "--hide-scrollbars", f"--user-data-dir={tmp}\\profile", f"--window-size={W},{H}",
                            f"--screenshot={png}", "file:///" + html.replace("\\", "/")], check=True, capture_output=True, timeout=60)
            jpg = os.path.join(OUT, f.__name__ + ".jpg")
            Image.open(png).convert("RGB").resize((W, H)).save(jpg, quality=70 if f is pattern else 82, optimize=True, progressive=False)
            print(f.__name__, os.path.getsize(jpg) // 1024, "KB")

    finally:
        shutil.rmtree(tmp, ignore_errors=True)  # Chrome may still hold a cache file


if __name__ == "__main__":
    main()
