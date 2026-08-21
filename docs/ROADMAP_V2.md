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
