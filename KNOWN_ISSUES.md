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
4. **Install Folder Must Be Admin-Write-Only**: v1 runs elevated (`Launch-WinForge.bat` → `RunAs`) and dot-sources `modules\*.ps1` from its own folder. If a standard user can write to `modules\` or `data\`, that is a privilege-escalation path; install v1 only in a folder whose ACL restricts write access to Administrators. Since Faz 0 (2026-12-18): catalogs are loaded as literal data only; tweak rollback is **refused** (`Result = Failed`, zero registry writes) when `backups\tweaks`, `backups\` or the snapshot file grants write/delete/ACL rights to any account other than SYSTEM, Administrators, TrustedInstaller or the running user, or when **any ancestor up to the volume root** lets such an account delete/rename entries or change its DACL/owner, or contains a reparse point (this includes inherited AppContainer capability SIDs, e.g. a sandbox tool's grant under `%TEMP%`, and folders created directly under `C:\`, which inherit `Authenticated Users: Modify`). The snapshot ACL is read from the same open file as its content; any store listing/access error is also `Failed` — the catalog-default fallback runs only when the snapshot is verifiably absent. Snapshots are schema-validated (exact JSON types) before any write. Verified 2026-12-18: a checkout under `C:\Dev\...` on the dev host is refused, `C:\Program Files\WinForge` passes. Module code is still trusted.
5. **System Temp Cleanup (Resolved in Faz 0, 2026-12-18, review round 2)**: the Temp root and every ancestor must be reparse-free (root handle real path = lexical long path). The root and each traversed directory are opened **without `FILE_SHARE_DELETE`** and stay open while their children are processed, so they cannot be renamed, deleted or replaced by a junction during cleanup; directories are listed through their handle, and each file/subdirectory is opened relative to the verified parent handle with `FILE_OPEN_REPARSE_POINT`, checked (no reparse point, same volume) and deleted through that handle. Side effect: while cleanup runs, another process cannot rename or delete a directory being processed (it gets a sharing violation). Roots on mount points/`subst` drives are skipped (fail-closed).
