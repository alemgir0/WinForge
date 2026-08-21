# Changelog

All notable changes to this project will be documented in this file.

## [Unreleased]
*(Target release candidate: **2.0.0-preview.1** — Modern .NET 10 / WPF Architecture & Printer Management v1)*

### Added
- **.NET 10 & WPF Foundation**: Modern desktop application architecture establishing `WinForge.Core`, `WinForge.Platform.Windows`, `WinForge.Modules.Printers`, and `WinForge.App`.
- **Printer Inventory & Details**: Read-only enumeration of local and network printer queues, installed drivers, assigned ports, and operational status flags.
- **Printer Configuration Diagnostics**: Deep inspection of per-user and per-machine `DEVMODE` structures, `DeviceCapabilities`, `DefaultPrintTicket`, `UserPrintTicket`, and `PrintCapabilities`.
- **Application Print Job Inspector**: Real-time inspection of active print spooler jobs with document titles, submission timestamps, sizes, and status flags.
- **Controlled A4 Diagnostic Print Probe**: Vector-rendered A4 test page print probe for verifying physical spooling, alignment grid, and machine identity.
- **A4 Defaults Remediation**: Lifecycle-driven detection and remediation of non-A4 page sizes with pre-mutation binary `DEVMODE` backup and rollback.
- **Default Printer Remediation**: Safe detection, mutation, verification, and rollback for system default printer selection.
- **Printer Queue Management**: Safe creation of printer queues with pre-installed driver validation, and safe removal with active-job verification and live-state revalidation.
- **Standard TCP/IP Port Management**: Safe creation and removal of Standard TCP/IP ports (IPv4 / RAW protocol) via Spooler XcvData interface with referencing queue protection.
- **Compound Network Printer Workflow**: Multi-step orchestrated workflow for provisioning TCP/IP ports and printer queues with automatic intermediate cleanup on failure.
- **Integration Test Safety Gating**: Granular test gating via `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` with dedicated administrator elevation assertions and disposable resource cleanup (`WindowsTestCleanupHelper`).

### Changed
- Consolidated UI presentation and view models for seamless navigation between printer inventory, diagnostics, and remediation modals.

---

## [1.1.0] - 2026-04-02
### Added
- Precision diagnostic logging to tweak execution core
- Integration of `Powercfg` commands seamlessly into Tweak logic.
- Included comprehensive documentation structure under `docs/`
- Included `package-release.ps1` for release pipelines.

### Changed
- Refactored winget preflight module to implement robust process-level timeout. (Dropped generic blocking `winget list` fallback)
- Cleaned up app install and tweak application summaries for standard UX reporting.
- Simplified Tweak 'Applicable' errors directly to localized outputs.

### Fixed
- Fixed random startup hangs tied to interactive winget license approvals.
- Fixed 'High Performance' powerplan failing on certain registry hooks by dropping Registry targeting via Powercfg fallback.
