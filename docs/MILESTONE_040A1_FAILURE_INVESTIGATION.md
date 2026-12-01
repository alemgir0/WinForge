# Milestone 040A.1 — directory guard failure investigation

2026-11-13. **Investigation and local fix verified; real-VM acceptance pending. Milestone incomplete.
Deployment execution remains Disabled.** This is an addendum to the historical 040A.1 report/evidence,
which have not been rewritten as new acceptance results.

## Finding and evidence boundary

The supplied VM result was `MoveFileExW(directory, alternate, 0)` failing with Win32 5 while the staging
lease remained active. The first three staging cases passed and fixture cleanup succeeded, according
to the operator's report. Raw VM TRX/token/ACL output was not available in this investigation. Those
reported observations are not represented as newly executed VM acceptance.

There is a **runtime directory-guard defect**, rather than a reason to accept error 5 as error 32.
`WindowsSecureStagingFileSystem.Open(directory: true)` requested `READ_CONTROL | FILE_READ_ATTRIBUTES`
(`0x20080`) with read/write sharing (`3`) and no delete sharing. Metadata-only access did not establish
the intended delete-sharing reservation on the tested Windows/NTFS configuration. An unpinned child
directory could be renamed while that handle was held. With a file inside it pinned for reading, the
same parent rename failed with **5**, although an explicit `DELETE` open of the parent still succeeded.
The child's open handle masked the missing parent guard.

That is a locally reproduced explanation of the supplied VM symptom, not a claim to have inspected
the original VM's internal failing kernel operation. The new controlled VM case must confirm it there.
In particular, error 5 from this high-level directory move does **not** alone prove a DACL denial.

## Handle trace and minimal fix

Relevant production locations:

- `src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs`: `Open` (line 24),
  `CreateDirectory` (line 34), `CreateFile` (line 45), `DeleteOwned` (line 60), `NativeObject.Dispose` (line 141).
- `src/WinForge.Platform.Windows/Apps/WindowsSecureDeploymentStagingProvider.cs`: ancestor guards
  (lines 43–47), source guards (52–58), owned directories (61–73), copy/write-to-read transition
  (84–108), `Lease.AddGuard` (256), `RevalidateCoreAsync` (306), `CleanupCoreAsync` (338).

| Handle | Access | Sharing / lifetime |
| --- | --- | --- |
| Directory guard, before fix | `READ_CONTROL | FILE_READ_ATTRIBUTES` = `0x20080` | Read/write = `3`; metadata-only reservation was ineffective |
| Directory guard, fixed | Adds **`FILE_LIST_DIRECTORY`** = `0x20081` | Still `3`, excludes delete; retains the directory's share-access reservation |
| Source/staged file read pin | `GENERIC_READ | READ_CONTROL` = `0x80020000` | Read only = `1`; excludes writes and delete/rename |
| New staged file writer | `GENERIC_READ | GENERIC_WRITE | READ_CONTROL` = `0xC0020000`, `CREATE_NEW` | No sharing = `0`; copy, flush, close, then reopen as read pin |
| Owned cleanup handle | `DELETE | READ_CONTROL | FILE_READ_ATTRIBUTES` = `0x30080` | Read/write = `3`, after owned pins/guards close; inspect exact identity/security, set disposition on that handle |

Normal native opens use `OPEN_EXISTING`, `FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT`
(`0x02200000`). Creation supplies the existing restrictive descriptor at creation, not by later repair.
The source writer/read-pin transition remains protected by that DACL. SafeFileHandle owns the native
handle; file objects also use FileStream, whose disposal releases its handle. Wrap/validation failure
paths dispose handles; lease failure invokes cleanup. Source guards/input handles end at their scoped
disposal. Staging ancestor/root guards, owned deployment/subdirectory guards and staged file pins stay
in the lease until cleanup. Revalidation inspects held objects, reopens their paths, checks identities,
security, length/hash and the expected tree. Cleanup serializes with revalidation, closes file pins and
owned directory guards first, removes only recorded objects in reverse order, then releases ancestor
guards. Closed-lease cleanup returns `ValidationFailed/StagingLeaseClosed`; it does not delete twice.

The production change adds only a read right and its explanation. Sharing flags, creation descriptors,
security validation, deletion logic, authorization and execution code are unchanged. If a source or
ancestor does not grant directory-list permission, the stronger open now fails closed; no ACL is repaired.

## ACL versus sharing semantics

Windows requires deletion rights on the object or delete-child rights in its parent for rename/delete;
destination access, existing destination state and directory/child constraints also matter. A successful
administrator open does not prove that a standard-user token has these rights. The protected descriptor
continues to allow SYSTEM/Administrators full access, set Administrators as owner and restrict OWNER
RIGHTS to READ_CONTROL; no actor write ACE is added to protected staging or production paths.

Share compatibility is a separate check. `FILE_SHARE_DELETE` admits subsequent delete access, including
rename. Omitting it on a participating handle blocks that access. Requesting only metadata is not
equivalent to requesting directory data/list access. Microsoft's [CreateFileW documentation](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)
describes access/share compatibility, metadata access and handle lifetime; [IoCheckLinkShareAccess](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-iochecklinkshareaccess)
distinguishes read/write/delete requests from other requests in its force-check flag. Rights are listed
in [File Access Rights Constants](https://learn.microsoft.com/en-us/windows/win32/fileio/file-access-rights-constants).
[MoveFileExW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-movefileexw)
documents rename permissions; it does not promise that every blocked directory move returns 32.
The attribution of the observed 5 to the pinned child is an inference supported by the controlled
before/during/after experiment, rather than a documented universal mapping of 5 to that condition.

## Controlled tests and what they prove

New VM-only test: `RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose`, in
`tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs` (line 99).
It uses fresh writable fixture children under the validated lab scratch directory. It never changes an
existing ACL. For each of three handle modes, it tests with and without a pinned inert child file:

| Held handle | Child pinned? | Direct parent DELETE open | Parent MoveFileExW |
| --- | --- | --- | --- |
| Old metadata-only access, share `3` | No | Succeeds | Succeeds: regression control exposes absent protection |
| Old metadata-only access, share `3` | Yes | Succeeds | Fails with 5: diagnostic control, **not** ACL/sharing acceptance |
| Actual fixed production `fs.Open`, share `3` | No / Yes | Fails with **32** | Fails with **32** |
| List access with delete sharing, share `7` | No | Succeeds | Succeeds: delete-sharing positive control |
| List access with delete sharing, share `7` | Yes | Succeeds | Fails with 5: child independently obstructs move |

Before and after each intentionally held handle, both DELETE open and same-parent rename/rename-back
must succeed under the same token/ACLs. No destination exists initially. These controls establish API,
path and access prerequisites and show that closing the handle removes the sharing barrier. The direct
DELETE open has share `7`, requests no write/disposition, closes immediately and cannot introduce its
own conflicting share mode. It isolates parent sharing from the higher-level directory move.

The existing `RealProtectedCreationCopyRevalidationAndOwnedCleanup` (now line 181) retains its strict
32 expectation and also requires a direct parent DELETE open to fail with 32. After each attempt it
asserts equal file identity, hash, length, link count, owner, DACL/protection and attributes; equal parent
identity, links, attributes, delete-pending state and owner/DACL; and no alternate destination.
It revalidates the lease after the attacks, asserts `CleanedUp` and checks staged file/directory absence.
Descriptor/inherited-child assertions remain. A snapshot validates observed creation security; it is
not a proof of every instant of object lifetime. The control test logs matching before/after state;
cleanup tracks known identities at original/renamed locations before assertions and deletes by exact
handle identity without recursive deletion. Disposal errors fail the test.

Unprivileged DACL evidence remains the separate existing matrix: genuine linked/independent tokens,
successful same-token writable controls, **5** on protected objects and identically protected **unpinned**
peers, unchanged state. A 32 there cannot be credited as ACL evidence. Neither elevated sharing tests
nor default unit tests prove standard-user isolation. The new `OpenDeleteParent` helper is not silently
added to or substituted for that ACL matrix.

## Development-PC verification

Environment: Windows `10.0.26200`, local NTFS, SDK `10.0.303`, non-elevated development context.
No VM assertions/security-test opt-ins were set; no lab bootstrap, ACL modifications, installers,
printer mutations or deployment authorization were performed.

- Native characterization used new inert writable directories only below repository
  `TestResults/M040A1-investigation`. Old metadata-only and list-access results match the table above
  (the initial native characterization covered five configurations; the six-case VM test is not run here).
- A second asserted probe called **the rebuilt production `WindowsSecureStagingFileSystem.Open`**
  through reflection, with/without a child pin. DELETE open and rename succeeded before/after, both
  failed with 32 while held. File and directory identity/security/attributes and file SHA-256 remained
  equal; exact-identity handle cleanup succeeded. The platform snapshot reads owner and DACL, not the
  primary group or privileged SACL/mandatory-label information; equality claims are limited to those
  observed fields. These are local sharing observations, not VM/DACL acceptance.
- `dotnet restore WinForge.slnx --disable-parallel -m:1`: succeeded, zero warnings/errors. The first
  default parallel solution restore exited 1 with no diagnostic error; serialized restore succeeded.
- `dotnet build WinForge.slnx --no-restore -m:1`: succeeded, **0 warnings, 0 errors**.
- Focused staging/harness tests: **85 passed, 0 failed**, recorded in `focused.trx`.
- `dotnet test WinForge.slnx --no-build -m:1`: **856 passed, 0 failed, 54 skipped, 910 total**.
  Per-project passed counts: App 164, Core 21, Apps module 166, Printers module 189, Windows platform
  316 (+54 skipped). All ten security-category tests skipped, as required on this PC. The explicitly
  named solution TRX was overwritten by successive projects; its final file contains platform results
  only. Counts above come from the test runner summaries; the focused TRX is retained separately.
- Local scripts/log: `TestResults/M040A1-investigation/{probe.ps1,production-probe.ps1,sharing-probe.log}`.
  They are ignored diagnostic artifacts, not additions to the acceptance harness or VM overlay.

## Exact changed files and VM transfer

Only these repository source/document files changed in this investigation; existing pending work was
preserved and no commit/tag/push was made:

1. `src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs`
2. `tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityTestNative.cs`
3. `tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs`
4. `docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md` (addendum only)
5. `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md` (this report)

Transfer these with their relative paths into the guest-local copy of the **same pending working-tree
baseline**. A clone of committed HEAD alone is insufficient: staging, app modules and harness files
are already untracked/pending in this development repository. Review any guest edits before replacing
these files. Do not transfer `bin`, `obj`, credentials or an old test DLL. A source overlay ZIP and SHA-256
manifest are provided under `TestResults/M040A1-investigation`; compare extracted file hashes against
the manifest. This overlay contains the five files above, not a standalone repository.

In the disposable VM, use the existing manual guide for checkpoint, protected lab, genuine linked
token and independent standard-user PID/SID prerequisites. Build with opt-ins absent:

```powershell
dotnet restore tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --disable-parallel -m:1
dotnet build tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-restore -m:1
```

Stop on any nonzero exit or compiler warning. After the existing manual guide's VM-only setup/opt-in
and token checks, run the new control, the originally failing test, then all ten security cases:

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName~RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose' --logger 'trx;LogFileName=sharing-control.trx' --logger 'console;verbosity=detailed' --results-directory TestResults/M040A1-vm-rerun
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName~RealProtectedCreationCopyRevalidationAndOwnedCleanup' --logger 'trx;LogFileName=protected-rerun.trx' --logger 'console;verbosity=detailed' --results-directory TestResults/M040A1-vm-rerun
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'Category=StagingSecurity' --logger 'trx;LogFileName=all-security.trx' --logger 'console;verbosity=detailed' --results-directory TestResults/M040A1-vm-rerun
```

Inspect each exit code immediately and stop on failure. Require **1/1**, **1/1**, then **10/10** passed
with zero skips, all six control configurations, correct native errors/token contexts, unchanged state
and successful owned cleanup. The lease may log `StagingLeaseClosed` on its later fixture disposal
after the explicitly asserted successful cleanup; that second call performs no mutation. Missing token
prerequisites/skips are incomplete evidence. Preserve the raw TRX/JSON logs and source hashes outside
the guest before reverting the checkpoint. Update acceptance evidence only from those actual results.

## Remaining risks / acceptance gate

The VM rerun has not occurred in this session. Local controlled behavior cannot establish protected
creation, same-user UAC or independent-account ACL isolation in that environment. The additional list
right may reject previously inspectable ancestors/source directories, safely. Error precedence may
vary with filesystem filters or Windows versions; an unexpected result needs investigation, never
reclassification to pass. Guards do not prevent metadata/security mutation by trusted administrators;
security revalidation and the trust model still apply. No launch-boundary, CreateProcess/msiexec path
reopening, dependency/DLL search or environment problem is solved here. Deployment remains disabled
and **040A.1 must not be marked complete until valid real-VM acceptance evidence passes**.
