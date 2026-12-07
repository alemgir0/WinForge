---
name: winforge-vm-acceptance
description: >-
  Prepare, validate, and classify operator-only disposable-VM security
  acceptance packages, overlays, SHA-256 manifests, TRX outputs, and real
  Windows security evidence (including Milestone 040A.1). Use when preparing VM
  transfer overlays or reviewing returned VM TRX/JSON evidence; never execute
  VM fixtures or adversarial security tests on the development PC.
---

# WinForge VM Acceptance

All real-Windows adversarial security acceptance tests (`Category=StagingSecurity`, `10` cases) and diagnostic probes (`Category=StagingSecurityDiagnostic`, `2` cases) execute **exclusively inside an operator-provisioned disposable Windows 10/11 VM** (Hyper-V host `YAVUZ` / operator VM host) — never on the active development computer (`AGENT-01`) or historical dev host (`YAVUZ`) and never by an agent accessing the VM directly.

## Core Rules

1. **Operator-only boundary**: Prepare exact `CleanSourceBaseline` (`schemaVersion: 2`) source packages, SHA-256 manifests, and step-by-step commands (per `docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md` Addendum 3) for the human VM operator. Never set `WINFORGE_RUN_STAGING_SECURITY_TESTS`, `WINFORGE_DISPOSABLE_TEST_VM`, `WINFORGE_STAGING_VM_FIXTURE_ROOT`, `WINFORGE_STAGING_STANDARD_USER_PID`, or `WINFORGE_STAGING_STANDARD_USER_SID` on the dev PC.
2. **Clean source baseline & external provenance integrity**:
   - Prefer self-consistent committed source packages via `scripts/vm-acceptance.ps1 -Mode PreparePackage` (`WinForge.VmAcceptanceSourcePackage`, `schemaVersion: 2`, `packageType: CleanSourceBaseline`) covering the full transitive `<ProjectReference>` closure and root build files from an exact Git commit (e.g., `540ac03`), rather than partial file overlays that can silently roll back Batch 2/3 security hardening or miss dependencies.
   - Verify packages with `scripts/vm-acceptance.ps1 -Mode VerifyPackage` (rejecting legacy `schemaVersion: 1` overlays, stale commits, missing/extra files, and hash mismatches). For standalone verification without Git (`-SkipGitCheck`), require both independently supplied `-ExpectedCommit` (40-hex SHA) and `-ExpectedArchiveSha256` (64-hex SHA-256) — an internally consistent manifest alone is not independent provenance.
   - Never transfer `.git/`, `.agents/`, `.codex/`, `bin/`, `obj/`, `TestResults/`, `publish/`, stale test DLLs, secrets, credentials, installers, or personal data.
   - Verify the archive SHA-256 before extraction and verify every extracted file hash and zero unmanifested extra files in a brand-new unique guest directory before building in the VM.
3. **VM hygiene, backup & rollback**:
   - Require a clean pre-fixture Hyper-V checkpoint before running `Prepare-StagingSecurityVmFixture.ps1`.
   - Never run recursive deletion on the lab root, never modify system/volume-root ACLs to force a prerequisite to pass, and always export raw TRX/JSON logs off the guest before reverting the VM checkpoint.
4. **Honest TRX & evidence classification**:
   - Inspect every individual `<UnitTestResult>` in raw `.trx` files via `scripts/vm-acceptance.ps1 -Mode AnalyzeTrx` (usable without Git) — exit code `0` alone does **not** exclude skips.
   - Report the `10` `Category=StagingSecurity` acceptance cases, the `2` `Category=StagingSecurityDiagnostic` diagnostic cases, and any preparation-only observations (`ReadOnlyRunnerContext`) separately.
   - A `Skip` is **NotExecuted**, never `Passed`.
   - Preserve historical evidence files (`docs/MILESTONE_040A1_SECURITY_EVIDENCE.json` and historical `8641d64` overlay under `TestResults/m040a1-operator-package/`) intact; never overwrite historical records or mechanically rewrite `SecurityBoundaryPartial` to `SecurityBoundaryProven`.
   - Staging acceptance alone never enables offline deployment execution (`IsDeploymentAuthorized` stays `false` until M040A.1 human sign-off and M040B launch-boundary review and authorization pass).

For exact M040A.1 10-case acceptance criteria, 84-row ACL matrix rules, and TRX parsing gates, read [references/m040a1-vm-gates.md](references/m040a1-vm-gates.md).
