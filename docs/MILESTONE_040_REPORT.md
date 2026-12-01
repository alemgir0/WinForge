# Milestone 040 — Security preflight completed; offline execution blocked

Date: 2026-11-06. Branch `main`, HEAD `38692e6`. Existing uncommitted Milestones 035–039,
branding, Printer Management and `publish/` were preserved. This is **not a completed offline
installation/update engine**. The task explicitly requires stopping before actual execution when
safe staging, signer enforcement or reliable installer authorization cannot be established.

## 1. Outcome and implementation

Stopped before implementing installer execution. Added a narrowly scoped, read-only policy
filesystem security inspection and a separate deployment security preflight. The preflight always
returns `IsDeploymentAuthorized=false`, including for `TrustedAndIntact` packages with a passing
policy ACL snapshot. There is no Apply API, installer runner, enabled installer recipe, installation
UI or execution receipt writer. The existing package verification/signing UI remains verification-only.

Fixed a concrete existing verification defect: `OfflinePackageVerificationService` previously
ignored `TrustedSignerPolicyLoadResult.IsValid` and could trust a matching key from a partially
invalid policy. It now discards all trusted entries from invalid policy results and reports
`InvalidTrustedSignerPolicy`. A mathematically valid signature may remain `ValidUntrusted`;
this does not grant trust or execution authority.

## 2. Exact files changed relative to task start

Production additions:

- `src/WinForge.Core/Apps/OfflineDeploymentSecurityModels.cs`
- `src/WinForge.Modules.Apps/OfflineDeploymentSecurityPreflight.cs`
- `src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicySecurityInspector.cs`

Production modifications:

- `src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicyProvider.cs`
- `src/WinForge.Modules.Apps/OfflinePackageVerificationService.cs`

Test addition:

- `tests/WinForge.Platform.Windows.Tests/WindowsTrustedSignerPolicySecurityTests.cs`

Test modification:

- `tests/WinForge.Modules.Apps.Tests/OfflinePackageVerificationServiceTests.cs`

Documentation: this report added; `README.md` and `docs/ROADMAP_V2.md` minimally updated.
No package dependency, solution/project, WPF, inventory, printer, v1, branding or publish change.

The following files already existed as **zero-byte placeholders** at task start and remain untouched:
`OfflinePackageInstallModels.cs`, `OfflineDeploymentService.cs`, `ApprovedInstallerRecipeRegistry.cs`,
`WindowsOfflineExecutionStagingService.cs`, `WindowsOfflineDeploymentTargetInspector.cs`,
`WindowsOfflineDeploymentReceiptStore.cs`, `WindowsInstallerProcessRunner.cs`, and the
`OfflineDeploymentViewModel.cs` / `OfflineDeploymentServiceTests.cs` placeholders.
Their filenames are not evidence of implemented execution/staging functionality.

## 3. Security audit: local signer policy

Audited `WindowsTrustedSignerPolicyProvider`, `OfflinePackageVerificationService`,
`WindowsOfflinePackageFileSystem`, `WindowsAuthenticodeInspector`, and
`OfflineDeploymentPackageManifest` against actual source, after reading the requested baseline reports.

The default policy path remains `%ProgramData%\WinForge\trust\trusted-signers.json`.
The content loader validates schema, RSA key size, canonical SPKI/key ID and entries, but does
**not** protect the file or its parents with ACLs, validate their owners, reject their reparse
points, or retain a protected policy handle. Its verification-only API remains distinct from
`InspectPolicySecurityAsync`; loading a policy is not filesystem authorization approval.

Actual read-only machine findings:

| Object | Existence / owner | Relevant finding |
| --- | --- | --- |
| `C:\` | Exists; TrustedInstaller | No reparse flag observed; Authenticated Users have create-subdirectory rights; inherit-only write ACE evaluated separately |
| `C:\ProgramData` | Exists; SYSTEM | No reparse flag observed; Users have effective `Write` (`0x116`) on this directory, with container inheritance |
| `C:\ProgramData\WinForge` | Absent | Cannot establish administrator-controlled owner/ACL |
| `...\WinForge\trust` | Absent | No protected trust directory provisioned |
| `...\trust\trusted-signers.json` | Absent | No production trusted signers provisioned |

`0x116` includes create-file/create-directory, write extended attributes and write attributes;
it is **not** a measured grant of `DELETE_CHILD`. The conservative inspector rejects ancestor
write-attribute/extended-attribute rights because redirection resistance has not been established.
This is a fail-closed finding, not a claim that an exploit of this machine was demonstrated.
No attacker file/directory was created in ProgramData and no ACL was modified.

Creating only a protected policy file is insufficient evidence that every ancestor is safe. On
the observed default layout, the new inspector rejects ProgramData before reaching the absent
WinForge directory. Do not broaden global ProgramData permissions or relax the check to make it
pass. Supporting such layouts requires a separately reviewed handle-based boundary that establishes
which ancestor rights can safely remain and prevents redirection/replacement throughout execution.

## 4. ACL inspection algorithm and limits

`WindowsTrustedSignerPolicyProvider.InspectPolicySecurityAsync` invokes the Windows-layer inspector
off the calling thread. It performs no writes, elevation, provisioning or certificate enrollment.

1. Require a local fixed NTFS volume; reject UNC, device paths and alternate data streams.
2. Walk from volume root to policy file, checking each existing component before the next.
3. Reject missing/inaccessible components and reparse points, including ancestors.
4. Require owner SID SYSTEM, Builtin Administrators or TrustedInstaller. An individual user's SID
   is not accepted merely because the current process is elevated.
5. Require a present, non-null DACL. Reject unreviewed/callback ACEs.
6. Reject non-administrative allow ACEs granting deletion, delete-child, ownership, DACL changes,
   write attributes or extended attributes on any examined component. Also reject content/child
   creation rights on the policy file and its immediate parent. Generic Write/All are rejected.
7. Ignore inherit-only ACEs on the current object; descendants are inspected independently.
   Do not subtract deny ACEs or infer group membership to excuse an unsafe allow grant.
8. Preserve cancellation and fail closed on read/security failures with bounded structured messages.

This intentionally conservative allowlist can reject legitimate custom administrative/service
ACLs. It does not calculate effective access or support all Windows ACL variants. Path-based ACL,
attribute and content observations can race; `PassedReadOnlyChecks=true` is an **instantaneous
prerequisite snapshot**, never a durable security capability. Policy JSON validity, signer presence,
and package signature verification are separate checks. This helper is not a safe execution boundary.

## 5. Deployment authorization algorithm

`OfflineDeploymentSecurityPreflight.AnalyzeAsync`:

1. Inspect local policy security anew. If rejected, stop before reading the package.
2. For a passing snapshot, call the existing offline verifier anew using the package path;
   never accept a UI-provided verification receipt as authority.
3. `AreTrustPrerequisitesSatisfied` requires the snapshot to pass and the fresh verification to
   report `TrustedAndIntact`, `ValidTrusted` and `Verified` integrity together.
4. Every result includes `SecureExecutionBoundaryUnavailable` and denies deployment unconditionally.

`IntegrityOnly`, `UntrustedSigner`, invalid/missing signatures, corrupted/incomplete payloads and
unsupported schemas never satisfy those trust prerequisites. Production trust must come from a
separately provisioned local public key. A public key carried in `package.sig` only permits
mathematical signature checking and cannot enroll itself. Ephemeral test keys prove the test
signature path only. Neither they nor passing tests establish production signer provisioning.

The preflight is a library security assessment, deliberately not composed into an enabled Apply
UI. OS/architecture, privilege, provenance, installer identity/recipe, dependencies, local installed
identity, safe version/action decisions and approval of an exact plan are **not yet implemented
deployment gates**. Passing the limited trust prerequisites does not assert any of those checks.

## 6. Staging / TOCTOU blocker

The existing `WindowsOfflinePackageFileSystem` is a **package builder** filesystem using temporary
staging; it has no execution-grade protected ACL/owner boundary. Existing path/reparse checks are
path observations. `OfflinePackageVerificationService` opens payloads with `FileShare.Read` for
hashing and releases each stream afterward. Manifest and payload observations are separate; no
handle or ancestor protection spans verification to installer launch. Authenticode inspection also
opens by path. A successful receipt cannot prevent replacement after verification.

The new same-size substitution regression test verifies a signed package, changes a payload byte,
and proves a later preflight detects the change. It does **not** prove a protected verification-to-
launch interval. Actual staging/launch TOCTOU protection, unique protected local execution staging,
allowlisted copy, exclusive creation, post-copy revalidation and held file/directory handles are
unimplemented. No installer is launched from USB, ZIP, temp or any other path. No cleanup of user
directories is introduced; the new policy inspector creates nothing to clean up.

## 7. Administrator-controlled signer provisioning procedure (documentation only)

1. Obtain the release signer's public SPKI and SHA-256 key ID through an independently authenticated
   administrator channel; do not trust public keys merely because they arrived with a USB package.
2. Have an administrator inspect the intended path, every ancestor, ownership, reparse state and
   ACLs before provisioning. Stop on unexpected ownership/reparse points; investigate rather than
   taking ownership of arbitrary existing directories.
3. For newly provisioned WinForge trust directories and policy, use administrator-controlled ownership
   and explicit protected ACLs. Only SYSTEM/Administrators should receive mutation rights; ordinary
   users need at most read/traverse. Avoid inheriting CREATOR OWNER/user write grants into these objects.
4. Provision `WinForge.TrustedSignerPolicy`, schema version 1, with independently verified `keyId`,
   `publicKeySpkiBase64`, `displayName`, and administrator-approved validity bounds. Verify canonical
   SPKI fingerprint, minimum 2048-bit RSA and the complete policy's validity; do not accept partial
   invalid policies. Keep private keys off target PCs and out of the package.
5. Reinspect the whole chain. On this machine the ProgramData ancestor fails the conservative
   prerequisite; provisioning the leaf alone will not make it acceptable. Do not alter shared
   ancestor ACLs as an automatic workaround. Request a reviewed protected-location/handle design.
6. Run read-only verification and review revocation limitations. Execution remains disabled even if
   a later environment passes the ACL snapshot. No provisioning operation is performed by WinForge.

No Windows Root/TrustedPublisher store changes, private-key export, certificate enrollment or
permission grants are part of this procedure's implementation.

## 8. Installer families, evidence and Essential Apps support

**No installer family or recipe is enabled.** MSI is the intended first candidate after the
security blockers are resolved. EXE families, MSIX/APPX and arbitrary manifest commands are deferred.
Manifest `InstallerType`, package ID, publisher text and extension are not executable authorization.

Primary documentation reviewed on 2026-11-06, without downloading or launching installers:

- [Microsoft msiexec](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/msiexec)
  documents MSI invocation including `/i`, `/quiet`, `/norestart`. These switches alone do not
  validate a package's identity, custom actions, upgrade behavior or installed-state verification.
- [Official 7-Zip downloads](https://www.7-zip.org/download.html) lists x64 MSI as an alternative
  installer. MSI availability does not prove safe EXE-to-MSI upgrade behavior.
- [VideoLAN's official x64 distribution index](https://download.videolan.org/pub/videolan/vlc/last/win64/)
  lists MSI payloads. No version-specific identity or upgrade recipe is approved here.
- [Mozilla MSI source documentation](https://firefox-source-docs.mozilla.org/browser/installer/windows/installer/MSI.html)
  explains that its MSI wraps the full installer and does not register a normal Windows Installer
  product. Generic MSI product registration assumptions are therefore insufficient for Firefox.
- [Git for Windows unattended-installation documentation](https://gitforwindows.org/silent-or-unattended-installation.html)
  documents Inno Setup options. Its example includes closing/restarting applications; it is not
  adopted as an approved WinForge recipe. Exit-code/identity/scope/offline behavior remain unvalidated.
- The Notepad++ manual at `https://npp-user-manual.org/docs/getting-started/` returned HTTP 403 during
  this audit. No silent recipe is enabled based on memory or third-party switch lists.

These are candidate-selection evidence, **not exact enabled recipes**. No unreviewed command line,
MSI property, script, URL, executable name, `/LOADINF` or custom pre/post action from USB JSON is run.

| WinForge Essential Apps ID | New install | Upgrade | Silent | Machine scope | Current-user scope | Offline install | Post-install version verification |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `7zip.7zip` | Blocked | Blocked | Disabled | Disabled | Disabled | Unproven | Not implemented |
| `VideoLAN.VLC` | Blocked | Blocked | Disabled | Disabled | Disabled | Unproven | Not implemented |
| `Notepad++.Notepad++` | Blocked | Blocked | Disabled | Disabled | Disabled | Unproven | Not implemented |
| `Mozilla.Firefox` | Blocked | Blocked | Disabled | Disabled | Disabled | Unproven | Not implemented |
| `Git.Git` | Blocked | Blocked | Disabled | Disabled | Disabled | Unproven | Not implemented |

This describes WinForge support, not the vendors' general installer capabilities. Builder and
read-only verification support for the five existing candidates is preserved.

## 9. Deferred installation behavior and restrictions

| Requirement | Current result / condition for a future engine |
| --- | --- |
| Target discovery | Existing 035 inventory retained; no second inventory, online query or WinGet runtime dependency introduced. Offline deployment OS/build/x64/privilege assessment is deferred. Windows 10/11 are not certified for execution. |
| Installed identity | Manifest schema has no MSI ProductCode/UpgradeCode or reviewed per-app registration recipe. Existing catalog evidence is not substituted for fresh offline identity validation; similar names/publishers do not authorize updates. |
| Install/update/skip | No action plan generated. Required future decisions: absent proven conflict -> Install; proven older -> Update; equal/newer -> Skip; unknown -> ManualReview; ambiguous/unsupported/incompatible/missing dependency/untrusted -> Blocked. |
| Versions | Original strings remain unchanged. No lexical or universal `System.Version` ordering, downgrade, uninstall/reinstall or side-by-side replacement is added. Per-installer semantics remain necessary. |
| Privileges | No automatic elevation, UAC bypass or elevated child process. Future machine actions must require privileges already available and report administrator privileges required otherwise. |
| Process invocation | No process launch in the new code. Future launch requires vetted code-owned recipe, absolute allowed executable, structured `ArgumentList`, `UseShellExecute=false`; no cmd/PowerShell, arbitrary manifest switches or parallel transactions. |
| Timeout/cancellation | Read-only assessment honors CancellationToken. Installer timeout, bounded logs, cancellation during critical transactions and single-machine transaction serialization are deferred. No speculative kill behavior exists. |
| MSI exit codes | No executable classifier yet. Future 0 requires independent verification; 3010 means reboot required with pending verification; 1641 means restart initiated/requested and must not be normal success. Nonzero EXE codes require reviewed family semantics. |
| Post-install verification | Not implemented; must re-enumerate real 035 inventory and validate identity/version/scope, not exit code. No claim of VerifiedInstalled/VerifiedUpdated is made. |
| Reboots | No automatic restart. Future reboot-required outcomes cannot claim all effects complete before restart. |
| Dependencies | Existing verifier checks declared files/hashes; that is not proof of complete prerequisite resolution, exact installer order, OS compatibility or offline readiness. No dependency installer, Windows feature/runtime enabling, or network fetch is added. |
| Provenance/revocation | Existing Authenticode and upstream hash results remain separate from local manifest trust. Offline revocation remains `RevocationUnknownOffline`, never promoted to Valid/Revoked. No deployment provenance acceptance policy is enabled. |
| Execution receipt | None produced because no execution occurs. Existing 039 verification receipt is unchanged and never authorizes deployment. Future bounded local receipt needs manifest hash, trusted key ID, compatibility, app IDs, before/requested/after versions, action/type, exit code, UTC times, reboot flag and error classification; no secrets or unnecessary personal paths. |
| Rollback | No speculative rollback or uninstall fallback. Installers may have irreversible/custom effects; a future engine must state limits explicitly. |
| UI | Existing verification UI retained. Install from Package / Review / Confirm / Apply / Verify execution UI deferred with the engine; no ignore-signature override or run-everything shortcut. |

## 10. Verification

`dotnet restore WinForge.slnx --disable-parallel -m:1 -nr:false`: succeeded, projects up to date.
Earlier standalone restore attempts without `-m:1` exited 1 with no diagnostic output; the
successful single-node restore and the builds' restore phases completed without warnings.

`dotnet build WinForge.slnx -m:1`: succeeded, **0 warnings / 0 errors**.

Focused tests ran first: existing verification service plus new preflight cases **48 passed**;
new deterministic policy ACL tests **36 passed**. Added coverage consists of **47 deterministic
cases and one opt-in read-only integration case**. It includes allowed administrative owners,
unexpected owners, unknown/user/creator SIDs, individual mutation rights, ancestor replacement,
generic rights, null DACL, callback ACEs, inherit-only/deny handling, unsupported policy locations,
missing policy/no provisioning, cancellation, invalid partial policy, trusted-but-unauthorized
packages, signature/integrity/schema failures, and repeated analysis detecting same-size substitution.
The final default suite also exercised the final same-size substitution fixture.

Default command (all three opt-in variables removed in the same shell first):

```powershell
Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_OFFLINE_INSTALL_TESTS -ErrorAction SilentlyContinue
dotnet test WinForge.slnx --no-build -m:1 --logger trx --results-directory TestResults/M040/default
```

| Test assembly | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| WinForge.App.Tests | 164 | 0 | 0 | 164 |
| WinForge.Core.Tests | 21 | 0 | 0 | 21 |
| WinForge.Modules.Apps.Tests | 153 | 0 | 0 | 153 |
| WinForge.Modules.Printers.Tests | 189 | 0 | 0 | 189 |
| WinForge.Platform.Windows.Tests | 231 | 0 | 44 | 275 |
| **Total** | **758** | **0** | **44** | **802** |

Read-only integration, run separately with the Windows integration opt-in and this exact filter:

```text
Category=ReadOnlyPackageVerification|Category=ReadOnlyAppsInventory|Category=ReadOnlyOfflineInventory|Category=ReadOnlyDeploymentSecurity
```

**4 total / 4 passed / 0 failed / 0 skipped**. Only those categories were enabled; no catalog,
download, printer mutation or installer test ran. The opt-in was removed in `finally`.
The local policy audit reported:

```text
Local policy ACL snapshot passed: False
[UnprivilegedTrustPolicyMutation]
[SecureExecutionBoundaryUnavailable]
```

The existing isolated-ephemeral-policy integration test still verifies signing, directory/ZIP
integrity and tamper rejection. Its pass is not evidence of production trust provisioning.
The other live checks re-enumerated real installed registrations and exported/imported an isolated
inventory file; no installed application was changed.

Regression evidence from the default suite:

| Area / test class | Passed | Skipped |
| --- | ---: | ---: |
| InstalledApplicationInventoryServiceTests | 15 | 0 |
| WindowsInstalledApplicationInventoryProviderTests | 26 | 0 |
| AppsViewModelTests | 5 | 0 |
| PackageCatalogServiceTests | 32 | 0 |
| OfflineInventoryServiceTests | 42 | 0 |
| OfflinePackageBuilderServiceTests | 16 | 0 |
| OfflinePackageBuilderViewModelTests | 2 | 0 |
| WindowsOfflinePackageBuilderPlatformTests | 5 | 1 (live download) |
| OfflinePackageVerificationServiceTests (including new cases) | 48 | 0 |
| OfflinePackageVerificationViewModelTests | 3 | 0 |
| WindowsOfflinePackageVerificationPlatformTests | 4 | 1 (separately passed read-only) |
| Printer module assembly | 189 | 0 |

All remaining Apps, Core, printer platform and WPF tests passed or retained explicit integration
skips as shown in the assembly totals. Existing printer source/test files were unchanged.
Evidence is under ignored `TestResults/M040/`: focused TRX files, `default/*.trx`,
`read-only-integration.trx`, `programdata-acl.json` and file/status snapshots.

No live mutation test is authorized or executed. No disposable test VM or explicit safe installer
fixture was supplied. This is a **deferred VM validation**, not an installer test counted among
the 44 skips. `WINFORGE_RUN_OFFLINE_INSTALL_TESTS=1` is reserved
for future tests and is not machine-installation permission; the old integration switch is not
reused as installer authorization.

The requested 41-case **execution-engine** suite is not claimed complete. ACL and trust-preflight
tests cover the implemented security slice; all remaining installer behavior tests are deferred
with the blocked engine. Fake-only tests cannot prove production installation success.

## 11. Repository preservation and safety

Starting file hashes and status were recorded under ignored `TestResults/M040/`. SHA-256 comparison
of pre-existing source, test, legacy module and publish files found only the explicitly listed
production/test modifications; README and ROADMAP were the only existing documentation files edited.
All zero-byte execution placeholders were preserved. Branding and published executable hashes:

| Preserved path | SHA-256 |
| --- | --- |
| src/WinForge.App/MainWindow.xaml | `EC7C74E4198CF78C0E6FCF22C35617323E13F54C2200CF76BF92B8DF74F4CC35` |
| src/WinForge.App/WinForge.App.csproj | `6DF1A6C5C47C01ACAC1DCE03BFC2F5AE253D63354F0FE4D8F655D5D1CEDD7CB6` |
| src/WinForge.App/Assets/WinForge.ico | `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F` |
| publish/WinForge/WinForge.exe | `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484` |

These are hashes actually measured in this task; earlier reports contain different recorded suffixes
for the first two files. Both matched this task's starting snapshot byte for byte.

`git diff --check`: exit 0, no whitespace errors. `git status --short` is reproduced below; it
includes earlier uncommitted work and must not be interpreted as this task's change list.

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
?? docs/MILESTONE_038_REPORT.md
?? docs/MILESTONE_039_REPORT.md
?? docs/MILESTONE_040_REPORT.md
?? publish/
?? src/WinForge.App/Assets/
?? src/WinForge.App/ViewModels/AppsViewModel.cs
?? src/WinForge.App/ViewModels/OfflineDeploymentViewModel.cs
?? src/WinForge.App/ViewModels/OfflinePackageBuilderViewModel.cs
?? src/WinForge.App/ViewModels/WinGetCatalogViewModel.cs
?? src/WinForge.App/Views/AppsView.xaml
?? src/WinForge.App/Views/AppsView.xaml.cs
?? src/WinForge.Core/Apps/
?? src/WinForge.Modules.Apps/
?? src/WinForge.Platform.Windows/Apps/
?? tests/WinForge.App.Tests/Fakes/FakeInstalledApplicationInventoryProvider.cs
?? tests/WinForge.App.Tests/ViewModels/AppsOfflineInventoryViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/AppsViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/OfflinePackageBuilderViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/OfflinePackageVerificationViewModelTests.cs
?? tests/WinForge.App.Tests/ViewModels/WinGetCatalogViewModelTests.cs
?? tests/WinForge.Modules.Apps.Tests/
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsInstalledApplicationInventoryProviderTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflineDeploymentPlatformTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflineInventoryIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflineInventoryStoreTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflinePackageBuilderPlatformTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsOfflinePackageVerificationPlatformTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsTrustedSignerPolicySecurityTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderTests.cs
```

No real installer,
installation, update, uninstall, printer mutation, trust-store change, automatic elevation or reboot
was run. No commit, merge, rebase, tag, push, reset, clean, stash or `.git` modification was performed.
Milestone 041 remains pending.
