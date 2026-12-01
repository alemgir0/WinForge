#!/usr/bin/env python3
"""WinForge AAR lesson writer (adapted from coopersimson96/aar-loop, MIT).

Appends structured, dated lessons to docs/LESSONS.md and lists existing entries
with optional tag filtering to prevent duplicates. Stdlib only; no network.
"""
import argparse
import datetime
import pathlib
import re
import sys

DEFAULT_FILE = "docs/LESSONS.md"

HEADER = (
    "# WinForge Engineering Lessons\n\n"
    "Persistent, deduplicated lessons captured via `winforge-aar` at meaningful\n"
    "engineering checkpoints. Read relevant entries before starting related work.\n"
    "Unconfirmed hypotheses must remain labeled as uncertainty and must never\n"
    "weaken security invariants or acceptance gates.\n"
)


def load_existing(path: pathlib.Path) -> str:
    if not path.exists():
        return HEADER
    text = path.read_text(encoding="utf-8")
    return text if text.strip() else HEADER


def normalize_key(text: str) -> str:
    return re.sub(r"\s+", " ", text.strip().lower())


def has_duplicate(existing: str, rule: str) -> bool:
    needle = normalize_key(rule)
    for line in existing.splitlines():
        if line.startswith("## "):
            # Format: ## YYYY-MM-DD -- <rule>
            parts = line.split("--", 1)
            candidate = parts[1] if len(parts) == 2 else line[3:]
            if normalize_key(candidate) == needle:
                return True
    return False


def format_entry(args: argparse.Namespace) -> str:
    date = args.date or datetime.date.today().isoformat()
    lines = [f"## {date} -- {args.rule.strip()}\n"]
    lines.append(f"- **Expected:** {args.expected.strip()}\n")
    lines.append(f"- **Actual:** {args.actual.strip()}\n")
    lines.append(f"- **Root Cause / Uncertainty:** {args.root_cause.strip()}\n")
    lines.append(f"- **Preventive Rule:** {args.rule.strip()}\n")
    if args.evidence:
        lines.append(f"- **Files / Evidence:** {args.evidence.strip()}\n")
    if args.tasks:
        lines.append(f"- **Applicable Future Tasks:** {args.tasks.strip()}\n")
    return "".join(lines)


def cmd_add(args: argparse.Namespace) -> int:
    path = pathlib.Path(args.file)
    path.parent.mkdir(parents=True, exist_ok=True)
    existing = load_existing(path)
    if has_duplicate(existing, args.rule):
        print(f"Duplicate lesson skipped (already present in {path}): {args.rule}", file=sys.stderr)
        return 2
    entry = format_entry(args)
    path.write_text(existing.rstrip("\n") + "\n\n" + entry, encoding="utf-8")
    print(f"Wrote lesson to {path}:")
    print(entry.strip())
    return 0


def cmd_list(args: argparse.Namespace) -> int:
    path = pathlib.Path(args.file)
    if not path.exists():
        print(f"No lessons file at {path} yet.")
        return 0
    text = path.read_text(encoding="utf-8")
    entries = re.split(r"\n(?=## )", text)
    shown = 0
    for entry in entries:
        entry = entry.strip()
        if not entry.startswith("## "):
            continue
        if args.tag:
            match = re.search(r"Applicable Future Tasks:\*\*\s*(.+)", entry, re.IGNORECASE)
            tasks = match.group(1).lower() if match else ""
            if args.tag.lower() not in tasks:
                continue
        print(entry)
        print()
        shown += 1
    if shown == 0:
        print("No matching lessons.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Append or list structured WinForge AAR lessons in docs/LESSONS.md."
    )
    parser.add_argument("--file", default=DEFAULT_FILE, help="Lessons Markdown file path")
    parser.add_argument("--date", help="Optional ISO date override (YYYY-MM-DD)")
    parser.add_argument("--rule", help="Concrete preventive rule (also entry title)")
    parser.add_argument("--expected", help="Expected behavior")
    parser.add_argument("--actual", help="Actual observed behavior")
    parser.add_argument("--root-cause", help="Confirmed root cause or explicit remaining uncertainty")
    parser.add_argument("--evidence", help="Relevant source files, commits, or TRX/log evidence")
    parser.add_argument("--tasks", help="Comma-separated applicable future task domains/tags")
    parser.add_argument("--list", action="store_true", help="List recorded lessons")
    parser.add_argument("--tag", help="With --list, filter by Applicable Future Tasks tag")
    args = parser.parse_args()

    if args.list:
        return cmd_list(args)

    missing = [
        name
        for name, val in [
            ("--rule", args.rule),
            ("--expected", args.expected),
            ("--actual", args.actual),
            ("--root-cause", args.root_cause),
        ]
        if not val
    ]
    if missing:
        parser.error(f"Missing required arguments: {', '.join(missing)}")

    return cmd_add(args)


if __name__ == "__main__":
    raise SystemExit(main())
