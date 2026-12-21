# SPEC — Faz 0 Stabilization (`fix/faz0-stabilization`)

- **Date**: 2026-12-17
- **Base**: `main @ 9540261` + fast-forward of `vm-wip-20261215 @ 45f464c`
- **Goal**: Close open stabilization debt before any new feature work, then request the `v1.1-stable` gate (merge/tag/push only on explicit operator approval).
- **Out of scope**: New features (Faz 1–5), UI changes, v1 feature work, Slice C implementation.

## Decisions (operator, 2026-12-17)

1. v1 PowerShell: **narrow security patch + feature freeze** (`frozen-legacy`).
2. SA03/SA04: Faz 0 accepts an **evidenced BLOCKED**; Slice C is a separate `fix/` branch before Faz 1 ([SLICE_C_SA03_SA04.md](SLICE_C_SA03_SA04.md)).
3. `C:\WinForge-Setup` lives inside the `<TEST_VM>` VM; it is imported only after a read-only listing and secret scan.

## Work Items

| ID | Item | Files | Status |
| --- | --- | --- | --- |
| B | UI harness 20 FAIL on Windows PowerShell 5.1 | `scripts/ui-acceptance/UIAcceptance.Common.psm1`, `tests/Test-UIAcceptanceHarness.ps1` | Done — host PS 7/5.1 `56/56`; `<TEST_VM>` PS 5.1 (`en-US`, build `26300.10251`) `56/56`, exit 0 |
| C | SA03/SA04 Slice C | `docs/specs/SLICE_C_SA03_SA04.md` (design only) | Done — evidenced BLOCKED on `<TEST_VM>` (see Acceptance 5) |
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

## Review Round 2 (Codex re-review of `522013b`, 2026-12-18: `DÜZELTME GEREKLİ`, round-1 findings closed, 1 P0 + 5 P1 + 1 P2 open)

| Sev | Finding | Fix (commit) | Verification |
| --- | --- | --- | --- |
| P0 | Temp: root/directories could be renamed or swapped during deletion; scope was an `OrdinalIgnoreCase` path-prefix check | Root and every traversed directory opened **without `FILE_SHARE_DELETE`** and held open while their children are processed; listing through the directory handle; each child opened **relative to the verified parent handle** (`NtCreateFile` RootDirectory, `FILE_OPEN_REPARSE_POINT`), reparse/volume-serial checked, deleted through that handle (`f1f4388`) | TMP-03 (case-variant root), TMP-05 (rename of subdir and root from a hook right before a delete must fail; a `FILE_SHARE_DELETE` mutation makes TMP-05 FAIL) |
| P1 | Snapshot trust: ancestor chain unchecked; ACL check and read on different opens; listing errors fell back to catalog defaults (fail-open) | Store + `backups` (write mask) and ancestors up to the volume root (delete/rename/DACL/owner mask, no reparse); ACL read from the same `FileStream` (`FileShare.Read`) as the JSON; `Get-WFSnapshotLookup` Found/None/Error, fallback only for verified absence; `Directory.GetFiles` with `IgnoreInaccessible=false` (PS 7 `Get-ChildItem` silently lists a denied directory as empty) (`9215cbf`) | RB-15 (listing denied, insecure ancestor, insecure snapshot file → `Failed`, 0 writes; verified absence → fallback) |
| P1 | `Get-WFSnapshotField` pipeline unrolling: `[]`→`$null`, `[x]`→`x` | Value returned unenumerated (comma operator); exact type checks for TweakId/Actions/Index/Path/Property/RevertMode/PreviousValueType; Binary/MultiString written as `byte[]`/`string[]` (`27c6eb1`) | RB-13 (empty/single/many), RB-14 (`[x]` in scalar fields); both FAIL on the previous code |
| P1 | Built-in scan excluded by absolute `FullName`; tracked files under gitleaks exclusions unscanned | Repo-relative exclusions = `.gitleaks.toml` allowlist; Git-tracked file under an excluded path = hard failure (`BLOCKED` if `git ls-files` fails at release level) (`6817ef8`) | `Test-GitleaksScope.ps1`: both scanners 4 detected / 3 excluded under parent `bin`; tracked `TestResults/` file → exit 1, untracked → exit 0; old audit FAILS it |
| P1 | VM import: case-sensitive `.git` checks (`.GIT/hooks` accepted as product file — reproduced), loose ZIP/manifest matching, optional pinned hash, hash/extract on separate opens | Windows path rules for entries and manifest (separators, rooted/drive, ADS, `..`, trailing dot/space, 8.3, device names); 1:1 entry↔manifest; mandatory `-ExpectedArchiveSha256`; hash + `ZipArchive` on one `FileStream`; reflogs rejected (`23ffc4e`) | `Test-WorkspaceTransfer.ps1` WT-04/WT-05 (8 tampered variants, nothing created) |
| P1 | VM export privacy: no inventory, history/reflog and evidence exported by default | Inventory before copy; credential/secret file patterns stop the export; default = working tree; `-IncludeGitHistory` (never `.git/logs`) and `-IncludeEvidence` opt-in; KURULUM/README updated (`23ffc4e`) | WT-01..WT-03 |
| P2 | winget `Win32Exception` → generic `WinGetInvocationFailed` | `NativeErrorCode` 2/3 → `WinGetNotFound`, 5 → `WinGetAccessDenied`, 1260 → `WinGetBlockedByPolicy`; native code kept (`1a9abe0`) | Theory test (5 codes) |
| — | Found during verification: PS 5.1 binds `Split([char]0, RemoveEmptyEntries)` to `Split(params char[])` (trailing empty entry; 514 vs 513 tracked) | `char[]` overload in `security-audit.ps1` / `validate.ps1` (`b4ecd0b`) | 513 tracked on both hosts |

Not changed (operator instruction): `New-UIBuildReceipt.ps1` keeps NuGetAudit enabled; `NU1900` stays visible (see Acceptance 5).

## Acceptance (Exit Gate)

Each result is reported only from real command output as `PASS / FAIL / BLOCKED / INCONCLUSIVE`.

1. `pwsh -File scripts/validate.ps1 -Level SecurityRelease`
2. `scripts/test-safe.ps1` — `>= 1130 PASS / 0 FAIL`
3. `tests/Test-UIAcceptanceHarness.ps1` — `57/57` (expected-id gate) on host PS 7, host PS 5.1, `<TEST_VM>` PS 5.1 (direct `-File` and wrapper invocation)
4. `tests/Test-V1Hardening.ps1` — `28/28` host PS 5.1 + PS 7 (`tr-TR`), `<TEST_VM>` PS 5.1 (`en-US`); `tests/Test-WorkspaceTransfer.ps1` `5/5` (PS 7)
5. `<TEST_VM>`: `-PreflightOnly` PASS; LIVE Apps = documented `BLOCKED (ExitCode=2, SA03_INVOKE_ACTION_UNVERIFIED)`; network mode `Offline` (no `Online` mode is needed in Faz 0 because the SA03 gate blocks before `WinForge.exe` launches)
   - **Evidence round 2 — CURRENT** (operator-run, 2026-12-18, `<TEST_VM>`, network `Offline`, checkpoint `pre-faz0-20261217` kept), commit **`b4ecd0bc55bbde6dbcb2d32f99bbccb5755d95db`**:
     - Git bundle SHA-256 (host = VM): `239BE57DE77C5063983A76EFA0B81AF9FA102D0A8B9B2CFBDF2AB64A9CBCCE7A`.
     - PS Direct (PS 5.1.26100.10248, `en-US`): UI harness exit `0`, `Expected=57 | MissingOrNotPassed=0 | Unexpected=0`, `57/57` (`SUPPLEMENTAL_PS51_NON_OFFICIAL_ONLY`); `Test-V1Hardening.ps1` exit `0`, `28/28`; `Test-WorkspaceTransfer.ps1` (pwsh) exit `0`, `5/5`.
     - Desktop session (`Medium`, git `2.56.1`, .NET SDK `10.0.303`): winapp `0.8.0.0` SHA-256 match `True` (operator-approved value above).
     - Receipt `ControlledBuild`: exit `0`, `closureFileCount=35`, `workingTreeClean=True`, `buildExitCode=0`, `warningCount=6` (offline `NU1900`), `formalG6Eligible=False`; receipt SHA-256 `37DBF14BAC8E9FD49A5D66AA5467402EAB7BC9D4276984656A181399DD7BA2F8`.
     - `-PreflightOnly` → `PASS (ExitCode=0)`, RunId `ui-acc-20261218-125018-5bbe82f4`.
     - LIVE Apps → `BLOCKED (ExitCode=2)`, RunId `ui-acc-20261218-125020-9d64c549`; `campaign-summary.json`: `campaignStatus=BLOCKED`, `exitCode=2`, module `Apps` `BLOCKED` (1/1 executed), scenario `APPS-CAPABILITY-GATE` (`Required`), `ReasonCode=SA03_INVOKE_ACTION_UNVERIFIED`, diagnostic "... live Apps campaign remains fail-closed until Slice C operator qualification; WinForge.exe was not launched.", `commands=[]`, `safetyEvents=[]`, `g6AcceptanceComplete=false`; `human-review-checklist.md`: no screenshots, `APPS-CAPABILITY-GATE: BLOCKED — SA03_INVOKE_ACTION_UNVERIFIED`. `-PreflightOnly` summary: `campaignStatus=PASS`, `exitCode=0`, no scenarios/commands. Evidence folder (VM): `faz0-r2-20261218-155000`.
   - Evidence round 1 (`522013b`, operator-run 2026-12-18): harness PS 5.1 `57/57`, v1 `25/25`, `-PreflightOnly` PASS, LIVE Apps `BLOCKED (2, SA03_INVOKE_ACTION_UNVERIFIED)` — superseded by round 2.
   - **Evidence round 0 — SUPERSEDED** (`UIAcceptance.Common.psm1` changed in round 1). Operator-run, 2026-12-17, `<TEST_VM>` desktop session, `Medium Mandatory Level`, PS `7.6.11`, network `Offline`, commit `0b0f5d6`:
     - Clean clone from a git bundle: HEAD `0b0f5d6884667f5bcf724ee9af2aa14527700501`, `workingTreeClean=True`.
     - winapp `0.8.0.0`, Authenticode `Valid` / `CN=Microsoft Corporation`, target SHA-256 `2F39DE49B8AE37017D1C7B168883834F7A7EB607FACC8C1DE62AB114454892E7` (operator-approved as `-ExpectedWinAppSha256`).
     - Receipt `ControlledBuild`: `buildExitCode=0`, `closureFileCount=35`, `warningCount=6`, `formalG6Eligible=False`, receipt SHA-256 `E3DC8C8592EA743D50ACB51E2FF6972585382F6BB91AB6540B79C22B226F2CAD`.
     - `-PreflightOnly` → `PASS (ExitCode=0)`, RunId `ui-acc-20261217-145106-5d99ab15`.
     - LIVE Apps → `BLOCKED (ExitCode=2)`, RunId `ui-acc-20261217-145108-54cf27c3`, scenario `APPS-CAPABILITY-GATE`, `SA03_INVOKE_ACTION_UNVERIFIED`, `WinForge.exe was not launched`.
   - **`warningCount=6` / `formalG6Eligible=False`**: all warnings are `NU1900` (NuGet vulnerability data unavailable: no route to `api.nuget.org` while `Offline`). Environment-only, not compiler/analyzer warnings; the same commit builds with `0` warnings on the networked host and `security-audit.ps1` NuGet audit is `PASSED` (`0` vulnerabilities, `18` projects). Faz 0 does not require formal G6 eligibility (SA03 blocks by design). **Slice C prerequisite**: a formal-G6 `ControlledBuild` needs either an `Online` run behind `Set-TestVMProdBlock.ps1 -Mode Enable -BlockedCidrs ...` or an operator-approved, documented handling of `NU1900`; do not silence warnings to obtain eligibility.
6. Independent second-eye review → operator approval → operator merge + `v1.1-stable` tag

## Rollback

- Code: `git switch main` (branch is unmerged); per-item revert by file.
- VM: `Restore-VMSnapshot -VMName <TEST_VM> -Name pre-faz0-20261217 -Confirm:$false` (checkpoint created 2026-12-17 17:19).
