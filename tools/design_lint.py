"""Design-system checks for the Windows app (AL1-SPEC-0014 §11.3; heygenda-strategy quality/UI-QUALITY-GATE.md).

- Every brush in Themes/Light.xaml and Themes/Dark.xaml equals what design/token-map.json says: a design-system token
  of the pinned version (with an optional alpha byte) or a reasoned exception; both themes define the same brushes.
- No color literals elsewhere in src/HeyGenda.App (XAML hex values, Color.FromRgb/FromArgb, Colors.X, Brushes.X, "#hex"
  strings) unless a sourceExceptions entry with a reason covers the line; no gradient brushes.
- The tag palette in Tags/TagUi.cs equals the map's; the brush pairs drawn on each other meet WCAG contrast in both
  themes; tags 3:1 on the surface.
- The pinned token files carry the version in design/DESIGN_SYSTEM_VERSION.

    python -I tools/design_lint.py      # exit 1 with a list of problems
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "HeyGenda.App"
THEMES = {"light": APP / "Themes" / "Light.xaml", "dark": APP / "Themes" / "Dark.xaml"}
TAG_UI = APP / "Tags" / "TagUi.cs"
XAML_HEX = re.compile(r"\"#[0-9A-Fa-f]{6,8}\"")
CS_LITERAL = re.compile(r"Color\.From(?:Rgb|Argb)\(|(?<![\w.])Colors\.[A-Z]\w+|(?<![\w.])Brushes\.[A-Z]\w+|\"#[0-9A-Fa-f]{6,8}\"")
GRADIENT = re.compile(r"(Linear|Radial)GradientBrush")


def load() -> dict:
    return {
        "version": (ROOT / "design" / "DESIGN_SYSTEM_VERSION").read_text(encoding="utf-8").strip(),
        "tokens": json.loads((ROOT / "design" / "tokens" / "colors.json").read_text(encoding="utf-8")),
        "map": json.loads((ROOT / "design" / "token-map.json").read_text(encoding="utf-8")),
    }


def resolve(ref, theme: str, ds: dict, name: str) -> str:
    """#AARRGGBB or #RRGGBB for a map entry in one theme. Raises ValueError for unknown, unapproved or bare exceptions."""
    if isinstance(ref, dict):
        if "value" in ref:
            if len(str(ref.get("reason", ""))) < 10:
                raise ValueError(f"{name}: an exception needs its reason")
            return ref["value"].upper()
        return resolve(ref[theme], theme, ds, name)
    token, _, alpha = ref.partition("@")
    token, _, forced = token.partition(".")
    entry = ds["tokens"]["color"].get(token)
    if entry is None:
        raise ValueError(f"{name}: unknown design token {token}")
    if entry.get("status") != "approved":
        raise ValueError(f"{name}: {token} is {entry.get('status')}, not approved")
    value = entry[forced or theme].upper()
    return ("#" + alpha.upper() + value[1:]) if alpha else value


def brushes(xaml: str) -> dict[str, str]:
    return {m.group(1): m.group(2).upper() for m in re.finditer(r'<SolidColorBrush x:Key="(\w+)" Color="(#[0-9A-Fa-f]{6,8})"', xaml)}


def opaque(value: str) -> str:
    return "#" + value[-6:]


def _lum(hex_color: str) -> float:
    h = hex_color.lstrip("#")[-6:]
    rgb = [int(h[i:i + 2], 16) / 255 for i in (0, 2, 4)]
    lin = [c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in rgb]
    return 0.2126 * lin[0] + 0.7152 * lin[1] + 0.0722 * lin[2]


def contrast(a: str, b: str) -> float:
    hi, lo = sorted((_lum(a), _lum(b)), reverse=True)
    return (hi + 0.05) / (lo + 0.05)


def theme_problems(ds: dict, themes: dict[str, dict[str, str]]) -> list[str]:
    out = []
    m = ds["map"]["brushes"]
    if set(themes["light"]) != set(themes["dark"]):
        out.append(f"Light.xaml and Dark.xaml define different brushes: {sorted(set(themes['light']) ^ set(themes['dark']))}")
    for theme, found in themes.items():
        for name, value in found.items():
            if name not in m:
                out.append(f"{theme}: {name} {value} is not in design/token-map.json (map it to a token or a reasoned exception)")
                continue
            try:
                want = resolve(m[name], theme, ds, name)
            except ValueError as e:
                out.append(str(e))
                continue
            if want != value:
                out.append(f"{theme}: {name} is {value}, the design system gives {want}")
        for name in m:
            if not name.startswith("$") and name not in found:
                out.append(f"{theme}: design/token-map.json maps {name}, which the theme no longer defines")
    return out


def source_problems(ds: dict) -> list[str]:
    out = []
    exceptions = ds["map"]["sourceExceptions"]
    for e in exceptions:
        if len(e.get("reason", "")) < 10:
            out.append(f"sourceExceptions {e['file']}: needs its reason")
    files = [p for p in APP.rglob("*") if p.suffix in (".xaml", ".cs") and "obj" not in p.parts and "bin" not in p.parts
             and p not in THEMES.values()]
    for path in sorted(files):
        rel = path.relative_to(ROOT).as_posix()
        for n, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
            code = line.split("//")[0] if path.suffix == ".cs" else re.sub(r"<!--.*?-->", "", line)
            hit = (XAML_HEX.search(code) if path.suffix == ".xaml" else CS_LITERAL.search(code))
            if GRADIENT.search(code):
                out.append(f"{rel}:{n}: gradient (not part of the design system, L15)")
            if not hit or hit.group(0) in ("Colors.Transparent", "Brushes.Transparent"):
                continue
            if not any(e["file"] == rel and e["contains"] in line for e in exceptions):
                out.append(f"{rel}:{n}: color literal {hit.group(0)} (use a theme brush, or list a reasoned exception)")
    return out


def tag_palette() -> dict[str, dict[str, str]]:
    text = TAG_UI.read_text(encoding="utf-8-sig")
    out = {}
    for theme, name in (("light", "PaletteLight"), ("dark", "PaletteDark")):
        m = re.search(name + r" = new\(\)\s*\{(.*?)\};", text, re.S)
        out[theme] = {k: f"#{r}{g}{b}".upper() for k, r, g, b in
                      re.findall(r'\["(\w+)"\] = Color\.FromRgb\(0x(\w\w), 0x(\w\w), 0x(\w\w)\)', m.group(1) if m else "")}
    return out


def contrast_problems(ds: dict, themes: dict[str, dict[str, str]], tags: dict[str, dict[str, str]]) -> list[str]:
    out = []
    c = ds["map"]["contrast"]
    for theme in ("light", "dark"):
        if tags.get(theme) != {k: v.upper() for k, v in ds["map"]["tags"][theme].items()}:
            out.append(f"Tags/TagUi.cs: the {theme} tag palette differs from design/token-map.json")
    for theme, b in themes.items():
        for pairs, minimum in ((c["text"], 4.5), (c["nonText"], 3.0)):
            for fg, bg in pairs:
                ratio = contrast(opaque(b[fg]), opaque(b[bg]))
                if ratio < minimum:
                    out.append(f"{theme}: {fg} {b[fg]} on {bg} {b[bg]} is {ratio:.2f}:1, needs {minimum}:1")
        for name, value in tags.get(theme, {}).items():
            ratio = contrast(value, opaque(b["SurfaceBrush"]))
            if ratio < 3:
                out.append(f"{theme}: tag {name} {value} on SurfaceBrush is {ratio:.2f}:1, needs 3:1")
    return out


def pinned_problems(ds: dict) -> list[str]:
    out = []
    for name in ("colors", "typography", "spacing", "components"):
        v = json.loads((ROOT / "design" / "tokens" / f"{name}.json").read_text(encoding="utf-8")).get("$version")
        if v != ds["version"]:
            out.append(f"design/tokens/{name}.json is {v}, the pinned version is {ds['version']}")
    return out


def main() -> int:
    ds = load()
    themes = {t: brushes(p.read_text(encoding="utf-8-sig")) for t, p in THEMES.items()}
    problems = theme_problems(ds, themes) + source_problems(ds) + contrast_problems(ds, themes, tag_palette()) + pinned_problems(ds)
    for p in problems:
        print(p)
    print(f"design lint: ok (design system {ds['version']})" if not problems else f"design lint: {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
