# Milestone 040A.1 — Real Windows security acceptance support

Date: 2026-11-06. Branch `main`, HEAD `38692e6`.
**SecurityBoundaryPartial. Deployment execution: Disabled.**

The missing adversarial evidence was not obtained on this development computer. The harness is
implemented for an independently provisioned disposable VM; no such VM, protected fixture or distinct
standard-user process was supplied. No privileged adversarial test or fixture bootstrap was launched.
Passing compilation/decision tests does not change acceptance to Proven. 040B and 041 are not implemented.

## 1. Previous four skipped tests

Exact historical test names are retained, including two names that now describe the old limitation:

| Test in WindowsSecureStagingSecurityIntegrationTests | Why 040A skipped | Elevation | Separate user | Harness finding and new prerequisite |
| --- | --- | --- | --- | --- |
| RealProtectedCreationCopyRevalidationAndOwnedCleanup | Test process was not elevated | Required | No | Body existed. Now requires disposable VM assertion, protected lab/marker/scratch and already elevated high-integrity runner. |
| RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories | No elevated fixture process | Required | Same account, distinct token | Old body manufactured a restricted token; it was not a genuine UAC linked-token test. Now obtains and validates the real linked limited token, with no synthetic fallback. |
| RealSymlinkedStagingRoot_IsRejected | No elevated fixture process | Required | No | Body existed. Now restricted to disposable VM with safe isolated paths; real symbolic-link creation capability must also be available. |
| SeparateStandardUserAccountAdversarialFixture_NotProvisioned | Empty body with unconditional Skip; no account/token fixture | Required for fixture creation | Required | The harness was incomplete. The body now acquires an existing independent account's process token, verifies it and runs actual native access attempts. It skips if prerequisites are absent. |

040A did not require a disposable-VM assertion for filesystem tests. 040A.1 now applies that restriction
to **all nine** security-category cases, including the three formerly passing nonprivileged native cases.
Those historical passes are not carried forward as current VM acceptance evidence. No test was removed
or weakened to reduce skips. Once the specified VM/accounts/token permissions exist, the suite can run
unattended; preparation is deliberately manual and never creates an account or obtains a password.

## 2. Exact files changed

No production source, project, solution, package, printer or application UI changes.

Modified existing test:

- `tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs`

New test/support files:

- `tests/WinForge.Platform.Windows.Tests/StagingSecurityHarnessDecisionTests.cs`
- `tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityVmEnvironment.cs`
- `tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityTestNative.cs`
- `tests/WinForge.Platform.Windows.Tests/Security/StagingAccessEvidence.cs`
- `tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1`

Documentation: this report and `docs/MILESTONE_040A1_SECURITY_EVIDENCE.json` added; README and ROADMAP
minimally updated. Existing 035–040A reports and production authorization/staging/trust code are preserved.

## 3. Isolation and reproducibility contract

Required environment inputs:

| Input | Required meaning |
| --- | --- |
| WINFORGE_RUN_STAGING_SECURITY_TESTS=1 | Explicit request for this filesystem security suite only |
| WINFORGE_DISPOSABLE_TEST_VM=1 | Operator asserts this is an independently provisioned disposable Windows 10/11 VM |
| WINFORGE_STAGING_VM_FIXTURE_ROOT | Exact `<drive>:\WinForgeSecurityLab`, a dedicated direct child on an existing local fixed NTFS volume |
| WINFORGE_STAGING_STANDARD_USER_PID | A still-running process owned by the independently provisioned standard account |
| WINFORGE_STAGING_STANDARD_USER_SID | Expected SID of that distinct non-administrator account |

An environment string and marker are **operator assertions, not cryptographic VM attestation**. They
cannot prove hypervisor identity, VM disposability or that an operator has told the truth. Actual
environment provisioning/snapshot ownership remains the VM operator's responsibility. The agent does
not infer permission from elevation or the opt-in switch alone and did not set the VM assertion here.

The discovery guard checks prerequisites without creating anything. It validates the volume/root,
owner, protected DACL, reparse state, non-null ACLs, ancestor replacement rights, protected marker and
protected scratch parent. The marker is bounded to 4096 bytes, schema version 1, exactly four unique
fields and a nonempty fixture GUID. Missing/unsafe paths or unavailable tokens cause a specific Skip.
Execution rechecks and holds root/ancestor/marker/scratch handles before fixture mutation. If state
changes after discovery, setup fails closed; no changed-environment result is credited as access proof.
This xUnit v2 repository does not support xUnit v3 runtime dynamic-skip infrastructure.

Protected lab, scratch, test roots and staged objects use the existing code-owned creation descriptor:

```text
O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)
```

The bootstrap uses exclusive native directory creation and CREATE_NEW for its marker; it does not
create permissively and then repair an ACL. An existing lab root is refused. It never provisions a
volume, changes a volume-root ACL, touches ProgramData trust or reuses a production staging root.
Ordinary test source and payload resources are GUID-scoped below the validated lab. Only individual
positive-control children receive actor access. Their control parent permits child operations but
denies actor mutation of the parent's attributes, DACL, owner and location.

### Manual disposable-VM runbook (not executed in this session)

1. Use a fresh disposable Windows 10/11 VM snapshot with an existing NTFS volume, an administrator
   account and a **different already provisioned standard account**. Keep production applications,
   signer policies, printers and personal data out of the fixture. Copy/build the repository in the VM.
2. Manually open an elevated VM console. Do not run these commands on the development PC. The bootstrap
   requires PowerShell 7, both explicit assertions and an additional manual switch:

   ```powershell
   $env:WINFORGE_RUN_STAGING_SECURITY_TESTS = '1'
   $env:WINFORGE_DISPOSABLE_TEST_VM = '1'
   $env:WINFORGE_STAGING_VM_FIXTURE_ROOT = 'C:\WinForgeSecurityLab'
   pwsh -File tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1 `
       -FixtureRoot $env:WINFORGE_STAGING_VM_FIXTURE_ROOT -DisposableVmConfirmed
   ```

   This creates only a fresh lab root, protected scratch child and marker with the creation descriptor.
   It refuses pre-existing paths, unsafe ancestry and unsupported filesystems. A partial setup failure
   leaves protected resources for VM-operator inspection; no recursive repair/cleanup is attempted.
3. In the VM's existing standard-user session, manually keep an inert PowerShell process alive. Obtain
   only its PID and SID (no username or password is needed by the harness):

   ```powershell
   $PID
   ([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value
   ```

   Keep that session/process running; switching users is different from signing out. In the elevated
   VM console set the two process/SID environment inputs to those observed values. Do not use the
   elevated runner's PID, an elevated second account, a filtered administrator or a fabricated SID.
   The current elevated runner must already be permitted to query/duplicate the selected process
   token. If Windows denies this, the case skips. The harness does not enable SeDebugPrivilege or
   alter another process/token DACL to make the prerequisite pass.
4. Run the existing xUnit project, not a new test framework:

   ```powershell
   try {
       dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj `
           --no-build -m:1 --filter 'Category=StagingSecurity' `
           --logger 'trx;LogFileName=vm-security.trx' --results-directory TestResults/M040A1/vm
   } finally {
       Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
       Remove-Item Env:WINFORGE_DISPOSABLE_TEST_VM -ErrorAction SilentlyContinue
       Remove-Item Env:WINFORGE_STAGING_VM_FIXTURE_ROOT -ErrorAction SilentlyContinue
       Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_PID -ErrorAction SilentlyContinue
       Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_SID -ErrorAction SilentlyContinue
   }
   ```

5. Preserve TRX/JSON output and inspect every positive control, operation result, token classification,
   before/after state and cleanup outcome. Missing controls or wrong denial causes are not successful
   adversarial evidence. Revert the disposable VM snapshot afterward. The suite never launches an
   installer, creates an account, requests/stores credentials or elevates a process.

The two token acquisition methods are distinct. Independent-user cases duplicate an actual process
token whose SID matches the externally supplied expected account and differs from the runner. The
actor must have no Administrators SID (including deny-only), must be non-elevated, medium integrity
and not AppContainer. UAC cases use TOKEN_LINKED_TOKEN from the current full elevated token and require
the same user SID, Limited elevation type, medium integrity and deny-only Administrators membership.
CreateRestrictedToken is no longer used. There is no fallback between these identities.

File accesses occur under WindowsIdentity.RunImpersonated with a SecurityImpersonation-level token
copied from those genuine Windows sources. Inside each attempt, current SID, elevation, integrity,
token type and impersonation level are rechecked. This is a Windows kernel access check under the
selected real identity, not an administrator-only call whose result is guessed from ACL display.
No separate-account process is automatically launched.

## 4. Access attempts and evidence semantics

The matrix executes against the actual pinned staged payload and an identically protected **unpinned
peer**. The latter distinguishes ACL/ownership protection from read-pin sharing restrictions. Policy
cases run the same matrix on an unpinned isolated signer-policy file. Each operation first succeeds
against deliberately writable fresh controls under the **same actor token**:

| Action | Native operation / relevant barrier |
| --- | --- |
| Open for write | CreateFileW with write access |
| Overwrite | Existing-file write open and WriteFile |
| Append | FILE_APPEND_DATA and WriteFile |
| Truncate | TRUNCATE_EXISTING |
| Delete / rename | DeleteFileW / MoveFileExW |
| Replace | MoveFileExW(REPLACE_EXISTING), with a writable incoming control file |
| Delete / rename parent | RemoveDirectoryW / MoveFileExW on the real parent |
| Create child | CREATE_NEW in the protected directory |
| Change DACL / owner | WRITE_DAC / WRITE_OWNER open and handle-based SetSecurityInfo |
| Junction redirection | Exclusive directory creation, reparse-aware handle and FSCTL_SET_REPARSE_POINT with mount-point data |
| External hardlink alias | CreateHardLinkW with alias in the writable control directory and protected target |

An operation denied at the first required API records that exact step. No fabricated access-denied
result is substituted for an unattempted call. Successful intermediate directory creation or obtaining
forbidden security-write access is a boundary failure even if a later API fails. Security descriptors
used for attack attempts are non-null and apply only to new inert fixture objects; actual file
security writes use SetSecurityInfo on a reparse-aware handle rather than following an attacker path.

Credit requires a successful corresponding positive control, actual native attempt, Win32 error 5,
and unchanged bytes, volume/file ID, link count, owner, DACL, inheritance state and directory identity.
Errors 2/3 (path), 32 (sharing), 1314 (privilege) or another unrelated failure are NotExecuted for
**ACL proof**, not access-denied evidence. Sharing is tested separately as sharing. Unknown state
changes, unauthorized success or crossed write/security barriers emit SecurityBoundaryBlocked and fail.
A failed positive control fails the scenario as setup/coverage failure; it is not a vulnerability finding.

JSON in xUnit output/TRX records test name, scope, Windows build, filesystem, real user SID, relevant
group SIDs/flags, elevation/elevation type, integrity RID, token type/impersonation level, owner SID,
DACL/ACE structure, inheritance, ancestor permissions, action, expected/actual result, native step/error,
before/after hashes and identities. No usernames, passwords, authentication-token contents or process
command lines are logged. The checked-in evidence summary omits the development runner's personal SID;
the explicit read-only observation is preserved under ignored local TestResults instead.

## 5. Owner Rights, parents, signer policy and cleanup

OWNER RIGHTS grants only READ_CONTROL, suppressing implicit ownership-derived WRITE_DAC; mutations
remain restricted to enabled administrative/SYSTEM principals in the production descriptor. The new
genuine linked-token matrix must empirically confirm this; the development runner's displayed groups
or synthetic contexts are not that proof. Production validators and descriptors were not modified.

Parent checks cover file DELETE, parent FILE_DELETE_CHILD, rename/replacement, WRITE_DAC/WRITE_OWNER,
inherited grants and reparse rights. Matrix metadata handles on unpinned parents are closed before
access attempts. A separate elevated sharing check verifies a held directory rejects rename with
sharing violation 32, and the lease still verifies identical file identity/hash afterward. Creation
tests inspect the descriptor on the first opened object and a separate inherited-child probe. The
claim of an atomic creation descriptor rests on the documented Windows creation API contract and
inspection; a snapshot is not presented as temporal sampling proof of every instant.

Two new policy cases use RSA.Create(2048) only to create an ephemeral public SPKI/key ID in a new
isolated test-only policy. The same WindowsTrustedSignerPolicyProvider and policy security inspector
must accept it before and after attacks. Append/write/replace/rename/DACL/owner/junction/parent
attempts must leave its full bytes and trusted-key list unchanged. Neither the real ProgramData policy
nor Windows certificate stores are touched; no production private key is loaded or exported.

Owned test resources are recorded by native volume/file identity. Cleanup opens exact recorded paths
without following the final reparse object, checks that the ID belongs to an object the test actually
created, and deletes by handle. Known renamed/linked outputs are tracked; arbitrary observed filenames
are not adopted. Unknown IDs/content or nonempty directories are left for VM investigation. There is
no recursive traversal deletion. Initialization cleanup and lease/root cleanup emit separate results.
The protected lab/marker/scratch setup is not owned by individual tests and is never removed by them.

## 6. Actual execution in this session

No disposable VM environment assertion, fixture root or independent-user PID/SID was configured.
The native read-only runner observation reports Windows **10.0.26200.0**, non-elevated token,
Limited elevation type **3**, integrity RID **8192 (Medium)**, primary token type **1** and zero
adversarial operations. Its SID/group flags are in ignored `TestResults/M040A1/runner-context.json`.
That is the development runner, not an independent standard-user attack context or VM attestation.

| Evidence class | Actual state |
| --- | --- |
| UnitTestsPassed | Prerequisite/token-classification/evidence decisions exercised with synthetic values; not ACL enforcement proof |
| WindowsIntegrationPassed | One read-only token observation; existing read-only integration results reported below |
| AdversarialAccessTestsPassed | **None executed** |
| NotExecuted | All 9 VM security cases skipped by prerequisites; no bootstrap or access attack attempted |
| SecurityBoundaryProven | **False** |
| SecurityBoundaryPartial | **True: critical real VM/token/access evidence absent** |
| SecurityBoundaryBlocked | No new vulnerability observed in an executed access test; no such test ran, so absence of a finding is not proof |
| Deployment execution | **Disabled**, regardless of future staging acceptance; separate 040B review still required |

New native access/fixture support has been compiled and reviewed against documentation, but its
privileged paths are **not Windows-acceptance-tested** here. Expected results are not actual results.
In the machine-readable summary, skipped operations have OperationReached=false, Win32Error=null,
and before/after states=null; no denied access or successful cleanup is invented for them.

## 7. Remaining launch boundary and proposed 040B review

No launch mechanism was implemented or exercised. Retaining a verified handle does not force
CreateProcessW or msiexec to use that file object. Future launch reopens paths and may use service-side
package reads, custom actions, repair sources or temporary extraction files. The trust-policy checks
are still snapshots, not a policy lease across launch. Protected bytes/IDs and repeat hashing are
necessary but do not alone eliminate all process-creation races.

040B should review a narrow launch handoff that retains ancestor/file protection through relevant
opens, revalidates exact identity/hash and independently provisioned trust for each action, uses a
vetted absolute executable and protected working directory, and defines a minimal controlled inherited
environment. No handle should be released merely to make an installer run without a replacement
argument. DLL search paths, PATH/current directory, registry-directed loading, vendor extraction,
child processes and external dependencies require per-recipe review. Staging ACL evidence cannot
prove all DLL side-loading vectors absent. This is a proposal only; 040B and 041 remain unimplemented.

Primary references used for the new test interop:

- [OpenProcessToken](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-openprocesstoken),
  [DuplicateTokenEx](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-duplicatetokenex),
  [GetTokenInformation](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-gettokeninformation),
  [TOKEN_LINKED_TOKEN](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-token_linked_token),
  [elevation types](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ne-winnt-token_elevation_type),
  [mandatory integrity label](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-token_mandatory_label).
- [Impersonation levels](https://learn.microsoft.com/en-us/windows/win32/secauthz/impersonation-levels),
  [SetSecurityInfo](https://learn.microsoft.com/en-us/windows/win32/api/aclapi/nf-aclapi-setsecurityinfo),
  [FSCTL_SET_REPARSE_POINT](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/fsctl-set-reparse-point),
  [REPARSE_DATA_BUFFER](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_reparse_data_buffer).

## 8. Final validation and preservation

Commands actually run:

```powershell
dotnet restore WinForge.slnx --disable-parallel -m:1 -nr:false
dotnet build WinForge.slnx -m:1
Remove-Item Env:WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_OFFLINE_INSTALL_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
dotnet test WinForge.slnx --no-build -m:1 --logger trx --results-directory TestResults/M040A1/final-default
git diff --check
git status --short
```

Restore succeeded. Final solution build succeeded, **0 warnings / 0 errors**. Focused harness run:
**40 passed**, comprising **39 synthetic prerequisite/evidence decisions and one real read-only
current-token observation**. The bootstrap PowerShell file passed AST parsing; it was not executed.

| Assembly | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| WinForge.App.Tests | 164 | 0 | 0 | 164 |
| WinForge.Core.Tests | 21 | 0 | 0 | 21 |
| WinForge.Modules.Apps.Tests | 166 | 0 | 0 | 166 |
| WinForge.Modules.Printers.Tests | 189 | 0 | 0 | 189 |
| WinForge.Platform.Windows.Tests | 316 | 0 | 53 | 369 |
| **Total** | **856** | **0** | **53** | **909** |

The previous 867/816/51 baseline was confirmed by source/test inventory. This milestone adds 40
safe harness checks and two VM-only policy cases: +42 total, +40 passed, +2 skipped. The formerly
empty independent-account case remains in the count and is now implemented, not silently removed.
The 53 default skips comprise 44 existing integration/download opt-ins plus the 9 VM security cases.

Separate existing read-only categories were explicitly rerun with the old Windows integration opt-in
scoped to the command and removed in `finally`; the staging/adversarial switch remained unset:

```text
Category=ReadOnlyPackageVerification|Category=ReadOnlyAppsInventory|Category=ReadOnlyOfflineInventory|Category=ReadOnlyDeploymentSecurity
```

Result: **4 total / 4 passed / 0 failed / 0 skipped**. No WinGet online/catalog/download test or printer
mutation category was enabled. No new privileged adversarial case was invoked with opt-in enabled.

Existing Apps inventory/catalog/offline inventory, Package Builder, Package Verification, Secure
Staging and all 189 printer-module tests passed their default cases. Production source and existing
test files other than the explicitly listed security fixture are byte-for-byte unchanged. No
regression fix or unrelated cleanup was mixed into this milestone.

Machine-readable evidence is in [MILESTONE_040A1_SECURITY_EVIDENCE.json](MILESTONE_040A1_SECURITY_EVIDENCE.json).
Ignored local evidence includes `TestResults/M040A1/final-default/*.trx`, `harness-verified.trx`,
`read-only-regressions.trx`, `runner-context.json`, `vm-case-results.json`, starting hashes and status
snapshots. Historical/earlier runs remain separate from the final counts.

All 9 VM cases currently report Skip / NotExecuted:

- RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames
- RealHardlinkAlias_IsDetectedThroughHandleMetadata
- RealUserWritableTemporaryRoot_IsRejectedWithoutRepair
- RealProtectedCreationCopyRevalidationAndOwnedCleanup
- RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories
- RealSymlinkedStagingRoot_IsRejected
- SeparateStandardUserAccountAdversarialFixture_NotProvisioned
- IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect
- IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights

Discovery's first unmet prerequisite is the deliberately unset staging opt-in. Independently
confirmed missing conditions are the disposable-VM assertion, configured protected lab and
independent PID/SID; the observed runner also lacks elevation. No attempt was made to set those
assertions merely to reduce the skip count. The JSON summary preserves exact test names, discovery
reasons and absent operation/identity/hash/error fields. Full security acceptance is still **Partial**.

`git diff --check`: exit 0, no whitespace errors. Newly added untracked code/docs were separately
checked for trailing whitespace. Branch/HEAD remain `main` / `38692e6`. Starting-snapshot SHA-256
comparison found only the intended existing-file changes: the security integration test, README and
ROADMAP. All production files, previous milestone reports, printer files, branding and complete
publish output remain unchanged. Representative preserved hashes:

| File | SHA-256 |
| --- | --- |
| src/WinForge.App/MainWindow.xaml | `EC7C74E4198CF78C0E6FCF22C35617323E13F54C2200CF76BF92B8DF74F4CC35` |
| src/WinForge.App/WinForge.App.csproj | `6DF1A6C5C47C01ACAC1DCE03BFC2F5AE253D63354F0FE4D8F655D5D1CEDD7CB6` |
| src/WinForge.App/Assets/WinForge.ico | `DDE336C3DD018290B642E341AA6E208DDE0506AC8DCA64F81E8A7EDF6A9B797F` |
| publish/WinForge/WinForge.exe | `8FA98C26379A2CBE637925E97366E31B7F5D9A0ADEC94D2CD8D026B603550484` |

Final `git status --short` includes earlier uncommitted work, not just this milestone:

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
?? docs/MILESTONE_040A1_REPORT.md
?? docs/MILESTONE_040A1_SECURITY_EVIDENCE.json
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
?? tests/WinForge.Platform.Windows.Tests/Security/
?? tests/WinForge.Platform.Windows.Tests/StagingSecurityHarnessDecisionTests.cs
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

No actual installer, automatic elevation/reboot, account creation, credential handling, printer
mutation, production trust change, commit, merge, rebase, tag, push, reset, clean or stash occurred.
Deployment authorization remains disabled even if a later VM run proves staging. 040B/041 were not implemented.
