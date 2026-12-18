# Dev VM Setup Kit (imported 2026-12-17)

Imported from `C:\WinForge-Setup` on the `Agent-01` Hyper-V VM during Faz 0 (read-only inventory, SHA-256 per file, gitleaks `no leaks`, full manual review). These scripts set up a **development VM** (2026-12-07 transfer kit); they are not the G6 UI acceptance tooling.

| File | Purpose | Runs on |
| --- | --- | --- |
| `New-WinForgeDevVM.ps1` | Creates a Gen 2 Hyper-V VM (Secure Boot, vTPM, `-WhatIf` support) | Hyper-V host, admin |
| `Move-WinForgeWorkspace.ps1` | `-Export` / `-Import` of the full working tree + Git state as a SHA-256 verified ZIP (rejects junctions, path traversal, Git redirection) | PowerShell 7 |
| `Initialize-WinForgeDevTools.ps1` | Installs/verifies Git, PowerShell 7, Node.js, Python 3.13, .NET SDK (SHA-512 + Authenticode), Codex CLI, Antigravity CLI, WinApp CLI | Dev VM, user account (UAC prompts) |
| `Start-WinForgeAgent.ps1` | Starts Codex / Antigravity in the repo with sandboxed settings | Dev VM |
| `KURULUM.md` | Step-by-step guide (Turkish) | — |

## Notes

- Not imported: `Initialize-WinForgeDevTools.ps1.backup-20261207-141015` (superseded) and `WinForge-DevVM-20261207.zip` (byte-identical copy of the older kit folder, verified by per-entry SHA-256).
- Historical, machine-specific defaults are kept as-is: `Move-WinForgeWorkspace.ps1 -Export` defaults to the old host checkout `C:\Full\Half\WinForge-dev`; the current host checkout is `C:\Dev\active\winforge` (pass `-Repository`).
- Faz 0 hardening (2026-12-18): import rebuilds `.git/config` from an allowlist before the first git call, accepts only repository data under `.git/` (no hooks/alternates), runs git with `core.fsmonitor=false`, and supports `-ExpectedArchiveSha256` (also passed through by `Initialize-WinForgeDevTools.ps1`); export no longer copies `user.name`/`user.email` unless `-IncludeGitIdentity` is given.
- Tool versions and model names (Codex `0.174.0`, agent model IDs) are pinned to the 2026-12-07 environment; review before reuse.
- `Initialize-WinForgeDevTools.ps1` installs software and changes the user profile; run only on a disposable dev VM, never on production machines.
