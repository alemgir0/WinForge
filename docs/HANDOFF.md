# WinForge v2 Session Handoff

## 1. Current Project State (2026-11-30)

- **Repository**: `C:\Full\Half\WinForge-dev`
- **Branch / `HEAD`**: `main` @ `38692e6c25a21e8e17c53dd5d4478e99679b7e24`
- **Bootstrap Status**: Complete (skills, custom subagents, Dynamic Workflows, deterministic quality gate scripts, proposed hooks, persistent docs, and verified baseline: Build `0 warnings / 0 errors`, Safe Tests `856 Passed / 0 Failed / 54 Skipped (910 Total)`, Live NuGet Audit `0 vulnerabilities across 10 projects`, Secret Scan clean across `388 files`).
- **Uncommitted Work Preserved Intact**: Milestones 035–040A.1 (Apps module, WinGet COM catalog, offline inventory, offline package builder, RSA-PSS verification, M040 preflight, M040A staging, M040A.1 harness + `FILE_LIST_DIRECTORY` fix), 10 zero-byte M040B placeholder files, and `publish/WinForge/WinForge.exe` (untracked — keep excluded from Git).
- **Security & Deployment Posture**:
  - Offline deployment execution: **Disabled** (`IsDeploymentAuthorized => false`).
  - M040A.1 security acceptance: **SecurityBoundaryPartial / AwaitingVmValidation** (0/10 VM cases run on disposable VM).
  - Parallel write-enabled worktrees: **Blocked** until the operator creates the local Git baseline checkpoint commit.

## 2. Mandatory Operator Actions Before Full Autonomous Development

1. **Create Local Baseline Checkpoint Commit** (no remote push):
   - Review the staging allowlist in the bootstrap report (confirm whether to keep or remove the 10 zero-byte M040B placeholder files, and keep `publish/` excluded).
   - Stage only the allowlisted files (never `git add -A` while `publish/` is untracked) and commit locally.
2. **Restart Antigravity Session & Verify Discovery**:
   - Restart `agy` and run `/agents` (or `agy agents`) to confirm all 7 custom subagents in `.agents/agents/` are loaded, and `/skills` to confirm all 31 workspace skills are discovered.
3. **Review Proposed Hooks (Optional)**:
   - Inspect `.agents/hooks.proposed.json` and `.agents/hooks/*.py`.
   - If approved, copy `.agents/hooks.proposed.json` to `.agents/hooks.json`, set desired `"enabled": true` flags, and verify via `/hooks`.
4. **Install Optional Machine Tools (Optional)**:
   - See exact commands in [DEVELOPMENT_ENVIRONMENT.md](DEVELOPMENT_ENVIRONMENT.md#5-missing-optional-machine-level-tools--official-install-commands) for `gitleaks`, `PSScriptAnalyzer`/`Pester v5`, `ReportGenerator`, and SHA-256-verified `sentrux v0.5.7`.
5. **Run M040A.1 VM Acceptance (Operator-Only, When Ready)**:
   - Follow [MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md](MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md) and [MILESTONE_040A1_FAILURE_INVESTIGATION.md](MILESTONE_040A1_FAILURE_INVESTIGATION.md) inside the disposable Hyper-V VM; analyze returned TRX files with `pwsh -NoProfile -File scripts/vm-acceptance.ps1 -Mode AnalyzeTrx -TrxDirectory <path>`.

## 3. First Commands for the Next Development Session

```powershell
# 1. Confirm clean baseline & safe build/test gate
git status --short
pwsh -NoProfile -File scripts/validate.ps1 -Level FullSafe

# 2. Check relevant prior lessons before editing
python .agents/skills/winforge-aar/scripts/append_lesson.py --list
```

## 4. Non-Negotiable Safety Boundaries

- Never run VM-only security tests (`Category=StagingSecurity`) or `Prepare-StagingSecurityVmFixture.ps1` on `YAVUZ`.
- Never execute installers, modify printers/Spooler, alter ACLs/accounts/UAC/Defender, commit, or push without explicit operator authorization.
- Never exceed 3 concurrent write-enabled agents in a wave, and keep shared files exclusively owned by the Lead Engineer.
- Never conflate local safe tests with VM security acceptance or production readiness.
