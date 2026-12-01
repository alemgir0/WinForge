# WinForge Architecture & v2 Roadmap

This document outlines the architectural roadmap for the modern **.NET 10 / WPF** WinForge platform following the initial completion of the foundation and the Printer Management v1 subsystem.

---

## 1. Completed Milestones

### Phase 1: Modern Foundation & Printer Management v1 (Completed)
- **Layered .NET 10 Architecture**: Established `WinForge.Core`, `WinForge.Platform.Windows`, `WinForge.Modules.Printers`, and `WinForge.App`.
- **Remediation Lifecycle Core**: Implemented unified `IRemediationLifecycle` contract (`Detect -> Plan -> Backup -> Apply -> Verify -> Rollback`).
- **Printer Discovery & Diagnostics**: Deep inspection of queues, drivers, ports, DEVMODE public/private fields, DeviceCapabilities, and PrintTickets.
- **Application Print Job Inspector & Diagnostic Probe**: Active spooler queue inspection and vector-drawn A4 calibration test print probes.
- **Safe Spooler Mutations**:
  - A4 defaults remediation with binary DEVMODE backups and full rollback.
  - Default printer switching and rollback.
  - Standard TCP/IP port creation (IPv4/RAW) and safe port removal.
  - Printer queue creation and safe removal.
  - Compound network printer provisioning workflow.
- **WPF Native Presentation**: Interactive management shell with real-time searching, diagnostics viewer, and structured action dialogs.
- **Integration Test Isolation**: Granular test gating and verified zero-leak resource cleanup harness.

---

## 2. Planned Future Work (Post-v1 / High-Level)

Milestone 035 adds read-only Installed Apps Inventory in `WinForge.Modules.Apps`, with an
HKLM/current-user HKCU uninstall-registry provider, deterministic queries and an Apps WPF page.
This foundation preserves source registration identities and missing metadata without guessing
package IDs or executable architecture. It does not provide a complete WinGet/MSIX/UWP inventory.
See README for scope, filtering, identity policy and the opt-in read-only integration test.

Milestone 036 adds optional structured WinGet community catalog queries for five curated IDs,
strict ProductCode/scope/registration identity verification, evidence and explicit ambiguous or
unavailable states, WinGet-native version comparison, cancellation/timeouts, and a separate Apps
catalog section. Local inventory remains independent of network/API availability. Catalog queries
may update WinGet metadata caches; installed software and source configuration are unchanged.
See `MILESTONE_036_REPORT.md` for current limitations and verified results.

Milestone 037 adds read-only Offline Inventory Export & Import (`schemaVersion: 1` portable JSON),
privacy-minimized application mapping, atomic temporary-file export without WinGet/network requirements,
strict untrusted JSON validation, and a dedicated **IMPORTED OFFLINE INVENTORY** view mode with search,
scope filtering, and deterministic sorting. See `MILESTONE_037_REPORT.md` for details.

Milestone 038 adds the Offline Package Builder (`WinForge.OfflineDeploymentPackage` `schemaVersion: 1`
`package.json`), two-stage `Analyze -> Build / Download` workflow, official WinGet COM catalog resolution,
narrowly scoped `winget.exe download` staging with upstream SHA-256 verification, symlink/reparse-point and
path-traversal guards, FAT32/free-space checks, and atomic Directory, USB/Removable Folder, and ZIP Archive
output finalization. See `MILESTONE_038_REPORT.md` for details.

Milestone 039 adds Offline Package Trust & Verification (`WinForge.OfflinePackageSignature` `schemaVersion: 1`
`package.sig`), exact-byte `RSA-PSS-SHA256` detached manifest signing and verification, independent local
trusted-signer policy enforcement (`WinForge.TrustedSignerPolicy` `schemaVersion: 1`), directory and bounded
ZIP integrity verification, offline `WinVerifyTrust` Authenticode inspection (`RevocationUnknownOffline`), and
explicit separation between package integrity, signer trust, and installer provenance. See `MILESTONE_039_REPORT.md`
for details.

Milestone 040 is blocked at its security preflight: read-only trusted-policy ACL/owner/ancestor checks
and an explicit always-denied deployment decision are implemented; protected execution staging,
installer authorization and actual installation/update remain unavailable. Invalid local policies
cannot supply partially parsed trusted keys. See `MILESTONE_040_REPORT.md` for findings and prerequisites.
No offline installer execution, installation, update, or uninstallation is enabled. Deployment Reports
(Milestone 041) remains pending.

Milestone 040A implements a narrow protected staging provider and signed-package staging orchestration.
It retains the 040 authorization gate unchanged. Acceptance is **Partial**, pending protected-creation,
unprivileged-token/independent-account Windows tests and independent security review. See
`MILESTONE_040A_REPORT.md`. Installer execution and Milestone 041 remain disabled/pending.

Milestone 040A.1 adds VM-only adversarial access-test support for independent standard-user and
genuine UAC linked tokens, isolated signer policy, positive controls and structured evidence.
No disposable VM fixture was supplied for acceptance execution; status remains Partial and the
deployment gate remains disabled. See `MILESTONE_040A1_REPORT.md`. 040B and 041 are not implemented.

Future development focuses on expanding module coverage within the .NET 10 architecture and transitioning legacy PowerShell capabilities into high-performance, strongly-typed native workflows:

### Windows Configuration & Tweaks Migration (.NET v2)
- **Domain-Modelled Tweak Engine**: Porting legacy registry and power management tweaks to strongly typed C# models with pre-mutation snapshotting and deterministic rollback.
- **Preset Management**: User-configurable profiles (e.g., Development, Administration, Performance) to evaluate and apply cohesive configuration sets.

### Application Management & Maintenance
- **Native Winget / Package Management Integration**: Integrating winget API / process orchestrators directly into the WPF shell with progress reporting and catalog updates.
- **System Cleanup & Maintenance Engine**: Native disk, temporary files, and service maintenance tasks with structured diagnostic output.

### Extended Hardware & Device Management
- **Extended Printing Capabilities**: Exploration of driver staging interfaces, IPP / cloud-print queues, and advanced spooler diagnostics.
- **Network & Adapter Tools**: Network configuration, DNS/adapter troubleshooting, and diagnostic probes.

---

*Note: Specific release dates and priorities are determined iteratively based on stability, safety verification, and operational requirements.*
