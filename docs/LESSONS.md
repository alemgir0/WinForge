# WinForge Engineering Lessons

Persistent, deduplicated lessons captured via `winforge-aar` at meaningful
engineering checkpoints. Read relevant entries before starting related work.
Unconfirmed hypotheses must remain labeled as uncertainty and must never
weaken security invariants or acceptance gates.

## 2026-11-13 -- Request FILE_LIST_DIRECTORY (0x20081) on staging directory guard handles, never metadata-only access (0x20080).
- **Expected:** Holding a directory handle opened with `READ_CONTROL | FILE_READ_ATTRIBUTES` (`0x20080`) and read/write sharing (`3`, no delete share) would block parent directory rename with Win32 error `32`.
- **Actual:** Metadata-only directory access did not establish a delete-sharing reservation on tested Windows/NTFS; unpinned child directories could still be renamed, while a pinned child file masked the defect by causing `MoveFileExW` to fail with Win32 error `5` even though direct `DELETE` open succeeded.
- **Root Cause / Uncertainty:** Windows share-access enforcement (`IoCheckLinkShareAccess`) requires data/list access (`FILE_LIST_DIRECTORY`), not metadata-only attributes. Local reproduction confirmed `0x20081` yields `32` for both direct `DELETE` open and `MoveFileExW`; real disposable-VM confirmation remains pending.
- **Preventive Rule:** Request FILE_LIST_DIRECTORY (0x20081) on staging directory guard handles, never metadata-only access (0x20080).
- **Files / Evidence:** `src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs`, `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md`
- **Applicable Future Tasks:** win32-staging, security-guards, m040a1, file-interop

## 2026-11-13 -- Use serialized restore and separate per-project TRX output for WinForge.slnx runs.
- **Expected:** Default parallel `dotnet restore WinForge.slnx` and a single named `--logger trx;LogFileName=...` on the solution would succeed and retain all 5 test assemblies' results.
- **Actual:** Parallel solution restore intermittently exited `1` with no diagnostic error, and a fixed solution-level TRX filename was overwritten by successive test projects so only the last assembly remained on disk.
- **Root Cause / Uncertainty:** Concurrent restore contention and VSTest per-project logger reuse of identical filenames.
- **Preventive Rule:** Use serialized restore (`dotnet restore WinForge.slnx --disable-parallel -m:1 -nr:false`) and separate per-project TRX output directories/filenames (`scripts/test-safe.ps1`).
- **Files / Evidence:** `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md`, `scripts/test-safe.ps1`
- **Applicable Future Tasks:** build, testing, ci-validation, trx-evidence

## 2026-11-30 -- Use `C:\Program Files\PowerShell\7\pwsh.exe` inside the terminal sandbox and expect MSIX aliases (`winapp`, Store `pwsh`) to require unsandboxed operator approval.
- **Expected:** Invoking `pwsh` and `winapp` via default PATH would execute directly inside the Windows terminal sandbox.
- **Actual:** WindowsApps MSIX execution aliases (`AppData\Local\Microsoft\WindowsApps\*.exe`) failed with `The file cannot be accessed by the system` inside the sandbox, whereas the MSI-installed `C:\Program Files\PowerShell\7\pwsh.exe` (7.6.10) executed cleanly in the sandbox.
- **Root Cause / Uncertainty:** Windows AppExecutionAlias reparse points under `%LOCALAPPDATA%\Microsoft\WindowsApps` are blocked by the Windows sandbox restriction boundary.
- **Preventive Rule:** Invoke `C:\Program Files\PowerShell\7\pwsh.exe` for sandboxed PowerShell 7 script verification, and reserve unsandboxed operator-approved runs strictly for `winapp ui` or required network fetches.
- **Files / Evidence:** `docs/DEVELOPMENT_ENVIRONMENT.md`
- **Applicable Future Tasks:** sandbox, powershell, winapp-ui-testing, dev-tooling

## 2026-11-30 -- Assert FileSystemInfo.Exists before testing FileAttributes bitmasks, and expect sandboxed shells to block workspace writes and mklink /J.
- **Expected:** Running `dotnet test --no-build` inside the terminal sandbox would either pass all 856 safe tests or fail cleanly at junction creation when `mklink /J` is blocked.
- **Actual:** Sandboxed `run_command` had read-only access to the workspace (`bin/`/`obj/`/`TestResults/` writes failed with `Access is denied`) and blocked `mklink /J` inside `%TEMP%`. In `OfflinePackageVerificationServiceTests.VerifyPackageAsync_DirectoryJunctionReparsePointEscape_RejectedAsCorrupted` (`:582-583`), `Assert.True((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)` falsely passed because `.NET` returns `(FileAttributes)(-1)` (`0xFFFFFFFF`) for non-existent paths, causing the test to fail later with `Expected: Corrupted, Actual: IntegrityOnly`. Outside the sandbox, all `856/856` safe tests passed.
- **Root Cause / Uncertainty:** Windows terminal sandbox restrictions on workspace shell writes and NTFS reparse-point creation, combined with `.NET`'s `INVALID_FILE_ATTRIBUTES` (`-1`) sentinel on `FileSystemInfo.Attributes`.
- **Preventive Rule:** Always assert `proc.ExitCode == 0` and `dirInfo.Exists` before checking `FileAttributes` bitmasks in tests; run full build/NTFS-junction/online-NuGet validation via operator shell or approved unsandboxed `scripts/validate.ps1`.
- **Files / Evidence:** `tests/WinForge.Modules.Apps.Tests/OfflinePackageVerificationServiceTests.cs#L562-L591`, `docs/DEVELOPMENT_ENVIRONMENT.md`
- **Applicable Future Tasks:** testing, security-tests, sandbox, ntfs-reparse

## 2026-11-30 -- Guard optional properties in dotnet package list --format json under PowerShell StrictMode.
- **Expected:** Under `Set-StrictMode -Version Latest`, iterating `$proj.frameworks` on `dotnet package list --vulnerable --include-transitive --format json` would cleanly report zero vulnerabilities.
- **Actual:** `.NET 10` omits the `"frameworks"` key entirely on projects with zero vulnerable packages, causing `Set-StrictMode` to throw `The property 'frameworks' cannot be found on this object` and misclassify a clean live audit as `UNAVAILABLE`.
- **Root Cause / Uncertainty:** Schema omission of empty `frameworks` arrays in NuGet's JSON output format.
- **Preventive Rule:** Check `.PSObject.Properties['problems']`, `.PSObject.Properties['sources']`, and `.PSObject.Properties['frameworks']` explicitly when parsing `dotnet package list --format json` under StrictMode, and treat non-empty `problems` or missing `sources` as `UNAVAILABLE`.
- **Files / Evidence:** `scripts/security-audit.ps1`
- **Applicable Future Tasks:** security-audit, nuget, powershell, release-engineering

## 2026-12-01 -- Omit unsupported MCP tool aliases from CLI 1.5.20 `.agents/agents/*/agent.md` `tools:` lists, and attach WPF `AutomationId` only to peer-backed elements.
- **Expected:** Custom subagents in `.agents/agents/*/agent.md` listing `call_mcp_tool`/`list_resources`/`read_resource` would invoke cleanly and reload on edit, and `AutomationProperties.AutomationId` on `ContentControl`/`Border`/`StackPanel`/`ItemsControl` would surface in UIA.
- **Actual:** Antigravity CLI 1.5.20 rejected `call_mcp_tool`, `list_resources`, and `read_resource` as unknown tool components at subagent startup and cached startup `.agents/agents/*/agent.md` snapshots until session restart; additionally, WPF elements whose `OnCreateAutomationPeer()` returns `null` are omitted from UIA trees.
- **Root Cause / Uncertainty:** CLI 1.5.20 subagent registry uses `read_file`, `write_file`, `edit_file`, `run_command`, `search_web` and loads `.agents/agents/*/agent.md` at session start; WPF UIA exposes controls with `AutomationPeer`s (`TextBlock`, `Button`, `TextBox`, `ComboBox`, `CheckBox`, `ProgressBar`, `DataGrid`, `ScrollViewer`).
- **Preventive Rule:** Omit unsupported MCP tool aliases from `.agents/agents/*/agent.md` (use session-scoped read-only `define_subagent` fallback if edited mid-session), and place `AutomationProperties.AutomationId` only on peer-backed WPF controls.
- **Files / Evidence:** `.agents/agents/*/agent.md`, `src/WinForge.App/Views/*.xaml`, `scripts/workflows/review-diff-workflow.py`
- **Applicable Future Tasks:** subagents, wpf-ui-testing, automation-id, batch-1-ui

## 2026-12-17 -- Use case-sensitive `-cmatch`/`-cnotmatch`/`-creplace` for ASCII letter-range regexes that must run on Windows PowerShell 5.1.
- **Expected:** `'Apps_ImportButton' -notmatch '^[A-Za-z][A-Za-z0-9_]+$'` is `False` on every runtime.
- **Actual:** On Windows PowerShell 5.1 with `tr-TR` culture it is `True`; PS 7 returns `False`. 13 UI harness tests failed on PS 5.1 only. The earlier "ExecutionPolicy" hypothesis was wrong (a Restricted policy would have run 0 tests, not 36).
- **Root Cause / Uncertainty:** PowerShell `-match` is case-insensitive; .NET Framework regex IgnoreCase uses the current culture, which lower-cases `I` to dotless `ı` (U+0131), outside `[a-z]`. .NET 10 case folding does not do this.
- **Preventive Rule:** Use case-sensitive regex operators (patterns list both cases) or `[StringComparison]::Ordinal*` for identifiers; run PowerShell tests under PS 5.1 and PS 7 with `tr-TR` culture.
- **Files / Evidence:** `scripts/ui-acceptance/UIAcceptance.Common.psm1`, `docs/specs/FAZ0_STABILIZATION.md`
- **Applicable Future Tasks:** powershell-5.1, turkish-i, ui-acceptance, faz1-i18n

## 2026-12-17 -- Run PowerShell self-test harnesses with `-File` and check the exit code; do not rely on script-scope functions inside `.GetNewClosure()` blocks.
- **Expected:** The UI harness gives the same result whether started with `powershell -File`, `& <script>` or PS Direct `Invoke-Command -FilePath`.
- **Actual:** Wrapper/PS Direct invocation produced `36 PASS / 20 FAIL` (matching the `Agent-01` VM run) on PS 5.1 and PS 7, and the wrapper process still exited `0`.
- **Root Cause / Uncertainty:** Closures from `.GetNewClosure()` resolve commands from the global scope; the harness helper `New-MockWindowSnapshot` was visible there only when the script ran via `-File`. A script that calls `exit 1` from `& <script>` does not make the outer process fail.
- **Preventive Rule:** Capture helpers used inside closures as a LOCAL variable in the scope that calls `.GetNewClosure()` (`$fn = ${function:Name}` → `& $fn`; closures copy only that scope's locals, script-scope variables are not visible under `& <script>`); do not publish to `function:global:`. Gate the exit code on the full list of expected case ids, not only on failure counts. Invoke harnesses with `-File` and assert `$LASTEXITCODE`.
- **Files / Evidence:** `tests/Test-UIAcceptanceHarness.ps1`, `scripts/validate.ps1`
- **Applicable Future Tasks:** ui-acceptance, vm-acceptance, ps-direct

## 2026-12-18 -- `@($null).Count` is 1: count possibly-null AST collections explicitly.
- **Expected:** `@($node.Traps).Count -eq 0` is true for a block without `trap`.
- **Actual:** `NamedBlockAst.Traps` is `$null` when empty, `@($null)` has one element, so every valid catalog was rejected by the new literal-only AST allowlist.
- **Root Cause / Uncertainty:** PowerShell array subexpression wraps `$null` into a one-element array.
- **Preventive Rule:** Use `($null -eq $x) -or ($x.Count -eq 0)` for AST collections (`Traps`, `Redirections`, `UsingStatements`) and test the positive path (real catalogs) together with negative cases.
- **Files / Evidence:** `WinForge.ps1` (`Import-WFDataFile`), `tests/Test-V1Hardening.ps1` (DF-01..DF-07)
- **Applicable Future Tasks:** powershell, ast, v1

## 2026-12-18 -- gitleaks path allowlists match the path as walked: anchor them to repo-relative paths.
- **Expected:** `(^|[\\/])(TestResults|bin|obj)[\\/]` excludes only generated output.
- **Actual:** With an absolute `--source`, a checkout below any folder named `bin`/`obj`/`TestResults` excluded the whole repository (gitleaks exit `0` on a planted token).
- **Root Cause / Uncertainty:** In `--no-git` mode finding paths are the walked paths; with `--source .` they are repo-relative (`src/x.cs`).
- **Preventive Rule:** Run gitleaks from the repo root with `--source .`, anchor allowlist regexes with `^`, keep a negative-control test (`tests/Test-GitleaksScope.ps1`), and treat a missing scanner as BLOCKED at release level.
- **Files / Evidence:** `.gitleaks.toml`, `scripts/security-audit.ps1`, `tests/Test-GitleaksScope.ps1`
- **Applicable Future Tasks:** security-audit, release

## 2026-12-18 -- Path checks before `Remove-Item` are not a security boundary; bind the delete to the verified handle.
- **Expected:** Re-checking every path component for reparse points right before `Remove-Item` prevents junction redirection.
- **Actual:** `Remove-Item` resolves the path again, so a junction swapped in after the check still redirects an elevated delete (time-of-check/time-of-use).
- **Root Cause / Uncertainty:** Any API that takes a path re-resolves it.
- **Preventive Rule:** Open with `FILE_FLAG_OPEN_REPARSE_POINT`, verify attributes and `GetFinalPathNameByHandle` through that handle, then delete through the same handle; verify the root's real path equals its lexical long path (covers ancestors). Test the race by swapping a directory for a junction after the scan.
- **Files / Evidence:** `modules/Invoke-Maintenance.ps1`, `tests/Test-V1Hardening.ps1` (TMP-01..TMP-06)
- **Applicable Future Tasks:** file-deletion, elevation, v2-maintenance

## 2026-12-18 -- A held directory handle without FILE_SHARE_DELETE is the scope boundary, not a path prefix.
- **Expected:** Handle-bound file deletes plus a case-insensitive "is under root" path check keep Temp cleanup inside the root.
- **Actual:** Between checks the root or a parent could still be renamed/replaced; text-prefix scope does not bind identity.
- **Root Cause / Uncertainty:** Anything re-resolved by path is racy; only open handles pin identity.
- **Preventive Rule:** Open the root and each traversed directory without `FILE_SHARE_DELETE`, keep them open while processing children, list through the handle and open children relative to the parent handle (`NtCreateFile` RootDirectory). Test with a hook that renames the directory and root right before a delete (mutating to `FILE_SHARE_DELETE` must fail the test).
- **Files / Evidence:** `modules/Invoke-Maintenance.ps1`, `tests/Test-V1Hardening.ps1` (TMP-05)
- **Applicable Future Tasks:** file-deletion, elevation, v2-maintenance

## 2026-12-18 -- PowerShell array/listing pitfalls that silently change data (PS 5.1 vs 7).
- **Expected:** Helpers return arrays unchanged; `Get-ChildItem -ErrorAction Stop` fails on a denied directory; `[ordered]` keys are case-sensitive; `Split([char]0, RemoveEmptyEntries)` drops empty entries everywhere.
- **Actual:** (1) `return $value` unrolls `[]`→`$null`, `[x]`→`x`; `Write-Output -NoEnumerate` on PS 7 wraps scalars. (2) PS 7 `Get-ChildItem` lists a denied directory as empty (no error). (3) `[ordered]@{}` is case-insensitive. (4) .NET Framework has no `Split(char, StringSplitOptions)`; PS 5.1 binds `Split(params char[])` and keeps a trailing empty entry.
- **Root Cause / Uncertainty:** Pipeline enumeration; .NET `EnumerationOptions.IgnoreInaccessible` default; overload resolution differences between .NET Framework and .NET.
- **Preventive Rule:** (1) `return , $value` and type-check JSON fields exactly. (2) Use `[IO.Directory]::GetFiles` with `EnumerationOptions{IgnoreInaccessible=$false}` on PS 6+ for security-relevant listings. (3) Use `OrderedDictionary([StringComparer]::Ordinal)` when case matters. (4) Use `Split([char[]]@([char]0), ...)`. Run every gate on PS 5.1 and PS 7.
- **Files / Evidence:** `modules/Set-WindowsTweaks.ps1` (RB-13..15), `tests/Test-WorkspaceTransfer.ps1`, `scripts/security-audit.ps1` (`b4ecd0b`)
- **Applicable Future Tasks:** powershell, v1-security, validation-scripts