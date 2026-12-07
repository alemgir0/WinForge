# Milestone 040B — Offline Deployment Launch Boundary Design & Fail-Closed Dry-Run

Status: **Non-Executing Design & Dry-Run Slice Only. `IsDeploymentAuthorized => false`, `CanApply => false`.**

## 1. Security Gate & Non-Negotiable Posture

Offline installer execution remains **completely disabled** across all WinForge layers, APIs, CLI flags, and UI controls. No `Process.Start`, `CreateProcessW`, or `msiexec.exe` invocation exists for offline deployment packages.

Unlocking execution in a future milestone requires **both**:
1. Full disposable Hyper-V VM acceptance of **M040A.1** (`10/10` `Category=StagingSecurity` pass, `0` skips, resolution of DACL `SetSecurityInfo` Win32 5 and genuine UAC linked-token Win32 1312 root causes).
2. Dedicated **M040B launch-boundary security review and VM proof** covering all process-creation and reopening vectors below.

## 2. Approved Installer Recipes (Curated Scope Only)

`ApprovedInstallerRecipeRegistry` constrains M040B dry-run planning exclusively to the five curated WinForge packages with exact `PackageId` + `InstallerType` matching:

| Package ID | Approved Installer Type | Launch Kind | Quiet Arguments | Expected Exit Codes | Elevation | Rollback |
| --- | --- | --- | --- | --- | --- | --- |
| `7zip.7zip` | `msi` | `MsiExec` | `/i {installer} /qn /norestart` | `0, 3010` | Required | Not supported |
| `VideoLAN.VLC` | `nullsoft` | `DirectExecutable` | `/S` | `0` | Required | Not supported |
| `Notepad++.Notepad++` | `nullsoft` | `DirectExecutable` | `/S` | `0` | Required | Not supported |
| `Mozilla.Firefox` | `msi` | `MsiExec` | `/i {installer} /qn /norestart` | `0, 3010` | Required | Not supported |
| `Git.Git` | `inno` | `DirectExecutable` | `/VERYSILENT /NORESTART /SP-` | `0, 3010` | Required | Not supported |

All other package IDs or installer types fail closed (`RecipeNotApproved` or `UnsupportedInstallerType`).

## 3. Launch-Boundary Threat Model (Mandatory Before Future Execution)

1. **Handle-to-Path Reopening**: Holding a verified file handle (`SafeFileHandle`) in M040A does not force `CreateProcessW` or `msiexec.exe` (Windows Installer service) to read the exact handle rather than reopening the path. Protected staging ancestors, `OWNER RIGHTS` restrictions, and pre-launch SHA-256/file-identity revalidation must hold continuously across handoff.
2. **DLL Side-Loading & Working Directory**: Installers launched from untrusted or writable directories can load attacker-planted DLLs. Future execution must pin the working directory to an administrator-owned, protected staging directory with `UseShellExecute = false` and `ArgumentList`.
3. **Environment & Search-Path Hygiene**: Inherited `PATH`, `TEMP`, `TMP`, and loader variables must be sanitized to vetted system/protected directories; `%SystemRoot%\System32\msiexec.exe` must be resolved explicitly without `PATH` lookup.
4. **Vendor Extraction & Child Processes**: NSIS/Inno self-extractors create temporary directories and spawn child processes; per-recipe VM monitoring must verify extracted temp ACLs and zero privilege leakage.

## 4. Implemented Fail-Closed Dry-Run Architecture (M040B Slice)

- **Core (`WinForge.Core.Apps`)**: `ApprovedInstallerRecipe` (`IsExecutionEnabled => false`), `OfflineDeploymentDryRunItem`, `OfflineDeploymentDryRunPlan` (`CanApply => false`, `IsDeploymentAuthorized => false`), `OfflineDeploymentExecutionAttemptResult`, `IOfflineDeploymentRecipeRegistry`.
- **Module (`WinForge.Modules.Apps`)**: `ApprovedInstallerRecipeRegistry`, `OfflineDeploymentPlanningService.PlanDryRunAsync` (combines `OfflineDeploymentSecurityPreflight` + verified manifest descriptors + approved recipe matching), and `ExecuteBlockedAsync` (unconditionally returns `Executed: false`, `BlockCode: "DeploymentExecutionDisabled"`).
- **WPF (`WinForge.App`)**: `OfflinePackageBuilderViewModel` exposes `PlanOfflineDeploymentCommand`, `IsDeploymentExecutionEnabled => false`, `CanApplyDeployment => false`, and `ExecuteOfflineDeploymentCommand` (`canExecute: _ => false`).
