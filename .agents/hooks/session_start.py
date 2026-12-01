#!/usr/bin/env python3
"""Antigravity SessionStart hook (PROPOSED — review before activating).

Injects bounded WinForge workspace safety and Git-baseline context once at
session startup. Read-only, deterministic, stdlib only.
"""
import json
import subprocess
import sys


def git_quick(cwd: str, args: list[str]) -> str:
    try:
        proc = subprocess.run(
            ["git", "-C", cwd, *args],
            capture_output=True,
            text=True,
            timeout=2,
            check=False,
        )
        return proc.stdout.strip() if proc.returncode == 0 else "unknown"
    except Exception:
        return "unknown"


def main() -> int:
    raw = sys.stdin.read()
    try:
        payload = json.loads(raw) if raw.strip() else {}
    except json.JSONDecodeError:
        payload = {}

    cwd = payload.get("cwd") or (payload.get("workspacePaths") or ["."])[0]
    branch = git_quick(cwd, ["branch", "--show-current"])
    head = git_quick(cwd, ["rev-parse", "--short", "HEAD"])
    status_lines = [l for l in git_quick(cwd, ["status", "--short"]).splitlines() if l.strip()]

    msg = (
        f"WinForge v2 session context: branch={branch}, HEAD={head}, "
        f"uncommitted_entries={len(status_lines)}. "
        "Safety gates active: offline deployment execution is Disabled; never run VM-only "
        "staging security tests or mutating OS/printer/installer commands on this dev PC; "
        "do not commit, push, or reset Git without explicit operator approval. "
        "Check docs/DEVELOPMENT_TRACKER.md and docs/LESSONS.md before starting feature work."
    )

    out = {
        "injectSteps": [
            {
                "systemMessage": {
                    "systemMessage": msg,
                }
            }
        ]
    }
    sys.stdout.write(json.dumps(out))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
