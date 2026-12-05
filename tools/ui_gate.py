"""UI quality gate screens for Windows (AL1-SPEC-0014 §10-§12; heygenda-strategy quality/TEST-MATRIX.md).

Runs the built app's own snapshot mode (--snapshot) in a throwaway --home folder per run, with the shared synthetic
dataset imported through the app's Tasks → Import validation (--import-todo) and the clock fixed to the dataset's day
(--clock), for every screen x theme x window size:

- the geometry report (<png>.txt, Shell/GeometryCheck: header and toolbar heights, insets, overflow, overlaps) has no
  FAIL line;
- the accessibility report (<png>.a11y.txt, Shell/AccessibilityCheck: spoken names, 24x24 targets, nothing cut at the
  window's side) has no problem;
- with A1_VISUAL=1 (CI job ui-visual on the fixed windows-latest image), the 100 % pictures are compared with the
  reviewed baselines in tests/ui-baselines/ (a pixel differs when a channel moves by more than 24; at most 0.1 %).

    python -I tools/ui_gate.py [path\\to\\HeyGenda.exe]     # pictures and reports in artifacts/ui-gate/
"""

from __future__ import annotations

import datetime as dt
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import uuid
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "artifacts" / "ui-gate"
BASELINES = ROOT / "tests" / "ui-baselines"
DATASET = ROOT / "tests" / "ui-dataset.json"
TODAY = dt.date(2026, 11, 30)
CLOCK = "2026-11-30T10:00:00+01:00"
SIZES = {"compact": (1024, 640, "1"), "laptop": (1366, 768, "1.25"), "desktop": (1920, 1080, "1.5")}
VISUAL_SIZE = "compact"  # baselines at 100 % (the larger sizes are checked for geometry and accessibility)
# What each snapshot's report must say it shows (workspace, To-do view, open task), so a wrong option cannot pass as
# the right screen.
EXPECT = {
    "myday": {"workspace": "To-do", "view": "smart:MyDay"},
    "planned": {"workspace": "To-do", "view": "smart:Planned"},
    "list": {"workspace": "To-do", "view": "list:"},
    "task": {"workspace": "To-do", "view": "list:", "detail": "Make a packing list"},
    "notes": {"workspace": "Notes"},
    "calendar": {"workspace": "Calendar"},
}
SCREENS = {
    "myday": ["--open=To-do", "--select=smart:MyDay"],
    "planned": ["--open=To-do", "--select=smart:Planned"],
    "list": ["--open=To-do", "--select=list-name:Summer vacation"],
    "task": ["--open=To-do", "--select=list-name:Summer vacation", "--detail=Make a packing list"],
    # A new profile is To-do only (Todo-first desktop spec): screens of the optional modules turn them on for the run.
    "notes": ["--features=mail,notes", "--open=Notes"],
    "calendar": ["--features=mail,notes", "--open=Calendar"],
    "settings": ["--open=To-do", "--dialog=settings"],  # opens on Settings > Features
}


def todo_document() -> dict:
    """The dataset as an Hey Genda to-do export (the format Tasks → Import reads), with fixed ids and times."""
    data = json.loads(DATASET.read_text(encoding="utf-8"))
    counter = iter(range(1, 10_000))
    start = dt.datetime(2026, 11, 30, 8, 0, tzinfo=dt.timezone.utc)

    def stamp() -> str:
        return (start + dt.timedelta(seconds=next(counter))).isoformat().replace("+00:00", "Z")

    def ident() -> str:
        return uuid.uuid5(uuid.NAMESPACE_URL, f"heygenda-ui-gate/{next(counter)}").hex

    def day(n: int) -> str:
        return (TODAY + dt.timedelta(days=n)).isoformat()

    def task(t: dict, list_id: str, my_day: bool, position: int) -> dict:
        created = stamp()
        out = {"id": ident(), "listId": list_id, "title": t["title"], "notes": "", "completed": bool(t.get("done")),
               "important": bool(t.get("important")), "position": position, "createdUtc": created, "modifiedUtc": created,
               "subtasks": [{"id": ident(), "title": s, "completed": False} for s in t.get("steps", [])],
               "reminders": [], "attachments": []}
        if t.get("done"):
            out["completedUtc"] = created
        if "due" in t:
            out["dueDate"] = day(t["due"])
        elif t.get("repeat"):
            out["dueDate"] = day(0)  # as the app does: choosing Repeat on a task without a date makes it due today
        if my_day:
            out["myDayDate"] = day(0)
        if t.get("repeat") == "weekly":
            out["recurrence"] = {"frequency": "Weekly", "interval": 1, "daysOfWeek": []}
        return out

    lists, tasks = [], []
    for i, l in enumerate(data["lists"]):
        entry = {"id": ident(), "name": l["name"], "position": i, "createdUtc": stamp()}
        lists.append(entry)
        tasks += [task(t, entry["id"], False, j) for j, t in enumerate(l["tasks"])]
    for j, t in enumerate(data["myDay"]):
        list_id = next(l["id"] for l in lists if l["name"] == t["list"]) if t.get("list") else ""
        tasks.append(task(t, list_id, True, 100 + j))
    return {"format": "alondra1-todo", "version": 1, "exportedUtc": stamp(), "groups": [], "lists": lists, "tasks": tasks, "history": []}


def read_png(path: Path) -> tuple[int, int, bytes]:
    """Width, height and RGBA bytes of an 8-bit RGB or RGBA, non-interlaced PNG (what the app's snapshot writes)."""
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"{path} is not a PNG")
    pos, idat, width = 8, b"", 0
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        chunk = data[pos + 8:pos + 8 + length]
        if kind == b"IHDR":
            width, height, depth, color, _, _, interlace = struct.unpack(">IIBBBBB", chunk)
            if depth != 8 or color not in (2, 6) or interlace:
                raise ValueError(f"{path}: unsupported PNG (depth {depth}, color {color}, interlace {interlace})")
            bpp = 4 if color == 6 else 3
        elif kind == b"IDAT":
            idat += chunk
        pos += 12 + length
    raw = zlib.decompress(idat)
    stride = width * bpp
    out = bytearray(width * height * 4)
    prev = bytearray(stride)
    for y in range(height):
        f = raw[y * (stride + 1)]
        line = bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
        for i in range(stride):
            a = line[i - bpp] if i >= bpp else 0
            b = prev[i]
            c = prev[i - bpp] if i >= bpp else 0
            if f == 1:
                line[i] = (line[i] + a) & 0xFF
            elif f == 2:
                line[i] = (line[i] + b) & 0xFF
            elif f == 3:
                line[i] = (line[i] + (a + b) // 2) & 0xFF
            elif f == 4:
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[i] = (line[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 0xFF
        for x in range(width):
            px = line[x * bpp:(x + 1) * bpp]
            out[(y * width + x) * 4:(y * width + x) * 4 + 4] = px if bpp == 4 else px + b"\xff"
        prev = line
    return width, height, bytes(out)


def visual_problem(actual: Path, baseline: Path) -> str | None:
    if not baseline.exists():
        return f"no reviewed baseline tests/ui-baselines/{baseline.name} (run the ci workflow with visual_candidates)"
    w1, h1, a = read_png(actual)
    w2, h2, b = read_png(baseline)
    if (w1, h1) != (w2, h2):
        return f"size {w1}x{h1}, baseline {w2}x{h2}"
    differing = sum(1 for i in range(0, len(a), 4) if a[i:i + 4] != b[i:i + 4]
                    and max(abs(a[i + k] - b[i + k]) for k in range(4)) > 24)
    ratio = differing / (w1 * h1)
    return f"{ratio * 100:.2f} % of pixels differ from the baseline" if ratio > 0.001 else None


def find_exe(argv: list[str]) -> Path:
    if argv:
        return Path(argv[0]).resolve()
    found = sorted((ROOT / "src" / "HeyGenda.App" / "bin").rglob("HeyGenda.exe"), key=lambda p: p.stat().st_mtime, reverse=True)
    if not found:
        raise SystemExit("no HeyGenda.exe: build first (dotnet build HeyGenda.slnx -c Release)")
    return found[0]


def main(argv: list[str]) -> int:
    exe = find_exe(argv)
    visual = os.environ.get("A1_VISUAL") == "1"
    shutil.rmtree(OUT, ignore_errors=True)
    OUT.mkdir(parents=True)
    work = Path(tempfile.mkdtemp(prefix="heygenda-ui-gate-"))
    doc = work / "dataset.atodo.json"
    doc.write_text(json.dumps(todo_document(), indent=2), encoding="utf-8")
    problems, runs = [], 0
    for size, (width, height, scale) in SIZES.items():
        (OUT / size).mkdir()
        for theme in ("light", "dark"):
            for screen, extra in SCREENS.items():
                name = f"{screen}-{theme}"
                png = OUT / size / f"{name}.png"
                home = work / f"{size}-{name}"
                args = [str(exe), f"--home={home}", f"--import-todo={doc}", f"--theme={theme}", f"--clock={CLOCK}",
                        f"--width={width}", f"--height={height}", f"--scale={scale}", *extra, f"--snapshot={png}", "--exit"]
                runs += 1
                label = f"{size} {name}"
                try:
                    subprocess.run(args, timeout=120, check=False)
                except subprocess.TimeoutExpired:
                    problems.append(f"{label}: timed out")
                    continue
                if not png.exists():
                    problems.append(f"{label}: no snapshot (logs in {home / 'logs'})")
                    continue
                geometry = Path(str(png) + ".txt")
                if geometry.exists():
                    lines = geometry.read_text(encoding="utf-8-sig").splitlines()
                    problems += [f"{label}: {line}" for line in lines if line.startswith("FAIL ")]
                    shown = dict(line.split("=", 1) for line in lines if "=" in line and not line.startswith(("ok ", "FAIL ")))
                    for key, want in EXPECT.get(screen, {}).items():
                        if not shown.get(key, "").startswith(want):
                            problems.append(f"{label}: shows {key}={shown.get(key)!r}, expected {want!r}")
                a11y = Path(str(png) + ".a11y.txt")
                if a11y.exists():
                    lines = a11y.read_text(encoding="utf-8-sig").splitlines()
                    problems += [f"{label}: {line}" for line in lines[1:]]
                    print(f"ok   {label}: {lines[0] if lines else ''}" if len(lines) <= 1 else f"FAIL {label}", flush=True)
                elif "--dialog=settings" not in extra:
                    problems.append(f"{label}: no accessibility report")
                if visual and size == VISUAL_SIZE:
                    problem = visual_problem(png, BASELINES / f"{name}.png")
                    if problem:
                        problems.append(f"{label}: {problem}")
    shutil.rmtree(work, ignore_errors=True)
    (OUT / "report.json").write_text(json.dumps({"runs": runs, "visual": visual, "problems": problems}, indent=2), encoding="utf-8")
    for p in problems:
        print("FAIL " + p)
    print(f"ui gate: {runs} snapshots, {len(problems)} problem(s){'' if visual else ' (visual comparison not run: A1_VISUAL=1 in CI)'}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
