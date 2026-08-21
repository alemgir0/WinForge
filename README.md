# WinForge

[![Platform](https://img.shields.io/badge/platform-Windows%2011%20%2F%2010-blue)](https://github.com/alemgir0/WinForge)
[![.NET](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF-blue)](https://github.com/dotnet/wpf)
[![PowerShell](https://img.shields.io/badge/PowerShell-5.1%20(Legacy)-lightgrey)](https://learn.microsoft.com/powershell/)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

WinForge is a native Windows IT utility suite designed to make Windows administration, troubleshooting, configuration, and software-management tasks faster, safer, and reversible.

The repository hosts the modern **.NET 10 / WPF** application architecture alongside the stable legacy PowerShell v1 automation tooling during an incremental migration.

---

## Architecture

WinForge follows a clear layered architecture separating domain logic, platform-specific integrations, and user presentation:

```
WinForge/
├── src/
│   ├── WinForge.Core/              # Domain models, contracts, and remediation lifecycle abstractions
│   ├── WinForge.Platform.Windows/  # Native Windows APIs, Win32 P/Invoke (winspool.drv, XcvData), Spooler
│   ├── WinForge.Modules.Printers/  # Printer domain logic, diagnostics, and workflow orchestration
│   └── WinForge.App/               # WPF presentation (MVVM), shell window, and action dialogs
├── tests/
│   ├── WinForge.Core.Tests/
│   ├── WinForge.Platform.Windows.Tests/
│   ├── WinForge.Modules.Printers.Tests/
│   └── WinForge.App.Tests/
├── modules/                        # Legacy PowerShell v1 modules
└── data/                           # Legacy catalog definitions
```

- **`WinForge.Core`**: Shared domain models and the reusable `IRemediationLifecycle` contract. Contains no direct Win32 or WPF dependencies.
- **`WinForge.Platform.Windows`**: Encapsulates Windows-specific implementations, Win32 Spooler P/Invoke declarations, XcvData TCP/IP port handlers, and OS-level queries.
- **`WinForge.Modules.Printers`**: Composes platform abstractions into domain workflows such as compound network printer provisioning and configuration diagnostics.
- **`WinForge.App`**: WPF UI composition with asynchronous dispatching, master-detail printer management, and structured remediation modals.

---

## Running the Modern Application

Prerequisites:
- Windows 10 (Build 17763+) or Windows 11
- .NET 10 SDK

To run the WPF application from source:
```powershell
dotnet run --project src/WinForge.App/WinForge.App.csproj
```

---

## Printer Management v1

Printer Management v1 provides comprehensive, non-destructive discovery, deep diagnostics, and safe lifecycle-driven remediation for Windows printers and the Print Spooler subsystem.

### Read-Only & Diagnostics Surface
- **Printer Inventory**: Enumeration of printer queues, installed drivers, assigned ports, operational statuses, and default printer identification.
- **Detailed Queue Diagnostics**: Live queue attributes, port bindings, driver models, and print processor configuration.
- **DEVMODE Diagnostics**: Deep inspection of user-level printing preferences and per-machine default `DEVMODE` structures.
- **DeviceCapabilities & PrintTicket Inspection**: Verification of `DeviceCapabilities`, `DefaultPrintTicket`, `UserPrintTicket`, and `PrintCapabilities`.
- **Application Print Job Inspector**: Live spooler queue inspection displaying active jobs, document titles, submitted timestamps, byte sizes, and job status flags.
- **Controlled A4 Diagnostic Print Probe**: Generates and spools a calibration test page with vector alignment grid, timestamp, machine identity, and spool verification.

### Safe Mutation Workflows
- **A4 Defaults Remediation**: Detects non-A4 page configurations, captures binary DEVMODE backups, updates `dmPaperSize = DMPAPER_A4`, verifies spooler state, and offers full rollback.
- **Set Default Printer**: Identifies current default, plans mutation, updates default queue, verifies the change, and provides one-click rollback.
- **Add Printer Queue**: Validates pre-installed driver and port availability, provisions queue via `AddPrinter`, and verifies spooler registration.
- **Remove Printer Queue**: Requires explicit user confirmation, verifies zero active print jobs, validates live queue presence, deletes queue via `DeletePrinter`, and verifies removal (rollback unavailable).
- **Standard TCP/IP Port Creation**: Provisions Standard TCP/IP printer ports (IPv4, RAW/TCP protocol, configurable port number) via Spooler XcvData interface (`TCPMON.DLL`).
- **Standard TCP/IP Port Removal**: Confirms zero active queues reference the port, deletes port via XcvData, and verifies removal (rollback unavailable).
- **Compound Network Printer Addition Workflow**: Multi-step orchestrated workflow (verifies port existence, provisions TCP/IP port if missing, validates driver, provisions queue, verifies registration) with automatic intermediate rollback if queue creation fails.

---

## Safety & Remediation Philosophy

WinForge enforces a strict lifecycle for all system-mutating operations:

$$\text{Detect / Analyze} \longrightarrow \text{Plan} \longrightarrow \text{Backup (where meaningful/available)} \longrightarrow \text{Apply} \longrightarrow \text{Verify} \longrightarrow \text{Rollback (where supported)}$$

1. **Least Privilege & No Blind Writes**: Discovery is strictly unprivileged. WinForge does not automatically elevate or invoke UAC; mutations requiring administrative permissions will surface clear Windows permission errors if not elevated.
2. **Reversibility**: Operations that support state restoration (e.g., A4 DEVMODE changes, default printer selection) capture pre-mutation state for verified rollback.
3. **Irreversible Action Discipline**: Destructive or creation operations that do not support automatic rollback (e.g., queue deletion, port removal) require explicit confirmation, revalidate live state, and verify completion.
4. **Non-Destructive Spooler Rules**:
   - Never deletes or uninstalls printer drivers during queue/port operations.
   - Never restarts or stops the Print Spooler service without explicit intent.
   - Prevents port deletion whenever an existing queue references that port.

---

## Intentional Limitations & Scope Exclusions

Printer Management v1 intentionally excludes the following capabilities:
- **Driver & INF Provisioning**: Does not install, stage, remove, or provision printer driver/INF packages (requires pre-installed Windows drivers).
- **TCP/IP Scope**: Supports **IPv4** and **RAW/TCP** protocol only. Hostname/DNS resolution, IPv6, and LPR protocols are excluded.
- **SNMP Administration**: Excludes SNMP community management, traps, or status polling beyond standard port monitor initialization.
- **WSD / IPP Creation**: Automated creation of WSD or cloud-managed IPP queues is excluded (read-only inventory discovery is supported).
- **Printer Sharing & Remote Servers**: Excludes network sharing administration and remote print server (`\\server`) RPC management.
- **Vendor-Private DEVMODE Reverse Engineering**: Remediates public standard DEVMODE fields; proprietary closed-source driver settings are excluded.
- **Spool File (SPL) Parsing**: Excludes low-level raw spool file decoding.

---

## Building & Testing

### Standard Build & Test
By default, the test suite runs all unit tests, MVVM presentation tests, and mock platform tests without requiring elevated privileges or modifying system state:

```powershell
# Build solution
dotnet build WinForge.slnx

# Run canonical test suite
Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
dotnet test WinForge.slnx
```

**Default Test Suite Baseline**:
- **Total**: 514
- **Passed**: 478
- **Failed**: 0
- **Skipped**: 36 (*Integration tests skipped because `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` is unset*)

### Windows Integration Test Gating
Tests in `WinForge.Platform.Windows.Tests` that interact with the Windows Print Spooler are gated by the `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` environment variable:

- **Environment variable unset (Default)**: All 36 Windows platform integration tests are skipped.
- **`WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1` in Non-Elevated Session**: Read-only integration tests execute; mutating tests requiring administrator privileges skip explicitly.
- **`WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1` in Elevated Session (Administrator)**: Full suite executes including live mutating tests (**167 passed / 0 failed / 0 skipped**).
  - Mutating tests allocate unique disposable resource names (e.g., `WinForge_TestPort_<GUID>`, `IP_127.0.0.1_<GUID>`).
  - Guaranteed multi-stage cleanup (`WindowsTestCleanupHelper`) ensures zero leftover test ports or queues.

---

## Legacy PowerShell v1 Tooling

The repository retains the stable PowerShell 5.1 v1 implementation for post-install setup, catalog-driven app installation via `winget`, and registry tweaks:
- **`Launch-WinForge.bat`**: Launches the legacy PowerShell CLI with UAC elevation.
- **`WinForge.ps1`**: Legacy CLI orchestrator and menu loop.
- **`modules/` & `data/`**: Legacy module scripts and application/tweak catalogs.

---

## License

This project is licensed under the [MIT License](LICENSE).
