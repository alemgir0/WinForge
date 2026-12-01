# WinForge v2 Feature Inventory

Authoritative inventory of implemented, in-progress, planned, blocked, and excluded WinForge capabilities. Implementation Status and Acceptance Status are tracked **separately** so compilation or local unit tests are never conflated with real-Windows or disposable-VM acceptance.

## Status Taxonomy

- `NotStarted` — Approved or identified scope with no implementation yet (zero-byte placeholders remain `NotStarted`).
- `InProgress` — Active partial implementation or ongoing investigation.
- `Implemented` — Vertical code exists in the working tree; verification still pending.
- `AutomatedTestsPassed` — Deterministic unit/ViewModel/mock tests pass on the dev PC.
- `AwaitingVmValidation` — Implementation and dev-PC tests complete; mandatory disposable-VM evidence pending.
- `VmValidated` — Real disposable-VM acceptance evidence collected, inspected, and accepted.
- `Blocked` — Deliberately halted at a security, design, or external prerequisite gate.
- `Excluded` — Intentionally out of scope or prohibited by WinForge security policy.

## v2 Modules & Milestones

| Area / Feature | Requirement Source | Implementation Status | Acceptance Status | Notes & Boundaries |
| --- | --- | --- | --- | --- |
| Layered .NET 10 / WPF Shell & `IRemediationLifecycle` | `docs/ROADMAP_V2.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | `Core`, `Platform.Windows`, `Modules.Printers`, `Modules.Apps`, `App`; 0 cycles |
| Printer Management v1 — Discovery, DEVMODE, PrintTicket, Jobs, A4 Probe | `docs/PRINTER_MANAGEMENT.md`, `docs/ROADMAP_V2.md` | `Implemented` | `AutomatedTestsPassed` | Live elevated Spooler qualification documented in `docs/RELEASE_CHECKLIST.md` |
| Printer Management v1 — Safe Mutations (A4, Default, Queue Add/Remove, TCP/IP IPv4 RAW Port Add/Remove, Compound Network Printer) | `docs/PRINTER_MANAGEMENT.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | 189 module tests pass; live Spooler tests require explicit opt-in + admin |
| M035 — Installed Apps Inventory (Read-Only HKLM/HKCU Uninstall Registry + Apps WPF Page) | `docs/MILESTONE_035_REPORT.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | Read-only integration test (`Category=ReadOnlyAppsInventory`) opt-in |
| M036 — WinGet Community Catalog Resolver (5 Curated IDs via COM API) | `docs/MILESTONE_036_REPORT.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | Read-only catalog test (`Category=ReadOnlyWinGetCatalog`) opt-in |
| M037 — Offline Inventory Export & Import (`schemaVersion: 1` JSON + Isolated View) | `docs/MILESTONE_037_REPORT.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | Privacy-minimized export; untrusted JSON validation |
| M038 — Offline Package Builder (`Analyze -> Build / Download`, Dir/USB/ZIP) | `docs/MILESTONE_038_REPORT.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | Live download test gated by `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS=1` |
| M039 — Offline Package Trust & Verification (`RSA-PSS-SHA256`, Local Signer Policy, Offline `WinVerifyTrust`) | `docs/MILESTONE_039_REPORT.md`, `README.md` | `Implemented` | `AutomatedTestsPassed` | Verification-only; `IsDeploymentAuthorized` always `false` |
| M040 — Offline Deployment Security Preflight & Policy ACL Audit | `docs/MILESTONE_040_REPORT.md`, `docs/ROADMAP_V2.md` | `Blocked` | `Blocked` | Always denies deployment (`SecureExecutionBoundaryUnavailable`) |
| M040A — Protected Directory-Package Secure Staging & Handle Lease | `docs/MILESTONE_040A_REPORT.md` | `Implemented` | `AwaitingVmValidation` | `SecurityBoundaryPartial`; deployment remains Disabled |
| M040A.1 — Disposable-VM Adversarial Access Harness & Directory-Guard Fix (`FILE_LIST_DIRECTORY`) | `docs/MILESTONE_040A1_REPORT.md`, `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md` | `InProgress` | `AwaitingVmValidation` | 10 VM-only `Category=StagingSecurity` tests; `0/10` executed on VM so far |
| M040B — Launch Boundary Review & Controlled Installer Execution | `docs/MILESTONE_040A1_REPORT.md` §7 | `NotStarted` | `Blocked` | 10 zero-byte placeholder `.cs` files exist; not implemented; blocked on M040A.1 + 040B review |
| M041 — Offline Deployment Reports | `docs/ROADMAP_V2.md` | `NotStarted` | `Blocked` | Pending M040A.1 + M040B |
| Shell Navigation — Dashboard Page | `src/WinForge.App/ViewModels/MainWindowViewModel.cs` | `NotStarted` | `NotStarted` | Currently `ComingSoonViewModel` placeholder |
| Shell Navigation — Windows Tweaks & Configuration Engine (with Presets & Rollback) | `docs/ROADMAP_V2.md`, `modules/Set-WindowsTweaks.ps1` | `NotStarted` | `NotStarted` | Currently `ComingSoonViewModel` placeholder |
| Shell Navigation — Network & Adapter Tools | `docs/ROADMAP_V2.md`, `MainWindowViewModel.cs` | `NotStarted` | `NotStarted` | Currently `ComingSoonViewModel` placeholder |
| Shell Navigation — System Maintenance, Inventory & Backup/Restore | `docs/ROADMAP_V2.md`, `modules/Invoke-Maintenance.ps1`, `modules/Invoke-BackupRestore.ps1` | `NotStarted` | `NotStarted` | Currently `ComingSoonViewModel` placeholder |
| Shell Navigation — Logs & Audit History View | `MainWindowViewModel.cs` | `NotStarted` | `NotStarted` | Currently `ComingSoonViewModel` placeholder |
| WPF `AutomationId` Coverage for Safe UI Automation | Bootstrap Structural Baseline (`0` found in XAML) | `NotStarted` | `NotStarted` | Required for deterministic `winapp ui` targeting |
| Extended Printing (Driver/INF Provisioning, IPv6, LPR, WSD/IPP Creation, SNMP Admin, Private DEVMODE, SPL Parsing) | `docs/PRINTER_MANAGEMENT.md`, `README.md` | `Excluded` | `Excluded` | Explicitly excluded from Printer Management v1 scope |
| Legacy `DisableWindowsDefenderRealtime` Tweak (`data/TweakCatalog.psd1`) | `AGENTS.md` (Privileged Operations) | `Excluded` | `Excluded` | Prohibited by WinForge security policy; never migrate to v2 |
| Native WinForge CLI / Silent Mode | Addendum §8 architectural reference only | `NotStarted` | `NotStarted` | Not yet approved in `docs/ROADMAP_V2.md`; architectural reference only in `docs/CLI_ARCHITECTURE_REFERENCE.md` |

## Legacy PowerShell v1 Preservation

| Asset | Status | Policy |
| --- | --- | --- |
| `WinForge.ps1`, `Launch-WinForge.bat`, `modules/*.ps1`, `data/*.psd1`, `tools/package-release.ps1` | Working v1 | Preserved intact; must retain Windows PowerShell 5.1 compatibility unless explicitly changed |
