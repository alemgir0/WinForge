# WinForge Legacy PowerShell v1 Migration Parity & Compatibility Audit

Authoritative Batch 4 (Slice 8) audit mapping all legacy PowerShell 5.1 (`v1`) entrypoints, modules, catalogs, and packaging tools against the modern `.NET 10 / WPF` (`v2`) architecture.

- **Baseline `HEAD`**: `8641d64fe72d9b1a3497e50915155c907acd5173` (`main`)
- **Policy**: Existing v1 scripts are working, stable code (`AGENTS.md`, `docs/FEATURE_INVENTORY.md`). None of the 10 legacy v1 files were modified; v1 remains usable and Windows PowerShell 5.1 compatible while v2 evolves under `src/` and `tests/`.

---

## 1. Legacy v1 File Inventory & Static PowerShell 5.1 Verification

All 10 legacy v1 assets have **0 uncommitted changes** against `8641d64`. Static AST validation (`[System.Management.Automation.Language.Parser]::ParseFile`) across all 9 PowerShell files (`.ps1` and `.psd1`) reported **0 parse errors** and **0 PowerShell 7-only operator tokens** (`??`, `??=`, `&&`, `||`).

| Legacy File | Size (Bytes) | Parse Errors | PS 7 Tokens | Functions Defined | Disposition / Role |
| --- | ---: | ---: | ---: | ---: | --- |
| `Launch-WinForge.bat` | 1,898 | N/A (Batch) | N/A | N/A | `IntentionallyReplaced` in v2 (least-privilege shell); v1 UAC launcher preserved |
| `WinForge.ps1` | 22,746 | 0 | 0 | 11 | `Replaced` by `WinForge.App` WPF shell; v1 menu/log host preserved |
| `modules/Invoke-PreflightCheck.ps1` | 14,846 | 0 | 0 | 7 | `Migrated / Safely Replaced` across `SystemHealth`, `Network`, `Apps`, `Security`, `Dashboard` |
| `modules/Install-Applications.ps1` | 25,001 | 0 | 0 | 8 | `PartiallyMigrated` (M035–M040B strict trust model; installer execution `Blocked`) |
| `modules/Set-WindowsTweaks.ps1` | 42,279 | 0 | 0 | 17 | `Migrated` for registry tweaks (`WinForge.Modules.Windows`); powercfg deferred |
| `modules/Invoke-Maintenance.ps1` | 14,564 | 0 | 0 | 7 | `PartiallyMigrated` (temp cleanup migrated & hardened; SFC/DISM read-only only) |
| `modules/Invoke-BackupRestore.ps1` | 25,035 | 0 | 0 | 7 | `PartiallyMigrated` (`IRemediationLifecycle` + M037 offline inventory; raw `reg.exe` / `winget import` legacy-only) |
| `data/AppCatalog.psd1` | 4,037 | 0 | 0 | 0 | **4 categories, 27 apps**; 5 curated IDs enabled in M036/M038/M040B |
| `data/TweakCatalog.psd1` | 27,231 | 0 | 0 | 0 | **18 tweaks** (`10` Safe, `5` Advanced, `3` Risky): `14` migrated, `3` excluded, `1` deferred |
| `tools/package-release.ps1` | 2,826 | 0 | 0 | 0 | `LegacyOnly` v1 distribution ZIP packager (see §5 findings) |

---

## 2. Module & Function-Level Parity Matrix

### A. Entrypoints & Shell

| v1 Asset / Functions | v1 Behavior | v2 Target | Status | Notes |
| --- | --- | --- | --- | --- |
| `Launch-WinForge.bat` | Checks `net session`; auto-elevates via `Start-Process -Verb RunAs` | `WinForge.App` (`App.xaml.cs`, `MainWindow.xaml`) | `IntentionallyReplaced` | v2 runs least-privilege by default (`AGENTS.md`); no auto-elevation on startup |
| `WinForge.ps1` (`Write-WFLog`, `Write-WFStatus`, `Write-WFSeparator`, `Show-WFBanner`, `Read-WFMenuChoice`, `Read-WFConfirmation`, `Read-WFDoubleConfirmation`, `Format-WFTable`, `Show-WFMainMenu`, `Invoke-WFExit`, `Invoke-WFMainLoop`) | Interactive console loop, Turkish status messages, Explorer restart prompt, `logs/WinForge_*.log` writer | `MainWindowViewModel`, `DashboardViewModel`, `WinForge.Modules.Logs`, `App.xaml.cs` | `Replaced` | `App.xaml.cs` resolves checkout-root `logs/` for `WinForge_*.log` interop (`LegacyLogsCompositionTests`) |
| `modules/Invoke-PreflightCheck.ps1` (`Get-WFOsInfo`, `Test-WFAdminElevation`, `Test-WFInternetAccess`, `Invoke-WFProcessWithTimeout`, `Test-WFWingetPresence`, `Test-WFWingetSourceHealth`, `Invoke-PreflightCheck`) | Registry OS build/edition check, `WindowsPrincipal` admin check, DNS lookup (`dns.google` / `one.one.one.one`), `winget --version` & `winget source list` stdout scraping | `WindowsSystemInventoryProvider`, `WindowsPrivilegeProbe`, `WinForge.Modules.Network`, `WinForge.Modules.Apps` (WinGet COM API), `DashboardViewModel` | `Migrated / Safely Replaced` | Replaces CLI stdout scraping with structured Windows APIs and WinGet COM catalog resolution |

### B. Applications (`Install-Applications.ps1` + `AppCatalog.psd1`)

- **v1 Functions (8)**: `Get-WFAppCatalog`, `Test-WFAppInstalled`, `Install-WFSingleApp`, `Start-WFBatchInstall`, `Show-WFCategoryAppsSelection`, `Show-WFAllAppsSelection`, `Show-WFInstalledStatus`, `Show-AppInstallMenu`.
- **v1 Catalog (`data/AppCatalog.psd1`)**: **4 categories, 27 apps** total:
  - `Temel Uygulamalar` (8): `7zip.7zip`, `voidtools.Everything`, `Notepad++.Notepad++`, `SumatraPDF.SumatraPDF`, `VideoLAN.VLC`, `Microsoft.PowerToys`, `Bitwarden.Bitwarden`, `ShareX.ShareX`.
  - `Tarayicilar` (3): `Brave.Brave`, `Mozilla.Firefox`, `Google.Chrome`.
  - `Teknik / Yonetici Araclari` (12): `Microsoft.PowerShell`, `Microsoft.WindowsTerminal`, `Microsoft.VisualStudioCode`, `Git.Git`, `WinSCP.WinSCP`, `PuTTY.PuTTY`, `WiresharkFoundation.Wireshark`, `Rufus.Rufus`, `CrystalDewWorld.CrystalDiskInfo`, `JAMSoftware.TreeSize.Free`, `AntibodySoftware.WizTree`, `RustDesk.RustDesk`.
  - `Multimedya / Iletisim` (4): `OBSProject.OBSStudio`, `Discord.Discord`, `Telegram.TelegramDesktop`, `qBittorrent.qBittorrent`.
- **v2 Parity**:
  - **Installed status (`Test-WFAppInstalled`)**: Replaced `winget list` stdout scraping with **M035** read-only HKLM/HKCU uninstall registry inventory (`WinForge.Modules.Apps` + `AppsView`).
  - **Catalog & offline packaging**: **M036–M040B** implement structured WinGet COM catalog resolution, offline inventory export/import, offline package build (`Analyze -> Build / Download`), `RSA-PSS-SHA256` signature & local trusted-signer policy verification, offline `WinVerifyTrust`, secure staging (M040A/M040A.1 VM-gated), and fail-closed dry-run planning for **5 curated recipes** (`7zip.7zip`, `VideoLAN.VLC`, `Notepad++.Notepad++`, `Mozilla.Firefox`, `Git.Git` — all 5 exist in `AppCatalog.psd1`).
  - **Live app installation (`Install-WFSingleApp`, `Start-WFBatchInstall`)**: **Blocked / Disabled** in v2 (`IsDeploymentAuthorized => false`, `CanApply => false`) pending M040A.1 VM acceptance and M040B launch-boundary sign-off.

### C. Maintenance & Backup/Restore (`Invoke-Maintenance.ps1` & `Invoke-BackupRestore.ps1`)

| v1 Capability / Functions | v1 Implementation | v2 Target & Disposition | Notes & Safety Delta |
| --- | --- | --- | --- |
| `Clear-WFTempFiles` | Deletes files older than 7 days in `$env:TEMP` & `%SystemRoot%\Temp` via `Get-ChildItem -Recurse` | `WinForge.Modules.SystemHealth` (`SystemMaintenanceService`, `WindowsSystemHealthNative`) — **Migrated & Hardened** | Adds handle-pinned ancestor checks, `NumberOfLinks == 1` enforcement, `IsUnsafeCleanupRoot`, and bounded `_maxScanEntries` against reparse/junction/hardlink escapes |
| `Invoke-WFSFC` | Runs mutating `sfc /scannow` | `WinForge.Modules.SystemHealth` — **PartiallyMigrated (Read-Only)** | Admin-gated `sfc /verifyonly` with `WorkingDirectory = Environment.SystemDirectory` |
| `Invoke-WFDISM` | Runs mutating `DISM /Online /Cleanup-Image /RestoreHealth` | `WinForge.Modules.SystemHealth` — **PartiallyMigrated (Read-Only)** | Admin-gated `DISM /Online /Cleanup-Image /CheckHealth` with `WorkingDirectory = Environment.SystemDirectory` |
| `Update-WFWingetApps` | Runs `winget upgrade --all --silent` | **Blocked / Deferred** | Software mutation remains disabled under M040/M040B posture |
| `Invoke-WFDiskCleanup` | Runs `cleanmgr.exe /sagerun:1` | **Deferred / LegacyOnly** | Relies on preconfigured `/sageset:1` state; not prioritized for v2 |
| `Clear-WFOldLogs` | Deletes `WinForge_*.log` older than 30 days | **Deferred / LegacyOnly** | v2 `WinForge.Modules.Logs` provides read-only query, account masking, and handle-bound redacted JSON/CSV export without deleting v1 logs |
| `Set-WFSingleTweak` / `Undo-WFSingleTweak` / `Save-WFSnapshotToDisk` (in `Set-WindowsTweaks.ps1`, 17 functions) | JSON tweak snapshots under `backups/tweaks/` | `IRemediationLifecycle` + `WindowsTweakService` + `NetworkDnsRemediationService` + `Printers` — **Migrated & Strengthened** | Adds typed `Detect -> Plan -> Backup -> Apply -> Verify -> Rollback`, strict `RegistryValueKind`, and mid-apply cancellation backup preservation |
| `New-WFFullBackup` (apps part) | `winget export` to `backups/full/` | **M037 Offline Inventory Export/Import** (`WinForge.Modules.Apps`) — **PartiallyMigrated** | Portable `schemaVersion: 1` privacy-minimized JSON without `winget` or network |
| `New-WFRegistryBackup`, `Get-WFBackupInventory`, `Show-WFBackupList`, `Restore-WFFromFullBackup`, `Remove-WFBackupEntry` | Arbitrary `reg.exe export` & `winget import` | **Deferred / LegacyOnly** | Arbitrary registry export and unverified `winget import` are outside current v2 safety model |

---

## 3. Exact 18-Tweak Parity Mapping (`TweakCatalog.psd1` -> `WindowsTweakCatalog.cs`)

`data/TweakCatalog.psd1` defines **18 tweaks** (`10` Safe, `5` Advanced, `3` Risky). `src/WinForge.Modules.Windows/WindowsTweakCatalog.cs` migrates **14**, permanently excludes **3** (`ExcludedTweakIds`), and defers **1** (`SetPowerHighPerformance`).

| # | v1 Tweak ID | v1 Risk / Scope | v1 `SupportsRollback` | v2 Status | v2 Notes / Policy |
| ---: | --- | --- | --- | --- | --- |
| 1 | `DisableTelemetry` | Safe / Machine | `$true` | `Migrated` | `RestorePrevious`; `Pro`/`Enterprise`/`Education` |
| 2 | `DisableAdvertisingId` | Safe / User | `$true` | `Migrated` | `RestorePrevious` |
| 3 | `DisableActivityHistory` | Safe / Machine | `$true` | `Migrated` | 2 HKLM policies; `RestorePrevious` |
| 4 | `DisableBingSearch` | Safe / User | `$true` | `Migrated` | `DeleteValue`; Explorer restart flagged |
| 5 | `ShowFileExtensions` | Safe / User | `$true` | `Migrated` | `RestorePrevious` |
| 6 | `ShowHiddenFiles` | Safe / User | `$true` | `Migrated` | `RestorePrevious` |
| 7 | `ShowSuperHiddenFiles` | Safe / User | `$true` | `Migrated` | `RestorePrevious` |
| 8 | `DisableStartupDelay` | Safe / User | `$true` | `Migrated` | `DeleteKeyIfCreated` |
| 9 | `SetPowerHighPerformance` | Safe / Machine | `$false` | `Deferred` | Uses `powercfg /setactive` with no rollback in v1; deferred until v2 adds active-plan capture & restore |
| 10 | `AutoEndHungTasks` | Safe / User | `$true` | `Migrated` | String `"1"` / `RestorePrevious` |
| 11 | `DisableLocationTracking` | Advanced / Machine | `$true` | `Migrated` | `DeleteValue` |
| 12 | `ClassicContextMenu` | Advanced / User | `$true` | `Migrated` | `(Default)` `""` property; `DeleteKeyIfCreated` (Build 22000+) |
| 13 | `DisableCortana` | Advanced / Machine | `$true` | `Migrated` | `DeleteValue`; `Pro`/`Enterprise`/`Education` |
| 14 | `DisableWebSearch` | Advanced / Machine | `$true` | `Migrated` | 2 HKLM policies; `DeleteValue` |
| 15 | `DisableGameBar` | Advanced / User | `$true` | `Migrated` | 2 HKCU values; `RestorePrevious` |
| 16 | `DisableWindowsSearch` | Risky / Machine | `$true` | `Excluded` | Explicitly blocked in `WindowsTweakCatalog.ExcludedTweakIds` |
| 17 | `DisableHibernation` | Risky / Machine | `$false` | `Excluded` | Non-reversible `hiberfil.sys` deletion; explicitly blocked in `ExcludedTweakIds` |
| 18 | `DisableWindowsDefenderRealtime` | Risky / Machine | `$false` | `Excluded` | Permanently prohibited by `AGENTS.md` security policy (`ExcludedTweakIds`) |

---

## 4. Concrete Audit Findings & Interoperability Notes

1. **Skill Reference Count Discrepancy**: `.agents/skills/winforge-legacy-migration/references/v1-parity-map.md` states `"17 safe/risky tweaks"` and still lists `Windows` tweaks, `System` maintenance, and `Dashboard` preflight as `NotStarted`. Actual `data/TweakCatalog.psd1` has **18 tweaks** (`14` migrated, `3` excluded, `1` deferred), and `Windows`, `SystemHealth`, `Logs`, and `Dashboard` are now implemented in `src/`. Flagged for a future operator-reviewed `.agents/` update (left untouched in this pass per scope rules).
2. **`tools/package-release.ps1` Scope Risk in Dual v1/v2 Repo**: `tools/package-release.ps1` copies `docs/` recursively and only strips `docs\RELEASE_CHECKLIST.md`. If run directly on the v2 branch without filtering, a v1 distribution ZIP would include v2 architecture/milestone docs. Do not alter `tools/package-release.ps1` unless a v1 maintenance release is explicitly requested.
3. **v1 -> v2 Log Interoperability**: `WinForge.ps1` writes `logs/WinForge_yyyyMMdd_HHmmss.log` at the repository root. `src/WinForge.App/App.xaml.cs` resolves checkout-root `logs/` for developer runs and app-base `logs/` for portable/published layouts, verified by `LegacyLogsCompositionTests` in `TestResults/safe-20261204-164054`.

---

## 5. Batch 4 Acceptance Criteria Separation

| Criterion | Status | Owner / Environment | Evidence / Gate |
| --- | --- | --- | --- |
| Static PS 5.1 AST compatibility (`0` parse errors, `0` PS 7 tokens across 9 `.ps1`/`.psd1` files) | `Completed` | Dev PC | Verified against `HEAD` `8641d64` (0 local modifications to v1 files) |
| Exhaustive v1 function & catalog parity mapping (`18` tweaks, `27` apps, 5 modules + entrypoint + packager) | `Completed` | Dev PC | This document + `docs/FEATURE_INVENTORY.md` |
| v2 automated unit/ViewModel/platform checks for migrated surfaces | `AutomatedTestsPassed` | Dev PC | `TestResults/safe-20261204-164054` (`1100P/0F/57S` across 9 assemblies) |
| Live PowerShell 5.1 smoke test (`Launch-WinForge.bat` / `WinForge.ps1` menu, preflight, safe tweaks, packaging) | `Pending` | Operator / Designated Windows Host | `docs/RELEASE_CHECKLIST.md` §2 |
| Batch 4 Slice 9 Release Readiness (live online NuGet audit G4, `winapp ui` G6, live Spooler G7, M040A.1 VM G8, release manifest & explicit push/publish approval) | `Blocked / Pending` | Operator / VM | `docs/ACCEPTANCE_MATRIX.md` |
