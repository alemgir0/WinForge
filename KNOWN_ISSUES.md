# Known Issues & Operational Limitations

This document lists operational boundaries and verified minor limitations across the modern **.NET 10 / WPF** application and the legacy **PowerShell v1** CLI tooling.

---

## 1. Modern .NET 10 / WPF Application Limitations

### Administrator Privileges & No Automatic Elevation
- **Behavior**: System-mutating operations (such as creating/deleting printer queues, adding/removing Standard TCP/IP ports, or altering machine-level printer defaults) require Windows Administrator permissions.
- **Limitation**: The modern application runs with least privilege and does not automatically trigger UAC elevation or restart itself with elevated tokens. When run in a non-elevated user context, mutations that require higher privileges will surface clear Windows permission errors (`Access Denied` / Win32 Error Code 5).
- **Resolution**: To perform privileged mutations, launch the application explicitly as Administrator.

### Pre-Installed Printer Driver Requirement
- **Behavior**: Provisioning a new printer queue via the Add Printer Queue or Add Network Printer workflow requires that the specified printer driver is already installed on the Windows machine.
- **Limitation**: WinForge v1 does not download, stage, install, or remove printer driver packages or INF files.

### Standard TCP/IP Port Creation Scope
- **Behavior**: Standard TCP/IP port provisioning is constrained to standard **IPv4** addresses and the **RAW/TCP** protocol (e.g., port 9100).
- **Limitation**: Hostnames, FQDN resolution, IPv6 addresses, and LPR protocol creation are intentionally outside the v1 scope.

### Vendor-Private DEVMODE Fields
- **Behavior**: The A4 Defaults Remediation engine inspects and remediates standard public `DEVMODE` fields (`dmPaperSize`, `dmFields`, `dmPaperWidth`, `dmPaperLength`).
- **Limitation**: Proprietary, closed-source driver extensions (such as vendor-specific tray mappings, hardware cassette definitions, or custom post-processing) stored in driver-private DEVMODE memory blocks are preserved but not generically altered.

### Port Removal Precondition (Referencing Queues)
- **Behavior**: Windows Print Spooler enforces that a port cannot be deleted while an active printer queue is bound to it.
- **Limitation**: WinForge verifies that zero queues reference the target port before permitting removal. Deleting a port bound to an existing printer queue is blocked until the queue is re-routed or deleted.

---

## 2. Legacy PowerShell v1 Tooling (Historical)

1. **Winget Source Scan Timeout in Filtered Networks**: In corporate networks with strict firewall filtering or proxy inspection, the initial winget preflight check may time out and fall back to degraded mode. This does not impair registry tweak operations.
2. **Interactive Menu Category Navigation**: Returning from specific sub-menus in the CLI script may reset the selection index back to the top of the category list.
3. **VM Hibernation Tweak Notice**: On virtual machines (e.g., Hyper-V, VMware, VirtualBox) where hibernation is disabled at the hypervisor level, power management tweaks targeting hibernation will report `Not Supported`.
4. **Install Folder Must Be Admin-Write-Only**: v1 runs elevated (`Launch-WinForge.bat` → `RunAs`) and dot-sources `modules\*.ps1` from its own folder. If a standard user can write to `modules\`, `data\` or `backups\`, that is a privilege-escalation path. Install v1 only in a folder whose ACL restricts write access to Administrators. Catalogs are loaded as data only and tweak rollback snapshot targets are allowlisted against the catalog (Faz 0, 2026-12-17), but module code and snapshot values are trusted.
5. **System Temp Cleanup Race (Residual)**: Temp cleanup skips junctions and re-checks every path component before deleting, but a time-of-check/time-of-use race in `C:\Windows\Temp` is not fully closed in v1. Prefer the v2 handle-based cleanup (System module) for elevated System Temp cleanup.
