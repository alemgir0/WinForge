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
│   ├── WinForge.Modules.Apps/      # Read-only installed application inventory and queries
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
- **`WinForge.Modules.Apps`**: Collects installed application registrations and provides deterministic search, scope filtering, and display-text sorting.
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

## Installed Applications — Milestone 035

The **Apps** navigation page collects read-only uninstall-registry registrations. It shows total,
machine and current-user counts, refresh/cancel, case-insensitive search across name/publisher/version,
scope filtering, Name/Publisher/Version display-text sorting, and selected registration provenance.
Loading, empty inventory, no matches, partial collection, and failed collection have separate states.
Collection runs off the WPF dispatcher. Canceling a refresh retains the previous snapshot.

Sources on 64-bit Windows (each enumerated once):

| Hive | Logical path | Explicit view | Scope |
| --- | --- | --- | --- |
| HKLM | `SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` | Registry64 | Machine |
| HKLM | `SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` | Registry32 (redirected `WOW6432Node` location) | Machine |
| HKCU | `SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` | Registry64 (shared key) | CurrentUser |

On a 32-bit OS only HKLM Registry32 and HKCU Registry32 are enumerated. HKCU means the user
running WinForge; other user profiles are not loaded or scanned. Machine scope describes the
registration hive, not verified accessibility to every user. Registry view does not establish
the application's executable architecture.

Each item retains source-specific identity (source + normalized hive/key/effective registry view),
unchanged display version, nullable publisher/version, available read-only metadata, and a UTC
collection timestamp. HKCU identity uses `Shared` regardless of the access view. Deduplication
uses only identical source identities; distinct HKLM views and distinct registration keys remain
separate even when all display values match. Identity is local registry provenance, not a portable
package ID. Missing or malformed optional metadata remains unknown. Installer-reported dates may
refer to servicing. An inaccessible value/key/root produces a structured diagnostic and preserves
other collected registrations. Missing roots are valid empty sources.

Entries without a usable string DisplayName, DWORD `SystemComponent=1`, and exact ReleaseType
markers `Update`, `Hotfix`, `Security Update`, `Update Rollup`, or `Service Pack` are excluded.
No filtering or merging guesses are made from display names. Counts describe returned registrations
after these exclusions, not unique verified executable installations.

This is **not a complete WinGet/MSIX/UWP inventory**: portable/unregistered apps, other user profiles,
and registrations hidden by access restrictions may be absent; stale or installer-maintained records
may remain. The Core provider contract is independent of Registry and can accept future sources.
Future catalog/package correlation must retain separate verified package identity and matching
provenance/confidence; DisplayName must never be guessed to be a WinGet ID. Install, update,
uninstall, download, export/import, USB packaging and offline deployment are outside this milestone.
The provider opens keys with `writable: false`, never reads/executes uninstall commands, and does
not use Win32_Product, PowerShell, WMI/CIM, automatic elevation, or Windows state mutation.

Run only the new live read-only integration test with explicit opt-in:

```powershell
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = '1'
try {
    dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build --filter 'Category=ReadOnlyAppsInventory'
} finally {
    Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
}
```

Implementation references: [Registry keys affected by WOW64](https://learn.microsoft.com/en-us/windows/win32/winprog64/shared-registry-keys),
[uninstall metadata](https://learn.microsoft.com/en-us/windows/win32/msi/uninstall-registry-key),
[read-only OpenSubKey](https://learn.microsoft.com/en-us/dotnet/api/microsoft.win32.registrykey.opensubkey?view=net-10.0).

### WinGet Catalog & Version Resolver — Milestone 036

Expand **WinGet catalog — five curated packages** on the Apps page and select **Check for Updates**
to query `7zip.7zip`, `VideoLAN.VLC`, `Notepad++.Notepad++`, `Mozilla.Firefox`, and `Git.Git`.
This optional metadata check uses the official `Microsoft.Management.Deployment` WinGet COM API
through `Microsoft.WindowsPackageManager.ComInterop` 1.29.380. It does not parse CLI tables or use
`Windows.Management.Deployment.PackageManager` for WinGet queries. Local registry inventory
loads independently, including on offline computers and systems without a usable WinGet API.

Only the configured official community source ID `Microsoft.Winget.Source_8wekyb3d8bbwe` is queried.
No sources are added/reset/replaced and source agreements are never accepted automatically.
The native factory and `.winmd` metadata are required together for unpackaged COM marshalling;
both and the upstream notices are carried into application/test/publish output. Building the
Windows projects uses SDK target 26100 with supported OS minimum 17763 (Windows 10 1809) retained.
The default factory build is x64; architecture-specific publication must use the corresponding
`win-x64`, `win-x86`, or `win-arm64` RID. Only Windows 11/x64 was exercised live. The installed
App Installer/WinGet server must expose the source-agreement and scoped-composite interfaces
(WinGet API contracts 5/6); unsupported/absent activation returns explicit Unavailable diagnostics,
without installation, repair or elevation. See the milestone report for distribution limitations.

Verified identity requires an exact registry key/ProductCode present in both the API's installed
record and catalog version metadata, matching installation scope, one registry registration in that
scope across registry views, and no conflicting known publisher. Composite/name correlation alone
is insufficient. Ambiguous registrations, products or sources do not get upgrade recommendations.
Original versions remain strings; update status uses WinGet `CompareToVersion` together with
`IsUpdateAvailable`, never lexical ordering or arbitrary `System.Version` conversion. Missing,
unknown, approximate or differently mapped installed versions remain UnknownVersion. A false API
update flag with a greater version is labeled BlockedOrPinned; exact pin reasons are not exposed by
this query surface. Compatibility is always NotEvaluated, including for Verified/UpdateAvailable.

**Network/cache effects:** a check may contact the community source, fetch catalog/manifest metadata,
update WinGet caches/indexes, and write WinGet diagnostic logs. It is read-only with respect to installed
software and Windows/source configuration, not entirely filesystem read-only. Available versions reflect
WinGet's effective catalog/cache at query time. Offline mode prevents provider invocation. Refreshing
local inventory invalidates old catalog results. A 60-second total wait and cancellation bound the UI;
an already-running COM/RPC call may finish afterward, with further checks rejected until it finishes.
There are no installer downloads, install/update/uninstall actions, inventory export, or USB tools.

Run only the new live metadata integration test:

```powershell
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = '1'
try {
    dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build --filter 'Category=ReadOnlyWinGetCatalog'
} finally {
    Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
}
```

Tests skip with an explicit reason when opt-in is absent or local COM activation is unavailable;
source/network failures after activation fail the live integration test. All deterministic tests
use fake providers/clients. Full implementation, evidence and verification: [Milestone 036 report](docs/MILESTONE_036_REPORT.md).

### Offline Inventory Export & Import — Milestone 037

On the **Apps** page, use **Export Inventory** to write a versioned, privacy-minimized `inventory.json`
(`schemaVersion: 1`) for offline deployment planning, and **Import Offline Inventory** to validate and
inspect a remote PC's application inventory without mixing it into the local machine's registrations.

- **Privacy & Data Minimization**: Exports only registration identity (with personal profile paths
  redacted to `%USERPROFILE%`), display name, raw version string, publisher, installation scope,
  registration source, registry view, and verified WinGet correlation if already evaluated. Never exports
  usernames, serial numbers, SIDs, MAC/IP addresses, install directories, uninstall commands, or license keys.
- **Offline-Safe Atomic Export**: Works without WinGet or network access; writes to a temporary file in
  the target directory, flushes to disk, and atomically finalizes without silently overwriting existing files.
- **Untrusted JSON Import Validation**: Enforces file size limits (10 MB default), JSON depth, schema version,
  UTC/offset timestamps, supported Windows OS/architecture identifiers, collection count limits (10,000 default),
  string length bounds, duplicate registration identity rejection, and strict catalog match consistency.
- **Isolated Read-Only Display**: Imported inventories open in a dedicated **IMPORTED OFFLINE INVENTORY**
  mode with search, scope filtering, and deterministic sorting. Importing never mutates local software/registry
  state, never executes imported strings, and never automatically queries online catalogs.

Run the opt-in read-only offline inventory round-trip integration test:

```powershell
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = '1'
try {
    dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build --filter 'Category=ReadOnlyOfflineInventory'
} finally {
    Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
}
```

Full implementation and verification: [Milestone 037 report](docs/MILESTONE_037_REPORT.md).

### Offline Package Builder — Milestone 038

On the **Apps** page, select **Offline Package Builder** to prepare portable deployment packages
(`Directory`, `UsbDirectory`, or `ZipArchive`) for the five curated WinGet packages (`7zip.7zip`,
`VideoLAN.VLC`, `Notepad++.Notepad++`, `Mozilla.Firefox`, `Git.Git`).

- **Two-Stage Workflow (Analyze -> Confirm Download)**: **1. Analyze Package Plan** resolves and pins
  exact catalog versions, installer types, target OS/architecture compatibility, and limitations via the
  official `Microsoft.Management.Deployment` COM API without downloading installers. **2. Build / Download Package**
  downloads installers into an isolated private staging directory using structured `winget.exe download`
  arguments (`ProcessStartInfo.ArgumentList`, `UseShellExecute = false`, `--disable-interactivity`).
- **Identity Separation**: User-selected catalog package identity is kept separate from observed local
  installed-application identity (`Ambiguous` and `NotMatched` local registrations are never converted into
  `Verified`).
- **Checksum Verification & Honest Trust Boundaries**: Downloaded files are hashed with streaming SHA-256
  and compared against the upstream WinGet manifest SHA-256 (`UpstreamHashVerified`, `HashRecordedOnly`,
  `VerificationUnavailable`, `VerificationFailed`). Generated `package.json` (`schemaType: "WinForge.OfflineDeploymentPackage"`,
  `schemaVersion: 1`) records `trustStatus: "UnsignedManifestNotTrusted"`. Authenticode signature verification
  and offline installation are deferred to Milestones 039 and 040.
- **Staging & Media Safety**: Enforces relative path validation, `..\` traversal rejection, symlink/reparse-point
  rejection (`FileAttributes.ReparsePoint`), FAT32 4 GiB file limits, free-space reserves, and atomic
  temporary-to-final output finalization without silently overwriting existing outputs.

Run the opt-in live package download verification test (`WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS=1`):

```powershell
$env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS = '1'
try {
    dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build --filter 'Category=LivePackageDownload'
} finally {
    Remove-Item Env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS -ErrorAction SilentlyContinue
}
```

Full implementation and verification: [Milestone 038 report](docs/MILESTONE_038_REPORT.md).

### Offline Package Trust & Verification — Milestone 039

Inside **Apps -> Offline Package Builder**, use **Verify Offline Package** to verify unpacked package folders, USB directories, or `.zip` archives completely offline (without internet, WinGet CLI, or WinGet COM), and **Sign Prepared Package** to create a detached `package.sig` (`schemaType: "WinForge.OfflinePackageSignature"`, `schemaVersion: 1`, `RSA-PSS-SHA256`) over the exact UTF-8 bytes of `package.json`:

- **Three Independent Trust Dimensions**:
  1. **Package Integrity (`FileIntegrityStatus`)**: Streaming SHA-256 and exact byte-size verification of all manifest-referenced installers, dependencies, and optional `tools/WinForge.exe`, plus rejection of unmanifested files/executables, symlinks/reparse points (`FileAttributes.ReparsePoint`), path traversal (`..`), absolute paths, NTFS Alternate Data Streams (`:`), case-insensitive path collisions, and ZIP safety limits (Zip Slip, duplicate entries, entry count, per-file/total size, and compression ratio).
  2. **Package Signer Trust (`ManifestSignatureStatus`)**: Detached `RSA-PSS-SHA256` signature verification over the exact UTF-8 bytes of `package.json` against the independent local trusted-signer policy (`%ProgramData%\WinForge\trust\trusted-signers.json`). Never trusts a public key supplied only by `package.sig`, never auto-enrolls signing keys into local policy or Windows certificate stores, and fails closed (`UntrustedSigner`) when no trusted signer is configured.
  3. **Installer Provenance (`ChecksumVerificationStatus` + `InstallerAuthenticodeStatus`)**: Preserves upstream WinGet SHA-256 verification status alongside optional offline Windows `WinVerifyTrust` (`WINTRUST_ACTION_GENERIC_VERIFY_V2` with `WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE`) inspection (`RevocationUnknownOffline`).
- **Verification-Only Boundary**: No package is ever marked `IsDeploymentAuthorized = true` in Milestone 039; unsigned packages (`UnsignedManifestNotTrusted`) can only reach `IntegrityOnly`, never `TrustedAndIntact`. Offline installation and updates remain deferred to Milestone 040.

Run the opt-in read-only package verification integration test (`WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1`):

```powershell
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = '1'
try {
    dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build --filter 'Category=ReadOnlyPackageVerification'
} finally {
    Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
}
```

Full implementation and verification: [Milestone 039 report](docs/MILESTONE_039_REPORT.md).

### Offline Deployment Security Preflight — Milestone 040 (blocked)

Milestone 040 stopped at its required security gate: existing package-builder staging and
verification snapshots do not establish a protected installer execution boundary. Added a separate
read-only policy ACL/owner/ancestor audit and a preflight that always denies deployment; invalid
local signer policies can no longer supply trusted keys through partial entries. No install/update
engine or Apply UI is enabled. All five Essential Apps remain unavailable for offline execution.
Administrator signer provisioning alone cannot enable installation. See the
[security audit, blockers and verification report](docs/MILESTONE_040_REPORT.md).
Milestone 041 remains pending.

Milestone **040A** adds a directory-package secure-staging component with creation-time restrictive
ACLs, held handles, volume/file identities, hardlink rejection, bounded copying and SHA-256 rechecks.
Its security acceptance is **Partial**: protected creation and unprivileged-token enforcement still
need privileged isolated Windows evidence and independent review. Installation remains disabled;
no production staging root, trust policy or ACL is automatically provisioned or repaired.
See [Milestone 040A security report](docs/MILESTONE_040A_REPORT.md).

Milestone **040A.1** adds disposable-VM prerequisites, genuine independent-user/UAC-token access
tests, positive controls and structured security evidence. These adversarial tests now require
explicit VM assertions and a protected isolated fixture; they must not run on the development PC.
Acceptance remains **Partial** and deployment stays disabled until real VM evidence and the separate
040B review. See the [040A.1 report and VM runbook](docs/MILESTONE_040A1_REPORT.md).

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
- **Total**: 754 (Milestone 039 verification)
- **Passed**: 711
- **Failed**: 0
- **Skipped**: 43 (*Integration and live download tests skipped because `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` and `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS` are unset*)

### Windows Integration Test Gating
Live tests in `WinForge.Platform.Windows.Tests`, including Print Spooler and Apps registry inventory, are gated by `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` (and live installer downloads by `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS`):

- **Environment variables unset (Default)**: All 43 Windows platform integration and live package download tests are skipped.
- **`WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1` in Non-Elevated Session**: Read-only integration tests execute; mutating tests requiring administrator privileges skip explicitly.
- **`WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1` in Elevated Session (Administrator)**: Live mutating tests are eligible to execute alongside read-only tests; use the narrow category filters above for Apps/WinGet verification. Full elevated-suite totals are not inferred from read-only runs.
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
