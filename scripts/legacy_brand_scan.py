#!/usr/bin/env python3
"""Legacy-branding scanner (AL1-SPEC-0017 §21.1, D-021).

Fails when a tracked file, a tracked path, or an inspected build artifact contains the retired product name in any
case or common misspelling, unless a narrow allowlist entry covers that exact identifier in that file.

Canonical copy: heygenda-strategy `scripts/legacy_brand_scan.py`. Each repository carries an identical copy and its
own `.legacy-brand-allow.json`:

    {"entries": [
      {"path": "src/config.go",                 # file or glob (fnmatch on the repo-relative path, "/" separators)
       "match": "OLDNAME_[A-Z_]+",              # regex for the identifier that is allowed (required)
       "reason": "fallback for old environment files",
       "compatibility": "hosts deployed before the rename",
       "removal": "infra sets only HEYGENDA_* on every host"},
      {"path": "CHANGELOG.md", "historical": true, "reason": "dated history", "removal": "never"}
    ]}

Historical entries allow any legacy token in the matching files; they must name files, not directories ("dir/*"
patterns and "**" are rejected unless the entry also sets "match"). An entry that matches nothing is reported as stale
and fails the scan, so the allowlist cannot grow silently.

Usage:
    python3 scripts/legacy_brand_scan.py                 # tracked files and paths
    python3 scripts/legacy_brand_scan.py --artifact out/ # also scan build output (text, UTF-8 and UTF-16 strings)
    python3 scripts/legacy_brand_scan.py --self-test
Exit codes: 0 clean, 1 findings or stale entries, 2 invalid allowlist.
"""
from __future__ import annotations

import argparse
import fnmatch
import json
import os
import re
import subprocess
import sys
from pathlib import Path

# Retired name, its "1" variant, the org and misspellings (doubled letters, missing or swapped letters, digit o).
LEGACY = re.compile(r"(?i)a+l+[o0]+n+d+r+a+|a+l+[o0]+n+r+d+a+|a+l+[o0]+d+r+a+|a+l+a+n+d+r+a+")
ALLOW_FILE = ".legacy-brand-allow.json"
MAX_BYTES = 20 * 1024 * 1024
REQUIRED = ("path", "reason", "removal")


def load_allow(root: Path) -> list[dict]:
    f = root / ALLOW_FILE
    if not f.exists():
        return []
    data = json.loads(f.read_text(encoding="utf-8"))
    entries = data.get("entries", [])
    for i, e in enumerate(entries):
        missing = [k for k in REQUIRED if not e.get(k)]
        if missing:
            raise ValueError(f"{ALLOW_FILE} entry {i}: missing {', '.join(missing)}")
        if not e.get("historical") and not e.get("match"):
            raise ValueError(f"{ALLOW_FILE} entry {i} ({e['path']}): needs 'match' or 'historical': true")
        if not e.get("historical") and not e.get("compatibility"):
            raise ValueError(f"{ALLOW_FILE} entry {i} ({e['path']}): needs 'compatibility'")
        p = e["path"]
        if e.get("historical") and not e.get("match") and ("**" in p or p.endswith("/*") or p in ("*", ".")):
            raise ValueError(f"{ALLOW_FILE} entry {i}: historical entries must name files, not '{p}'")
        if e.get("match"):
            e["_re"] = re.compile(e["match"])
        e["_hits"] = 0
    return entries


def tracked(root: Path) -> list[str]:
    out = subprocess.run(["git", "ls-files", "-z"], cwd=root, capture_output=True, check=True).stdout
    return [p for p in out.decode("utf-8").split("\0") if p]


def strings_of(data: bytes) -> list[str]:
    """Text views of a file: UTF-8 (lossy) and, for binaries, UTF-16LE strings as .NET and Windows resources use."""
    views = [data.decode("utf-8", errors="replace")]
    if b"\0" in data[:8192]:
        views.append(data.decode("utf-16-le", errors="replace"))
        views.append(data[1:].decode("utf-16-le", errors="replace"))
    return views


def allowed(entries: list[dict], rel: str, line: str, token_span: tuple[int, int]) -> bool:
    for e in entries:
        if not fnmatch.fnmatchcase(rel, e["path"]):
            continue
        if e.get("historical") and not e.get("match"):
            e["_hits"] += 1
            return True
        for m in e["_re"].finditer(line):
            if m.start() <= token_span[0] and token_span[1] <= m.end():
                e["_hits"] += 1
                return True
    return False


def scan_text(entries: list[dict], rel: str, text: str, findings: list[str]) -> None:
    for n, line in enumerate(text.splitlines(), 1):
        for m in LEGACY.finditer(line):
            if not allowed(entries, rel, line, m.span()):
                findings.append(f"{rel}:{n}: {line.strip()[:160]}")


def scan(root: Path, artifacts: list[Path]) -> tuple[list[str], list[str]]:
    entries = load_allow(root)
    findings: list[str] = []
    files = tracked(root)
    for rel in files:
        if rel == ALLOW_FILE:
            continue
        if LEGACY.search(rel) and not allowed(entries, rel, rel, LEGACY.search(rel).span()):
            findings.append(f"{rel}: path contains a legacy name")
        p = root / rel
        if not p.is_file() or p.stat().st_size > MAX_BYTES:
            continue
        data = p.read_bytes()
        seen: set[str] = set()
        for text in strings_of(data):
            local: list[str] = []
            scan_text(entries, rel, text, local)
            for f in local:
                if f not in seen:
                    seen.add(f)
                    findings.append(f)
    for a in artifacts:
        for p in ([a] if a.is_file() else sorted(x for x in a.rglob("*") if x.is_file())):
            if p.stat().st_size > MAX_BYTES:
                continue
            rel = "artifact:" + p.as_posix()
            if LEGACY.search(p.name):
                findings.append(f"{rel}: artifact name contains a legacy name")
            for text in strings_of(p.read_bytes()):
                scan_text(entries, rel, text, findings)
    stale = [f"{ALLOW_FILE}: stale entry (matches nothing): {e['path']} {e.get('match', '(historical)')}"
             for e in entries if e["_hits"] == 0 and not e.get("optional")]
    return findings, stale


def self_test() -> int:
    import tempfile
    ok = True
    # Samples are assembled so that this file does not match itself.
    a, b = "Alo", "ndra"
    pos = [a + b + "1", (a + b).lower() + "1-api", (a + b).upper() + "1_DOMAIN", (a + b).lower() + "uno",
           "All" + "ondra", "Alon" + "rda", "al0" + b, "Alo" + "dra", "Ala" + b, "window." + (a + b).lower(),
           "data-" + (a + b).lower() + "-mark"]
    neg = ["Hey Genda", "heygenda-api", "HEYGENDA_DOMAIN", "agenda", "London", "Alexandra", "alone", "Andromeda"]
    for s in pos:
        if not LEGACY.search(s):
            print(f"self-test: should match: {s}"); ok = False
    for s in neg:
        if LEGACY.search(s):
            print(f"self-test: should not match: {s}"); ok = False
    with tempfile.TemporaryDirectory() as d:
        r = Path(d)
        subprocess.run(["git", "init", "-q"], cwd=r, check=True)
        old = a + b + "1"
        (r / "a.txt").write_text(f"Hey Genda\n{old.upper()}_DOMAIN fallback\n", encoding="utf-8")
        (r / "b.txt").write_text(f"Welcome to {old}\n", encoding="utf-8")
        (r / "c.bin").write_bytes("x\0".encode() + old.encode("utf-16-le"))
        (r / ALLOW_FILE).write_text(json.dumps({"entries": [
            {"path": "a.txt", "match": old.upper() + "_[A-Z_]+", "reason": "r", "compatibility": "c", "removal": "x"},
            {"path": "gone.txt", "match": "x", "reason": "r", "compatibility": "c", "removal": "x"}]}),
            encoding="utf-8")
        subprocess.run(["git", "add", "-A"], cwd=r, check=True)
        findings, stale = scan(r, [])
        if [f for f in findings if f.startswith("a.txt")]:
            print("self-test: allowlisted identifier reported"); ok = False
        if not [f for f in findings if f.startswith("b.txt")]:
            print("self-test: user-visible legacy name missed"); ok = False
        if not [f for f in findings if f.startswith("c.bin")]:
            print("self-test: UTF-16 string in binary missed"); ok = False
        if len(stale) != 1:
            print("self-test: stale entry not reported"); ok = False
        (r / ALLOW_FILE).write_text(json.dumps({"entries": [
            {"path": "docs/*", "historical": True, "reason": "r", "removal": "never"}]}), encoding="utf-8")
        try:
            load_allow(r)
            print("self-test: directory-wide historical entry accepted"); ok = False
        except ValueError:
            pass
    print("self-test: ok" if ok else "self-test: FAILED")
    return 0 if ok else 1


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--root", default=".")
    ap.add_argument("--artifact", action="append", default=[], help="build output file or folder to inspect")
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args()
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if args.self_test:
        return self_test()
    root = Path(args.root).resolve()
    try:
        findings, stale = scan(root, [Path(a) for a in args.artifact])
    except ValueError as e:
        print(f"legacy-brand: {e}")
        return 2
    for f in findings + stale:
        print(f)
    if findings or stale:
        print(f"legacy-brand: {len(findings)} unauthorised legacy references, {len(stale)} stale allowlist entries. "
              f"Rename them (D-021) or add a narrow entry to {ALLOW_FILE} with reason, compatibility and removal.")
        return 1
    print(f"legacy-brand: clean ({os.path.basename(str(root))})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
