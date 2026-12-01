# Milestone 037 — Offline Inventory Export / Import

Verified 2026-11-06 on Windows 11/x64, .NET SDK 10.0.303 / runtime 10.0.11.
Branch/HEAD: `main` / `38692e6`. Uncommitted working-tree changes from Milestones 035 and 036 were preserved; this report documents Milestone 037 additions and modifications relative to that starting state.

## 1. Export/import implementation

Implemented a read-only Offline Inventory Export / Import subsystem across the four WinForge layers:

- **`WinForge.Core`** (`src/WinForge.Core/Apps/OfflineInventoryModels.cs`): Portable schema models (`OfflineInventoryDocument`, `OfflineInventoryProducer`, `OfflineInventoryTarget`, `OfflineInventoryApplication`), validation limits (`OfflineInventoryValidationLimits`), structured diagnostics (`OfflineInventoryDiagnostic`), export/import result envelopes (`OfflineInventoryExportResult`, `OfflineInventoryImportResult`), and the platform store contract (`IOfflineInventoryStore`).
- **`WinForge.Platform.Windows`** (`src/WinForge.Platform.Windows/Apps/WindowsOfflineInventoryStore.cs`): Local OS target discovery (`Windows`, `Environment.OSVersion.Version`, and `RuntimeInformation.OSArchitecture` mapped to `x64`/`x86`/`arm64`), atomic temporary-file export (`WriteExportFileAsync`) with flush-to-disk and overwrite protection, and size-bounded file reads (`ReadImportFileAsync`).
- **`WinForge.Modules.Apps`** (`src/WinForge.Modules.Apps/OfflineInventoryService.cs`): Inventory-to-portable-document mapping, personal profile path redaction in registration identities, deterministic UTF-8 JSON serialization via `Utf8JsonWriter`, untrusted JSON validation (`ValidateAndParse`), and deterministic ordinal case-insensitive search/scope/sort querying (`Query`) for imported snapshots.
- **`WinForge.App`** (`src/WinForge.App/ViewModels/AppsViewModel.cs`, `src/WinForge.App/ViewModels/WinGetCatalogViewModel.cs`, `src/WinForge.App/Views/AppsView.xaml`, `src/WinForge.App/Views/AppsView.xaml.cs`, `src/WinForge.App/App.xaml.cs`): Export/import commands, `SaveFileDialog` / `OpenFileDialog` integration, cancellation and progress indicators, explicit error/status banners, and isolated **LOCAL INVENTORY** vs **IMPORTED OFFLINE INVENTORY** view modes.

## 2. Schema version and fields

Schema version is `1` (`OfflineInventorySchema.CurrentVersion = 1`). Serialized JSON uses deterministic property ordering, `camelCase` field names, explicit `null` values for unknown optional fields, and `\n` line endings:

```json
{
  "schemaVersion": 1,
  "exportedAtUtc": "2026-11-06T12:00:00.0000000Z",
  "producer": {
    "name": "WinForge",
    "schemaVersion": 1
  },
  "target": {
    "osFamily": "Windows",
    "osVersion": "10.0.26100.0",
    "architecture": "x64"
  },
  "applications": [
    {
      "registrationIdentity": {
        "source": "Windows.UninstallRegistry",
        "id": "HKLM\\SOFTWARE\\MICROSOFT\\WINDOWS\\CURRENTVERSION\\UNINSTALL\\7-ZIP [REGISTRY64]"
      },
      "displayName": "7-Zip 25.01 (x64)",
      "displayVersion": "25.01",
      "publisher": "Igor Pavlov",
      "scope": "Machine",
      "registrationSource": "Windows.UninstallRegistry",
      "registryView": "Registry64",
      "verifiedPackageId": "7zip.7zip",
      "packageSource": {
        "id": "Microsoft.Winget.Source_8wekyb3d8bbwe",
        "name": "winget",
        "type": "Microsoft.PreIndexed.Package"
      },
      "identityStatus": "Verified",
      "updateStatus": "UpdateAvailable",
      "availableVersion": "26.05"
    }
  ]
}
```

Explicit null/unknown semantics:
- `displayVersion`: preserved verbatim as the original raw installer string when present; `null` when absent or whitespace-only.
- `publisher`: trimmed string when known; `null` when absent or whitespace-only.
- `registryView`: `"Registry64"`, `"Registry32"`, or `"Shared"` for `Windows.UninstallRegistry`; `null` when not applicable.
- `verifiedPackageId`, `packageSource`, `availableVersion`: non-null **only** when `identityStatus == "Verified"`. Always `null` when `identityStatus` is `"Ambiguous"`, `"NotMatched"`, or `"Unavailable"`.
- `updateStatus`: `"Unavailable"` whenever `identityStatus != "Verified"`.

## 3. Privacy considerations

By default, exported JSON excludes all machine/user identifying and filesystem-execution fields:
- Excluded: Windows username, domain username, computer serial number, machine SID, MAC address, IP address, user profile paths, uninstall command lines, installation directories (`Metadata.InstallLocation`), installer servicing dates (`Metadata.InstallDate`), URLs (`Metadata.InformationUrl`), estimated sizes, authentication tokens, and software license keys.
- Registration identity sanitization (`OfflineInventoryService.SanitizeIdentityId`) redacts any embedded Windows user profile path (`C:\Users\<user>` or `C:\Documents and Settings\<user>`) to `%USERPROFILE%`.
- The Apps UI displays an explicit privacy notice detailing what fields are exported, what is excluded, and that inventory files remain sensitive because they list installed software and versions.
- No automatic network upload or telemetry exists.

## 4. Exact production files changed

Added for 037:
- `src/WinForge.Core/Apps/OfflineInventoryModels.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsOfflineInventoryStore.cs`
- `src/WinForge.Modules.Apps/OfflineInventoryService.cs`

Modified for 037:
- `src/WinForge.App/App.xaml.cs` — compose `OfflineInventoryService` and `WindowsOfflineInventoryStore` into `AppsViewModel`.
- `src/WinForge.App/ViewModels/WinGetCatalogViewModel.cs` — expose `CurrentResult` (`PackageCatalogCheckResult?`) for optional correlation during export; clear on `Invalidate()`.
- `src/WinForge.App/ViewModels/AppsViewModel.cs` — add export/import workflows, cancellation, diagnostics, and isolated local vs imported view state.
- `src/WinForge.App/Views/AppsView.xaml` — add Export/Import toolbar, privacy notice, status/error banners, mode indicator badge, and dedicated **IMPORTED OFFLINE INVENTORY** panel.
- `src/WinForge.App/Views/AppsView.xaml.cs` — cancel in-flight export/import operations when the view unloads.

Documentation modified/added: `README.md`, `docs/ROADMAP_V2.md`, and `docs/MILESTONE_037_REPORT.md`.

## 5. Exact test files added/changed

Added for 037:
- `tests/WinForge.Modules.Apps.Tests/OfflineInventoryServiceTests.cs` — 42 deterministic test cases covering export, import, round-trip, privacy minimization, catalog match states, Unicode/Turkish text, malformed JSON, schema versions, size/count/length bounds, invalid types/timestamps, unknown optional fields, cancellation, and write failures.
- `tests/WinForge.Platform.Windows.Tests/WindowsOfflineInventoryStoreTests.cs` — 8 deterministic filesystem/target tests using isolated temporary directories.
- `tests/WinForge.Platform.Windows.Tests/WindowsOfflineInventoryIntegrationTests.cs` — 1 opt-in read-only live registry export/import round-trip test (`Category=ReadOnlyOfflineInventory`).
- `tests/WinForge.App.Tests/ViewModels/AppsOfflineInventoryViewModelTests.cs` — 4 deterministic ViewModel workflow tests.

No existing 035, 036, or Printer Management test files were modified.

## 6. UI behavior

- **Apps -> Export Inventory** opens a `SaveFileDialog` defaulting to `inventory.json` with overwrite confirmation enabled, supporting local directories and USB/removable storage.
- **Apps -> Import Offline Inventory** opens an `OpenFileDialog` for selecting an `inventory.json` file.
- When an offline inventory is imported, the UI switches to **IMPORTED OFFLINE INVENTORY** mode with a distinct blue header badge and read-only remote snapshot banner showing:
  - Source file name
  - Export timestamp (UTC)
  - Target OS and architecture
  - Application count (Total, Machine, Current user, and Verified WinGet matches)
  - Read-only `DataGrid` with Name, Installed Version, Publisher, Scope, Verified WinGet ID, Identity Status, and Update Status
  - Independent search box (matching name, publisher, version, or verified WinGet ID), scope filter, and deterministic Name/Publisher/Version sorting
- Users can switch freely between **Local Inventory** and **Imported Offline Inventory**, or close the imported file. Local registrations are never mixed with imported registrations.

## 7. Offline behavior

- Exporting does not require WinGet or network connectivity and never triggers a WinGet catalog check.
- When WinGet catalog data has not been queried, is in Offline mode, or is unavailable, export succeeds using local uninstall-registry registrations and records `identityStatus: "Unavailable"` and `updateStatus: "Unavailable"`.
- Importing an offline inventory file never invokes online catalog queries.

## 8. Malformed JSON handling

Imported files are treated as untrusted input:
- Empty files, truncated JSON, trailing commas, comments, non-object roots, and JSON exceeding maximum depth (16) are rejected with `MalformedJson`.
- Files exceeding `MaxFileSizeBytes` (10 MB default) are rejected before/during read with `OversizedInput`.
- Application arrays exceeding `MaxApplicationCount` (10,000 default) are rejected with `ExcessiveApplicationCount`.
- Duplicate `(source, id)` registration identities are rejected with `DuplicateRegistrationIdentity`.
- Missing required fields, wrong JSON value kinds, invalid enum values, strings exceeding field length limits, embedded NUL characters, invalid timestamps or timestamps without timezone offsets, unsupported OS families (`!= "Windows"`), unsupported architectures, and inconsistent catalog verification records (e.g. `Ambiguous` or `NotMatched` entries claiming a `verifiedPackageId`) are all rejected with explicit diagnostic codes.
- Imported paths and strings are never opened as filesystem instructions or executed as commands/scripts.

## 9. Schema compatibility behavior

- Documents with `schemaVersion != 1` (e.g. `0`, `-1`, `2`, `99`) or mismatched `producer.schemaVersion` are rejected with `UnsupportedSchemaVersion`.
- Within `schemaVersion: 1`, omitted or `null` optional fields (`displayVersion`, `publisher`, `registryView`, `verifiedPackageId`, `packageSource`, `availableVersion`) are accepted as `null` (and omitted `identityStatus`/`updateStatus` default to `Unavailable`).
- Unrecognized extra properties in JSON objects (provided property names are well-formed and total payload size/depth stay within limits) are safely ignored without failing import and without binding or executing their contents.
- Known fields with invalid types or unsupported enum values always fail closed.

## 10. Export/import round-trip test results

- Deterministic unit round-trip tests (`OfflineInventoryServiceTests`) verified exact preservation of schema metadata, 7-Zip and VLC (`Verified`, `UpdateAvailable`), Git (`Ambiguous`), Notepad++ and Firefox (`NotMatched`), missing optional metadata, raw version strings, empty inventories, and Turkish/Unicode text (`Geliştirici Araçları — Çağdaş Şifreleme & İletişim (Özel Sürüm)`).
- Opt-in live read-only integration test (`Category=ReadOnlyOfflineInventory`): **1 passed / 0 failed / 0 skipped**, exporting and re-importing all **75 live local registrations** (47,840 bytes) in an isolated temp directory with zero `.tmp` leftovers.

## 11. Build result

`dotnet build WinForge.slnx -m:1`: **Succeeded — 0 Warning(s), 0 Error(s)**. No NuGet vulnerability or offline database warnings occurred.

## 12. Test totals

With `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` unset, `dotnet test WinForge.slnx --no-build -m:1`:

| Project | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| WinForge.App.Tests | 159 | 0 | 0 | 159 |
| WinForge.Core.Tests | 21 | 0 | 0 | 21 |
| WinForge.Modules.Apps.Tests | 89 | 0 | 0 | 89 |
| WinForge.Modules.Printers.Tests | 189 | 0 | 0 | 189 |
| WinForge.Platform.Windows.Tests | 186 | 0 | 41 | 227 |
| **Total** | **644** | **0** | **41** | **685** |

Added 54 new deterministic test cases (all passing) and 1 new opt-in read-only integration test (skipped by default; passed when opted in with `--filter 'Category=ReadOnlyOfflineInventory'`).

## 13. Existing Apps regression

All Milestone 035 tests (`InstalledApplicationInventoryServiceTests`, `WindowsInstalledApplicationInventoryProviderTests`, `AppsViewModelTests`) passed without modification.

## 14. Existing WinGet regression

All Milestone 036 tests (`PackageCatalogServiceTests`, `WindowsWinGetCatalogProviderTests`, `WinGetCatalogViewModelTests`) passed without modification.

## 15. Existing Printer Management regression

All 189 tests in `WinForge.Modules.Printers.Tests` and all Printer Management tests in `WinForge.Core.Tests`, `WinForge.Platform.Windows.Tests`, and `WinForge.App.Tests` passed. Zero printer production or test files were modified in Milestone 037.

## 16. git diff --check

`git diff --check`: **Passed (0 output, exit code 0)**.

## 17. git status --short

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
?? docs/MILESTONE_037_REPORT.md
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
?? tests/WinForge.App.Tests/ViewModels/AppsOfflineInventoryViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/AppsViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/WinGetCatalogViewModelTests.cs
?? tests/WinForge.Modules.Apps.Tests/
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflineInventoryIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflineInventoryStoreTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderTests.cs
```

## 18. Unrelated changes preserved

Uncommitted Milestone 035/036 changes, Printer Management code, branding, and portable build outputs were preserved untouched. Verified SHA-256 hashes:
- `src/WinForge.App/MainWindow.xaml`: `EC7C74E4198CF78C0E6FCF22C35617323E13F54C2200CF76BF92B8DF8DB24414`
- `src/WinForge.App/WinForge.App.csproj`: `6DF1A6C5C47C01ACAC1DCE03BFC2F5AE253D63354F0FE4D8F655D5D0303B1469`
- `src/WinForge.App/Assets/WinForge.ico`: `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F`
- `publish/WinForge/WinForge.exe`: `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484`

## 19. No installation/update/uninstall/download

No application installation, update, uninstallation, or installer download was implemented or executed. No USB drive was formatted, modified, or written to during automated tests. Milestone 038 and later were not started.

## 20. No automatic elevation

No UAC prompt, process elevation, service mutation, or registry write occurred.

## 21. No commit/merge/tag/push

No `git commit`, `merge`, `rebase`, `tag`, `push`, `reset`, `clean`, or `stash` was executed. Branch and HEAD remain `main` / `38692e6`.
