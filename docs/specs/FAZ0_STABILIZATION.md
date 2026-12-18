# SPEC — Faz 0 Stabilization (`fix/faz0-stabilization`)

- **Date**: 2026-12-17
- **Base**: `main @ 9540261` + fast-forward of `vm-wip-20261215 @ 45f464c`
- **Goal**: Close open stabilization debt before any new feature work, then request the `v1.1-stable` gate (merge/tag/push only on explicit operator approval).
- **Out of scope**: New features (Faz 1–5), UI changes, v1 feature work, Slice C implementation.

## Decisions (operator, 2026-12-17)

1. v1 PowerShell: **narrow security patch + feature freeze** (`frozen-legacy`).
2. SA03/SA04: Faz 0 accepts an **evidenced BLOCKED**; Slice C is a separate `fix/` branch before Faz 1 ([SLICE_C_SA03_SA04.md](SLICE_C_SA03_SA04.md)).
3. `C:\WinForge-Setup` lives inside the `Agent-01` VM; it is imported only after a read-only listing and secret scan.

## Work Items

| ID | Item | Files | Status |
| --- | --- | --- | --- |
| B | UI harness 20 FAIL on Windows PowerShell 5.1 | `scripts/ui-acceptance/UIAcceptance.Common.psm1`, `tests/Test-UIAcceptanceHarness.ps1` | Done — host PS 7/5.1 `56/56`; `Agent-01` PS 5.1 (`en-US`, build `26300.10251`) `56/56`, exit 0 |
| C | SA03/SA04 Slice C | `docs/specs/SLICE_C_SA03_SA04.md` (design only) | Done — evidenced BLOCKED on `Agent-01` (see Acceptance 5) |
| D1 | `winget.exe` fixed path + `WorkingDirectory` | `src/WinForge.Platform.Windows/Apps/WindowsWinGetPackageDownloadClient.cs`, `tests/WinForge.Platform.Windows.Tests/WindowsOfflinePackageBuilderPlatformTests.cs` | Done |
| D2 | `validate.ps1` PowerShell AST + harness step; `.psm1` secret-scan gap | `scripts/validate.ps1`, `scripts/security-audit.ps1` | Done |
| A2 | v1 narrow security patch | `WinForge.ps1`, `modules/Set-WindowsTweaks.ps1`, `modules/Install-Applications.ps1`, `modules/Invoke-Maintenance.ps1`, `tests/Test-V1Hardening.ps1` | Done |
| D3 | `C:\WinForge-Setup` under version control | `scripts/vm-setup/` | Done — dev-VM kit (2026-12-07) imported after inventory + SHA-256 + gitleaks `no leaks` + manual review; backup and duplicate ZIP excluded |
| D4 | Doc sync | `docs/*`, `KNOWN_ISSUES.md`, `AGENTS.md` | Done |

## Root Causes (Verified)

### B — Harness failures were not caused by ExecutionPolicy

Reproduced on the host with Windows PowerShell 5.1 (`tr-TR` culture), no VM needed:

1. **Turkish-I in case-insensitive regex (PS 5.1 / .NET Framework)**: `'Apps_ImportButton' -notmatch '^[A-Za-z][A-Za-z0-9_]+$'` returns `True` under `tr-TR` because .NET Framework lower-cases `I` to dotless `ı` (U+0131), which is outside `[a-z]`. PS 7 (.NET 10) returns `False`. Direct `-File` run: `43 PASS / 13 FAIL`.
   - **Fix**: letter-range regexes use case-sensitive operators (`-cmatch`, `-cnotmatch`, `-creplace`). The patterns already list both cases, so validation is unchanged or stricter.
2. **Closure command resolution depends on invocation style**: mock transport scriptblocks created with `.GetNewClosure()` call the harness helper `New-MockWindowSnapshot`; closures resolve commands from the global scope. Running the harness through `& <script>` or PS Direct `Invoke-Command -FilePath` (instead of `powershell -File`) hid the helper → `36 PASS / 20 FAIL` (same as the VM), on both PS 5.1 and PS 7. The wrapper path also returned exit code `0` despite failures.
   - **Fix**: the harness publishes `New-MockWindowSnapshot` to `function:global:` and removes it before exit.
   - **Operator rule**: run the harness with `-File` and check the process exit code; `validate.ps1` does this.

### A2 — v1 findings

| Finding | Verified state | Patch |
| --- | --- | --- |
| `.psd1` catalogs executed via `[scriptblock]::Create(...).Invoke()` | Confirmed (`Set-WindowsTweaks.ps1`, `Install-Applications.ps1`) | `Import-WFDataFile` (`WinForge.ps1`): UTF-8 read + `Parser::ParseInput` + single `HashtableAst.SafeGetValue()`. `Import-PowerShellDataFile` was rejected: on PS 5.1 it reads the BOM-less UTF-8 catalog as ANSI and corrupts Turkish text. Deep comparison of the old and new loader output is identical on PS 5.1 and 7. |
| Rollback trusts registry paths from `backups\tweaks\*.json` | Confirmed (`Undo-WFSingleTweak`) | `Test-WFSnapshotAgainstCatalog`: TweakId, Index (in range, unique), Path, Property (`OrdinalIgnoreCase`) and RevertMode (`Ordinal`) must match the catalog; any mismatch rejects the entire rollback before any write. `UseDefaultValue` takes `DefaultValue` from the catalog, never from JSON. **Residual**: targets are allowlisted, values are not — `PreviousValue`, `PreviousValueType`, `ValueExisted`, `KeyExisted` and `Applied` still come from JSON, so a writer of `backups\` can choose the value restored at a catalog path or trigger deletion of a catalog key. Mitigation: the install folder must be Administrators-write-only (`KNOWN_ISSUES.md`). |
| Temp cleanup follows junctions | **Not reproduced** for directory junctions: `Get-ChildItem -Recurse` did not enumerate through a junction on PS 5.1.26100 or PS 7.6 | Defense-in-depth: explicit stack walk that skips reparse points, root-prefix check, rejects a Temp root that is itself a junction (the old code would list the junction target), and re-checks the file and every ancestor up to the root for reparse points immediately before each delete. **Residual (pre-existing, not closed)**: a time-of-check/time-of-use race remains — a standard user who swaps a subdirectory of `C:\Windows\Temp` for a junction between the check and `Remove-Item` can still redirect an elevated delete. Full closure needs handle-based deletion or limiting System Temp subdirectories by owner; out of scope for the frozen v1. |
| `WinForge.ps1` module loading via `[scriptblock]::Create` | Equivalent to dot-sourcing; risk = install-folder ACL | Unchanged by decision; documented in `KNOWN_ISSUES.md`. |

## Acceptance (Exit Gate)

Each result is reported only from real command output as `PASS / FAIL / BLOCKED / INCONCLUSIVE`.

1. `pwsh -File scripts/validate.ps1 -Level SecurityRelease`
2. `scripts/test-safe.ps1` — `>= 1130 PASS / 0 FAIL`
3. `tests/Test-UIAcceptanceHarness.ps1` — `56/56` on host PS 7, host PS 5.1, `Agent-01` PS 5.1 (direct `-File` and wrapper invocation)
4. `tests/Test-V1Hardening.ps1` — host PS 5.1 + PS 7, `Agent-01` PS 5.1
5. `Agent-01`: `-PreflightOnly` PASS; LIVE Apps = documented `BLOCKED (ExitCode=2, SA03_INVOKE_ACTION_UNVERIFIED)`; network mode `Offline` (no `Online` mode is needed in Faz 0 because the SA03 gate blocks before `WinForge.exe` launches)
   - **Evidence (operator-run, 2026-12-17, `Agent-01` desktop session, `Medium Mandatory Level`, PS `7.6.11`, network `Offline`)**:
     - Clean clone from a git bundle: HEAD `0b0f5d6884667f5bcf724ee9af2aa14527700501`, `workingTreeClean=True`.
     - winapp `0.8.0.0`, Authenticode `Valid` / `CN=Microsoft Corporation`, target SHA-256 `2F39DE49B8AE37017D1C7B168883834F7A7EB607FACC8C1DE62AB114454892E7` (operator-approved as `-ExpectedWinAppSha256`).
     - Receipt `ControlledBuild`: `buildExitCode=0`, `closureFileCount=35`, `warningCount=6`, `formalG6Eligible=False`, receipt SHA-256 `E3DC8C8592EA743D50ACB51E2FF6972585382F6BB91AB6540B79C22B226F2CAD`.
     - `-PreflightOnly` → `PASS (ExitCode=0)`, RunId `ui-acc-20261217-145106-5d99ab15`.
     - LIVE Apps → `BLOCKED (ExitCode=2)`, RunId `ui-acc-20261217-145108-54cf27c3`, scenario `APPS-CAPABILITY-GATE`, `SA03_INVOKE_ACTION_UNVERIFIED`, `WinForge.exe was not launched`.
   - **`warningCount=6` / `formalG6Eligible=False`**: all warnings are `NU1900` (NuGet vulnerability data unavailable: no route to `api.nuget.org` while `Offline`). Environment-only, not compiler/analyzer warnings; the same commit builds with `0` warnings on the networked host and `security-audit.ps1` NuGet audit is `PASSED` (`0` vulnerabilities, `18` projects). Faz 0 does not require formal G6 eligibility (SA03 blocks by design). **Slice C prerequisite**: a formal-G6 `ControlledBuild` needs either an `Online` run behind `Set-TestVMProdBlock.ps1 -Mode Enable -BlockedCidrs ...` or an operator-approved, documented handling of `NU1900`; do not silence warnings to obtain eligibility.
6. Independent second-eye review → operator approval → operator merge + `v1.1-stable` tag

## Rollback

- Code: `git switch main` (branch is unmerged); per-item revert by file.
- VM: `Restore-VMSnapshot -VMName Agent-01 -Name pre-faz0-20261217 -Confirm:$false` (checkpoint created 2026-12-17 17:19).
