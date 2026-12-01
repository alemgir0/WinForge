#!/usr/bin/env python3
"""Antigravity PreToolUse safety guard (PROPOSED — review before activating).

Defense-in-depth shell command check scoped strictly to run_command.
NEVER matches file-edit tools (write_file/edit_file), so authoring C#/PowerShell
source code containing Win32, Registry, or Printer APIs is completely unaffected.

Exit 0 with JSON {"decision": "allow"|"deny"|"force_ask", "reason": "..."}.
"""
import json
import re
import sys

# Commands that search/read text rather than invoking destructive executables
READ_ONLY_PREFIX = re.compile(
    r"^\s*(Select-String|Get-Content|git\s+(status|diff|log|show|grep|branch|rev-parse|check-ignore)|rg|findstr)\b",
    re.IGNORECASE,
)

# Hard-deny patterns on the development computer
DENY_RULES: list[tuple[str, re.Pattern[str]]] = [
    (
        "Destructive Git history/working-tree discard is prohibited without explicit operator execution.",
        re.compile(r"\bgit\b[^\r\n;|&]*\b(reset\s+--hard|clean\s+-[a-zA-Z]*f|push\s+[^\r\n;|&]*(--force|--force-with-lease|-f\b))", re.IGNORECASE),
    ),
    (
        "VM-only staging security tests and fixture bootstrap must never execute on the development PC.",
        re.compile(r"(Prepare-StagingSecurityVmFixture\.ps1|WINFORGE_RUN_STAGING_SECURITY_TESTS\s*=\s*['\"]?1|WINFORGE_DISPOSABLE_TEST_VM\s*=\s*['\"]?1)", re.IGNORECASE),
    ),
    (
        "Weakening Windows security controls (Defender, firewall, UAC) is strictly prohibited.",
        re.compile(r"(Set-MpPreference\b[^\r\n;|&]*-Disable|netsh\s+advfirewall\b[^\r\n;|&]*state\s+off|\bEnableLUA\b[^\r\n;|&]*\b0\b)", re.IGNORECASE),
    ),
    (
        "Destructive disk or boot configuration commands are strictly prohibited.",
        re.compile(r"(^|[;&|\r\n]\s*)(diskpart|bcdedit|Clear-Disk|Format-Volume)\b", re.IGNORECASE),
    ),
    (
        "Mutating live printers, drivers, or Print Spooler service on the dev PC is prohibited without explicit approval.",
        re.compile(r"(^|[;&|\r\n]\s*)(Remove-Printer|Remove-PrinterDriver|Remove-PrinterPort|(Stop|Restart)-Service\b[^\r\n;|&]*Spooler|net\s+stop\s+spooler)\b", re.IGNORECASE),
    ),
]

# Always prompt operator before Git mutations or package/installer executions
FORCE_ASK_RULES: list[tuple[str, re.Pattern[str]]] = [
    (
        "Git state-mutating operations (commit/push/merge/rebase/tag/stash) require explicit operator approval.",
        re.compile(r"(^|[;&|\r\n]\s*)git\b[^\r\n;|&]*\b(commit|push|merge|rebase|tag|stash)\b", re.IGNORECASE),
    ),
    (
        "Installer or package installation commands require explicit operator approval.",
        re.compile(r"(^|[;&|\r\n]\s*)(msiexec|winget\s+(install|upgrade|uninstall))\b", re.IGNORECASE),
    ),
]


def evaluate(payload: dict) -> dict:
    tool_call = payload.get("toolCall") or {}
    tool_name = str(tool_call.get("name") or "")
    if tool_name != "run_command":
        return {"decision": "allow"}

    args = tool_call.get("args") or {}
    cmd = str(args.get("CommandLine") or "")
    if not cmd.strip():
        return {"decision": "allow"}

    # Allow pure read-only text inspection commands so inspecting docs/code mentioning dangerous strings is unaffected
    if READ_ONLY_PREFIX.search(cmd) and not re.search(r"[;&|]", cmd):
        return {"decision": "allow"}

    for reason, pattern in DENY_RULES:
        if pattern.search(cmd):
            return {"decision": "deny", "reason": f"[WinForge Safety Guard] {reason}"}

    for reason, pattern in FORCE_ASK_RULES:
        if pattern.search(cmd):
            return {"decision": "force_ask", "reason": f"[WinForge Safety Guard] {reason}"}

    return {"decision": "allow"}


def main() -> int:
    raw = sys.stdin.read()
    try:
        payload = json.loads(raw) if raw.strip() else {}
    except json.JSONDecodeError:
        sys.stdout.write(json.dumps({"decision": "allow"}))
        return 0

    result = evaluate(payload)
    sys.stdout.write(json.dumps(result))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
