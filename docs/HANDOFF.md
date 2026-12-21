# WinForge v2 Session Handoff

## 0. Current State (2026-12-18 — Faz 0 Stabilization on `fix/faz0-stabilization`, review round 2 fixes)

- **Host / repository**: Windows 11 dev host `<DEV_HOST>`, `C:\Dev\active\winforge` (supersedes the `<TEST_VM>` dev-host paths in §1). `<TEST_VM>` is now the Hyper-V **test VM** driven from this host (`<WORKSPACE_SCRIPTS>\Set-TestVMNetworkMode.ps1`, in-guest `Set-TestVMProdBlock.ps1`, which needs `-BlockedCidrs` for `-Mode Enable`).
- **Branch**: `fix/faz0-stabilization` = `main @ 9540261` + fast-forward `vm-wip-20261215 @ 45f464c` + Faz 0 commits (local only; nothing pushed, merged or tagged). Round 0 ended at `f68a7f3`, review round 1 at `522013b`, review round 2 code at `b4ecd0b` (see `FAZ0_STABILIZATION.md` "Review Round 1/2"). Remotes: `origin`, `internal-mirror`.
- **Spec and status**: [docs/specs/FAZ0_STABILIZATION.md](specs/FAZ0_STABILIZATION.md). Slice C design: [docs/specs/SLICE_C_SA03_SA04.md](specs/SLICE_C_SA03_SA04.md).
- **Host evidence (2026-12-18, review round 2, commit `b4ecd0b`, `tr-TR`)**: `validate.ps1 -Level SecurityRelease` PASS on PS 7.6.11 and PS 5.1.26100: build `0` warnings; `test-safe.ps1` `1147 PASS / 0 FAIL / 57 NotExecuted (1204)`; AST check `29` files `0` errors; UI harness `57/57` (expected-id gate); `Test-V1Hardening.ps1` `28/28`; `Test-WorkspaceTransfer.ps1` `5/5`; secret-scan scope test PASS (both scanners + tracked-file rejection); gitleaks `no leaks`; built-in scan `482` files clean; `513` tracked, none under gitleaks exclusions; NuGet audit `PASSED`. Earlier numbers belong to their commits: round 1 `522013b` (`1142/0/57`, `25/25`, `28` files), round 0 `f68a7f3` (`1138/0/57`, `56/56`, `15/15`, `23` files).
- **Open**:
  - Resolved (operator decision 2026-12-17): gitleaks `8.30.1` had `5` pre-existing synthetic findings. The redactor fixture value was changed to a low-entropy synthetic value (`LogSensitiveDataRedactorTests` `20/20`); `.gitleaks.toml` keeps all default rules and excludes only generated `TestResults/`, `bin/`, `obj/` (negative control: `src/` and `binary/` still detected). `security-audit.ps1` → `PASS`.
  - `<TEST_VM>` (operator-run, admin host shell, 2026-12-17): checkpoint `pre-faz0-20261217`; network `Offline`; harness PS 5.1 `56/56`; `Test-V1Hardening.ps1` `15/15`; `C:\WinForge-Setup` dev-VM kit imported to `scripts/vm-setup/`. Desktop session (`Medium`, PS 7, `Offline`) on clean clone `0b0f5d6`: `-PreflightOnly` `PASS (0)`; LIVE Apps `BLOCKED (2, SA03_INVOKE_ACTION_UNVERIFIED)`, `WinForge.exe` not launched. Receipt `formalG6Eligible=False` only because of `6x NU1900` (offline NuGet audit), not code warnings — details in `FAZ0_STABILIZATION.md` Acceptance 5. **This VM evidence is for `0b0f5d6` and is superseded** by review round 1 (`UIAcceptance.Common.psm1` changed).
  - Review round 1 (Codex, 2026-12-18): `DÜZELTME GEREKİR` (1 P0 + 6 P1 + 4 P2) → fixed (`522013b`); `<TEST_VM>` round-1 evidence on `522013b` superseded.
  - Review round 2 (Codex re-review of `522013b`): `DÜZELTME GEREKLİ` (1 P0 + 5 P1 + 1 P2) → fixed (`f1f4388`..`b4ecd0b`). `<TEST_VM>` (operator-run, `Offline`) on `b4ecd0b`: bundle SHA-256 host = VM; harness PS 5.1 `57/57`, v1 `28/28`, workspace transfer `5/5`; `ControlledBuild` receipt `37DBF14B…7BA2F8` (`formalG6Eligible=False`, `6x NU1900` offline only); `-PreflightOnly` `PASS (0)`; LIVE Apps `BLOCKED (2, SA03_INVOKE_ACTION_UNVERIFIED)`, `WinForge.exe` not launched, `commands=[]` (campaign-summary evidence). Next: Codex re-review `ONAY`, then operator approval for merge/push/`v1.1-stable` tag.

## 1. Current Project State (2026-12-07 — `<TEST_VM>` Baseline Sync + Batch 3 Committed @ `540ac03` + Batch 4 Slice 9 In Progress)

- **Active Development Host**: `<TEST_VM>` (`Windows 11` / OS `10.0.26200.0`, Build `26200.9974`, `25H2`; historical source & Hyper-V host: `<DEV_HOST>`).
- **Repository**: `<VM_REPO_DIR>` *(historical `<DEV_HOST>` path: `<DEV_REPO_DIR>`)*.
- **Operating Mode**: **Antigravity-only** temporary mode (Antigravity CLI `1.5.25`, `7` custom agents loaded, `32` workspace skill directories / `31` model-invocable workspace skills, MCP servers not loaded in active runtime, lifecycle hooks disabled). Codex CLI `0.174.0` is installed but temporarily unavailable due to quota; do not invoke Codex/OpenAI API resources.
- **Branch / `HEAD`**: `main` (`ahead 21` vs `origin/main`) @ `540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23` (`checkpoint(winforge): preserve reviewed Batch 3 product baseline`, **112 files changed**, `20961 insertions(+)`, `467 deletions(-)`).
- **Verified Ancestors**: `8641d64fe72d9b1a3497e50915155c907acd5173` (Apps/bootstrap baseline), `38692e6c25a21e8e17c53dd5d4478e99679b7e24` (`fix(printers): support safe first-queue creation`).
- **Remaining Working Tree (Post-`540ac03`)**:
  - `1` post-checkpoint Slice 9 product test edit: `tests/WinForge.Core.Tests/LogSensitiveDataRedactorTests.cs` (runtime-assembled synthetic PEM fixture).
  - Remaining non-product paths kept outside the Batch 3 commit (`.agents/**`, `.codex/**`, `docs/**`, `scripts/*.ps1`, `scripts/workflows/review-diff-workflow.py`, `.gitignore`), including the `<TEST_VM>` baseline synchronization updates to the 4 operational docs and `scripts/vm-acceptance.ps1` + `scripts/security-audit.ps1`. `TestResults/` and `publish/` remain excluded/ignored.
  - Parallel write worktrees remain **blocked** until the remaining working tree is clean; work serially with a single writer.
- **Verified Safe Suite Evidence** (for `540ac03` product baseline):
  - **`<TEST_VM>` FullSafe Run** (`TestResults/safe-20261207-141343`): `1100` passed, `0` failed, `57` skipped (`NotExecuted`), `1157` total across 9 assemblies (`App` `199`, `Core` `77`, `Apps` `196`, `Logs` `12`, `Network` `23`, `Printers` `189`, `SystemHealth` `7`, `Windows` `7`, `Platform.Windows` `390P/0F/57S [447T]`).
  - **Historical `<DEV_HOST>` Batch 3 Runs**: Focused (`TestResults/safe-20261204-163803`: `182P/0F/2S [184T]`) and FullSafe (`TestResults/safe-20261204-164054`: `1100P/0F/57S [1157T]`, build `0` warnings/errors, architecture boundaries & `git diff --check` passed).
  - **Skip Reconciliation (`57` `NotExecuted` skips)**: `44` opt-in Windows integration + `10` `[Trait("Category", "StagingSecurity")]` acceptance + `2` `[Trait("Category", "StagingSecurityDiagnostic")]` diagnostics (`DiagnosticDaclPositiveControl_MaskAB_IndependentStandardUser`, `DiagnosticLinkedTokenQuery_CurrentSessionContext`) + `1` opt-in live package download (`10 + 2 = 12` VM-only security cases).
  - **Independent Reviews (Batch 3)** (`TestResults/batch3-review-20261204-r2/product.patch`, SHA-256 `3A3AE31ECBD8CD1AEFFEDEB33A5A799FFC01AE43008198E4661EEC7167CE6BC3`): Independent Code Review = **Approved**; Independent Security Review = **`APPROVE_WITH_NOTES`**.
- **Batch 4 Slice 8 (Completed)**: [LEGACY_MIGRATION_PARITY.md](LEGACY_MIGRATION_PARITY.md) (`18` legacy tweaks in `data/TweakCatalog.psd1`: `14` migrated into `WinForge.Modules.Windows`, `3` excluded, `1` deferred `SetPowerHighPerformance`; `27` apps / `4` categories audited; `9/9` `.ps1`/`.psd1` PS 5.1 AST `0` errors / `0` PS 7 tokens; `0` local edits to v1 files). `.agents/skills/winforge-legacy-migration/references/v1-parity-map.md` reconciled to `18` legacy capabilities (`14` migrated, `3` excluded, `1` deferred) while keeping legacy capability counts distinct from v2 implemented counts and preserving pending live acceptance gates.
- **Batch 4 Slice 9 (Dev-PC Release Readiness & M040A.1 Package Integrity)**:
  - **Focused Redaction Re-verification (Historical `<DEV_HOST>`)**: `dotnet test tests/WinForge.Core.Tests/WinForge.Core.Tests.csproj --no-restore --filter "FullyQualifiedName~LogSensitiveDataRedactorTests"` -> **20 passed, 0 failed, 0 skipped** (`592 ms`).
  - **Live Security & G4 NuGet Audit (Historical `<DEV_HOST>`, `scripts/security-audit.ps1 -SkipRestore`, approved network run against `https://api.nuget.org/v3/index.json`)**:
    - `NuGet Vulnerability Audit`: **PASSED** (`0` known vulnerabilities across `18` project(s)). *(Inside `<TEST_VM>` sandbox without network, NuGet audit reports `UNAVAILABLE`; re-run in operator shell with network before final release sign-off.)*
    - `Secret Scan`: **PASSED**.
    - `Security Invariants`: **PASSED** (`10` `Category=StagingSecurity` acceptance + `2` `Category=StagingSecurityDiagnostic` diagnostics reported separately; `IsDeploymentAuthorized => false`).
    - `Release Integrity`: **PASSED** (`Deterministic=true`, `EnableNETAnalyzers=true`, HTTPS-only `NuGet.Config`).
  - **Artifact Integrity Snapshot**:
    - Committed source `HEAD`: `540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23`
    - Reviewed Batch 3 patch `TestResults/batch3-review-20261204-r2/product.patch`: `3A3AE31ECBD8CD1AEFFEDEB33A5A799FFC01AE43008198E4661EEC7167CE6BC3`
    - **Active M040A.1 Clean Source Package (`540ac03`, `schemaVersion: 2`)**:
      - Directory: `TestResults/m040a1-source-package-540ac03-20261207-145837`
      - Archive `m040a1-vm-source-package.zip`: `F2C1BB75F36D3C6802953F609F0ABFDFB6799A6E49D6CF9659AB966107792937` (`149` committed files across 4-project transitive closure)
      - Manifest `package-manifest.json`: `0597137940CCE261D2C877799C15A75897F502C25A41895687A2E711CBB1E219`
    - **Historical `8641d64` Overlay (INCOMPATIBLE / DO NOT APPLY TO `540ac03`)**:
      - `TestResults/m040a1-operator-package/m040a1-vm-overlay.zip`: `2238B104F44027CE2774B2E9E5EF6B3F9BF1A48A5AD13498AB6F9F96D102C762` — preserved intact as historical `2026-12-01` evidence only; incompatible with `540ac03` (would silently roll back Batch 2/3 security hardening in `WindowsTrustedSignerPolicyProvider.cs` and `WindowsTrustedSignerPolicySecurityInspector.cs`, and omits transitive dependencies). Explicitly rejected by `scripts/vm-acceptance.ps1 -Mode VerifyPackage`.
    - **Stale Publish Warning**: `publish/WinForge` (`2026-08-21`) predates v2 Batches 0–4 and is **NOT** current build evidence. Any new `dotnet publish`, release manifest, tag, or push requires separate explicit operator approval.

## 2. Consolidated Operator Evidence & Fixture Package (Pending Gates)

- **G6 — Live WPF & Runtime Acceptance** (Dev PC / designated Windows host, outside sandbox):
  1. `winapp ui` UIA inspection across views including `LogsView` (`21` `AutomationId`s) and `DashboardView` (`8` `AutomationId`s), plus live Logs/Dashboard navigation and file-picker export.
  2. Authorized read-only observation of live Windows `Security` event channel (4624 account masking in target locale).
  3. Provisioned Authenticode signing identity (end-to-end signing + cancellation rollback check) and real signed EXE/MSI fixtures for `WinVerifyTrust` handle inspection.
- **G7 — Live Elevated Qualification & Legacy PS 5.1 Smoke Test**:
  1. Designated test host live TCP/IP Spooler qualification + zero-leak cleanup (`docs/RELEASE_CHECKLIST.md` §1.C).
  2. Live Windows PowerShell 5.1 v1 smoke test (`Launch-WinForge.bat`, preflight, safe tweaks, packaging — `docs/RELEASE_CHECKLIST.md` §2).
- **G8 — Disposable Hyper-V VM Security Acceptance (`M040A.1` OPEN)**:
  - Transfer and extract the **clean `540ac03` source package** `TestResults/m040a1-source-package-540ac03-20261207-145837/m040a1-vm-source-package.zip` (SHA-256 `F2C1BB75F36D3C6802953F609F0ABFDFB6799A6E49D6CF9659AB966107792937`) into a fresh guest directory per [MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md](MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md#addendum-3-clean-540ac03-source-package-supersedes-8641d64-overlay) — **do NOT apply the stale historical `8641d64` overlay** — and return TRX results for `10` `StagingSecurity` acceptance cases + `2` `StagingSecurityDiagnostic` cases.
- **Current Gate Posture**: `M040A.1` **OPEN**; `M041` **Blocked**; Deployment execution **Disabled** (`IsDeploymentAuthorized => false`, `CanApply => false`); Release readiness **Blocked** pending G4 live `<TEST_VM>` NuGet audit (`-FailOnAuditUnavailable`), G6, G7, G8, and explicit publish/tag/push approval.

## 3. Non-Negotiable Safety Boundaries

- Never run VM-only security tests (`Category=StagingSecurity` or `Category=StagingSecurityDiagnostic`) or `Prepare-StagingSecurityVmFixture.ps1` on the development PC.
- Never execute installers, modify printers/Spooler, alter ACLs/accounts/UAC/Defender, push, tag, or publish without explicit operator authorization.
- Never conflate local safe tests or stale `publish/WinForge` outputs with VM security acceptance or production readiness.
