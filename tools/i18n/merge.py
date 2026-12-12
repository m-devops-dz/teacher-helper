"""python tools/i18n/merge.py FILE.py: FILE defines T = [(en, fr, ru), ...] in the order of `l10n.py missing en`;
fills those keys in lang\\en.json, fr.json, ru.json. Checks the {0} placeholders match the Arabic."""
import json, os, re, runpy, sys
sys.stdout.reconfigure(encoding="utf-8")
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
P = re.compile(r"\{\d+(?:[,:][^}]*)?\}")
def path(c): return os.path.join(ROOT, "lang", c + ".json")
data = {c: json.load(open(path(c), encoding="utf-8")) for c in ("en", "fr", "ru")}
keys = [k for k, v in data["en"].items() if not v]
T = runpy.run_path(sys.argv[1])["T"]
if len(T) > len(keys):
    sys.exit(f"{len(T)} translations for {len(keys)} keys")
keys = keys[:len(T)]  # a batch: the first untranslated keys, in order
bad = 0
for k, row in zip(keys, T):
    for c, text in zip(("en", "fr", "ru"), row):
        if sorted(P.findall(k)) != sorted(P.findall(text)):
            print(f"placeholders differ ({c}): {k!r} -> {text!r}"); bad += 1
        data[c][k] = text
if bad: sys.exit("not saved")
for c, d in data.items():
    with open(path(c), "w", encoding="utf-8", newline="\n") as h:
        json.dump(d, h, ensure_ascii=False, indent=1); h.write("\n")
print(f"{len(keys)} keys filled")
