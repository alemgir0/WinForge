# Milestone 036 — WinGet Catalog & Version Resolver

Verified 2026-11-06 on Windows 11/x64, .NET SDK 10.0.303 / runtime 10.0.11.
Actual branch/HEAD: `main` / `38692e6`. Milestone 035 was present as uncommitted working-tree
changes at the start of this task. Those changes were preserved; this report lists 036 changes
relative to that starting working tree, rather than attributing every HEAD diff to 036.

## 1. Integration approach and rationale

Use official structured `Microsoft.Management.Deployment` COM/WinRT results through the Microsoft
`Microsoft.WindowsPackageManager.ComInterop` 1.29.380 NuGet package. BCL-only code does not supply
this API's generated C# projection or unpackaged activation factory. The dependency supplies them
without introducing Windows App SDK, MSIX packaging, a third-party wrapper, CLI parsing, or a new
application architecture. `Windows.Management.Deployment.PackageManager` is not used for WinGet.

The shipped native DLL is Microsoft's client activation factory, not a new installation of WinGet.
It connects to an already installed App Installer/WinGet server. Missing/incompatible activation
fails closed with an HRESULT and safe diagnostic; no installation, repair, COM registration,
source reset, certificate override, or elevation fallback is attempted.

## 2. Official API and requirements

Calls are limited to `PackageManager.GetPackageCatalogs`, `CreateCompositePackageCatalog`,
`PackageCatalogReference.ConnectAsync`, `PackageCatalog.FindPackagesAsync`, and package/version
metadata getters including `ProductCodes`, `GetMetadata(InstalledScope)`, `AvailableVersions`,
`GetPackageVersionInfo`, `DefaultInstallVersion`, `CompareToVersion` and `IsUpdateAvailable`.
Scopes use separate System/User composite catalogs. Queries use exact case-insensitive ID filters.

The managed projection targets Windows SDK 26100; Windows projects now explicitly target
`net10.0-windows10.0.26100.0`, retaining declared API floor `SupportedOSPlatformVersion=10.0.17763.0`.
This declaration is not a certification of every Windows release; .NET 10 runtime support policy
also applies. A registered WinGet server supporting scoped composites and source-agreement
interfaces (API contracts 5/6) is required. Older/missing interfaces return Unavailable.

The default native factory architecture is x64. `win-x86`/x86 and `win-arm64`/ARM64 builds select
the matching upstream DLL. Only Windows 11/x64 was tested live; Windows 10, x86 and ARM64 are not
claimed as live-verified here. Native/managed architecture mismatches fail closed.

Both `Microsoft.Management.Deployment.dll` and `Microsoft.Management.Deployment.winmd` must ship
beside the app. The managed projection, Windows SDK runtime dependencies and `WinGet-NOTICE.txt`
also ship in normal folder output. Missing `.winmd` prevented unpackaged interface marshalling
even when activation DLLs were present; that packaging defect was reproduced and corrected.
WinRT vector views are copied by Count/index because their IIterable projection failed in the
prototype. No custom COM vtables, GUID factories or manual native-loader workaround remains.

Framework-dependent folder publication was verified under ignored `TestResults/M036/publish-smoke`.
Both native/metadata artifacts and notices were present. Existing `publish/` was not touched.
Single-file/self-contained redistribution and other architectures were not validated; distribution
must preserve the required external metadata/factory files and upstream MIT/third-party notices.

Primary references:

- [Official package 1.29.380](https://www.nuget.org/packages/Microsoft.WindowsPackageManager.ComInterop/1.29.380)
- [Version-pinned API IDL](https://github.com/microsoft/winget-cli/blob/v1.29.380/src/Microsoft.Management.Deployment/PackageManager.idl)
- [Official COM API design](https://github.com/microsoft/winget-cli/blob/master/doc/specs/%23888%20-%20Com%20Api.md)
- [Official projection activation model](https://github.com/microsoft/winget-cli/blob/master/src/Microsoft.Management.Deployment.Projection/Initializers/ActivationFactoryInstanceInitializer.cs)
- [WinGet installed-status implementation](https://github.com/microsoft/winget-cli/blob/v1.29.380/src/AppInstallerRepositoryCore/PackageInstalledStatus.cpp)

## 3. Exact production files added/modified for 036

Added:

- `src/WinForge.Core/Apps/PackageCatalogModels.cs`
- `src/WinForge.Modules.Apps/PackageCatalogService.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsWinGetCatalogProvider.cs`
- `src/WinForge.Platform.Windows/Apps/WinGetComCatalogClient.cs`
- `src/WinForge.App/ViewModels/WinGetCatalogViewModel.cs`

Modified:

- `src/WinForge.Platform.Windows/WinForge.Platform.Windows.csproj` — official dependency, SDK/API floor,
  native architecture selection, and propagation of factory, metadata and notices to consumers.
- `src/WinForge.App/WinForge.App.csproj` — explicit Windows SDK target/API floor only; branding retained.
- `src/WinForge.App/App.xaml.cs` — compose optional catalog service/provider.
- `src/WinForge.App/ViewModels/AppsViewModel.cs` — optional catalog view model and inventory-refresh invalidation.
- `src/WinForge.App/Views/AppsView.xaml` — separate collapsible catalog section.
- `src/WinForge.App/Views/AppsView.xaml.cs` — cancel catalog work when the view unloads.

Documentation modified: `README.md`, `docs/ROADMAP_V2.md`; this report added.
No 036 solution/project additions or changes to MainWindow navigation were needed.

## 4. Exact tests added/modified for 036

Added:

- `tests/WinForge.Modules.Apps.Tests/PackageCatalogServiceTests.cs` — 32 deterministic cases.
- `tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderTests.cs` — 6 deterministic cases.
- `tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderIntegrationTests.cs` — one opt-in live
  query/resolution test plus explicit local-activation gating.
- `tests/WinForge.App.Tests/ViewModels/WinGetCatalogViewModelTests.cs` — 7 deterministic cases.

Modified:

- `tests/WinForge.App.Tests/WinForge.App.Tests.csproj` — matching SDK target/API floor.
- `tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj` — matching SDK target/API
  floor and Apps module reference for end-to-end live correlation verification.

Coverage includes exact/ambiguous/no matches; similar names/different publishers; duplicate registry
views and multiple versions; separate scopes; missing/unknown/mapped versions; WinGet upgrade/equal/
newer-installed/blocked signals; conflicting sources/products; partial local/catalog results; provider
errors, unavailability, timeout, cancellation, offline no-call behavior, exact five curated IDs, deployment
artifacts, optional UI querying, reentry prevention, late-result invalidation and local inventory independence.

## 5. Package identity policy

Registry registrations from 035 remain the installed-app source. The WinGet source must be the
configured official community ID `Microsoft.Winget.Source_8wekyb3d8bbwe` with pre-indexed source type;
exactly one such configured source is required. Private/Store/font sources are not queried. Configured
source names, registrations, intervals and agreements are not modified. Current source-agreement
acceptance is read; pending agreements return an explicit diagnostic.

A Verified row requires the same exact registry subkey/ProductCode in API installed ProductCodes and
catalog ProductCodes (default available version or an exact installed-version catalog record), matching
explicit scope, one registration across views in that scope, and no conflicting known publisher.
Registry source identity consistency is checked. Missing optional publisher is not fabricated.
DisplayName resemblance and composite InstalledVersion association alone do not prove identity.

Multiple source results, duplicate package/scope results, duplicate local registrations, conflicting
scope/publisher, missing catalog ProductCode, incomplete relevant scans, or one registration linked to
two curated products fail closed. Uncertain matches receive no update recommendation. Registry view
does not become an executable architecture claim. Different architectures sharing a code in the same
scope remain ambiguous. Identity, original registry version, source, evidence, query time, comparison
confidence and target compatibility are separate model fields.

## 6. Version algorithm

Preserve original Registry and API version strings. For a Verified identity, require nonempty/non-Unknown,
non-approximate versions and exact agreement between Registry DisplayVersion and API installed version.
Mapped/differing values remain UnknownVersion. Use available-version `CompareToVersion(installed)` and
the composite `IsUpdateAvailable` flag together:

| WinGet comparison | API update flag | Result |
| --- | --- | --- |
| Greater | true | UpdateAvailable |
| Equal | false | UpToDate |
| Lesser | false | NewerInstalled |
| Greater | false | BlockedOrPinned |
| Unknown, missing, inconsistent | any | UnknownVersion |

There is no lexical or arbitrary System.Version comparison. Pin details are not exposed by the queried
surface; NotExposed is explicit. BlockedOrPinned indicates a suppressed update signal, not proof of a
specific pin. Available is WinGet's DefaultInstallVersion/effective cached result, not a guarantee of the
globally latest version for every target. Compatibility is always NotEvaluated; no offline-installability
claim or automatic upgrade recommendation for uncertain matches is made.

## 7. Five target results

Observed in the final live integration query on 2026-11-06 (versions may change later):

| Exact ID | Scope | Installed | Available | Identity | Update status |
| --- | --- | --- | --- | --- | --- |
| `7zip.7zip` | Machine | `25.01` | `26.05` | Verified | UpdateAvailable |
| `VideoLAN.VLC` | Machine | `3.0.21` | `3.0.24` | Verified | UpdateAvailable |
| `Notepad++.Notepad++` | — | unknown | `8.9.8.1` | NotMatched | Unavailable |
| `Mozilla.Firefox` | — | unknown | `159.0` | NotMatched | Unavailable |
| `Git.Git` | Machine | `2.55.0.3` | `2.56.0.4` | Ambiguous | Unavailable |

All catalog results came from the official community source. 7-Zip and VLC had matching catalog/installed
ProductCode evidence, scope and a unique registry registration. Git's installed association had no
matching catalog ProductCode evidence and therefore stayed Ambiguous despite a newer catalog version.
NotMatched for Notepad++/Firefox means no sufficiently evidenced local correlation, not proof of absence
from every installation method/profile. No guessed identities or update actions were generated.

## 8–10. Apps UI, offline behavior and side effects

The Apps page retains all 035 columns, counts, search, scope filtering and display-text sorting. A separate
collapsible WinGet catalog section offers Check for Updates (also refresh), Cancel check and Offline mode.
It shows package ID, scope, installed/available version, source, identity/update status and evidence, with
explicit diagnostics and loading/unavailable/ambiguous/unmatched states. Work runs off the dispatcher.
Refreshing inventory cancels/invalidates older catalog results; late results cannot replace a new snapshot.

Catalog querying is optional and never invoked by loading the local inventory. Offline mode bypasses the
provider entirely. A missing API or network/source failure leaves registry inventory available immediately.
A 60-second bound limits the caller's wait. COM/RPC cancellation is best effort; a call already inside the
server can finish later and may finish cache work. The provider rejects new work while its old worker lives,
preventing unbounded abandoned workers.

Catalog connection/metadata access may contact the network, retrieve index/manifest data, refresh WinGet
caches and write diagnostic logs. These are not entirely filesystem read-only operations. No installed-app
mutation or deliberate Windows/source configuration mutation API is called. No source agreement setter,
source-reset/replace operation, installer method, command built from metadata, or token/raw exception logging
is present. Only safe messages, stage codes and HRESULTs are exposed.

Manual computer-use checks observed the unchanged Printers startup page, 75 local registrations loading
without a catalog check, separate catalog expansion, asynchronous checking, the same five live outcomes,
and Offline mode preserving all 75 local registrations. Online results and Offline mode were both observed.

## 11–13. Build, tests and live integration

`dotnet restore WinForge.slnx --force --disable-parallel`: succeeded. An early cached NU1900 warning was
resolved by an allowed network restore; final verification had no warnings.

`dotnet build WinForge.slnx -m:1`: **succeeded, 0 warnings, 0 errors**.

With `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` removed, `dotnet test WinForge.slnx --no-build -m:1`:

| Project | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| WinForge.App.Tests | 155 | 0 | 0 | 155 |
| WinForge.Core.Tests | 21 | 0 | 0 | 21 |
| WinForge.Modules.Apps.Tests | 47 | 0 | 0 | 47 |
| WinForge.Modules.Printers.Tests | 189 | 0 | 0 | 189 |
| WinForge.Platform.Windows.Tests | 178 | 0 | 40 | 218 |
| **Total** | **590** | **0** | **40** | **630** |

There are 45 new deterministic cases and one new opt-in live case. Narrow deterministic tests ran before
the full solution suite. The full suite uses fake providers/clients and does not need a live network.

Final opt-in `--filter 'Category=ReadOnlyWinGetCatalog'`: **1 passed / 0 failed / 0 skipped**. This test
actually queried all five IDs via the production provider and correlated real read-only Registry inventory.
Only this category was enabled; no mutating printer integration test was run. The opt-in variable was
removed in finally. The pass is separate from default suite totals.

Earlier integration attempts honestly skipped with `COMException HRESULT 0x80073D54` before the missing
metadata deployment was fixed. A later workspace-restricted attempt failed with catalog access denied
`0x80070005`; repeating with authorized access to WinGet's user cache passed. This was a sandbox permission
change, not Windows/UAC elevation. No early skip/failure was counted as live success. Future missing OS,
opt-in, native interface availability or bounded activation failures have explicit skip reasons; source/network
errors after activation fail the live test instead of silently passing.

Evidence: ignored `TestResults/M036/final_*.trx`, `winget-live-final.trx`; earlier diagnostic runs remain
there. Publication smoke output is under `TestResults/M036/publish-smoke`, outside the user's publish tree.

## 14–18. Regressions, Git and preserved files

All existing Apps inventory tests passed in the full suite. The original Core inventory models, Registry
adapter/provider, inventory query service and inventory test files are byte-for-byte unchanged from the
start of 036. Only narrow Apps presentation/composition hooks were added. All 189 printer module tests
passed; 123 existing printer/printing-related source/test files checked against the start-of-task SHA-256
manifest had **zero changes**. This includes the 035 printer fixture corrections, which were preserved.
Legacy PowerShell v1 and printer UI/production behavior were not changed by 036.

`git diff --check`: **passed**. Branch/HEAD remain `main` / `38692e6`. No staging occurred. The final status
contains earlier 035 work as well as this milestone; that earlier work was not reset or reattributed.

MainWindow.xaml, Assets/WinForge.ico and publish/WinForge/WinForge.exe are byte-for-byte unchanged
from task start. WinForge.App.csproj retains its Resource, AssemblyName, ApplicationIcon and existing
project references; only the explicit Windows SDK target/API floor was added for 036. Preserved hashes:

- Icon: `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F`
- Existing publish EXE: `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484`

Final `git status --short`:

```text
 M README.md
 M WinForge.slnx
 M docs/ROADMAP_V2.md
 M src/WinForge.App/App.xaml.cs
 M src/WinForge.App/MainWindow.xaml
 M src/WinForge.App/ViewModels/MainWindowViewModel.cs
 M src/WinForge.App/WinForge.App.csproj
 M src/WinForge.Platform.Windows/WinForge.Platform.Windows.csproj
 M tests/WinForge.App.Tests/ViewModels/MainWindowViewModelTests.cs
 M tests/WinForge.App.Tests/WinForge.App.Tests.csproj
 M tests/WinForge.Modules.Printers.Tests/PrinterQueueCreationServiceTests.cs
 M tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj
?? docs/MILESTONE_035_REPORT.md
?? docs/MILESTONE_036_REPORT.md
?? publish/
?? src/WinForge.App/Assets/
?? src/WinForge.App/ViewModels/AppsViewModel.cs
?? src/WinForge.App/ViewModels/WinGetCatalogViewModel.cs
?? src/WinForge.App/Views/AppsView.xaml
?? src/WinForge.App/Views/AppsView.xaml.cs
?? src/WinForge.Core/Apps/
?? src/WinForge.Modules.Apps/
?? src/WinForge.Platform.Windows/Apps/
?? tests/WinForge.App.Tests/Fakes/FakeInstalledApplicationInventoryProvider.cs
?? tests/WinForge.App.Tests/ViewModels/AppsViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/WinGetCatalogViewModelTests.cs
?? tests/WinForge.Modules.Apps.Tests/
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderTests.cs
```

## 19–20. Safety and scope confirmation

No application installation, update, uninstallation, installer/software payload download, USB work,
inventory export/import, signing, or installer execution occurred. Development NuGet/SDK dependency
restores and catalog metadata retrieval did occur, as described above. No WinGet binary installation or
repair, automatic source-agreement acceptance, source reconfiguration, or automatic elevation occurred.
No arbitrary command was derived from Registry/catalog content. Milestone 037 was not implemented.

No commit, reset, merge, tag, push, rebase or Git-history modification occurred. No `.git` internals were edited.
