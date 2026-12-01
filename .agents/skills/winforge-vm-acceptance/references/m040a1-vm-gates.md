# Milestone 040A.1 VM Acceptance Gates Reference

Authoritative source documents: `docs/MILESTONE_040A1_REPORT.md`, `docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md`, and `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md`.

## Current Suite Scope (10 `Category=StagingSecurity` Cases)
1. `RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames`
2. `RealHardlinkAlias_IsDetectedThroughHandleMetadata`
3. `RealUserWritableTemporaryRoot_IsRejectedWithoutRepair`
4. `RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose` *(added 2026-11-13)*
5. `RealProtectedCreationCopyRevalidationAndOwnedCleanup`
6. `RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories`
7. `RealSymlinkedStagingRoot_IsRejected`
8. `SeparateStandardUserAccountAdversarialFixture_NotProvisioned`
9. `IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect`
10. `IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights`

## Required Guest Contexts
- **Elevated administrator** (`ElevationType=2`, High integrity `>= 12288`, genuine linked token).
- **Ordinary filtered administrator** (same SID, `ElevationType=3`, Medium `8192`, `S-1-5-32-544` deny-only).
- **Independent standard user** (distinct SID, non-elevated, Medium `8192`, zero `S-1-5-32-544` entries, live shell PID/SID verified via `Win32_Process.GetOwnerSid`).

## Acceptance Pass Gate (All Required)
- **10/10 Passed, 0 Failed, 0 Skipped** in a fresh results directory, with exact source SHA-256 manifest match.
- All 6 directory-guard control configurations pass (`FILE_LIST_DIRECTORY | READ_CONTROL | FILE_READ_ATTRIBUTES` share `3` returns Win32 error `32` for both direct parent `DELETE` open and `MoveFileExW`).
- All **84 ACL target matrix rows** (28 + 28 + 14 + 14 across cases 05/07/08/09) record: passing same-token writable positive control -> real native attempt -> Win32 error `5` -> `Actual=AdversarialAccessTestsPassed` -> identical before/after SHA-256, length, volume/file ID, links, owner, DACL, inheritance, and parent state.
- Errors `2`/`3`/`32`/`1314` in the ACL matrix are `NotExecuted` for ACL proof, never credited as denial.
- Any unauthorized mutation, side effect, or unexpected state change is `SecurityBoundaryBlocked`.
- Owned cleanup reports `CleanedUp` (`1`) or documented post-explicit-dispose `StagingLeaseClosed`, with `ProtectedRootRemoved=true` and `SourceRootRemoved=true` and zero unexpected residual objects.
- Raw TRX + JSONL evidence + source hashes exported outside the VM before checkpoint rollback.
