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

All real-Windows adversarial security acceptance tests (`Category=StagingSecurity`) execute **exclusively inside an operator-provisioned disposable Windows 10/11 VM** — never on the development computer (`YAVUZ`) and never by an agent accessing the VM directly.

## Core Rules

1. **Operator-only boundary**: Prepare exact overlay packages, SHA-256 manifests, and step-by-step commands for the human VM operator. Never set `WINFORGE_RUN_STAGING_SECURITY_TESTS`, `WINFORGE_DISPOSABLE_TEST_VM`, `WINFORGE_STAGING_VM_FIXTURE_ROOT`, `WINFORGE_STAGING_STANDARD_USER_PID`, or `WINFORGE_STAGING_STANDARD_USER_SID` on the dev PC.
2. **Baseline & overlay integrity**:
   - Record exact Git `HEAD`, branch, working-tree status, and SHA-256 hashes of every production and test file included in a VM transfer overlay.
   - Because pending working-tree files are not yet in `HEAD`, always verify the guest has the exact matching baseline plus reviewed overlay files — never transfer `bin/`, `obj/`, stale test DLLs, secrets, or personal data.
   - Verify extracted file hashes against the overlay manifest before building in the VM.
3. **VM hygiene, backup & rollback**:
   - Require a clean pre-fixture Hyper-V checkpoint before running `Prepare-StagingSecurityVmFixture.ps1`.
   - Never run recursive deletion on the lab root, never modify system/volume-root ACLs to force a prerequisite to pass, and always export raw TRX/JSON logs off the guest before reverting the VM checkpoint.
4. **Honest TRX & evidence classification**:
   - Inspect every individual `<UnitTestResult>` in raw `.trx` files — exit code `0` alone does **not** exclude skips.
   - A `Skip` is **NotExecuted**, never `Passed`.
   - Preserve historical evidence files (e.g., `docs/MILESTONE_040A1_SECURITY_EVIDENCE.json`) intact; never overwrite historical records or mechanically rewrite `SecurityBoundaryPartial` to `SecurityBoundaryProven`.
   - Staging acceptance alone never enables offline deployment execution (`IsDeploymentAuthorized` stays `false` until M040B launch-boundary review and authorization pass).

For exact M040A.1 10-case acceptance criteria, 84-row ACL matrix rules, and TRX parsing gates, read [references/m040a1-vm-gates.md](references/m040a1-vm-gates.md).
