#!/usr/bin/env python3
"""Antigravity Stop hook (PROPOSED — review before activating).

Checks whether C#/XAML/project edits exist at turn end and emits a single
bounded verification/handoff reminder if not already continuing.
Respects continuationActive to guarantee zero infinite loops.
"""
import json
import subprocess
import sys


def main() -> int:
    raw = sys.stdin.read()
    try:
        payload = json.loads(raw) if raw.strip() else {}
    except json.JSONDecodeError:
        sys.stdout.write(json.dumps({"decision": "allow"}))
        return 0

    # Never block on errors, cancellations, or an already-continued turn
    if payload.get("continuationActive") or payload.get("terminationReason") != "NO_TOOL_CALL":
        sys.stdout.write(json.dumps({"decision": "allow"}))
        return 0

    cwd = payload.get("cwd") or (payload.get("workspacePaths") or ["."])[0]
    try:
        proc = subprocess.run(
            ["git", "-C", cwd, "diff", "--name-only"],
            capture_output=True,
            text=True,
            timeout=2,
            check=False,
        )
        changed = [l.strip() for l in proc.stdout.splitlines() if l.strip()]
    except Exception:
        changed = []

    code_changed = [
        p for p in changed if p.endswith((".cs", ".xaml", ".csproj", ".slnx", ".props"))
    ]

    # Default non-blocking posture; operator may switch decision to "continue" if strict stop-gating is desired
    out = {
        "decision": "allow",
        "reason": (
            f"Tracked code edits detected ({len(code_changed)} file(s)). "
            "Ensure scripts/validate.ps1 and docs/HANDOFF.md reflect actual verified results."
            if code_changed
            else "No tracked .NET code diffs detected."
        ),
    }
    sys.stdout.write(json.dumps(out))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
