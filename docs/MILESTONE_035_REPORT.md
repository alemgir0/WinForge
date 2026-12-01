# Milestone 035 — Read-only Installed Apps Inventory

Verified on 2026-11-06, branch `main`, HEAD `38692e6`.

## Implementation

Added Core application registration models and a read-only asynchronous provider contract;
a Windows provider using `Microsoft.Win32.RegistryKey`; `WinForge.Modules.Apps` for collection,
ordinal case-insensitive search, scope filtering and deterministic Name/Publisher/Version display
sorting; and an Apps WPF page using the existing composition root, navigation, MVVM and commands.
Versions remain unchanged strings. No new production NuGet dependency or generic plugin framework
was introduced. Legacy PowerShell v1 is unchanged. Milestone 036 and later are not implemented.

## Exact production files

Added:

- `src/WinForge.Core/Apps/InstalledApplication.cs`
- `src/WinForge.Core/Apps/IInstalledApplicationInventoryProvider.cs`
- `src/WinForge.Platform.Windows/Apps/ReadOnlyRegistry.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsInstalledApplicationInventoryProvider.cs`
- `src/WinForge.Modules.Apps/WinForge.Modules.Apps.csproj`
- `src/WinForge.Modules.Apps/InstalledApplicationInventoryService.cs`
- `src/WinForge.App/ViewModels/AppsViewModel.cs`
- `src/WinForge.App/Views/AppsView.xaml`
- `src/WinForge.App/Views/AppsView.xaml.cs`

Modified:

- `src/WinForge.App/App.xaml.cs` — compose the Apps provider, service and view model.
- `src/WinForge.App/ViewModels/MainWindowViewModel.cs` — replace the Apps placeholder target.
- `src/WinForge.App/MainWindow.xaml` — add the Apps data template; preserve the existing icon change.
- `src/WinForge.App/WinForge.App.csproj` — add the Apps project reference; preserve branding properties/resources.

Solution/documentation files: `WinForge.slnx`, `README.md`, `docs/ROADMAP_V2.md`, and this report.

## Exact test files

Added:

- `tests/WinForge.Modules.Apps.Tests/WinForge.Modules.Apps.Tests.csproj`
- `tests/WinForge.Modules.Apps.Tests/InstalledApplicationInventoryServiceTests.cs`
- `tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderTests.cs`
- `tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderIntegrationTests.cs`
- `tests/WinForge.App.Tests/Fakes/FakeInstalledApplicationInventoryProvider.cs`
- `tests/WinForge.App.Tests/ViewModels/AppsViewModelTests.cs`

Modified:

- `tests/WinForge.App.Tests/ViewModels/MainWindowViewModelTests.cs` — Apps injection and navigation assertion.
- `tests/WinForge.Modules.Printers.Tests/PrinterQueueCreationServiceTests.cs` — complete four pre-existing
  test plans with `PrintProcessor="winprint"` and `DataType="RAW"`; no assertion or production change.

Added coverage includes valid/missing/malformed registry values, missing publisher/version,
arbitrary version strings, source identity deduplication, independent registry views, same-name
registrations, scope semantics, deterministic search/sorting/filtering, empty results, partial
root/key/value failures, disappearing keys, cancellation, handle disposal, read-only behavior,
provider errors, loading/reentry/cancel states, selection and navigation.

## Registry paths, views, scope and identity

| Hive/path | Access view on 64-bit Windows | Scope |
| --- | --- | --- |
| `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` | `Registry64` | Machine |
| `HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall` | `Registry32`, using the logical path without `WOW6432Node` | Machine |
| `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` | `Registry64`, shared key, enumerated once | CurrentUser |

On a 32-bit OS use only HKLM Registry32 and HKCU Registry32. No source uses RegistryView.Default.
Machine scope means HKLM registration. CurrentUser means the account running the process;
no other profiles are scanned. Registry view is provenance, not executable architecture.

Deduplication uses identical source + canonical uppercase hive/key/effective-view identity only.
HKCU uses `Shared` identity independently of access view. Different HKLM views and different
keys remain separate even with the same display name. Registry identity is local provenance,
not a portable WinGet/MSIX package ID. A future matching layer must preserve separate verified
package identities and matching provenance/confidence; no mapping is guessed here.

## Limitations and UI

This is uninstall-registry inventory, not complete WinGet/MSIX/UWP discovery. Portable/unregistered
apps and other profiles are absent; installer records can be stale. Missing optional values remain
null. Missing/blank/non-string DisplayName is excluded. Explicit SystemComponent DWORD 1 and exact
update ReleaseType markers are excluded; names are never used to guess component status. Counts
represent retained registrations, not unique proven installations. InstallDate is raw installer
metadata and may describe servicing. Individual registry calls cannot be interrupted, but cancellation
is checked between sources, keys and value reads. Read failures retain other collected registrations.

The Apps page shows total/machine/current-user counts, Refresh/Cancel, search, scope, sorting,
Name/Version/Publisher/Scope columns and optional registration details. WrapPanel controls, star-sized
columns, scrolling and row virtualization support varying window sizes. Registry collection runs
on a worker thread. Loading, empty inventory, no matching results, partial inventory and failure are
distinct states. Canceling refresh retains the previous snapshot. Install/Update/Uninstall/USB
buttons are absent. Printer startup selection and all Printer Management views remain unchanged.

Manual checks using the computer-use skill observed the running page, correct counts, `vLc` matching
VLC, a no-results message for an unmatched query, and Current user filtering to 13 registrations.
Empty/error/partial/loading/cancellation behavior was verified with deterministic view model tests.

## Build and test results

- `dotnet restore WinForge.slnx --disable-parallel`: succeeded.
- `dotnet build WinForge.slnx -m:1`: succeeded, 0 errors, 4 repeated `NU1900` warnings across two
  test projects because NuGet vulnerability data at `https://api.nuget.org/v3/index.json` was
  unavailable. Restore retry confirmed the warning; no compiler/analyzer warnings remain.
- `Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue` followed by
  `dotnet test WinForge.slnx --no-build -m:1`: succeeded.

| Project | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| WinForge.App.Tests | 148 | 0 | 0 | 148 |
| WinForge.Core.Tests | 21 | 0 | 0 | 21 |
| WinForge.Modules.Apps.Tests | 15 | 0 | 0 | 15 |
| WinForge.Modules.Printers.Tests | 189 | 0 | 0 | 189 |
| WinForge.Platform.Windows.Tests | 172 | 0 | 39 | 211 |
| **Total** | **545** | **0** | **39** | **584** |

The new read-only Windows integration test was run separately with explicit integration opt-in and
`--filter 'Category=ReadOnlyAppsInventory'`: **1 passed / 0 failed / 0 skipped**. It collected
**75 registrations: 62 Machine, 13 CurrentUser, 0 errors**. The opt-in variable was removed in
`finally`. No unrelated mutating integration test was enabled. These are separate run totals.

The first complete test run exposed four already-failing printer test fixtures. An isolated
`git archive HEAD` copy under ignored `TestResults/M035/baseline` reproduced all four failures.
Each fixture declared resolved print configuration without supplying processor/data type, so the
existing safety guard fired before the intended test branch. Eight fixture-only additions corrected
the setup. All four focused tests and all 189 printer module tests now pass. Printer production
code, platform printing code, UI and behavior have no changes.

TRX evidence is under ignored `TestResults/M035/`: `verified_*.trx`, `apps-integration.trx`,
`printer-baseline.trx` and `printer-fixtures.trx`. Earlier runs remain there for diagnosis.

## Repository and safety checks

`git diff --check`: passed. Branch and HEAD remain `main` / `38692e6`.
No files were staged. No commit, merge, tag, push, reset, rebase or `.git` internal modification.

Existing branding edits in MainWindow.xaml and WinForge.App.csproj were retained. The untracked
icon and publish artifact were unchanged (SHA-256):

- `src/WinForge.App/Assets/WinForge.ico`: `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F`
- `publish/WinForge/WinForge.exe`: `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484`

No application installation/uninstallation, registry writes/deletes, installer/uninstall invocation,
Win32_Product, PowerShell/WMI/CIM mutation, printer mutation or automatic elevation occurred.
No download/package/export/import/offline deployment functionality was added.

Final `git status --short`:

```text
 M README.md
 M WinForge.slnx
 M docs/ROADMAP_V2.md
 M src/WinForge.App/App.xaml.cs
 M src/WinForge.App/MainWindow.xaml
 M src/WinForge.App/ViewModels/MainWindowViewModel.cs
 M src/WinForge.App/WinForge.App.csproj
 M tests/WinForge.App.Tests/ViewModels/MainWindowViewModelTests.cs
 M tests/WinForge.Modules.Printers.Tests/PrinterQueueCreationServiceTests.cs
?? docs/MILESTONE_035_REPORT.md
?? publish/
?? src/WinForge.App/Assets/
?? src/WinForge.App/ViewModels/AppsViewModel.cs
?? src/WinForge.App/Views/AppsView.xaml
?? src/WinForge.App/Views/AppsView.xaml.cs
?? src/WinForge.Core/Apps/
?? src/WinForge.Modules.Apps/
?? src/WinForge.Platform.Windows/Apps/
?? tests/WinForge.App.Tests/Fakes/FakeInstalledApplicationInventoryProvider.cs
?? tests/WinForge.App.Tests/ViewModels/AppsViewModelTests.cs
?? tests/WinForge.Modules.Apps.Tests/
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderTests.cs
```
