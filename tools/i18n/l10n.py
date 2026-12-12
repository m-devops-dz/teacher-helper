r"""Translation helper for MyClassRoom (Shared/L10n.cs).

  python tools/i18n/l10n.py wrap FILE...   wraps the Arabic string literals of these C# files in L.T(...):
                                           "نص" -> L.T("نص"),  $"نص {x}" -> L.T("نص {0}", x)
                                           Skipped: Log.* lines, const, case labels, attributes, lines marked
                                           // no-l10n, literals already inside L.T(.
  python tools/i18n/l10n.py extract        collects every L.T("...") / {sh:T '...'} key of src\ into lang\*.json
                                           (keeps the translations already there, drops the keys no longer used)
  python tools/i18n/l10n.py missing LANG   lists the keys with no translation in lang\LANG.json
"""
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
LANGS = ["en", "fr", "ru"]
ARABIC = re.compile(r"[؀-ۿ]")


# ---------------------------------------------------------------- C# lexer (strings only)

class Lit:
    def __init__(self, start, end, kind, raw):
        self.start, self.end, self.kind, self.raw = start, end, kind, raw  # kind: s, v, i, iv


def scan(src, pos=0, stop=None):
    """Yields the top-level string literals of src from pos (skips comments and char literals)."""
    n = len(src)
    i = pos
    depth = 0
    while i < n:
        c = src[i]
        if stop is not None and depth == 0 and c in stop:
            return
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        if src.startswith("//", i):
            j = src.find("\n", i)
            i = n if j < 0 else j
            continue
        if src.startswith("/*", i):
            j = src.find("*/", i + 2)
            i = n if j < 0 else j + 2
            continue
        if c == "'":
            j = i + 1
            while j < n and src[j] != "'":
                j += 2 if src[j] == "\\" else 1
            i = j + 1
            continue
        m = re.match(r'(\$@|@\$|\$|@)?"', src[i:i + 3])
        if m:
            prefix = m.group(1) or ""
            interp = "$" in prefix
            verbatim = "@" in prefix
            j = i + len(prefix) + 1
            while j < n:
                ch = src[j]
                if verbatim and ch == '"':
                    if j + 1 < n and src[j + 1] == '"':
                        j += 2
                        continue
                    break
                if not verbatim and ch == "\\":
                    j += 2
                    continue
                if not verbatim and ch == '"':
                    break
                if interp and ch == "{":
                    if src.startswith("{{", j):
                        j += 2
                        continue
                    j = hole_end(src, j + 1)
                    continue
                j += 1
            kind = ("iv" if verbatim else "i") if interp else ("v" if verbatim else "s")
            yield Lit(i, j + 1, kind, src[i:j + 1])
            i = j + 1
            continue
        i += 1


def hole_end(src, j):
    """Index just after the '}' closing an interpolation hole that starts at j."""
    depth = 0
    n = len(src)
    while j < n:
        c = src[j]
        if c == '"' or src.startswith('$"', j) or src.startswith('@"', j):
            lit = next(scan(src, j), None)
            if lit is not None and lit.start == j:
                j = lit.end
                continue
        if c in "([{":
            depth += 1
        elif c in ")]":
            depth -= 1
        elif c == "}":
            if depth == 0:
                return j + 1
            depth -= 1
        j += 1
    return n


def split_interpolated(raw, verbatim):
    """$"a {x:N0} b" -> ('a {0:N0} b', ['x'])."""
    body = raw[raw.index('"') + 1:-1]
    out, args = [], []
    i = 0
    while i < len(body):
        if body.startswith("{{", i) or body.startswith("}}", i):
            out.append(body[i:i + 2])
            i += 2
            continue
        if body[i] == "{":
            end = hole_end(body, i + 1)
            hole = body[i + 1:end - 1]
            expr, spec = split_hole(hole)
            out.append("{" + str(len(args)) + spec + "}")
            args.append(expr.strip())
            i = end
            continue
        out.append(body[i])
        i += 1
    return ("@" if verbatim else "") + '"' + "".join(out) + '"', args


def split_hole(hole):
    """'x,5:N0' -> ('x', ',5:N0'): the first ',' or ':' outside brackets and strings."""
    depth = 0
    i = 0
    while i < len(hole):
        c = hole[i]
        if c == '"' or hole.startswith('$"', i) or hole.startswith('@"', i):
            lit = next(scan(hole, i), None)
            if lit is not None and lit.start == i:
                i = lit.end
                continue
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        elif c == "?" and depth == 0:
            depth += 100  # ternary: its ':' is not a format
        elif c == ":" and depth >= 100:
            depth -= 100
        elif c in ",:" and depth == 0:
            return hole[:i], hole[i:]
        i += 1
    return hole, ""


# ---------------------------------------------------------------- wrap

SKIP_LINE = re.compile(r"\bLog\.(Info|Error|Warn)\b|L\.IsDefault\(|\bconst\s+string\b|^\s*case\s|^\s*\[|no-l10n")


def line_of(src, pos):
    a = src.rfind("\n", 0, pos) + 1
    b = src.find("\n", pos)
    return src[a:b if b >= 0 else len(src)]


def wrap_text(src):
    out = []
    last = 0
    count = 0
    for lit in scan(src):
        if not ARABIC.search(lit.raw):
            continue
        before = src[max(0, lit.start - 4):lit.start]
        if before.endswith("L.T("):
            # already wrapped: still wrap literals inside the arguments of an interpolation? (none: L.T takes plain)
            continue
        if SKIP_LINE.search(line_of(src, lit.start)):
            continue
        out.append(src[last:lit.start])
        out.append(convert(lit))
        last = lit.end
        count += 1
    out.append(src[last:])
    return "".join(out), count


def convert(lit):
    if lit.kind in ("s", "v"):
        return "L.T(" + lit.raw + ")"
    fmt, args = split_interpolated(lit.raw, lit.kind == "iv")
    args = [wrap_text(a)[0] for a in args]
    if not args:
        return "L.T(" + fmt + ")"
    return "L.T(" + fmt + ", " + ", ".join(args) + ")"


XAML_ATTR = re.compile(r'(\s(?:Content|Header|Text|Title|ToolTip|Value)=)"([^"{][^"]*)"')
XAML_RTL = re.compile(r'FlowDirection="RightToLeft"|(<Setter Property="FlowDirection" Value=)"RightToLeft"')


def wrap_xaml(src):
    """Text="نص" -> Text="{sh:T 'نص'}"; FlowDirection="RightToLeft" -> the program's direction."""
    count = 0

    def attr(m):
        nonlocal count
        if not ARABIC.search(m.group(2)):
            return m.group(0)
        count += 1
        return m.group(1) + '"{sh:T \'' + m.group(2).replace("\\", "\\\\").replace("'", "\\'") + '\'}"'

    src = XAML_ATTR.sub(attr, src)
    src = XAML_RTL.sub(lambda m: (m.group(1) + '"{x:Static sh:L.Flow}"') if m.group(1) else 'FlowDirection="{x:Static sh:L.Flow}"', src)
    if count and 'xmlns:sh=' not in src:
        src = re.sub(r'(xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml")', r'\1\n        xmlns:sh="clr-namespace:TeacherHelper.Shared"', src, count=1)
    return src, count


def wrap(files):
    for f in files:
        with open(f, encoding="utf-8-sig") as h:
            src = h.read()
        new, count = wrap_xaml(src) if f.endswith(".xaml") else wrap_text(src)
        if count and f.endswith(".cs") and "using TeacherHelper.Shared;" not in new and "namespace TeacherHelper.Shared" not in new:
            new = "using TeacherHelper.Shared;\n" + new
        if new != src:
            with open(f, "w", encoding="utf-8-sig" if open(f, "rb").read(3) == b"\xef\xbb\xbf" else "utf-8", newline="") as h:
                h.write(new)
        print(f"{count:4}  {os.path.relpath(f, ROOT)}")


# ---------------------------------------------------------------- extract

def unescape(raw):
    if raw.startswith("@"):
        return raw[2:-1].replace('""', '"')
    return json.loads(raw.replace("\\'", "'")) if True else raw


def keys_in_cs(src):
    for lit in scan(src):
        if src[max(0, lit.start - 4):lit.start] == "L.T(" and lit.kind in ("s", "v"):
            yield unescape(lit.raw)


XAML_T = re.compile(r"\{sh:T\s+'((?:[^'\\]|\\.)*)'\s*\}")


def all_keys():
    keys = []
    seen = set()
    for base, dirs, files in os.walk(os.path.join(ROOT, "src")):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj", "target") and not d.endswith(".Rust")]
        for name in sorted(files):
            path = os.path.join(base, name)
            if name.endswith(".cs"):
                with open(path, encoding="utf-8-sig") as h:
                    found = list(keys_in_cs(h.read()))
            elif name.endswith(".xaml"):
                with open(path, encoding="utf-8-sig") as h:
                    found = [html_unescape(re.sub(r"\\(.)", r"\1", k)) for k in XAML_T.findall(h.read())]
            else:
                continue
            for k in found:
                if k not in seen:
                    seen.add(k)
                    keys.append(k)
    return keys


def html_unescape(s):
    import html
    return html.unescape(s)


def lang_path(code):
    return os.path.join(ROOT, "lang", code + ".json")


def load(code):
    p = lang_path(code)
    if not os.path.exists(p):
        return {}
    with open(p, encoding="utf-8") as h:
        return json.load(h)


def save(code, data):
    os.makedirs(os.path.dirname(lang_path(code)), exist_ok=True)
    with open(lang_path(code), "w", encoding="utf-8", newline="\n") as h:
        json.dump(data, h, ensure_ascii=False, indent=1)
        h.write("\n")


def extract():
    keys = all_keys()
    for code in LANGS:
        old = load(code)
        new = {k: old.get(k, "") for k in keys}
        save(code, new)
        missing = sum(1 for v in new.values() if not v)
        dropped = len([k for k in old if k not in new])
        print(f"{code}: {len(new)} keys, {missing} untranslated, {dropped} dropped")


def missing(code):
    for k, v in load(code).items():
        if not v:
            print(json.dumps(k, ensure_ascii=False))


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    cmd = sys.argv[1] if len(sys.argv) > 1 else ""
    if cmd == "wrap":
        wrap(sys.argv[2:])
    elif cmd == "dry":
        for f in sys.argv[2:]:
            src = open(f, encoding="utf-8-sig").read()
            for lit in scan(src):
                if ARABIC.search(lit.raw):
                    skip = src[max(0, lit.start - 4):lit.start] == "L.T(" or SKIP_LINE.search(line_of(src, lit.start))
                    print(("SKIP " if skip else "     ") + (lit.raw if skip else convert(lit)))
    elif cmd == "extract":
        extract()
    elif cmd == "missing":
        missing(sys.argv[2])
    else:
        print(__doc__)
