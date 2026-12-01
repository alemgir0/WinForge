# Windows Native Security Boundaries Reference

Verify every structure layout, flag constant, privilege prerequisite, and Win32 error semantic via Microsoft Learn MCP (`microsoft_docs_search` / `microsoft_docs_fetch`) before modifying native security interop.

## 1. Access Tokens & UAC

- **Genuine UAC Linked Token**: Obtain from an already elevated full token (`TokenElevationTypeFull = 2`) via `GetTokenInformation(..., TokenLinkedToken, ...)`. Validate same user SID, `TokenElevationTypeLimited = 3`, Medium integrity (`RID 8192`), not AppContainer, and `S-1-5-32-544` (Administrators) present as `SE_GROUP_USE_FOR_DENY_ONLY` and NOT enabled.
- **Independent Standard User Token**: Duplicate from a live process owned by a distinct non-admin SID via `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `OpenProcessToken(TOKEN_QUERY | TOKEN_DUPLICATE)` + `DuplicateTokenEx(..., SecurityImpersonation, TokenImpersonation, ...)`. Require zero `S-1-5-32-544` group entries (not even deny-only), non-elevated, Medium integrity, not AppContainer. Never enable `SeDebugPrivilege` to force access.
- **Impersonation Verification**: Inside `WindowsIdentity.RunImpersonated`, re-verify current SID, elevation, integrity RID, `TokenType = 2`, and `ImpersonationLevel = 2`.

## 2. NTFS Permissions, DACL, SACL & OWNER RIGHTS

- **Null DACL is full access to everyone**: Reject any null DACL immediately (`SetSecurityInfo` with `DACL_SECURITY_INFORMATION` and `pDacl = NULL` grants Everyone full access).
- **OWNER RIGHTS (`S-1-3-4`)**: Including `(A;OICI;RC;;;OW)` suppresses implicit owner `WRITE_DAC` so an unelevated linked token of the owning administrator cannot rewrite the DACL.
- **Protected DACL (`D:P`)**: Prevents inherited permissive ACEs from weakening newly created protected staging roots/files.
- **SACL**: Setting `SACL_SECURITY_INFORMATION` requires `SE_SECURITY_NAME`; do not request or mutate SACLs unless explicitly designed and reviewed.
- **Trusted Owners**: Accept only `SYSTEM` (`S-1-5-18`), Builtin `Administrators` (`S-1-5-32-544`), or `TrustedInstaller` (`S-1-5-80-...`). Reject individual user SIDs even when the current process is elevated.
- **Sharing vs ACL Semantics**:
  - Directory guards require `FILE_LIST_DIRECTORY | READ_CONTROL | FILE_READ_ATTRIBUTES` (`0x20081`) with `FILE_SHARE_READ | FILE_SHARE_WRITE` (`3`, omitting `FILE_SHARE_DELETE`). Metadata-only opens (`0x20080`) do not establish delete-sharing protection.
  - Win32 error `32` (`ERROR_SHARING_VIOLATION`) proves sharing exclusion, **never** DACL denial.
  - ACL denial proof requires Win32 error `5` (`ERROR_ACCESS_DENIED`) against an **unpinned peer** under an unprivileged actor token, preceded by a passing same-token writable positive control.

## 3. SafeHandle & Native Memory Lifetime

- Wrap every Win32 `HANDLE`, token handle, and security descriptor allocation in a dedicated `SafeHandle` (`SafeFileHandle`, `SafeAccessTokenHandle`, or custom `SafeHandleZeroOrMinusOneIsInvalid`).
- Never pass raw `IntPtr` handles across async boundaries without explicit ownership and `try/finally` disposal.
- Close held pins/guards in deterministic order before owned-handle deletion, and treat post-disposal cleanup as idempotent (`StagingLeaseClosed`), never double-deleting.

## 4. Authenticode & Package Trust

- Offline Authenticode inspection uses `WinVerifyTrust` (`WINTRUST_ACTION_GENERIC_VERIFY_V2`) with `WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE`, reporting `RevocationUnknownOffline` honestly rather than claiming online revocation proof.
- Detached package signatures (`package.sig`, `RSA-PSS-SHA256`) verify exact UTF-8 bytes of `package.json` solely against the independently provisioned local policy (`%ProgramData%\WinForge\trust\trusted-signers.json`). Never trust a public key embedded in `package.sig`, and never auto-enroll signers.

## 5. Evidence Classification

Distinguish and never conflate:
- `UnitTestsPassed` (synthetic logic/decision coverage)
- `WindowsIntegrationPassed` (read-only host observations)
- `AdversarialAccessTestsPassed` (executed VM matrix with positive controls + Win32 error 5 + unchanged before/after hashes & identities)
- `NotExecuted` (skipped due to missing prerequisites — **never** credited as pass)
- `SecurityBoundaryPartial` (some controls verified, critical real-VM/launch proof missing)
- `SecurityBoundaryBlocked` (unauthorized access, state mutation, or crossed security barrier)
- `SecurityBoundaryProven` (requires complete reviewed real-VM evidence; never set mechanically)
