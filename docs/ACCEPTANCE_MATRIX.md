# WinForge v2 Acceptance Matrix

Separates **Local Safe Automated Verification** (dev PC, unprivileged, non-mutating) from **Opt-In Host Integration**, **Disposable-VM Adversarial Security Acceptance**, and **Release Readiness**.

## Verification Gate Definitions

| Gate | Command / Owner | Environment | What Passing Proves | What Passing Does NOT Prove |
| --- | --- | --- | --- | --- |
| **G1 — Fast Build & Focused Safe Tests** | `pwsh -File scripts/validate.ps1 -Level Fast` | Dev PC (sandboxed) | Zero warnings/errors; focused unit & ViewModel regression pass | Real OS behavior, ACL enforcement, UI rendering |
| **G2 — Module & Architecture Check** | `pwsh -File scripts/validate.ps1 -Level Module -Module <Name>` | Dev PC (sandboxed) | Layer boundaries (`Core <- Platform`, P/Invoke isolation), module + App tests pass | Live Windows integration, VM security |
| **G3 — Full Safe Suite** | `pwsh -File scripts/validate.ps1 -Level FullSafe` | Dev PC (sandboxed) | Full solution build (0 warnings), all non-gated tests pass, exact TRX skip inventory | Any skipped integration, download, or VM security case |
| **G4 — Security & Release Audit** | `pwsh -File scripts/validate.ps1 -Level SecurityRelease` | Dev PC (network needed for NuGet advisory feed) | Secret scan clean, fail-closed invariants intact, NuGet vulnerability audit (`PASSED` or explicitly `UNAVAILABLE`) | Production readiness if audit is `UNAVAILABLE` or VM gates unmet |
| **G5 — Read-Only Windows Integration** | Opt-in `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1` (narrow `Category=ReadOnly*` filter) | Dev PC (non-elevated) | Live read-only registry, offline inventory, package verification, and policy inspection | Mutating Spooler workflows, VM adversarial ACL enforcement |
| **G6 — Safe Read-Only WPF UI Verification** | `winapp ui` (`winapp 0.8.0`, per `winforge-ui-testing`) | Dev PC (non-elevated, outside sandbox) | Window launch, UIA tree, navigation, read-only states, disabled commands, screenshots | Mutating operations |
| **G7 — Elevated Live Spooler Qualification** | `docs/RELEASE_CHECKLIST.md` §1.C | Designated Windows test host (elevated) | Live TCP/IP port & queue creation/removal + zero-leak cleanup invariants | Offline installer execution safety |
| **G8 — Disposable-VM Adversarial Security (M040A.1)** | Operator-only (`docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md` + `scripts/vm-acceptance.ps1 -Mode AnalyzeTrx`) | Disposable Hyper-V Windows 11 VM | 10/10 `Category=StagingSecurity` pass, 0 skips, 84 ACL rows (`Win32=5`), 6 directory-guard controls (`Win32=32`), owned cleanup | Launch-boundary safety (M040B still required) |

## Current Milestone Acceptance Matrix

| Milestone / Subsystem | G1–G3 Safe Suite | G4 Security Audit | G5 Read-Only Win | G6 UI Check | G7 Elevated Spooler | G8 VM Security | Overall Acceptance |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Printer Management v1 | Verified (see latest safe run) | Applicable | Applicable | Pending `AutomationId` | Historical v1 qualification (`RELEASE_CHECKLIST.md`) | N/A | `AutomatedTestsPassed` (re-qualify before release) |
| M035 Installed Apps Inventory | Verified | Applicable | Historical 4/4 pass (M040A.1 report) | Pending | N/A | N/A | `AutomatedTestsPassed` |
| M036 WinGet Catalog Resolver | Verified | Applicable | Opt-in live COM check | Pending | N/A | N/A | `AutomatedTestsPassed` |
| M037 Offline Inventory Export/Import | Verified | Applicable | Historical pass | Pending | N/A | N/A | `AutomatedTestsPassed` |
| M038 Offline Package Builder | Verified | Applicable | Opt-in live download gated | Pending | N/A | N/A | `AutomatedTestsPassed` |
| M039 Package Trust & Verification | Verified | Applicable | Historical pass | Pending | N/A | N/A | `AutomatedTestsPassed` |
| M040 Deployment Security Preflight | Verified | Applicable | Historical pass | N/A (Apply UI disabled) | N/A | N/A | `Blocked` (Execution Disabled) |
| M040A / M040A.1 Secure Staging & Harness | Harness decision tests verified (40 safe cases) | Applicable | Read-only token observation only | N/A | N/A | **NotExecuted (0/10)** | `SecurityBoundaryPartial` / `AwaitingVmValidation` |
| M040B / M041 Offline Execution & Reports | `NotStarted` | N/A | N/A | N/A | N/A | Blocked on M040A.1 | `Blocked` |

> **Rule**: A `Skip` is strictly `NotExecuted`. Never reclassify a skipped or unavailable check as `Passed`.
