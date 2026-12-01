#!/usr/bin/env python3
"""Antigravity PostToolUse audit logger (PROPOSED — review before activating).

Records bounded, secret-redacted command execution outcomes into gitignored
TestResults/hooks/tool-audit.jsonl. Never logs file contents or credentials.
"""
import datetime
import json
import pathlib
import re
import sys

SECRET_PATTERNS = [
    re.compile(r"(?i)(password|passwd|secret|token|apikey|api_key)\s*[:=]\s*\S+"),
    re.compile(r"\b(ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|sk-[A-Za-z0-9]{20,})\b"),
]


def redact(text: str) -> str:
    cleaned = text.replace("\r", " ").replace("\n", " ").strip()
    for pat in SECRET_PATTERNS:
        cleaned = pat.sub("[REDACTED]", cleaned)
    return cleaned[:160]


def main() -> int:
    raw = sys.stdin.read()
    try:
        payload = json.loads(raw) if raw.strip() else {}
    except json.JSONDecodeError:
        sys.stdout.write("{}")
        return 0

    tool_call = payload.get("toolCall") or {}
    if str(tool_call.get("name") or "") == "run_command":
        workspaces = payload.get("workspacePaths") or []
        root = pathlib.Path(workspaces[0]) if workspaces else pathlib.Path(".")
        log_dir = root / "TestResults" / "hooks"
        try:
            log_dir.mkdir(parents=True, exist_ok=True)
            entry = {
                "ts": datetime.datetime.now(datetime.timezone.utc).isoformat(),
                "conversationId": str(payload.get("conversationId") or "")[:36],
                "stepIdx": payload.get("stepIdx"),
                "tool": "run_command",
                "commandPreview": redact(str((tool_call.get("args") or {}).get("CommandLine") or "")),
                "hadError": bool(payload.get("error")),
            }
            with (log_dir / "tool-audit.jsonl").open("a", encoding="utf-8") as fh:
                fh.write(json.dumps(entry) + "\n")
        except OSError:
            pass

    sys.stdout.write("{}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
