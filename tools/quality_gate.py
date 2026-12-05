"""UI quality gate (AL1-SPEC-0014 §10; heygenda-strategy quality/UI-QUALITY-GATE.md). The same file in every app
repository; what it runs and which files count as UI-affecting come from ui-gate.json next to it (one level up).

    python -I tools/quality_gate.py               # run every required check on the staged snapshot, write the report
    python -I tools/quality_gate.py --check       # pre-commit: a passing report for exactly the staged tree?
    python -I tools/quality_gate.py --pre-push    # pre-push hook (reads the refs being pushed on stdin)
    python -I tools/quality_gate.py --show        # print the latest report

The report (.ui-quality/report.json and report.md) is bound to the staged tree (git write-tree), the pinned design-system
version and a hash of the gate configuration and test sources. A report for another tree, another configuration, a
failed or skipped required check, or a missing report is refused. Unstaged changes to UI files are refused too: the
gate tests what will be committed, nothing else. Hooks are a convenience; CI runs the same checks on the exact commit
and is authoritative. Never bypass them with --no-verify.
"""

from __future__ import annotations

import datetime as _dt
import fnmatch
import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
from pathlib import Path

VERSION = "1"
ROOT = Path(__file__).resolve().parent.parent
CONFIG = ROOT / "ui-gate.json"
REPORT_DIR = ROOT / ".ui-quality"
REPORT = REPORT_DIR / "report.json"
ZERO = "0" * 40


def load_config() -> dict:
    return json.loads(CONFIG.read_text(encoding="utf-8"))


def git(*args: str, check: bool = True) -> str:
    return subprocess.run(["git", *args], cwd=ROOT, check=check, capture_output=True, text=True).stdout.strip()


def is_ui(path: str, cfg: dict) -> bool:
    return any(path == p or (p.endswith("/") and path.startswith(p)) for p in cfg["uiPaths"])


def config_hash(cfg: dict, tree: str) -> str:
    """Hash of the gate itself (its configuration, this tool and the test sources it runs) as they are in `tree`: the
    staged tree for a report and a commit, the pushed commit's tree for pre-push, never the working copy."""
    h = hashlib.sha256()
    listed = git("ls-tree", "-r", "--name-only", tree).splitlines()
    files = set(cfg.get("configFiles", [])) | {"ui-gate.json", "tools/quality_gate.py"}
    for pattern in cfg.get("configGlobs", []):
        files |= {name for name in listed if fnmatch.fnmatchcase(name, pattern)}
    for name in sorted(files & set(listed)):
        h.update(name.encode())
        blob = subprocess.run(["git", "cat-file", "blob", f"{tree}:{name}"], cwd=ROOT, check=True, capture_output=True).stdout
        h.update(blob.replace(b"\r\n", b"\n"))
    return h.hexdigest()[:16]


def design_version(cfg: dict) -> str:
    return (ROOT / cfg["designVersionFile"]).read_text(encoding="utf-8").strip()


def unstaged_ui_files(cfg: dict) -> list[str]:
    files = git("diff", "--name-only").splitlines() + git("ls-files", "--others", "--exclude-standard").splitlines()
    return [f for f in files if is_ui(f, cfg)]


def problems_with(report: dict | None, tree: str, cfg_hash: str, version: str) -> list[str]:
    """Why a report does not allow this tree (empty when it does). Pure, so the refusals are unit-tested."""
    if not report:
        return ["no UI quality report: run `python -I tools/quality_gate.py` first"]
    out = []
    if report.get("tree") != tree:
        out.append(f"the report is for tree {str(report.get('tree'))[:12]}, the candidate is {tree[:12]} (stale report)")
    if report.get("configHash") != cfg_hash:
        out.append("the gate configuration or its tests changed since the report")
    if report.get("designSystem") != version:
        out.append("the pinned design-system version changed since the report")
    if report.get("status") != "passed":
        out.append(f"the report status is {report.get('status')!r}, not passed")
    for check in report.get("checks", []):
        if check.get("required") and check.get("status") != "passed":
            out.append(f"required check {check['name']!r} is {check.get('status')}")
    return out


def load_report() -> dict | None:
    try:
        return json.loads(REPORT.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def run(check: dict) -> dict:
    cmd = list(check["command"])
    if cmd[0].startswith("./") and os.name == "nt" and (ROOT / (cmd[0][2:] + ".bat")).exists():
        cmd[0] = str(ROOT / (cmd[0][2:] + ".bat"))  # ./gradlew → gradlew.bat
    else:
        cmd[0] = shutil.which(cmd[0]) or cmd[0]  # npm.cmd, dotnet.exe on Windows
    print(f"== {check['name']}: {' '.join(check['command'])}", flush=True)
    started = _dt.datetime.now(_dt.timezone.utc)
    env = {**os.environ, **check.get("env", {})}
    proc = subprocess.run(cmd, cwd=ROOT, env=env)
    seconds = round((_dt.datetime.now(_dt.timezone.utc) - started).total_seconds(), 1)
    return {"name": check["name"], "command": " ".join(check["command"]), "required": check.get("required", True),
            "seconds": seconds, "status": "passed" if proc.returncode == 0 else "failed"}


def tool_versions(cfg: dict) -> dict:
    out = {"os": platform.platform(), "python": platform.python_version()}
    for name, cmd in cfg.get("versions", {}).items():
        exe = shutil.which(cmd[0]) or cmd[0]
        try:
            out[name] = subprocess.run([exe, *cmd[1:]], cwd=ROOT, capture_output=True, text=True, timeout=60).stdout.strip().splitlines()[0]
        except (OSError, IndexError, subprocess.SubprocessError):
            out[name] = "unknown"
    return out


def gate(cfg: dict) -> int:
    unstaged = unstaged_ui_files(cfg)
    if unstaged:
        print("refused: these UI files differ from what is staged (stage or stash them, then run again):")
        print("\n".join("  " + f for f in unstaged[:20]))
        return 2
    tree = git("write-tree")
    checks = []
    for check in cfg["checks"]:
        result = run(check)
        checks.append(result)
        if result["status"] != "passed" and check.get("stopOnFailure"):
            break
    ran = {c["name"] for c in checks}
    checks += [{"name": c["name"], "command": " ".join(c["command"]), "required": c.get("required", True), "seconds": 0,
                "status": "not_run"} for c in cfg["checks"] if c["name"] not in ran]
    checks += [{"name": c["name"], "required": False, "status": "not_run", "command": c["where"], "seconds": 0}
               for c in cfg.get("ciOnly", [])]
    status = "passed" if all(c["status"] == "passed" for c in checks if c["required"]) else "failed"
    report = {
        "repository": cfg["repository"], "spec": "AL1-SPEC-0014", "gateVersion": VERSION, "tree": tree,
        "head": git("rev-parse", "HEAD", check=False), "designSystem": design_version(cfg), "configHash": config_hash(cfg, tree),
        "environment": "local", "runner": tool_versions(cfg),
        "createdAt": _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="seconds"), "checks": checks, "status": status,
    }
    REPORT_DIR.mkdir(exist_ok=True)
    REPORT.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    md = [f"# UI quality gate ({cfg['repository']}): {status}", "",
          f"- Tree `{tree}`, design system {report['designSystem']}, gate config {report['configHash']}",
          f"- {report['createdAt']} on {report['runner']['os']}", "",
          "| Check | Required | Status | Seconds |", "| --- | --- | --- | --- |"]
    md += [f"| {c['name']} | {'yes' if c['required'] else 'no'} | {c['status']} | {c['seconds']} |" for c in checks]
    (REPORT_DIR / "report.md").write_text("\n".join(md) + "\n", encoding="utf-8")
    print("\n".join(md))
    return 0 if status == "passed" else 1


def check_tree(cfg: dict, tree: str) -> int:
    problems = problems_with(load_report(), tree, config_hash(cfg, tree), design_version(cfg))
    for p in problems:
        print("UI quality gate: " + p)
    return 1 if problems else 0


def pre_commit(cfg: dict) -> int:
    staged = [f for f in git("diff", "--cached", "--name-only").splitlines() if is_ui(f, cfg)]
    if not staged:
        return 0  # nothing UI-affecting staged
    unstaged = unstaged_ui_files(cfg)
    if unstaged:
        print("UI quality gate: unstaged UI changes differ from the staged snapshot: " + ", ".join(unstaged[:5]))
        return 1
    return check_tree(cfg, git("write-tree"))


def pre_push(cfg: dict, lines: list[str]) -> int:
    """Each pushed commit whose range touches UI files needs a passing report for its tree."""
    status = 0
    for line in lines:
        parts = line.split()
        if len(parts) != 4 or parts[1] == ZERO:
            continue
        local, remote = parts[1], parts[3]
        rng = f"{local}~1..{local}" if remote == ZERO else f"{remote}..{local}"
        changed = git("diff", "--name-only", rng, check=False).splitlines()
        if any(is_ui(f, cfg) for f in changed):
            status |= check_tree(cfg, git("rev-parse", f"{local}^{{tree}}"))
    return status


def main(argv: list[str]) -> int:
    cfg = load_config()
    if "--show" in argv:
        md = REPORT_DIR / "report.md"
        print(md.read_text(encoding="utf-8") if md.exists() else "no report")
        return 0
    if "--check" in argv:
        return pre_commit(cfg)
    if "--pre-push" in argv:
        return pre_push(cfg, sys.stdin.read().splitlines())
    if "--check-tree" in argv:
        return check_tree(cfg, argv[argv.index("--check-tree") + 1])
    return gate(cfg)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
