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
| Rollback trusts registry paths from `backups\tweaks\*.json` | Confirmed (`Undo-WFSingleTweak`) | `Test-WFSnapshotAgainstCatalog`: TweakId, Index (in range, unique), Path, Property (`OrdinalIgnoreCase`) and RevertMode (`Ordinal`) must match the catalog. Review round 1 added `Test-WFSnapshotSchema` (before any write: `Applied`/`ValueExisted`/`KeyExisted` must be `bool`; `PreviousValueType` in DWord/QWord/String/ExpandString/MultiString/Binary with a type-correct, in-range `PreviousValue`) and `Test-WFSnapshotStoreSecure` (rollback refused when `backups\tweaks`, `backups\` or the snapshot file grants write/delete/ACL rights or ownership to anyone but SYSTEM, Administrators, TrustedInstaller or the running user). Targets, `DefaultValue` and `ValueType` for `UseDefaultValue` always come from the catalog. **Residual**: within a secure store the restored *value* is still taken from the (schema-valid) snapshot — by design, it is the previous state. |
| Temp cleanup follows junctions | **Not reproduced** for directory junctions with `Get-ChildItem -Recurse` (PS 5.1.26100 / PS 7.6) | Review round 1 (P0): the root and all ancestors must be reparse-free (root handle `GetFinalPathNameByHandle` = lexical long path); every delete opens the file with `FILE_FLAG_OPEN_REPARSE_POINT`, verifies through the same handle that it is a plain file whose real path is under the verified root, and deletes through that handle (`SetFileInformationByHandle`, `FileDispositionInfoEx` + legacy fallback). The former path-based pre-check + `Remove-Item` (TOCTOU) was removed. TMP-05 simulates the race by swapping the scanned directory for a junction after the scan. |
| `WinForge.ps1` module loading via `[scriptblock]::Create` | Equivalent to dot-sourcing; risk = install-folder ACL | Unchanged by decision; documented in `KNOWN_ISSUES.md`. |

## Review Round 1 (independent Codex review, 2026-12-18: `DÜZELTME GEREKİR`, 1 P0 + 6 P1 + 4 P2)

| Sev | Finding | Fix | Verification |
| --- | --- | --- | --- |
| P0 | v1 Temp: no ancestor check; delete re-resolves the path (`Remove-Item`); TMP-02 could pass without a junction | Root/ancestor verification + handle-bound delete (`Invoke-Maintenance.ps1`); `New-Junction` asserts every fixture | TMP-01..TMP-06 (ancestor junction, post-scan junction swap, read-only file) PS 5.1 + 7 |
| P1 | v1 loader: the `using` keyword is resolved at parse time; AST check not exhaustive; missing `EndBlock` | Letter-run `using` rejection (OrdinalIgnoreCase = keyword matching) before `ParseInput`; whole-tree literal-node allowlist; explicit `EndBlock` check | DF-03..DF-07 (12 node kinds; the module-load marker is never created) |
| P1 | Rollback: JSON fields unvalidated (missing `Applied` crashed under StrictMode), store ACL not enforced, PS 5.1 `Split-Path -LiteralPath -Parent` parameter-set error | `Test-WFSnapshotSchema`, `Test-WFSnapshotStoreSecure`, string-based `Get-WFRegistryParentPath`, verified key-tree delete | RB-09..RB-12 (incl. `BUILTIN\Users:Write` on the store → refused, 0 writes) |
| P1 | gitleaks allowlist matched absolute paths; built-in scan could PASS without gitleaks | `--source .` from repo root, `^`-anchored repo-relative allowlist (`TestResults/`, `src\|tests/<project>/bin\|obj/`); `-RequireGitleaks` at SecurityRelease → `BLOCKED` | `tests/Test-GitleaksScope.ps1` (parent folder `bin`; old config FAILS it); `BLOCKED`/exit 1 with gitleaks removed from `PATH` |
| P1 | UI leak check `-cmatch` vs case-preserving redactor (`"User"`/`"UserName"` masked text flagged) | Field names `(?i:username\|user)` culture-invariant; placeholder `[REDACTED_USER]` exact | Harness `PRIV-01` (en-US + tr-TR); fails with the old check |
| P1 | VM kit: archived `.git/config` trusted on import; Git identity exported by default; stale KURULUM | Allowlist-rebuilt `.git/config` before the first git call, `.git` path allowlist (no hooks/alternates), `core.fsmonitor=false`, `-ExpectedArchiveSha256` + provenance warning, `-IncludeGitIdentity` opt-in; KURULUM/README updated | Synthetic repo round-trip; malicious config (fsmonitor/hooksPath/include/alias) dropped; hook file rejected; wrong pinned hash rejected. Old importer PoC did **not** reproduce fsmonitor execution here (stopped at a Git-state mismatch), so the fix is preventive |
| P2 | `git ls-files` without `-z` (octal-escaped non-ASCII names silently skipped) | NUL-separated, UTF-8 read via `ProcessStartInfo` | Turkish file name found on PS 5.1 + 7 (old output: `\304\237...`) |
| P2 | Harness global helper; exit 0 possible with missing cases | Helper captured as local before `.GetNewClosure()`; expected-id list (57) gates the exit code | 57/57 via `-File` and `& <script>`; missing/unexpected id → exit 1 |
| P2 | winget: `File.Exists` hides access errors; staging failure unhandled | `WinGetNotFound` / `WinGetAccessDenied` / `WinGetPathInaccessible` / `StagingDirectoryUnavailable` | 4 new platform tests (17 pass, 1 live skip) |
| P2 | Doc/evidence drift | This section, HANDOFF §0, KNOWN_ISSUES 4–5, LESSONS | — |

Residual (new): compact JSON such as `{"User":"x"}` is redacted to `User=[REDACTED_USER]}` (two rules apply) and then reported as a leak — over-reporting, fail-closed, pre-existing and unrelated to the case fix.

## Acceptance (Exit Gate)

Each result is reported only from real command output as `PASS / FAIL / BLOCKED / INCONCLUSIVE`.

1. `pwsh -File scripts/validate.ps1 -Level SecurityRelease`
2. `scripts/test-safe.ps1` — `>= 1130 PASS / 0 FAIL`
3. `tests/Test-UIAcceptanceHarness.ps1` — `57/57` (expected-id gate) on host PS 7, host PS 5.1, `Agent-01` PS 5.1 (direct `-File` and wrapper invocation)
4. `tests/Test-V1Hardening.ps1` — `25/25` host PS 5.1 + PS 7 (`tr-TR`), `Agent-01` PS 5.1
5. `Agent-01`: `-PreflightOnly` PASS; LIVE Apps = documented `BLOCKED (ExitCode=2, SA03_INVOKE_ACTION_UNVERIFIED)`; network mode `Offline` (no `Online` mode is needed in Faz 0 because the SA03 gate blocks before `WinForge.exe` launches)
   - **Evidence round 0 — SUPERSEDED for review round 1** (`UIAcceptance.Common.psm1` changed; fresh run on the new HEAD required). Operator-run, 2026-12-17, `Agent-01` desktop session, `Medium Mandatory Level`, PS `7.6.11`, network `Offline`, commit `0b0f5d6`:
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
