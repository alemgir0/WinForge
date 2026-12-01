# Milestone 038 Report — Offline Package Builder

## 1. Summary

Milestone 038 implements a secure, two-stage (`Analyze -> Confirm Download`) **Offline Package Builder** (`Apps -> Offline Package Builder`) for WinForge v2 on .NET 10 / WPF. It prepares portable deployment packages (`Directory`, `UsbDirectory`, or `ZipArchive`) for the five curated WinGet community packages (`7zip.7zip`, `VideoLAN.VLC`, `Notepad++.Notepad++`, `Mozilla.Firefox`, `Git.Git`) without executing downloaded installers, mutating local software or registry state, or altering WinGet source configuration.

Key capabilities delivered:
- **Catalog-vs-Local Identity Separation**: User-selected catalog package identity (`OfflinePackagePlanItem.PackageId`) is strictly separated from observed local installed-application identity (`InstalledIdentityStatus`, `InstalledRegistrationIdentity`, `InstalledVersion`). Packages whose local correlation is `Ambiguous` (`Git.Git`) or `NotMatched` (`Notepad++.Notepad++`, `Mozilla.Firefox`) can be explicitly selected and downloaded from the catalog while their local identity status remains `Ambiguous` or `NotMatched` (never silently converted into `Verified`).
- **Two-Stage Workflow**:
  1. **Analyze Package Plan (`AnalyzeAsync`)**: Resolves and pins exact catalog versions, source identities, installer types, scopes, locales, and compatibility limitations using the official `Microsoft.Management.Deployment` COM API. Never downloads installer binaries during analysis.
  2. **Build / Download Package (`BuildAsync`)**: Downloads installers only after explicit user confirmation into an isolated private staging directory using structured `winget.exe download` arguments (`ProcessStartInfo.ArgumentList`, `UseShellExecute = false`, `--disable-interactivity`).
- **SHA-256 Verification & Provenance**: Computes streaming SHA-256 hashes over every staged file and compares against the upstream WinGet manifest SHA-256 (`UpstreamHashVerified`, `HashRecordedOnly`, `VerificationUnavailable`, `VerificationFailed`). Mismatched files are rejected and cleaned up before output finalization.
- **Versioned Deployment Package Manifest (`package.json`)**: Writes a deterministic UTF-8 JSON manifest (`schemaType: "WinForge.OfflineDeploymentPackage"`, `schemaVersion: 1`, `trustStatus: "UnsignedManifestNotTrusted"`) distinct from Milestone 037's `inventory.json`.
- **Staging & Media Safety**: Enforces relative path validation, `..\` path traversal rejection, symlink/junction/reparse-point rejection (`FileAttributes.ReparsePoint`), allowed installer extension checks, FAT32 4 GiB single-file limit checks, free-space reserve checks, and atomic temporary-to-final output finalization without silently overwriting existing folders or `.zip` archives.

---

## 2. Official Download Backend Documentation Consulted

- **Windows Package Manager COM API (`Microsoft.Management.Deployment`)**:
  - `PackageManager`, `FindPackagesOptions`, `PackageMatchFilter` (`PackageMatchField.Id`, `PackageFieldMatchOption.EqualsCaseInsensitive`)
  - `CatalogPackage.DefaultInstallVersion` (`PackageVersionInfo`), `PackageVersionInfo.GetCatalogPackageMetadata()`, `PackageVersionInfo.GetApplicableInstaller(InstallOptions)`
  - Inspected directly against the referenced `Microsoft.WindowsPackageManager.ComInterop` `1.29.380` metadata (`Microsoft.Management.Deployment.winmd`).
- **Windows Package Manager CLI (`winget download`)**:
  - Official Microsoft documentation and live `winget download --help` (WinGet `v1.29.380`) verifying supported flags: `--id`, `--exact`, `--source`, `--version`, `--architecture`, `--download-directory`, `--disable-interactivity`.

---

## 3. API vs `winget download` Decision and Rationale

1. **Structured Catalog Resolution (`WindowsWinGetPackageCatalogResolver`)**:
   - Reuses Milestone 036's official `Microsoft.Management.Deployment` COM API (`Microsoft.WindowsPackageManager.ComInterop` `1.29.380`) against the official community source (`Microsoft.Winget.Source_8wekyb3d8bbwe`).
   - Calls `PackageVersionInfo.GetApplicableInstaller(InstallOptions)` with strict `AllowedArchitectures` (`X64`, `X86`, or `Arm64`, plus `Neutral` fallback detection) to resolve exact pinned version, `InstallerType`, `NestedInstallerType`, `Scope`, `Locale`, `PackageAgreements`, and `AuthenticationInfo` without downloading any binary payload.
2. **Actual Installer Download (`WindowsWinGetPackageDownloadClient`)**:
   - Inspection of `Microsoft.Management.Deployment.winmd` (`1.29.380`) confirmed that `PackageManager` exposes `DownloadPackageAsync`, which downloads into WinGet's internal cache rather than exporting a portable standalone installer layout with companion YAML manifest metadata, and `PackageInstallerInfo` does not expose `InstallerSha256`, `MinimumOSVersion`, or `Dependencies` prior to download.
   - Therefore, actual installer downloading uses the documented `winget.exe download` command with structured `ProcessStartInfo.ArgumentList` (`UseShellExecute = false`, `CreateNoWindow = true`):
     ```text
     winget.exe download --id <id> --exact --source <source> --version <pinnedVersion> --architecture <arch> --download-directory <stagingDir> --disable-interactivity
     ```
   - `winget.exe download` writes both the installer binary (plus any `Dependencies/` binaries) and the package's `.yaml` manifest into the isolated staging directory. `WindowsWinGetPackageDownloadClient` parses the companion `.yaml` manifest in staging to extract the authoritative upstream `InstallerSha256`, `MinimumOSVersion`, `InstallerType`, and `Dependencies`, then removes the `.yaml` file from the installer file list before assembly.
   - Localized console tables from `winget` stdout are never parsed as authoritative package identity metadata.

---

## 4. Curated Package Resolution Matrix

Observed against the live WinGet community source (`winget` / `Microsoft.Winget.Source_8wekyb3d8bbwe`) on Windows 11 `x64`:

| Curated Package | Exact Catalog ID | Observed Local Identity | Pinned Catalog Version (`x64`) | Installer Type | Upstream Manifest SHA-256 (`x64`) | Offline Package Readiness |
| --- | --- | --- | --- | --- | --- | --- |
| 7-Zip | `7zip.7zip` | `Verified` (local `25.01`) | `26.05` | `wix` (`.msi`) / `exe` | `3fe4ab99fa15629c652944309a2b2bc6e41fc933fc6b63f5df1ebcf3aea68263` (`.msi`) | `CandidateNotProvenOfflineReady` (`UpstreamHashVerified`) |
| VLC media player | `VideoLAN.VLC` | `Verified` (local `3.0.21`) | `3.0.24` | `wix` (`.msi`) / `nullsoft` | `22172095ce4c2d5f5b600bb4c142d78105db29a77fa59a931941876f3b20f6d0` (`.msi`) | `CandidateNotProvenOfflineReady` (`UpstreamHashVerified`) |
| Notepad++ | `Notepad++.Notepad++` | `NotMatched` | `8.9.8.1` | `wix` (`.msi`) / `nullsoft` | `0c4f4fe82babd7688f5c1431b1357392491563af6ffedf4e37f5de0bd71babb4` (`.msi`) | `CandidateNotProvenOfflineReady` (`UpstreamHashVerified`) |
| Mozilla Firefox | `Mozilla.Firefox` | `NotMatched` | `159.0` | `nullsoft` (`.exe`) / `wix` | `8776887b79925abbdd407fcdfe257d8382b54e24be52a6466426b95a804d6790` (`.exe`) | `CandidateNotProvenOfflineReady` (`UpstreamHashVerified`) |
| Git for Windows | `Git.Git` | `Ambiguous` (local `2.55.0.3`) | `2.56.0.4` | `inno` (`.exe`) | `4961a4a8cc778d8b6e00a5819e5fe4d078b754555aff7aedc2d77a5d74c2de80` (`.exe`) | `CandidateNotProvenOfflineReady` (`UpstreamHashVerified`) |

---

## 5. Catalog Selection vs Local Installed Identity Separation

`OfflinePackagePlanItem` and `SelectableOfflinePackageItem` explicitly separate:
- **A. User-selected catalog package identity**: `PackageId`, `PackageName`, `Publisher`, `Source`, `PinnedVersion`, `ResolutionStatus`.
- **B. Observed local installed-application identity**: `InstalledIdentityStatus` (`Verified`, `Ambiguous`, `NotMatched`, `Unavailable`), `InstalledRegistrationIdentity`, `InstalledVersion`.

Selecting or downloading `Git.Git` (`Ambiguous`), `Notepad++.Notepad++` (`NotMatched`), or `Mozilla.Firefox` (`NotMatched`) in the Offline Package Builder never mutates or upgrades their local `PackageIdentityStatus` to `Verified`.

---

## 6. Target OS / Architecture Compatibility Handling

- Supported target architectures: `X64` (`x64`, default), `X86` (`x86`), `Arm64` (`arm64`), with `Neutral` tracked explicitly.
- If a package has no applicable installer for the requested architecture, `EvaluateCandidate` marks it `PackageResolutionStatus.Unsupported` with blocking limitation `PackageLimitationKind.UnsupportedArchitecture`.
- If the catalog resolves a `Neutral` installer for a specific architecture request, it records non-blocking limitation `PackageLimitationKind.ArchitectureAmbiguity` (`ReadyWithKnownLimitations`).
- Target Windows OS version is validated against minimum supported Windows 10 (`10.0.17763.0`) and compared against the package's `MinimumOSVersion` (both during `AnalyzeAsync` if known and during `BuildAsync` when inspected from the downloaded WinGet YAML manifest). Incompatible OS versions are rejected with `UnsupportedWindowsVersion`.

---

## 7. Dependency Handling and Limitations

`OfflinePackageBuilderService` and `WindowsWinGetPackageDownloadClient` capture four dependency categories from catalog/YAML metadata (`PackageDependencyKind`):
1. `WindowsFeature` -> Never bundled; recorded in `dependencies` and flagged with `PackageLimitationKind.WindowsFeatureRequired`.
2. `WindowsLibrary` -> Recorded in `dependencies`; if not bundled in `Dependencies/`, flagged with `PackageLimitationKind.MissingDependencies`.
3. `Package` -> Matched against files downloaded by WinGet into `Dependencies/`; bundled files are copied to `dependencies/<packageId>/<fileName>` with SHA-256 and `isIncludedInPackage: true`. Unbundled package dependencies are flagged with `PackageLimitationKind.MissingDependencies`.
4. `External` -> Recorded in `dependencies` with `isIncludedInPackage: false` and flagged with `PackageLimitationKind.MissingDependencies`.

Every package also carries `PackageLimitationKind.OfflineInstallNotProven` ("Downloading an installer does not by itself prove complete offline installability on the target PC").

---

## 8. Supported vs Unsupported Installer Types

- **Supported desktop installer types**: `exe`, `inno`, `nullsoft`, `msi`, `wix`, `zip`, `msix`, `burn`, `portable` (with allowed file extensions `.exe`, `.msi`, `.msix`, `.msixbundle`, `.appx`, `.appxbundle`, `.zip`, `.cab`, `.mst`).
- **Bootstrap / stub warning**: `burn` installers or small stub `.exe` installers are flagged with `PackageLimitationKind.WebBootstrapInstaller` (`ReadyWithKnownLimitations`).
- **Unsupported / blocked**:
  - `msstore` packages or `msstore` sources -> Rejected (`PackageLimitationKind.StoreLicensingRequired`).
  - Unknown/unsupported installer types -> Rejected (`PackageLimitationKind.UnsupportedInstallerType`).
  - Packages requiring interactive agreements or authentication -> Rejected (`PackageAgreementsRequired` / `AuthenticationRequired`).
  - Unexpected file extensions in staging (e.g., `.bat`, `.ps1`, `.cmd`, `.vbs`) -> Rejected (`UnmappedExecutableRejected`).

---

## 9. Staging Directory Design

- Each build creates a fresh, isolated staging directory under `%TEMP%\WinForge_PackageStaging\offline_pkg_build_<GUID>` with `downloads\<sanitizedPackageId>` and `assembled\` subdirectories.
- Partial or failed downloads never touch the user's destination folder or USB drive.
- A `finally` block in `OfflinePackageBuilderService.BuildAsync` guarantees deletion of the outer staging directory on success, validation failure, or cancellation.

---

## 10. SHA-256 Verification and Provenance Model

- `WindowsOfflinePackageFileSystem.InspectAndHashStagedFileAsync` computes lowercase hexadecimal SHA-256 over the full file stream (`FileStream` + `SHA256.HashDataAsync`).
- Upstream SHA-256 comparison states (`ChecksumVerificationStatus`):
  - `UpstreamHashVerified`: Computed SHA-256 matches the upstream WinGet manifest `InstallerSha256` (`checksumProvenance: "WinGetManifestSha256"`).
  - `HashRecordedOnly`: Upstream hash was not available; computed SHA-256 is recorded for transfer integrity (`checksumProvenance: "ComputedFromDownloadedFileOnly"`).
  - `VerificationUnavailable`: File could not be hashed or download did not complete.
  - `VerificationFailed`: Computed SHA-256 did not match upstream expected SHA-256; build fails with `UpstreamHashMismatch` and staging is deleted.

---

## 11. `package.json` Schema (`schemaVersion: 1`)

- Distinct from Milestone 037's `inventory.json`:
  - `schemaType`: `"WinForge.OfflineDeploymentPackage"`
  - `schemaVersion`: `1`
  - `createdAtUtc`: ISO-8601 UTC timestamp
  - `producer`: `{ "name": "WinForge", "schemaVersion": 1 }`
  - `trustStatus`: `"UnsignedManifestNotTrusted"`
  - `trustNotice`: Explicit notice that the manifest is unsigned and SHA-256 values do not establish publisher signature trust or deployment authorization.
  - `target`: `{ "osFamily": "Windows", "osVersion": "...", "architecture": "x64" }`
  - `bundledRuntime`: `null` by default, or `{ "relativePath": "tools/WinForge.exe", "fileName": "WinForge.exe", "fileSizeBytes": ..., "sha256": "...", "trustStatus": "UnsignedCopiedExecutableNotVerified" }`
  - `packages`: Deterministically ordered array of `OfflinePackageManifestEntry` records with pinned versions (never `"latest"`), normalized forward-slash relative paths, SHA-256 hashes, provenance, dependencies, and limitations.

---

## 12. Folder / USB / ZIP Output Structure

```text
WinForge-Offline-Package/
├── package.json
├── installers/
│   └── <packageId>/
│       └── <pinnedVersion>/
│           └── <arch>/
│               └── <installerFile>
├── dependencies/
│   └── <packageId>/
│       └── <dependencyFile>
├── metadata/
└── tools/                  (only when optional WinForge.exe bundling is requested)
    └── WinForge.exe
```

Supported output formats (`OfflinePackageOutputFormat`):
1. `Directory`: Atomically finalized via sibling temporary directory move (`Directory.Move`).
2. `UsbDirectory`: Validates removable volume readiness, free space, and FAT32 4 GiB limits before atomic finalization.
3. `ZipArchive`: Writes to a temporary `.tmp` archive, flushes to disk, checks FAT32 size limits, and atomically moves to `<PackageFolderName>.zip`.

---

## 13. Optional `WinForge.exe` Bundling Behavior

- Disabled (`null`) by default.
- When `optionalWinForgeExecutablePath` is supplied, `OfflinePackageBuilderService` verifies that the file name is `WinForge.exe`, is not a symlink/reparse point, computes its SHA-256, copies it to `tools/WinForge.exe`, and records `trustStatus: "UnsignedCopiedExecutableNotVerified"`. It never rebuilds or self-mutates the running binary.

---

## 14. Security and Filesystem Safety Rules

- `WindowsOfflinePackageFileSystem.IsSafeRelativePath` rejects rooted paths, drive letters (`:`), UNC paths (`\\`), `..` segments, trailing dots/spaces, control characters, and paths exceeding length limits (`180` relative / `240` full target path).
- `EnsureNoReparsePointsInHierarchy` inspects `FileAttributes.ReparsePoint` on the staging root and every directory/file in the hierarchy, rejecting symbolic links and NTFS junctions (`ErrorReparsePointHResult`).
- Existing output directories or `.zip` files are never overwritten silently (`OutputCollision`).
- Enforces single-installer size limit (`4 GiB - 1`), FAT32 per-file limit (`4,294,967,295` bytes), total package limit (`16 GiB`), and minimum free-space reserve (`64 MiB`).

---

## 15. Error and Cancellation Handling

- Structured diagnostics cover `InvalidDestinationPath`, `UnsupportedWindowsVersion`, `UnsupportedArchitecture`, `NoPackagesSelected`, `CatalogResolutionFailed`, `UsbDriveDisconnected`, `DestinationUnavailable`, `DownloadTimedOut`, `UpstreamHashMismatch`, `ReparsePointRejected`, `PathTraversalRejected`, `Fat32FileSizeLimitExceeded`, `OutputCollision`, `DiskFull`, `PathTooLong`, `AccessDenied`, and `AgreementsOrAuthenticationRequired`.
- `CancellationToken` flows through `AnalyzeAsync`, `BuildAsync`, process execution (killing the child `winget.exe` process tree on cancellation/timeout), file hashing, and finalization.
- `OfflinePackageBuilderViewModel` supports `CancelCommand` and `RetryFailedCommand` (`RetryFailedPackagesAsync`), and `AppsView.xaml.cs` cancels active package builder operations on `Unloaded`.

---

## 16. WPF UI Integration

- Extended `src/WinForge.App/Views/AppsView.xaml` and `src/WinForge.App/ViewModels/AppsViewModel.cs` with an **Offline Package Builder** mode alongside **Local Inventory** and **Imported Offline Inventory**.
- Displays selectable curated packages, target architecture (`X64` default), target Windows OS version, output format (`Directory`, `UsbDirectory`, `ZipArchive`), package folder name, destination path browser, **1. Analyze Package Plan**, **2. Build / Download Package**, **Retry Failed**, **Cancel**, per-package status columns (`Local Identity`, `Pinned Version`, `Source`, `Arch`, `Installer`, `Size`, `Download Status`, `Checksum Status`, `Offline Readiness`, `Dependencies`, `Warnings / Errors`), completed output path, and the required completion notice:
  `"Package prepared for transfer. Offline trust verification and installation are not available in this milestone."`

---

## 17. Files Created / Modified

### Created
- `src/WinForge.Core/Apps/OfflinePackageModels.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsWinGetPackageCatalogResolver.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsWinGetPackageDownloadClient.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsOfflinePackageFileSystem.cs`
- `src/WinForge.Modules.Apps/OfflinePackageBuilderService.cs`
- `src/WinForge.App/ViewModels/OfflinePackageBuilderViewModel.cs`
- `tests/WinForge.Modules.Apps.Tests/OfflinePackageBuilderServiceTests.cs`
- `tests/WinForge.Platform.Windows.Tests/WindowsOfflinePackageBuilderPlatformTests.cs`
- `tests/WinForge.App.Tests/ViewModels/OfflinePackageBuilderViewModelTests.cs`
- `docs/MILESTONE_038_REPORT.md`

### Modified
- `src/WinForge.App/ViewModels/AppsViewModel.cs`
- `src/WinForge.App/Views/AppsView.xaml`
- `src/WinForge.App/Views/AppsView.xaml.cs`
- `src/WinForge.App/App.xaml.cs`
- `README.md`
- `docs/ROADMAP_V2.md`

---

## 18. Exact Build Commands and Results

```powershell
dotnet build WinForge.slnx -m:1
```

Result:
- `Build succeeded. 0 Warning(s), 0 Error(s)` across all 10 projects (`WinForge.Core`, `WinForge.Platform.Windows`, `WinForge.Modules.Printers`, `WinForge.Modules.Apps`, `WinForge.App`, and all 5 test projects).

---

## 19. Exact Test Commands and Results

### Default Deterministic Suite (`WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` and `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS` unset)

```powershell
Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS -ErrorAction SilentlyContinue
dotnet test WinForge.slnx --no-build -m:1
```

Per-project breakdown:
- `WinForge.App.Tests`: `161` total (`161` passed, `0` failed, `0` skipped)
- `WinForge.Core.Tests`: `21` total (`21` passed, `0` failed, `0` skipped)
- `WinForge.Modules.Apps.Tests`: `105` total (`105` passed, `0` failed, `0` skipped)
- `WinForge.Modules.Printers.Tests`: `189` total (`189` passed, `0` failed, `0` skipped)
- `WinForge.Platform.Windows.Tests`: `233` total (`191` passed, `0` failed, `42` skipped)

---

## 20. Total / Passed / Failed / Skipped Counts

- **Total**: `709`
- **Passed**: `667`
- **Failed**: `0`
- **Skipped**: `42` (`41` Windows integration tests + `1` opt-in live package download test skipped by default)

---

## 21. Live Download Verification (`WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS=1`)

Command executed:
```powershell
try {
    $env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS = "1"
    dotnet test tests\WinForge.Platform.Windows.Tests\WinForge.Platform.Windows.Tests.csproj --no-build --filter "FullyQualifiedName~Live_Download_7Zip" --logger "console;verbosity=detailed"
} finally {
    Remove-Item Env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS -ErrorAction SilentlyContinue
}
```

Result:
- **Passed** (`1` total, `1` passed, `0` failed).
- Resolved `7zip.7zip` v`26.05` (`wix`, `x64`), downloaded `7-Zip_26.05_Machine_X64_wix_en-US.msi` (`2,008,576` bytes), verified computed SHA-256 `3fe4ab99fa15629c652944309a2b2bc6e41fc933fc6b63f5df1ebcf3aea68263` against the upstream WinGet manifest (`UpstreamHashVerified`), wrote `package.json`, never executed the `.msi`, and deleted the temporary directory in `finally`.

---

## 22. Explicit Verification That No Installers Were Executed

- `WindowsWinGetPackageDownloadClient` only invokes `winget.exe` with first argument `"download"` and `--disable-interactivity`.
- Unit test `DownloadClient_UsesStructuredArgumentList_NeverPassesProhibitedFlags_AndParsesYamlManifest` verifies that `install`, `upgrade`, `uninstall`, `--ignore-security-hash`, `--accept-package-agreements`, and `--accept-source-agreements` are never passed.
- Neither `OfflinePackageBuilderService`, `WindowsOfflinePackageFileSystem`, nor `OfflinePackageBuilderViewModel` contains any `Process.Start` call for downloaded files.

---

## 23. Explicit Verification That No Local Software / Registry State Was Mutated

- `OfflinePackageBuilderService` and `WindowsOfflinePackageFileSystem` operate exclusively on temporary staging directories under `%TEMP%\WinForge_PackageStaging` and user-selected output paths.
- No Registry writes, package installations, uninstallations, or WinGet source modifications are performed.

---

## 24. Explicit Verification That Printer Management and Milestones 035 / 036 / 037 Remain Intact

- All `189` `WinForge.Modules.Printers.Tests` and all Printer Management platform/UI tests pass without modification.
- All Milestone 035 (Installed Apps Inventory), Milestone 036 (WinGet Catalog & Version Resolver), and Milestone 037 (Offline Inventory Export / Import) unit and ViewModel tests pass without regression.

---

## 25. Explicit Verification That Branding and `publish/` Remain Intact

Verified SHA-256 hashes unchanged:
- `src/WinForge.App/MainWindow.xaml`: `EC7C74E4198CF78C0E6FCF22C35617323E13F54C2200CF76BF92B8DF8DB24414`
- `src/WinForge.App/WinForge.App.csproj`: `6DF1A6C5C47C01ACAC1DCE03BFC2F5AE253D63354F0FE4D8F655D5D0303B1469`
- `src/WinForge.App/Assets/WinForge.ico`: `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F`
- `publish/WinForge/WinForge.exe`: `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484`

---

## 26. Known Limitations and Milestone 039 / 040 Handoff Notes

1. **Unsigned Manifest & No Authenticode Verification Yet (Milestone 039 Scope)**:
   - `package.json` is unsigned (`trustStatus: "UnsignedManifestNotTrusted"`). SHA-256 values record file hash and upstream WinGet manifest hash comparison at build time, not Authenticode digital signature validation or tamper-resistant manifest signing on an offline target machine. Milestone 039 should validate `package.json`, verify file SHA-256 hashes and Authenticode publisher signatures on the target offline PC, and enforce trust policies before any execution is allowed.
2. **No Offline Execution or Silent Installation Yet (Milestone 040 Scope)**:
   - Milestone 038 ends strictly at package creation and verification. Milestone 040 should consume a Milestone 039-verified `WinForge.OfflineDeploymentPackage` manifest to orchestrate controlled offline installation/updates with rollback/verification semantics.
3. **WinGet COM Pre-Download Metadata Scope**:
   - `PackageVersionInfo.GetApplicableInstaller` does not expose `InstallerSha256`, `MinimumOSVersion`, or `Dependencies` prior to download; those fields are extracted from the companion `.yaml` manifest downloaded into isolated staging during `BuildAsync` and verified before any file is accepted into the assembled package.
