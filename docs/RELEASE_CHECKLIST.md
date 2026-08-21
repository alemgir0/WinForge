# WinForge Release Checklist

This document details the mandatory pre-release qualification steps for both the modern **.NET 10 / WPF** application and the legacy **PowerShell v1** package.

---

## 1. Modern .NET 10 / WPF Application Release Qualification

### A. Repository & Working Tree Hygiene
- [ ] **Git Working Tree**: Verify working tree is clean (`git status --short`).
- [ ] **Git Whitespace & Formatting**: Verify no whitespace/line ending anomalies:
  ```powershell
  git diff --check
  ```

### B. Standard Build & Canonical Test Suite (Non-Elevated / CI)
Normal developer builds and CI runs execute the unit test suite with integration tests disabled by default:
```powershell
# Ensure integration test gating variable is unset
Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue

# Build solution
dotnet build WinForge.slnx --no-restore -m:1

# Run canonical test suite
dotnet test WinForge.slnx --no-build -m:1
```
- [ ] **Build Quality**: 0 Errors, 0 Warnings.
- [ ] **Baseline Test Results**:
  - **Total**: 514
  - **Passed**: 478
  - **Failed**: 0
  - **Skipped**: 36 (*Gated Windows platform integration tests*)

### C. Live Windows Platform Qualification (Explicit Opt-In)
*Note: Elevated mutating tests are not required for standard developer builds. They are run as part of pre-release qualification on a designated Windows test host.*

#### 1. Non-Elevated Opt-In Run
In a standard (non-elevated) PowerShell terminal:
```powershell
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = "1"
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj
```
- [ ] **Read-Only Integration Tests**: Pass successfully.
- [ ] **Privileged Mutating Tests**: Explicitly skipped due to non-elevated session.

#### 2. Elevated Administrator Qualification Run
In an **Elevated (Administrator)** PowerShell terminal:
```powershell
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = "1"
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj
```
- [ ] **Full Platform Suite Execution**:
  - **Total**: 167
  - **Passed**: 167
  - **Failed**: 0
  - **Skipped**: 0

#### 3. Post-Test System Invariant Verification
- [ ] **Disposable Resource Cleanup**: Verify zero lingering test ports (e.g. `WinForge_TestPort_*`, `IP_127.0.0.1_*`) or ephemeral test queues.
- [ ] **Default Printer**: Unchanged from initial state.
- [ ] **Queue Count**: Active printer queue count matches initial pre-test baseline (queue comparison empty).
- [ ] **Driver Count**: Installed printer driver count matches initial pre-test baseline (driver comparison empty).

### D. WPF Application Launch & Smoke Test
```powershell
dotnet run --project src/WinForge.App/WinForge.App.csproj
```
- [ ] **Shell Window**: Launches smoothly with responsive navigation.
- [ ] **Printer Inventory View**: Correctly enumerates local printers, default status, and details pane.
- [ ] **Diagnostic Panes**: DEVMODE diagnostics, PrintTicket capabilities, and print job inspector load without exceptions.

---

## 2. Legacy PowerShell v1 Packaging (Maintenance Releases)

If preparing a legacy PowerShell distribution zip:
- [ ] **Launch Test**: `Launch-WinForge.bat` launches PowerShell 5.1 and triggers UAC elevation.
- [ ] **Preflight Check**: Preflight succeeds or handles degraded mode cleanly.
- [ ] **App Catalog**: `AppCatalog.psd1` loads correctly.
- [ ] **Tweak Engine (Safe)**: Safe tweaks apply and roll back cleanly via snapshots.
- [ ] **Maintenance**: Temp cleaner and `winget upgrade` execute without errors.
- [ ] **Packaging Script**: `tools/package-release.ps1` builds clean distribution archive with `.keep` files in `logs/` and `backups/`.
