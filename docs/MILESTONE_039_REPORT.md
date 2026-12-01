# Milestone 039 Report — Offline Package Trust & Verification

Verified 2026-11-06 on Windows 11/x64, .NET SDK 10.0.303 / runtime 10.0.11.
Branch/HEAD: `main` / `38692e6`. Uncommitted working-tree changes from Milestones 035–038 were preserved intact.

---

## 1. Implementation Summary

Milestone 039 implements the offline security, detached manifest signing, trusted-signer policy enforcement, and package integrity verification layer (`Apps -> Offline Package Builder -> Verify Offline Package` and `Sign Prepared Package`) for deployment packages created by Milestone 038:

- **Three Strictly Independent Trust Dimensions**:
  1. **Package Integrity (`FileIntegrityStatus`)**: `Verified`, `Failed`, `Incomplete`, `Unavailable`. Verifies that every manifest-listed installer, bundled dependency, and optional `tools/WinForge.exe` exists, matches its exact recorded byte length and streaming SHA-256 digest, contains no symlinks/reparse points (`FileAttributes.ReparsePoint`), and that the package directory or `.zip` archive contains no unmanifested executables or extra files.
  2. **Package Signer Trust (`ManifestSignatureStatus`)**: `ValidTrusted`, `ValidUntrusted`, `Missing`, `Invalid`, `Unsupported`. Verifies the detached `package.sig` (`RSA-PSS-SHA256`) over the **exact UTF-8 bytes** of `package.json` against an independent local trusted-signer policy (`%ProgramData%\WinForge\trust\trusted-signers.json`). Never trusts a public key supplied solely inside the package, never auto-enrolls keys into local trust policy or Windows certificate stores, and fails closed (`UntrustedSigner`) when the local policy is empty.
  3. **Installer Provenance (`ChecksumVerificationStatus` + `InstallerAuthenticodeStatus`)**: Preserves upstream WinGet manifest SHA-256 provenance (`UpstreamHashVerified`, `HashRecordedOnly`, `VerificationUnavailable`, `VerificationFailed`) and optionally inspects Windows Authenticode signatures on unpacked `.exe`/`.msi` files completely offline using `WinVerifyTrust` (`WINTRUST_ACTION_GENERIC_VERIFY_V2` with `WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE`), reporting `OfflineRevocationStatus.RevocationUnknownOffline`.
- **Verification-Only Boundary**: No package is ever marked `IsDeploymentAuthorized = true` in Milestone 039. An unsigned package (`PackageTrustStatus.UnsignedManifestNotTrusted`, `ManifestSignatureStatus.Missing`) can only reach `PackageVerificationStatus.IntegrityOnly`, never `TrustedAndIntact`. Offline installation and updates remain deferred to Milestone 040.

---

## 2. Exact Production Files Changed

### Created
- `src/WinForge.Core/Apps/OfflinePackageVerificationModels.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicyProvider.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsPackageSigner.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsAuthenticodeInspector.cs`
- `src/WinForge.Modules.Apps/OfflinePackageVerificationService.cs`

### Modified
- `src/WinForge.App/ViewModels/OfflinePackageBuilderViewModel.cs`
- `src/WinForge.App/ViewModels/AppsViewModel.cs`
- `src/WinForge.App/Views/AppsView.xaml`
- `src/WinForge.App/App.xaml.cs`
- `README.md`
- `docs/ROADMAP_V2.md`

---

## 3. Exact Test Files Changed

### Created
- `tests/WinForge.Modules.Apps.Tests/OfflinePackageVerificationServiceTests.cs`
- `tests/WinForge.Platform.Windows.Tests/WindowsOfflinePackageVerificationPlatformTests.cs`
- `tests/WinForge.App.Tests/ViewModels/OfflinePackageVerificationViewModelTests.cs`

---

## 4. Signature Scheme

- **File**: `package.sig` (detached signature placed alongside `package.json` at the package root).
- **Schema**: `schemaType: "WinForge.OfflinePackageSignature"`, `schemaVersion: 1`.
- **Algorithm**: `RSA-PSS-SHA256` (`System.Security.Cryptography.RSA` with `HashAlgorithmName.SHA256` and `RSASignaturePadding.Pss`), minimum RSA key size `2048` bits (`OfflinePackageSignatureSchema.MinimumRsaKeySizeBits`).
- **Exact Bytes Signed**: Signs and verifies the **exact on-disk UTF-8 byte array** of `package.json` without deserializing or reserializing `package.json` prior to signature computation or verification. Even a single whitespace change in `package.json` invalidates the signature (`ManifestSignatureStatus.Invalid`, `PackageVerificationStatus.InvalidSignature`).
- **Key Identifier (`keyId`)**: Lowercase 64-character hexadecimal SHA-256 fingerprint of the canonical ASN.1 DER `SubjectPublicKeyInfo` (`RSA.ExportSubjectPublicKeyInfo()`) bytes.
- **Envelope Structure**:
  ```json
  {
    "schemaType": "WinForge.OfflinePackageSignature",
    "schemaVersion": 1,
    "algorithm": "RSA-PSS-SHA256",
    "keyId": "<64-char-hex-sha256-of-spki>",
    "manifestSha256": "<64-char-hex-sha256-of-exact-package.json-bytes>",
    "signedAtUtc": "2026-11-06T12:00:00.0000000Z",
    "signatureBase64": "<base64-rsa-pss-sha256-signature>",
    "signerMetadata": {
      "displayName": "...",
      "certificateThumbprint": "...",
      "notBeforeUtc": "...",
      "notAfterUtc": "...",
      "publicKeySpkiBase64": "..."
    }
  }
  ```

---

## 5. Trusted Signer Source

- **Policy Provider**: `ITrustedSignerPolicyProvider` implemented by `WindowsTrustedSignerPolicyProvider`.
- **Default Policy Path**: `%ProgramData%\WinForge\trust\trusted-signers.json` (`SchemaType: "WinForge.TrustedSignerPolicy"`, `SchemaVersion: 1`).
- **Validation Rules**:
  - Each `TrustedSignerEntry` must provide `keyId`, `publicKeySpkiBase64`, and `displayName` (plus optional `notBeforeUtc`, `notAfterUtc`, `certificateThumbprint`, `notes`).
  - `WindowsTrustedSignerPolicyProvider` imports `publicKeySpkiBase64` via `RSA.ImportSubjectPublicKeyInfo`, rejects trailing bytes, rejects RSA keys `< 2048` bits, exports canonical SPKI DER bytes, and verifies `SHA256(canonicalSpki) == keyId`.
  - Duplicate `keyId` entries and malformed entries are rejected with structured `InvalidTrustedSignerPolicyEntry` / `DuplicateTrustedSignerKeyId` diagnostics.
- **Fail-Closed Behavior**:
  - When `%ProgramData%\WinForge\trust\trusted-signers.json` is absent or contains zero valid signers, `LoadPolicyAsync` returns an empty signer list and verification reports `ManifestSignatureStatus.ValidUntrusted` and `PackageVerificationStatus.UntrustedSigner` (with diagnostic `EmptyTrustedSignerPolicy`).
  - Manual administrator provisioning is required to populate `%ProgramData%\WinForge\trust\trusted-signers.json` on target offline machines.

---

## 6. Private Key Handling

- Private keys are **never** embedded in `WinForge.exe`, source code, `package.json`, `package.sig`, settings, or test outputs.
- In production, `WindowsPackageSigner` opens `X509Store(StoreName.My, StoreLocation.CurrentUser)` strictly with `OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly` and signs in-place via `cert.GetRSAPrivateKey()` without exporting private key parameters or PFX files.
- Signing is never required to build an unsigned package in Milestone 038; signing is an explicit, optional user-triggered action (`SignPreparedPackageAsync`) that requires explicit user selection of a signing identity (`SelectedSigningKey` is never auto-selected).
- All automated tests use ephemeral in-memory `RSA.Create(2048)` keys wrapped in `using` blocks and disposed immediately after test execution.

---

## 7. Detached Signature Verification

`OfflinePackageVerificationService.EvaluateDetachedSignatureAsync` enforces:
1. If `package.sig` is missing: returns `ManifestSignatureStatus.Missing` (`PackageVerificationStatus.IntegrityOnly` if all files verify).
2. Parses `package.sig` with strict `JsonDocumentOptions` (`MaxDepth = 16`, `AllowTrailingCommas = false`, `CommentHandling = Disallow`) and size cap (`256 KB`).
3. Rejects unsupported `schemaType`, `schemaVersion`, or `algorithm` with `ManifestSignatureStatus.Unsupported` (`PackageVerificationStatus.Unsupported`).
4. Validates `signerMetadata.publicKeySpkiBase64` (if present): rejects RSA keys `< 2048` bits as `ManifestSignatureStatus.Unsupported` (`WeakSigningKeyRejected`) and rejects any mismatch between `SHA256(spki)` and `envelope.KeyId` as `ManifestSignatureStatus.Invalid` (`SignerKeyIdMismatch`).
5. Verifies `envelope.ManifestSha256` against the actual SHA-256 of the exact `package.json` bytes; mismatches return `ManifestSignatureStatus.Invalid`.
6. Resolves `envelope.KeyId` against `ITrustedSignerPolicyProvider`:
   - If matched in local policy: verifies the `RSA-PSS-SHA256` signature using the **locally trusted public key** over the exact `package.json` UTF-8 bytes, checks key/certificate validity window (`NotBeforeUtc` / `NotAfterUtc`), and returns `ManifestSignatureStatus.ValidTrusted` (or `ManifestSignatureStatus.Invalid` with `SignerCertificateValidityStatus.Expired` / `NotYetValid` if outside validity bounds).
   - If not matched in local policy: verifies cryptographic signature validity against envelope SPKI (returning `ManifestSignatureStatus.Invalid` if tampered, or `ManifestSignatureStatus.ValidUntrusted` if mathematically valid but untrusted).

---

## 8. Package Integrity Verification

For every file referenced in `package.json` (`packages[].files`, included `packages[].dependencies`, and optional `bundledRuntime`):
- Validates safe relative paths (`TryValidateSafeRelativePath`): rejects empty paths, rooted/absolute paths (`C:\`, `/`, `\`), parent traversal (`..`), NTFS Alternate Data Streams (`:`), trailing dots/spaces, invalid filename characters, reserved names (`package.json`, `package.sig`), and paths exceeding `180` characters.
- Enforces Windows-appropriate case-insensitive path collision detection (`StringComparer.OrdinalIgnoreCase`), distinguishing exact duplicates (`DuplicateManifestEntry`) and case collisions (`CaseInsensitivePathCollision`).
- Verifies file existence, exact byte length (`FileSizeMismatch`), and streaming `SHA256.HashDataAsync` (`FileHashMismatch`).
- Scans the entire package directory or ZIP entry table for any file not declared in `package.json` (other than `package.json` and `package.sig`), rejecting unmanifested executables/scripts (`UnmanifestedExecutableRejected`) and arbitrary extra files (`UnmanifestedFileRejected`).

---

## 9. Directory Verification

- Rejects package root directories, subdirectories, `package.json`, `package.sig`, or payload files carrying `FileAttributes.ReparsePoint` (symlinks, NTFS junctions, mount points) with `ReparsePointRejected` (`PackageVerificationStatus.Corrupted`).
- Enforces canonical root containment (`fullCandidatePath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)`).
- Performs strictly read-only file opens (`FileMode.Open, FileAccess.Read, FileShare.Read`).

---

## 10. ZIP Verification

- Validates `.zip` archives in `ZipArchiveMode.Read` without blindly extracting files to disk.
- Rejects corrupted archives (`CorruptedZipArchive`), archives exceeding `MaxZipEntryCount` (`512`, `ExcessiveZipEntryCount`), Zip Slip traversal entries (`ZipSlipRejected`), symlink/reparse-point external attributes (`ReparsePointRejected`), and duplicate case-insensitive normalized entry paths (`DuplicateZipEntryPath`).
- Enforces per-file size limits (`4 GiB - 1`, `ZipEntryExceedsMaxFileSize`), total uncompressed size limits (`16 GiB`, `ZipTotalUncompressedSizeExceeded`), and compression ratio limits (`100:1` above threshold, `ZipCompressionRatioExceeded`) both on ZIP headers and during bounded streaming decompression (`HashBoundedZipEntryAsync`).

---

## 11. Authenticode Support and Limitations

- `WindowsAuthenticodeInspector` P/Invokes `WinVerifyTrust` (`wintrust.dll`) with `WINTRUST_ACTION_GENERIC_VERIFY_V2` (`{00AAC56B-CD44-11d0-8CC2-00C04FC295EE}`), `WTD_UI_NONE`, `WTD_REVOKE_NONE`, and `dwProvFlags = WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL` (`0x00001010`).
- Distinguishes `ValidSignatureOfflineRevocationUnknown`, `UnsignedExecutable`, `InvalidSignature`, `UntrustedOrUnknownPublisher`, `CertificateExpired`, `NotApplicable` (non-`.exe`/`.msi`), and `NotEvaluated` (e.g., installers inside unextracted `.zip` archives).
- Installer Authenticode status is recorded per file (`VerifiedPackageFileEntry.AuthenticodeResult`) and kept strictly independent from `ManifestSignatureStatus` and `PackageVerificationStatus`.

---

## 12. Offline Revocation Limitations

- Offline verification cannot query online Certificate Revocation Lists (CRLs) or OCSP responders.
- Both manifest signature verification and `WinVerifyTrust` Authenticode inspection explicitly report `OfflineRevocationStatus.RevocationUnknownOffline` (and diagnostic `RevocationUnknownOffline`) rather than claiming live revocation freshness.
- No trusted RFC 3161 timestamping authority is assumed in v1; expired signer certificates/keys fail closed (`SignerCertificateValidityStatus.Expired`, `ManifestSignatureStatus.Invalid`, `PackageVerificationStatus.InvalidSignature`).

---

## 13. Trust-Status Classification

| Dimension | Enum | Values |
|---|---|---|
| **Manifest Signature** | `ManifestSignatureStatus` | `ValidTrusted`, `ValidUntrusted`, `Missing`, `Invalid`, `Unsupported` |
| **File Integrity** | `FileIntegrityStatus` | `Verified`, `Failed`, `Incomplete`, `Unavailable` |
| **Upstream Provenance** | `ChecksumVerificationStatus` | `UpstreamHashVerified`, `HashRecordedOnly`, `VerificationUnavailable`, `VerificationFailed` |
| **Installer Authenticode** | `InstallerAuthenticodeStatus` | `ValidSignatureOfflineRevocationUnknown`, `UnsignedExecutable`, `InvalidSignature`, `UntrustedOrUnknownPublisher`, `CertificateExpired`, `NotApplicable`, `NotEvaluated` |
| **Overall Package Status** | `PackageVerificationStatus` | `TrustedAndIntact`, `IntegrityOnly`, `UntrustedSigner`, `InvalidSignature`, `Corrupted`, `Unsupported`, `Incomplete` |

---

## 14. UI Behavior

- Inside `Apps -> Offline Package Builder`, an expandable **Verify Offline Package & Detached Signing** panel provides:
  - Package Folder / `.zip` Archive path input with **Browse Folder…**, **Browse ZIP…**, and **Verify Offline Package** buttons.
  - Optional **Explicit Signing Identity** selector (`AvailableSigningKeys`, **Load Keys**, **Sign Prepared Package**) that never auto-selects a key.
  - Structured summary displaying **Overall Status**, **Signer Trust**, **File Integrity**, **Upstream Provenance**, **Package Name**, **Created Timestamp**, **Schema**, **Signer Identity**, **Installer Count**, **Dependency Count**, **Limitations**, **Diagnostics**, and the verification-only notice.
  - **Zero Install or Update buttons**: verified by unit test reflection over `OfflinePackageBuilderViewModel` command properties.

---

## 15. Actual Signature Validation Example

From the opt-in read-only Windows integration test (`LiveReadOnlyPackageVerification_WithIsolatedEphemeralPolicy_VerifiesSignedDirectoryAndZipAndRejectsTampering`):
- **Signer KeyId**: `61d58a9d3a42b01dcc3837a74b3f726ec4584321f30bae2a1633d897c91eedf3`
- **Manifest SHA-256**: `acc4eed21b862d2d8cece5f0fd8f6b4fdc0f6537bce117ee6b0e8fdbc5c01feb`
- **Algorithm**: `RSA-PSS-SHA256` (2048-bit RSA)
- **Directory & ZIP Verification Result**: `OverallStatus = TrustedAndIntact`, `SignatureStatus = ValidTrusted`, `IntegrityStatus = Verified`, `UpstreamProvenanceSummary = UpstreamHashVerified`, `RevocationStatus = RevocationUnknownOffline`, `IsDeploymentAuthorized = false`.

---

## 16. Tampered Package Rejection Example

When the last byte of `installers/7zip.7zip/26.05/x64/7z2605-x64.exe` in the signed package above was flipped (`^= 0xFF`) without changing file length:
- **Verification Result**: `OverallStatus = Corrupted`, `SignatureStatus = ValidTrusted`, `IntegrityStatus = Failed`, `Receipt = null`, `IsDeploymentAuthorized = false`.
- **Diagnostic**: `[FileHashMismatch] File 'installers/7zip.7zip/26.05/x64/7z2605-x64.exe' SHA-256 mismatch`.
When a single trailing space was appended to `package.json`:
- **Verification Result**: `OverallStatus = InvalidSignature`, `SignatureStatus = Invalid`, `Diagnostic = [SignatureInvalid]`.

---

## 17. Build Result

```text
dotnet build WinForge.slnx -m:1
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

---

## 18. Test Totals

With `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` and `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS` unset:

| Test Assembly | Passed | Failed | Skipped | Total |
|---|---:|---:|---:|---:|
| `WinForge.App.Tests` | 164 | 0 | 0 | 164 |
| `WinForge.Core.Tests` | 21 | 0 | 0 | 21 |
| `WinForge.Modules.Apps.Tests` | 142 | 0 | 0 | 142 |
| `WinForge.Modules.Printers.Tests` | 189 | 0 | 0 | 189 |
| `WinForge.Platform.Windows.Tests` | 195 | 0 | 43 | 238 |
| **Total** | **711** | **0** | **43** | **754** |

---

## 19. Read-Only Integration Test Result

```text
$env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS = '1'
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build --filter 'Category=ReadOnlyPackageVerification'

Passed WinForge.Platform.Windows.Tests.WindowsOfflinePackageVerificationPlatformTests.LiveReadOnlyPackageVerification_WithIsolatedEphemeralPolicy_VerifiesSignedDirectoryAndZipAndRejectsTampering [980 ms]
Total tests: 1, Passed: 1, Failed: 0, Skipped: 0
```

---

## 20. Existing Apps Regression

All Milestone 035 (Installed Apps Inventory), Milestone 036 (WinGet Catalog & Version Resolver), and Milestone 037 (Offline Inventory Export / Import) unit and ViewModel tests passed without regression.

---

## 21. Existing Package Builder Regression

All Milestone 038 (Offline Package Builder) service, platform, and ViewModel tests passed without regression.

---

## 22. Printer Management Regression

All `189` `WinForge.Modules.Printers.Tests` and all printer ViewModel/platform unit tests passed without modification or regression.

---

## 23. `git diff --check`

`git diff --check` completed with exit code `0` and zero whitespace/conflict issues.

---

## 24. `git status --short`

All Milestone 035–038 files and Milestone 039 additions are cleanly tracked/untracked in the working tree with no unintended modifications.

---

## 25. Branding and Publish Paths Preserved

Verified unchanged by SHA-256 hash:
- `src/WinForge.App/MainWindow.xaml`: `EC7C74E4198CF78C0E6FCF22C35617323E13F54C2200CF76BF92B8DF8DB24414`
- `src/WinForge.App/WinForge.App.csproj`: `6DF1A6C5C47C01ACAC1DCE03BFC2F5AE253D63354F0FE4D8F655D5D0303B1469`
- `src/WinForge.App/Assets/WinForge.ico`: `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F`
- `publish/WinForge/WinForge.exe`: `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484`

---

## 26. No Installer Execution

Verified: neither `OfflinePackageVerificationService`, `WindowsAuthenticodeInspector`, nor any test executes packaged `.exe`, `.msi`, or script files.

---

## 27. No Installation / Update / Uninstall

Verified: Milestone 039 ends strictly at package signing, verification, and receipt generation (`IsDeploymentAuthorized = false`). No software installation, update, or uninstallation is implemented.

---

## 28. No Automatic Elevation

Verified: all verification, policy loading, certificate enumeration (`CurrentUser\My` read-only), and `WinVerifyTrust` inspection run unprivileged without UAC prompts or elevation.

---

## 29. No Automatic Certificate Trust Enrollment

Verified: `WindowsTrustedSignerPolicyProvider` and `WindowsPackageSigner` never write to `%ProgramData%\WinForge\trust\trusted-signers.json` and never add certificates to Windows `Root` or `TrustedPublisher` stores.

---

## 30. No Commit / Merge / Tag / Push

Verified: no `git commit`, `git merge`, `git rebase`, `git reset`, `git clean`, `git stash`, `git tag`, or `git push` operations were executed.
