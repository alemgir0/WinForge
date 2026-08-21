# Printer Management Subsystem (v1)

This document provides a technical overview of the **Printer Management v1** module in WinForge, covering the capability matrix, lifecycle semantics, safety model, and integration qualification.

---

## 1. Capability Matrix

| Capability Category | Feature | Supported Surface in v1 | Excluded / Out of Scope |
| :--- | :--- | :--- | :--- |
| **Discovery** | Inventory | Local queues, network queues, drivers, ports, status flags, default printer indicator | Remote print server clusters (`\\server`) |
| **Diagnostics** | DEVMODE Inspection | User preferences & per-machine default `DEVMODE` public fields (`dmPaperSize`, `dmOrientation`, etc.) | Reverse-engineering proprietary closed-source driver-private blocks |
| **Diagnostics** | PrintTicket / Capabilities | `DeviceCapabilities`, `DefaultPrintTicket`, `UserPrintTicket`, `PrintCapabilities` | SPL file decoding / byte stream reverse engineering |
| **Diagnostics** | Active Jobs | Live queue job listing: document name, submitted timestamp, size (KB), job status | Manipulating or pausing 3rd-party remote jobs |
| **Diagnostics** | Diagnostic Probe | Controlled vector-drawn A4 test page with calibration grid, machine ID, queue metadata | Color profiling / CMYK density calibration |
| **Mutation** | A4 Defaults Remediation | Standard DEVMODE page size realignment (`dmPaperSize = DMPAPER_A4`) with binary backup | Physical tray / cassette paper source mapping |
| **Mutation** | Default Printer | Atomic default printer switching with prior-default backup & rollback | Per-application printer redirection |
| **Mutation** | Queue Creation | Local/network queue provisioning with pre-installed driver validation | Driver/INF package staging, installation, or removal |
| **Mutation** | Queue Removal | Safe queue deletion with active job validation and live-state recheck | Force deletion with pending active jobs |
| **Mutation** | TCP/IP Port Creation | Standard TCP/IP port creation (**IPv4**, **RAW/TCP** protocol, port number) via `XcvData` | **LPR** protocol, **IPv6** addresses, Hostname / FQDN resolution |
| **Mutation** | TCP/IP Port Removal | Standard TCP/IP port deletion via `XcvData` with referencing queue checks | Deleting ports while referenced by existing queues |
| **Mutation** | Compound Workflow | Add Network Printer: orchestrates port check/creation, driver check, queue creation | Automatic printer driver discovery or network SNMP sweeping |

---

## 2. Safety Model & Workflow Remediation Semantics

Operations in Printer Management v1 follow the structured lifecycle:
$$\text{Detect / Analyze} \longrightarrow \text{Plan} \longrightarrow \text{Backup (where meaningful/available)} \longrightarrow \text{Apply} \longrightarrow \text{Verify} \longrightarrow \text{Rollback (where supported)}$$

| Workflow | Pre-Mutation Validation | Pre-Mutation Backup | Verification Method | Rollback Availability |
| :--- | :--- | :--- | :--- | :--- |
| **A4 Defaults Remediation** | Checks non-A4 paper size & DEVMODE validity | Full binary `DEVMODE` snapshot | Re-reads `DEVMODE` via `DocumentProperties` | **Supported** (Restores original `DEVMODE` binary) |
| **Set Default Printer** | Confirms target queue exists and is not default | Records previous default queue name | Re-reads default printer via Win32 Spooler | **Supported** (Restores previous default queue) |
| **Add Printer Queue** | Validates driver is installed and port exists | N/A | Verifies queue presence in Spooler | **Unavailable** (Requires manual removal) |
| **Remove Printer Queue** | Confirms 0 active jobs and queue existence | N/A | Verifies queue absence from Spooler | **Unavailable** (Irreversible; explicit confirm) |
| **Create TCP/IP Port** | Validates valid IPv4 address, RAW protocol, unique port | N/A | Queries port list via `EnumPorts` / `XcvData` | **Unavailable** (Requires manual removal) |
| **Remove TCP/IP Port** | Verifies **0** active printer queues reference port | N/A | Queries port list to verify deletion | **Unavailable** (Irreversible; explicit confirm) |
| **Add Network Printer (Compound)** | Checks port availability & installed driver | Captures whether port was created in this run | Verifies both port and queue registration | **Intermediate Rollback**: Deletes newly created port if queue creation fails |

---

## 3. Standard TCP/IP Port Creation Specification

Standard TCP/IP port creation is handled directly via the Win32 Spooler `XcvData` interface (`TCPMON.DLL`):
- **Protocol**: `RAW` (Protocol type 1). *LPR (type 2) is explicitly out of scope.*
- **IP Addressing**: Validated **IPv4** dotted-quad format (`X.X.X.X`). *IPv6 and Hostname/DNS lookups are out of scope.*
- **Port Number**: Standard RAW port `9100` (configurable within valid TCP port range `1–65535`).
- **SNMP Configuration**: Port creation initializes with fixed monitor settings (SNMP disabled by default). Advanced SNMP community or OID management is out of scope.

---

## 4. Integration Test Qualification & System Safety

To ensure that WinForge never corrupts or leaves residual state on test machines, all integration tests adhere to strict qualification standards:

1. **Gated Execution**: Tests interacting with live Win32 Spooler APIs require explicit opt-in via `$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = "1"`.
2. **Elevation Gating**: Mutating tests assert Administrator privilege; in non-elevated opt-in runs, mutating tests skip explicitly while read-only tests execute.
3. **Unique Resource Identities**: Each mutating test allocates an exact unique resource identity (e.g. `WinForge_TestPort_<GUID>`, `IP_127.0.0.1_<GUID>`, `WF_Test_Rem_<GUID>`).
4. **Guaranteed Cleanup Harness**: `WindowsTestCleanupHelper` provides guaranteed multi-stage resource cleanup targeting exact test-owned identities, even if test assertions fail.
5. **Post-Qualification Invariants**: Verified on Windows 11 host with zero leftover test ports, zero leftover test queues, unchanged default printer, and identical queue/driver counts (queue and driver comparison empty).
