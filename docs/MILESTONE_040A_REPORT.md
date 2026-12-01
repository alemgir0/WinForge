# Milestone 040A — Secure staging and TOCTOU boundary

Date: 2026-11-06. Branch `main`, HEAD `38692e6`. Overall security acceptance: **Partial**.
Deployment execution: **disabled**. No installer, background service, elevation or Apply UI added.
The existing Milestone 040 fail-closed authorization implementation is unchanged.

## 1. Root cause and threat model

040 stopped because package-builder temporary staging was not an execution security boundary:
path observations and SHA-256 verification released their handles, allowing later path-based
operations to observe different objects. Trusted-signer policy loading did not establish a stable
filesystem authorization boundary. A verification receipt cannot protect a later process launch.

The attacker can modify USB content before/after verification; race path/file/directory replacement;
create symlinks, junctions, hardlinks and malformed paths; write ordinary user-writable directories;
and act as another standard account or the same administrator's **unelevated** user token.
The defender is WinForge with permissions already available, potentially elevated. Neither an
installer recipe nor a manifest field is presumed trustworthy merely because it names an executable.

The trusted computing boundary includes Windows kernel/filesystem/security enforcement, the .NET
runtime, WinForge's code, independently provisioned local trust, SYSTEM, trusted administrators and
TrustedInstaller. A compromised kernel, SYSTEM or malicious trusted administrator is **out of scope**.
There is no claim of protection against those principals, process-memory compromise, or a malicious
installer that an administrator has independently authorized. UAC elevation is never automated.

The objective is to retain verified **copied bytes and their exact local path objects** against
unprivileged mutation/redirection while a lease is alive. Staging is a prerequisite, not authorization
to install. Full proof requires actual protected-creation and adversarial-token Windows evidence,
plus independent review; that evidence is incomplete in this session.

## 2. Official mechanisms researched

Primary Microsoft references consulted before implementation:

- [File security and access rights](https://learn.microsoft.com/en-us/windows/win32/fileio/file-security-and-access-rights):
  creation-time security descriptors, independent child-object permissions and standard mutation rights.
- [Windows security identifiers / OWNER RIGHTS](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/understand-security-identifiers):
  an OWNER RIGHTS ACE suppresses implicit owner READ_CONTROL/WRITE_DAC grants; the creation DACL
  explicitly restores owner read-control only and reserves mutations for enabled administrative SIDs.
- [CreateDirectoryW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createdirectoryw):
  supply `SECURITY_ATTRIBUTES` at creation; existing directories are not silently reused or repaired.
- [CreateFileW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew):
  `CREATE_NEW`, sharing modes, directory `FILE_FLAG_BACKUP_SEMANTICS`, and final-component
  `FILE_FLAG_OPEN_REPARSE_POINT`. Sharing restrictions are not a replacement for attribute/DACL checks.
- [GetSecurityInfo](https://learn.microsoft.com/en-us/windows/win32/api/aclapi/nf-aclapi-getsecurityinfo):
  inspect owner/DACL on the actual opened handle, not just a separately resolved name.
- [GetFileInformationByHandleEx](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getfileinformationbyhandleex),
  [FILE_ID_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info),
  [FILE_STANDARD_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_standard_info):
  combine volume serial and 128-bit ID; inspect length, link count and pending deletion.
- [SetFileInformationByHandle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle),
  [FILE_DISPOSITION_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_disposition_info):
  remove an identity-checked owned object by its opened handle, without recursive deletion.
- [CreateProcessW](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw):
  process launch names an application path; retaining a file handle does not make that API execute it.
- [DLL search order](https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order):
  executable bytes alone do not constrain all loader inputs or an installer's own dependency loading.
- [Windows Installer command-line options](https://learn.microsoft.com/en-us/windows/win32/msi/standard-installer-command-line-options):
  msiexec interprets a package path; this milestone does not test its package reopen/service/custom-action behavior.
- [CreateRestrictedToken](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-createrestrictedtoken)
  and [RunImpersonated](https://learn.microsoft.com/en-us/dotnet/api/system.security.principal.windowsidentity.runimpersonated?view=net-10.0):
  isolated future tests disable the Administrators SID and maximum privileges; they never bypass policy.

No undocumented launch-by-file-handle mechanism is invented. No Context7 tool was available.

## 3. Architecture and exact production additions

All production changes are new files; no pre-existing production or test file is edited:

- `src/WinForge.Core/Apps/SecureDeploymentStagingModels.cs`: typed statuses, expected-byte specifications,
  file identity records, staging provider/lease contracts. Every assessment has computed
  `IsDeploymentAuthorized=false`.
- `src/WinForge.Platform.Windows/Apps/SecureStagingFileSystem.cs`: narrow internal handle/filesystem
  seam and snapshots used for deterministic adversarial tests.
- `src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs`: documented native creation,
  opens, handle metadata/security, resolved-path checks and exact owned-object deletion.
- `src/WinForge.Platform.Windows/Apps/WindowsSecureDeploymentStagingProvider.cs`: root validation,
  allowlisted copy, byte/identity/security checks, retained lease and cleanup.
- `src/WinForge.Modules.Apps/SecureOfflinePackageStagingService.cs`: fresh source trust verification,
  staging, protected-copy trust verification and final lease revalidation.

No NuGet/project/solution changes. No duplicate installed-app inventory. Existing zero-byte installer
execution placeholders remain untouched. The new provider is not wired into an enabled installer UI.
`README.md` and `docs/ROADMAP_V2.md` receive only a short status/link addition; this report is new.

## 4. Staging root, filesystem and ownership model

The default **candidate** root is `%ProgramFiles%\WinForge.Staging`. It must already be independently
provisioned by an administrator with a reviewed owner and protected DACL. The provider does not
create or repair this root, its ancestors or any production ACL. It creates only unique per-operation
`deployment_<GUID>` directories inside a successfully validated root. A supplied root is application
configuration, not executable instructions from USB JSON.

ProgramData is not assumed safe just because its name is conventional. On this machine:

| Path | Read-only finding |
| --- | --- |
| `C:\` | TrustedInstaller owner; no reparse flag observed. Unrelated child-creation grants are distinguished from rights to mutate/replace an existing child. |
| `C:\Program Files` | TrustedInstaller owner; no reparse flag; ordinary users have read/execute, not relevant mutation grants. |
| `C:\Program Files\WinForge.Staging` | Absent; not provisioned during this task. |
| `C:\ProgramData` | SYSTEM owner; Users `Write` (`0x116`) on the directory. The existing conservative policy check rejects write-attribute/extended-attribute rights. |
| `C:\ProgramData\WinForge\trust\trusted-signers.json` | Absent; no production trust provisioned. |

These observations do not prove every possible installation has the same ACL. Each operation checks
the configured root chain anew. Missing, inaccessible, untrusted-owned or unsafe roots fail closed.
An unsafe pre-existing directory is never taken over, chmodded, repaired or reused as a fallback.

Destination restrictions: canonical local drive paths, fixed **NTFS**, supported handle metadata,
no UNC/device/ADS path and no reparse component. FAT32/exFAT/removable execution staging is rejected.
The initial orchestrator supports unpacked **directory packages only**; ZIP extraction is explicitly
unsupported. Source drives need not be NTFS, but must support the requested identity/link metadata
and exact handle-path observations; unsupported USB/filesystem behavior fails closed. No physical
USB or FAT/exFAT source compatibility is claimed from the tests.

## 5. Exact ACL and directory creation decisions

New deployment directories, payload directories and payload files receive this self-relative
security descriptor through `SECURITY_ATTRIBUTES` **at creation**:

```text
O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)
```

Owner/group: Builtin Administrators. DACL: protected; only SYSTEM and Builtin Administrators get
full control. OWNER RIGHTS receives only read-control, suppressing implicit owner WRITE_DAC.
Directory inheritance is explicitly controlled; each newly created child also
receives its own explicit descriptor. No create-permissively-then-fix window exists in this design.
All new handles are non-inheritable.

The owner is deliberately not the elevated person's individual SID. Otherwise the same user's
unelevated token could retain implicit owner permission to change the DACL. The explicit OWNER
RIGHTS restriction additionally avoids depending on subtle owner-group matching behavior of filtered
tokens. An Administrators-owned root/ancestor without that non-mutating restriction is rejected by
the new staging validator (the existing 040 policy inspector is unchanged). A filtered token's deny-only
Administrators SID cannot use the administrative allow ACE to gain access. The privileged token test
also probes WRITE_DAC/WRITE_OWNER opens without modifying an ACL; it is not executed here.

Handle-based owner/DACL checks reuse the unchanged conservative 040 descriptor evaluator:
SYSTEM, Administrators and TrustedInstaller are the only accepted owners/mutation principals.
All other allow SIDs are treated as potentially attacker-controlled, avoiding unsafe membership
guesses. Explicit and inherited grants are inspected. Deny ACEs never excuse unsafe allows;
inherit-only ACEs do not apply to the current object, while each descendant is checked separately.
Null/missing DACLs and unsupported/callback ACEs fail closed. Existing ACLs can be rejected even
when an administrator believes their custom groups are safe; no general effective-access solver
is claimed.

Every existing ancestor is opened, checked for reparse state and inspected for deletion, delete-child,
DACL/owner and attribute-redirection rights. Root/new staging objects additionally reject content
write/child-creation rights for unprivileged SIDs and require a protected DACL. An outer ancestor's
ability to create unrelated siblings alone does not authorize replacement of an already protected
child. The immediate staging root permits no unprivileged creation/deletion/mutation.

## 6. Trust policy boundary

The original `WindowsTrustedSignerPolicyProvider`, policy security inspector and 040 preflight
are byte-for-byte unchanged. The 040 correction that discards **all** trusted entries when
`IsValid=false` is preserved. Malformed or partially invalid policy cannot supply trusted keys.
Keys carried by USB `package.sig` cannot enroll themselves. No trust-store writes, signer enrollment
or policy ACL changes occur.

The orchestration calls local policy security inspection before reading/staging a package and again
after copying; the existing verifier loads the independently provisioned policy afresh for source
and destination. The protected copy must have the same trusted signer key ID and exact manifest
SHA-256. Offline revocation remains unknown, not promoted to Valid or Revoked.

The policy inspector is still a **path-based snapshot**, and it has not gained the new staging
validator's explicit OWNER RIGHTS requirement for Administrators-owned objects. Do not infer a
new policy-ownership guarantee from the staging DACL hardening. It does not retain an authorization policy
lease across a future installer launch; policy revocation/rotation after staging is not handled by
the filesystem lease. The observed default policy remains unprovisioned/blocked. Any future execution
design must bind a freshly accepted policy to each exact launch in addition to these staging controls.

## 7. Copy and verification algorithm

1. Inspect independent local policy security. Reject failed trust prerequisites before copying.
2. Verify the source package with the existing 039 verifier: supported manifest, trusted detached
   signature and all payload integrity. Only `TrustedAndIntact` / `ValidTrusted` / `Verified` qualify.
3. Build an immutable-in-use copy of the allowlist from verified file results. Read bounded manifest
   and signature metadata; reject a manifest whose bytes changed since verification.
4. Validate the configured root filesystem and open/hold each ancestor and root. Reject unsafe
   ownership/DACL/reparse state before destination creation.
5. Walk the source without trusting its ACLs, rejecting reparse points, hardlinks, unexpected files
   and unexpected directories. Validate normalized relative paths and case-insensitive collisions.
6. Create the unique deployment directory and exact needed subdirectories with restrictive security
   descriptors at creation; `CreateDirectoryW` existing-name failure is never a reuse instruction.
7. Open each source through reparse-aware native handles and compare its resolved path. Create each
   destination using `CREATE_NEW`; never overwrite. Copy only allowlisted files in bounded chunks,
   limiting the copy to its expected length. Flush each destination to disk.
8. Inspect created-object security/identity, close its write handle and open a retained read pin.
   The handle transition relies on the creation-time DACL to exclude unprivileged interference.
9. Compare volume/file ID with the created object; require no reparse state, no pending deletion,
   one link, exact length and streaming SHA-256 equality. Do not retain whole installers in memory.
10. Reverify the protected package signature/manifest/payloads against local trust, compare original
    manifest hash/signer and revalidate the complete lease before returning it.

Relative paths reject traversal, rooted/drive paths, ADS, empty segments, trailing dots/spaces,
control/invalid characters and DOS device names (including superscript COM/LPT aliases). Two file
paths cannot collide by Windows case rules or conflict as file-versus-directory ancestors.
Limits: 512 total staged files including metadata, 180-character relative paths, 240-character
configured absolute paths, single files at most 4 GiB minus 1, total at most 16 GiB, tree scans at
most 2048 entries. Sources exceeding or changing these constraints fail closed.

Source races can cause refusal, copying failure or hash/signature rejection; source handles are
not claimed to make an untrusted USB immutable. The security-relevant output is the independently
checked copied content under the protected destination. Nothing is executed during this algorithm.

## 8. File identity, retained handles and TOCTOU argument

Each record contains relative path, volume serial, 128-bit file ID, expected length and SHA-256.
The native adapter uses `GetSecurityInfo` and `GetFileInformationByHandleEx` on opened objects.
`GetFinalPathNameByHandleW` must match the exact expected DOS path; alias/redirection mismatches
are rejected. `OPEN_REPARSE_POINT` protects only the final component, so it is combined with checks
and retained handles for the ancestor chain rather than treated as an all-path solution.

Directory handles omit `FILE_SHARE_DELETE`, opposing directory rename/replacement. They permit
read/write sharing for ordinary directory operations; safe ACLs, not sharing flags alone, exclude
unprivileged attribute/reparse mutation. Read-pinned files permit only `FILE_SHARE_READ`, excluding
conflicting write/delete opens while retained. New protected files have no untrusted pre-existing
writable handle or hardlink alias. Files with multiple links are rejected rather than assuming
that protecting one pathname protects another alias.

`RevalidateAsync` checks held directory metadata/security, reopens each exact directory path and
compares identities, hashes both the held file and a fresh path-opened file, rechecks file security/
link count and scans for unexpected content. Any failed revalidation invalidates the lease;
later checks cannot silently revive it. Revalidation and cleanup are serialized per lease and
blocking metadata operations run off the caller's dispatcher thread.

The argument is that restrictive ACLs prevent an unprivileged attacker from gaining mutation/
replacement access, directory guards retain names, and file pins additionally oppose conflicting
opens; identity/hash rechecks detect broken assumptions. **A final hash alone does not eliminate
TOCTOU.** A held handle is not an undocumented `CreateProcess` input. A future launch reopens a
path, must keep this protection alive through relevant installer accesses, independently revalidate
policy/authorization, and use a vetted absolute application path and structured arguments.

No `CreateProcessW`, `Process.Start`, msiexec or installer compatibility test is performed. Potential
sharing incompatibilities with real image loading, msiexec's service, package reopening, repair
sources or custom actions are unproven. No handles are released merely to make a future launch
succeed. This milestone is not independent review of its own code.

## 9. DLL side-loading and remaining surfaces

The protected lease directory is the candidate future working directory; no future installer should
inherit a USB/user-writable current directory. Allowlisting and rejecting unexpected DLLs prevents
arbitrary adjacent files from being copied into staging. That does not constrain every DLL search
path, environment/PATH, vendor temporary extraction directory, registry-directed load, child process,
installer-generated script or downloaded dependency. Trusted bytes can still implement unsafe
behavior. Installer-specific provenance, identity, offline dependency recipes, loader behavior,
privilege requirements and post-install verification remain separate unimplemented execution gates.

SYSTEM/trusted-administrator changes remain outside the model. Handle observations are not a defense
against kernel compromise. Source filesystem support, Windows 10 behavior, real USB/removal,
protected creation under the intended elevated token, and separate-account adversaries are not
certified by fake tests or this machine's three nonprivileged native tests.

## 10. Owned cleanup and failure behavior

The lease records only newly created deployment directories/files and their identities. Root and
ancestors are never owned/deleted. Cleanup closes file/owned-directory pins, retains root/ancestor
guards, and reopens only the recorded exact paths with DELETE access. It rechecks object identity,
security, reparse state and link count, then uses `FileDispositionInfo` on that handle. It does not
enumerate-and-delete arbitrary files, recurse, repair ACLs or remove substituted/unknown resources.

Successful cleanup returns `CleanedUp`, not a ready/available staging decision. Unknown content
makes directory deletion fail nonempty; identity mismatch leaves the substitute
untouched. Cleanup failures return `Indeterminate` diagnostics. Cancellation still cleans recorded
partial copies. If native object creation succeeds but the first identity-bearing open/inspection fails,
the new restrictive object may remain: without a trustworthy identity the provider deliberately
does not guess and delete by name. Such a failure cannot produce a ready lease or execution authority.
No crash-recovery scavenger is added; a process crash may leave protected staging for administrator
investigation. Successful cleanup is resource cleanup, never application rollback.

## 11. Tests and Windows evidence

New test files only:

- `tests/WinForge.Platform.Windows.Tests/WindowsSecureDeploymentStagingProviderTests.cs`
- `tests/WinForge.Modules.Apps.Tests/SecureOfflinePackageStagingServiceTests.cs`
- `tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs`

Deterministic filesystem models test security decisions, source/destination validation, identities,
mutation/replacement, bounded copying, cancellation and exact cleanup. Real temporary signed-package
tests use an ephemeral in-memory key and a fake staging provider to exercise before/after-copy trust
validation. Neither set proves native DACL enforcement or production signer provisioning.

Separate opt-in: `WINFORGE_RUN_STAGING_SECURITY_TESTS=1`. It does not enable installers and is not
the old Windows integration or offline-install switch. Tests needing protected temporary creation
also require an **already elevated** test process. The task does not elevate to run them.

Executed real Windows evidence, using GUID-named isolated user temporary directories and inert `.bin`
files, with no executable launch or production policy/ACL changes:

| Real test | Result / what it proves |
| --- | --- |
| RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames | Passed: repeated volume/file IDs agree; conflicting write/delete/rename attempts return sharing violation 32 while read pins are alive. This proves sharing behavior on the inert file, not admin-only ACL enforcement. |
| RealHardlinkAlias_IsDetectedThroughHandleMetadata | Passed: two aliases have equal volume/file IDs and link count 2; boundary rejects the alias condition. |
| RealUserWritableTemporaryRoot_IsRejectedWithoutRepair | Passed: staging is refused; before/after root security descriptor bytes match; no destination content is created. |
| RealProtectedCreationCopyRevalidationAndOwnedCleanup | NotExecuted/Skip: current process is not elevated; administrative protected creation unavailable. |
| RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories | NotExecuted/Skip: requires an already elevated fixture process. Test disables Administrators/max privileges and probes unpinned objects, to distinguish DACL denial from sharing denial. It does not represent a separate account. |
| RealSymlinkedStagingRoot_IsRejected | NotExecuted/Skip: privileged isolated fixture unavailable. |
| SeparateStandardUserAccountAdversarialFixture_NotProvisioned | Explicit Skip: no independent standard-user account/token fixture; no account or credentials are created/requested. |

Real security category: **7 total, 3 passed, 0 failed, 4 skipped**. No privileged temporary directory
or production staging root was created in this session. To complete acceptance, run the privileged
cases in an explicitly prepared isolated Windows environment and add independently provisioned
standard-user-account attempts. Do not infer their results from the fake filesystem or a successful
administrator-only copy test.

Coverage against the requested adversarial list:

- 1–8: secure modeled flow; writable ancestors/root, owner, inherited write, delete-child, null DACL,
  malformed descriptor handling. Actual protected creation remains unexecuted.
- 9–12: modeled root/source/new-directory reparse and source/staged hardlinks; real link-count evidence.
  Privileged real symlink case remains skipped; no real junction proof is claimed.
- 13–17: traversal/ADS/device names, duplicate/case/file-directory collisions, unexpected entries,
  expected hash mismatch and real signature/manifest rejection in orchestration.
- 18–23: staged mutation, replacement, volume/file IDs, repeated hash checks, untrusted package
  rejection and modeled non-NTFS refusal. Real identity/sharing evidence is scoped above.
- 24–27: conservative ACL rules are exercised; actual protected-object unprivileged write/delete/
  rename/replacement enforcement is **not proven** because the token fixtures were skipped.
- 28–30: before/during-copy cancellation, partial cleanup, owned identity cleanup and preserving
  unknown/substituted objects; real privileged cleanup is unexecuted.
- 31–35: policy ACL/reparse failure diagnostics stop orchestration; unchanged 040 policy checks;
  real no-repair evidence; code contains no elevation/process-launch/security-repair API.
- 36–38: existing package verification, Apps and Printer Management suites retained for final run.

## 12. Build, default totals and repository evidence

Commands actually completed:

```powershell
dotnet restore WinForge.slnx --disable-parallel -m:1 -nr:false
dotnet build WinForge.slnx -m:1
Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_OFFLINE_INSTALL_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
dotnet test WinForge.slnx --no-build -m:1 --logger trx --results-directory TestResults/M040A/verified-default
git diff --check
git status --short
```

Restore succeeded. Final build succeeded with **0 warnings / 0 errors**. The final suite includes
the explicit `CleanedUp` status, OWNER RIGHTS checks and corrected numeric ACL test fixtures.
Focused staging tests passed **45/45**, and orchestration tests passed **13/13**. An earlier
focused run exposed fake-path normalization and SDDL test-fixture mistakes; these were corrected
and are not counted as passing evidence until rerun. No compiler warnings were suppressed.

| Assembly | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| WinForge.App.Tests | 164 | 0 | 0 | 164 |
| WinForge.Core.Tests | 21 | 0 | 0 | 21 |
| WinForge.Modules.Apps.Tests | 166 | 0 | 0 | 166 |
| WinForge.Modules.Printers.Tests | 189 | 0 | 0 | 189 |
| WinForge.Platform.Windows.Tests | 276 | 0 | 51 | 327 |
| **Total** | **816** | **0** | **51** | **867** |

The baseline was 802 total / 758 passed / 44 skipped. Additions are 58 deterministic cases
(45 staging + 13 orchestration) and 7 separately gated Windows/security cases. All 7 are skipped
in the default suite; the separate native run actually passed 3 and skipped 4 as detailed above.

The four existing read-only integration categories were also explicitly rerun, with the old Windows
integration opt-in scoped to that command and removed in `finally`:

```text
Category=ReadOnlyPackageVerification|Category=ReadOnlyAppsInventory|Category=ReadOnlyOfflineInventory|Category=ReadOnlyDeploymentSecurity
```

**4 total / 4 passed / 0 failed / 0 skipped**. No WinGet catalog/network/download or printer mutation
category was enabled. Signature verification still uses only an isolated ephemeral test policy.
The real default signer policy remained absent/blocked.

Regression details from the default suite:

| Existing area | Actual result |
| --- | --- |
| Apps inventory/catalog/offline inventory and WPF | All default cases passed in the assemblies above; original files unchanged. |
| OfflinePackageBuilderServiceTests | 16 passed |
| WindowsOfflinePackageBuilderPlatformTests | 5 passed, 1 live-download skip |
| OfflinePackageVerificationServiceTests | 48 passed |
| WindowsOfflinePackageVerificationPlatformTests | 4 passed, 1 read-only skip (separately passed) |
| WindowsTrustedSignerPolicySecurityTests | 36 passed, 1 read-only skip (separately passed) |
| Printer module | 189 passed; all printer source/test files unchanged |

No actual installation, update, uninstall or installer mutation test was executed. No approval to
install software was inferred from any environment variable. No real installer fixture/VM was used.

Evidence under ignored `TestResults/M040A/`: `verified-default/*.trx`, `staging-verified-final.trx`,
`staging-orchestration.trx`, `windows-security-final.trx`, `read-only-regressions.trx`,
`starting-files.json`, status snapshots and `local-path-audit.json`. Earlier diagnostic TRX runs
are retained and kept separate from final counts.

`git diff --check`: exit 0, no whitespace errors. New untracked files were additionally checked
for trailing whitespace. Final branch/HEAD remain `main` / `38692e6`; no staging or Git-history writes.

SHA-256 comparison against the task's starting snapshot found **zero modifications** to pre-existing
production/test/legacy/publish files, including all 040 gate/trust files and Printer Management.
Only README and ROADMAP changed among existing files. Branding and publish samples remained:

| Preserved file | SHA-256 |
| --- | --- |
| src/WinForge.App/MainWindow.xaml | `EC7C74E4198CF78C0E6FCF22C35617323E13F54C2200CF76BF92B8DF74F4CC35` |
| src/WinForge.App/WinForge.App.csproj | `6DF1A6C5C47C01ACAC1DCE03BFC2F5AE253D63354F0FE4D8F655D5D1CEDD7CB6` |
| src/WinForge.App/Assets/WinForge.ico | `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F` |
| publish/WinForge/WinForge.exe | `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484` |

Final `git status --short` includes earlier uncommitted milestones, not just this task:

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
?? docs/MILESTONE_040A_REPORT.md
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
?? tests/WinForge.Platform.Windows.Tests/WindowsSecureDeploymentStagingProviderTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsTrustedSignerPolicySecurityTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderIntegrationTests.cs
?? tests/WinForge.Platform.Windows.Tests/WindowsWinGetCatalogProviderTests.cs
```

No installer execution, automatic elevation, reboot, production trust/ACL modification or printer
mutation occurred. No commit, merge, rebase, tag, push, reset, clean, stash or `.git` modification.

Acceptance remains **Partial**, regardless of unit test totals. Deployment execution remains
**disabled**; 040's authorization gate is preserved. Milestone 041 is not implemented.
