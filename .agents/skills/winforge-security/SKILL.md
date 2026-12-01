---
name: winforge-security
description: >-
  Enforce Windows native security invariants and secure coding rules in
  WinForge: access tokens, UAC linked tokens, NTFS DACL/SACL/OWNER RIGHTS,
  SafeHandle ownership, creation-time secure staging, Authenticode, offline
  package trust, fail-closed authorization, reparse/path/ZIP safety, evidence
  classification, and security regression testing. Use for any security-sensitive
  code, file/path/process/policy handling, or security review.
---

# WinForge Security

Verify material native Windows API assumptions against **Microsoft Learn MCP** before writing or approving security-sensitive code. Official Microsoft documentation and observed Windows kernel behavior always take precedence over generic security advice.

## Mandatory Invariants

1. **Fail closed everywhere**: Missing policy, malformed JSON, invalid ACLs, inaccessible ancestors, unexpected token attributes, or unverifiable trust must deny access. Never partially parse invalid signer policies into trusted keys.
2. **Creation-time protection, never create-then-repair**: Create protected staging directories and files with restrictive `SECURITY_ATTRIBUTES` at creation (`CreateDirectoryW` / `CreateFileW` with `CREATE_NEW`), using the code-owned descriptor `O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)`. Never reuse or chmod an existing unsafe directory.
3. **Eliminate path-based TOCTOU**: Hold verified native handles (`SafeFileHandle`), request `FILE_LIST_DIRECTORY` alongside `READ_CONTROL | FILE_READ_ATTRIBUTES` without `FILE_SHARE_DELETE` for directory guards, inspect security via `GetSecurityInfo` on handles, verify volume serial + 128-bit file ID + link count (`FILE_ID_INFO` / `FILE_STANDARD_INFO`), and delete owned objects strictly by verified handle disposition without recursive traversal.
4. **Separate trust dimensions honestly**: Keep Package Integrity (SHA-256 + exact sizes), Package Signer Trust (`RSA-PSS-SHA256` against independent local policy), Installer Provenance (upstream hash + offline `WinVerifyTrust`), and Deployment Execution Authorization strictly separate. Deployment execution remains **Disabled** until M040A.1 VM acceptance and M040B launch-boundary review pass.
5. **No synthetic security proof**: Never substitute `CreateRestrictedToken`, synthetic admin checks, or local dev-PC observations for real UAC `TOKEN_LINKED_TOKEN` or independent standard-user VM evidence.
6. **Least privilege & security-control preservation**: Never auto-elevate, never enable `SeDebugPrivilege` as a shortcut, never modify real system/ProgramData ACLs, and never disable Defender, UAC, SmartScreen, firewall, or TLS certificate validation.

## Reference Guides (Read Matching Surface Before Editing)

- Windows tokens, UAC, NTFS/DACL/SACL/OWNER RIGHTS, SafeHandle, staging, Authenticode, and evidence classes: [references/windows-security-boundaries.md](references/windows-security-boundaries.md)
- Desktop-applicable secure coding rules (path traversal, reparse points, ADS, ZIP safety, command execution, deserialization, sensitive logging — selectively adapted from `VibeSec-Skill`, Apache-2.0, `1d5b2af0`): [references/secure-coding-rules.md](references/secure-coding-rules.md)
