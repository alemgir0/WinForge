# Milestone 040A.1 — manual Hyper-V VM acceptance guide

**2026-12-07 clean source-package addendum (`540ac03`):** **DO NOT apply the historical `2026-12-01` partial overlay (`TestResults/m040a1-operator-package/m040a1-vm-overlay.zip`, generated from `8641d64`) onto a `540ac03` baseline.** That historical overlay embeds pre-Batch-2/3 versions of `WindowsTrustedSignerPolicyProvider.cs` and `WindowsTrustedSignerPolicySecurityInspector.cs` and omits transitive `WinForge.Core.Security` and `WinForge.Platform.Windows.SystemHealth` dependencies; applying it would silently roll back Batch 2/3 security hardening. Use **Addendum 3** below with the self-consistent clean source package generated from committed `540ac03` (`TestResults/m040a1-source-package-540ac03-20261207-145837/m040a1-vm-source-package.zip`). The suite currently contains **10 `Category=StagingSecurity` acceptance cases** and **2 separate `Category=StagingSecurityDiagnostic` diagnostic cases** (`12` VM-only tests total). Acceptance remains pending; deployment execution remains **Disabled**.

**2026-11-13 failure-investigation addendum:** use [the investigation and transfer instructions](MILESTONE_040A1_FAILURE_INVESTIGATION.md)
with this guide. The updated suite has **ten** `Category=StagingSecurity` cases: the original nine plus
`RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose`. Transfer the platform implementation
as well as the test helpers; a test-only update leaves the directory-guard defect in place. All references
below to nine cases describe the original runbook. Acceptance remains pending; execution stays Disabled.

Prepared 2026-11-12 from the current working tree. **Preparation only; no commands in this guide have been executed as VM acceptance. Deployment execution remains Disabled.**

This guide covers the nine existing `Category=StagingSecurity` cases in `WindowsSecureStagingSecurityIntegrationTests`. It does not authorize deployment or implement 040B/041. The historical names containing `RestrictedCurrentUserToken` and `NotProvisioned` are intentional; their current bodies use genuine Windows tokens.

## 1. Scope, source of truth, and operator inputs

Read these existing files with this guide:

- [040A.1 report](MILESTONE_040A1_REPORT.md) and [historical security evidence](MILESTONE_040A1_SECURITY_EVIDENCE.json).
- [Bootstrap](../tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1).
- [Nine acceptance tests](../tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs).
- [Environment/fixture guard](../tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityVmEnvironment.cs), [native token/access helpers](../tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityTestNative.cs), and [evidence/matrix implementation](../tests/WinForge.Platform.Windows.Tests/Security/StagingAccessEvidence.cs).
- [Read-only token observation](../tests/WinForge.Platform.Windows.Tests/StagingSecurityHarnessDecisionTests.cs).

Unknown until the operator supplies them: actual VM name/ID, guest repository location, suitable existing volume/ancestor ACL, real standard-user PID/SID, token query/duplicate permission, and genuine UAC linkage. None is inferred from this development computer.

All code blocks below are **manual instructions**, not an automation script to run end-to-end. Host and guest blocks must stay on their indicated machines. `Read-Host` obtains operator input; its PowerShell variables are local convenience variables, not new harness environment variables. Output filenames introduced below are proposed capture files, not existing results.

Do not run installers, the application deployment flow, account-provisioning commands, automatic elevation, ACL/privilege repairs, certificate-store changes, or changes to Defender/UAC/firewall. Do not commit or push. Do not run this suite against the development PC, a host-mounted folder, a production staging directory, or production signer policy.

## 2. Hyper-V host — prerequisites and clean checkpoint

Use an already available Hyper-V host and an independently provisioned disposable Windows 11 VM. Host VM-management rights are separate from guest administrator rights. This guide does not enable Hyper-V, create a VM/user, attach/format disks, or elevate a shell.

Before checkpointing, manually prepare the guest with:

- Windows 11 and an existing **local fixed NTFS** volume. No shared folder, network path, removable volume, or reparse-point volume root may hold the lab.
- PowerShell **7 or later** for bootstrap; the script declares `#requires -Version 7.0`.
- The SDK selected by `global.json`: **10.0.303**, `rollForward=latestPatch`, `allowPrerelease=false`. A release SDK accepted by that resolver must already be present. The test target is `net10.0-windows10.0.26100.0` with WPF. No toolchain installer is executed by this guide.
- The two existing guest accounts described in section 3, and a guest-local copy of the current repository with its pending/untracked milestone files. A fresh clone of HEAD alone can omit this working tree's harness. Copy the complete required source/configuration; do not copy credentials or personal data. A guest path need not match `C:\Full\Half\WinForge-dev` on the development PC.
- Dependencies already restored, or an operator-approved package source available for `dotnet restore`. The adversarial run can be disconnected from external networks once preparation is complete. Keep production data, printers and applications out of the VM; do not expose host-writeable shares to the adversarial fixture.

Manually shut down the guest normally. In an **already authorized Hyper-V host PowerShell console**, select the actual disposable VM and create the pre-fixture checkpoint:

```powershell
Get-VM | Select-Object Name, Id, State, CheckpointType
$acceptanceVmName = Read-Host 'Exact name of the disposable Windows 11 VM'
$acceptanceVm = Get-VM -Name $acceptanceVmName -ErrorAction Stop
if ($acceptanceVm.State -ne 'Off') { throw 'Shut down the guest normally before checkpointing.' }
$acceptanceCheckpointName = 'WinForge-M040A1-before-fixture'
if (Get-VMSnapshot -VMName $acceptanceVm.Name -Name $acceptanceCheckpointName -ErrorAction SilentlyContinue) {
    throw 'Checkpoint name already exists. Review it; do not overwrite or silently reuse it.'
}
Checkpoint-VM -VM $acceptanceVm -SnapshotName $acceptanceCheckpointName -ErrorAction Stop
Get-VMSnapshot -VMName $acceptanceVm.Name -Name $acceptanceCheckpointName |
    Select-Object VMName, Name, Id, CreationTime
```

Record the VM ID and checkpoint ID outside the guest. Verify the checkpoint exists in Hyper-V Manager, then manually start/connect to this exact VM. Do not change checkpoint type or delete checkpoint disk files. Checkpoint creation uses Microsoft's documented [Checkpoint-VM](https://learn.microsoft.com/en-us/powershell/module/hyper-v/checkpoint-vm?view=windowsserver2025-ps) command.

## 3. Guest VM — required security contexts

Accounts must already have been provisioned manually by the VM operator. There are **two distinct accounts**, with two contexts for the administrator:

| Context | Required properties | Use |
| --- | --- | --- |
| Administrator, ordinary interactive shell | Genuine UAC-filtered logon; same SID as the elevated shell; medium integrity; Administrators SID deny-only | Read-only preparation comparison |
| Same administrator, manually opened elevated PowerShell 7 console | Elevated full token (`ElevationType=2`), high integrity RID at least `12288` (`0x3000`), genuine linked limited token | Bootstrap and all nine test commands |
| Different standard account, ordinary interactive shell kept alive | Distinct real `S-1-5-21-...` SID; not elevated; medium RID `8192`; not AppContainer; **no** `S-1-5-32-544` Administrators group, even deny-only | Independent-user actor process |

Use an ordinary UAC-enabled administrator rather than a configuration with no split token. Leave UAC policy unchanged. Open consoles manually; the harness never prompts for elevation. Switching users must leave the standard account's process running; do not sign it out. Do not substitute a filtered administrator for the independent standard account.

The elevated runner must **already** have permission to query and duplicate that standard process's token. The harness uses `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)`, `OpenProcessToken(TOKEN_QUERY | TOKEN_DUPLICATE)`, and `DuplicateTokenEx`. Elevation alone does not establish that access. If Windows denies it, the affected tests skip; stop preparation and report the unmet prerequisite. Do not enable SeDebugPrivilege or change process/token DACLs. Microsoft documents that requested token rights are checked against the token DACL in [OpenProcessToken](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-openprocesstoken).

## 4. Guest VM — build the existing harness before opting in

In a guest development console, locate the actual copied repository. Repeat `Set-Location` in each guest console as needed. Store outputs outside `WinForgeSecurityLab`.

```powershell
$acceptanceRepo = Read-Host 'Absolute guest-local path to the copied WinForge repository'
Set-Location -LiteralPath $acceptanceRepo -ErrorAction Stop
Get-Content global.json
dotnet --version
if ($LASTEXITCODE -ne 0) { throw 'Required SDK unavailable; stop.' }
$PSVersionTable.PSVersion

# Keep all acceptance opt-ins absent during build/read-only context checks.
Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_DISPOSABLE_TEST_VM -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_STAGING_VM_FIXTURE_ROOT -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_PID -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_SID -ErrorAction SilentlyContinue

dotnet restore tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj
if ($LASTEXITCODE -ne 0) { throw 'Restore failed; stop.' }
dotnet build tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-restore -m:1
if ($LASTEXITCODE -ne 0) { throw 'Build failed; stop.' }
```

Use this default Debug build with the `--no-build` commands below. Investigate warnings. Do not run an unfiltered integration suite as a preparation step. The existing `ReadOnlyRunnerTokenObservation_DoesNotAttemptAnyAccessAttack` test is the only test used before the confirmation stop.

Record the source revision **and working tree**, because the report's historical `main`/`38692e6` is not a guarantee of the copied contents:

```powershell
git rev-parse HEAD
git status --short
Get-FileHash -Algorithm SHA256 -LiteralPath @(
    'global.json',
    'tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj',
    'tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs',
    'tests/WinForge.Platform.Windows.Tests/StagingSecurityHarnessDecisionTests.cs',
    'tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1',
    'tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityVmEnvironment.cs',
    'tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityTestNative.cs',
    'tests/WinForge.Platform.Windows.Tests/Security/StagingAccessEvidence.cs',
    'src/WinForge.Core/Apps/OfflineDeploymentSecurityModels.cs',
    'src/WinForge.Core/Apps/SecureDeploymentStagingModels.cs',
    'src/WinForge.Modules.Apps/OfflineDeploymentSecurityPreflight.cs'
)
```

Compare these input hashes with the source copy before attributing results to it. A source-only transfer without Git metadata must retain the original revision/status and matching hashes externally instead of inventing a revision.

## 5. Guest VM — real PID/SID and read-only context observations

### Independent standard-user session

Manually open an inert PowerShell console as the already provisioned standard account, and run:

```powershell
$PID
([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value
whoami /user
whoami /groups
```

Record only the real PID/SID for the harness. Keep **this shell** alive at its prompt for the whole run. No credentials enter environment variables, commands, scripts, or evidence. `whoami` output may display an account name; review it locally rather than publishing it.

In this standard session, from the guest repository root with opt-ins absent, run the existing read-only observation (the process under test inherits this user's context). It launches a normal testhost, not an installer or adversarial fixture:

```powershell
Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_DISPOSABLE_TEST_VM -ErrorAction SilentlyContinue
$contextResults = Join-Path ([IO.Path]::GetTempPath()) 'WinForge-M040A1-context'
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.StagingSecurityHarnessDecisionTests.ReadOnlyRunnerTokenObservation_DoesNotAttemptAnyAccessAttack' --logger 'trx;LogFileName=standard-context.trx' --logger 'console;verbosity=detailed' --results-directory $contextResults
if ($LASTEXITCODE -ne 0) { throw 'Read-only observation failed; stop preparation.' }
```

The per-user temporary result directory above is an output choice. Ensure the account can read the guest build and the toolchain can start without granting it writes to the protected lab. If the repository or tooling is inaccessible, stop and resolve the preparation externally; do not loosen security descriptors as an automatic workaround. The observed testhost PID is **not** the persistent shell PID supplied to the harness. Its observation supports the session classification; later `SeparateToken` validates the exact supplied shell token.

### Same administrator, ordinary and elevated sessions

In the administrator's **ordinary** guest shell, with opt-ins absent, run the same read-only observation command above with `LogFileName=filtered-admin-context.trx`. In the administrator's **already elevated** guest PowerShell 7 shell, repeat it with `LogFileName=elevated-admin-context.trx`. Each session defines its own `$contextResults` as above. Preserve the three TRX files before restoring the VM.

Inspect each test's JSON output (`Schema=WinForge.ReadOnlyRunnerContext.v1`):

| JSON token field | Elevated administrator | Ordinary same administrator | Independent standard user |
| --- | --- | --- | --- |
| `UserSid` | Administrator SID | Exactly same administrator SID | Exact recorded standard SID, different from administrator |
| `Elevated` | `true` | `false` | `false` |
| `ElevationType` | `2` (Full) | `3` (Limited) | No numeric value mandated by `ValidateSeparateContext`; normally `1` |
| `IntegrityRid` | At least `12288` | `8192` | `8192` |
| `AppContainer` | `false` | `false` | `false` |
| `RelevantGroups`, SID `S-1-5-32-544` | Enabled administrator context | `(Attributes & 0x10) != 0` and `(Attributes & 4) == 0` | Must be entirely absent |
| `TokenType` | Normally `1` (primary) | Normally `1` | Normally `1` |

Require `AdversarialOperationsAttempted=0`; this observation explicitly has `VmAssertionValidated=false`. It does not prove access denial, VM identity, or a relationship between separately observed tokens.

**Genuine linkage verification:** the acceptance harness obtains `TOKEN_LINKED_TOKEN` (information class 19) **from the current elevated runner**, requires the same SID, Full runner / Limited actor, medium actor integrity, no AppContainer, and deny-only/non-enabled Administrators membership. It duplicates this actual token as an impersonation token. No `CreateRestrictedToken`, password, or fallback identity is used. During every matrix attempt it rechecks SID/elevation/integrity, token type `2`, and impersonation level `2` under `WindowsIdentity.RunImpersonated`. The existing two linked-token tests perform this validation at discovery and again during execution. There is no separate repository CLI that validates the linked handle without running those tests. Before confirmation, the read-only observations establish preparation; **actual linkage remains pending until the authorized harness run**. See Microsoft's [TOKEN_LINKED_TOKEN](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-token_linked_token) and [TOKEN_ELEVATION_TYPE](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ne-winnt-token_elevation_type).

## 6. Guest VM — isolated fixture and exact environment

This section is for the **human VM operator in the already elevated guest PowerShell 7 console**. It is privileged preparation, not permission for the agent to execute it. Check the VM/checkpoint identity first.

The only five environment inputs used by this suite are:

| Environment variable | Exact value/source |
| --- | --- |
| `WINFORGE_RUN_STAGING_SECURITY_TESTS` | `1` |
| `WINFORGE_DISPOSABLE_TEST_VM` | `1`, operator's disposable-VM assertion |
| `WINFORGE_STAGING_VM_FIXTURE_ROOT` | `C:\WinForgeSecurityLab` in the report's example, or exactly `<drive>:\WinForgeSecurityLab` on another already suitable guest volume |
| `WINFORGE_STAGING_STANDARD_USER_PID` | Decimal PID printed by the still-running independent standard shell |
| `WINFORGE_STAGING_STANDARD_USER_SID` | Exact real SID printed in that shell |

Set them only in this guest process; child testhosts inherit them. Do not persist them with `setx`, machine/user environment APIs, profiles, CI settings, or host configuration. There is **no deployment-authorization environment switch** to enable. `SecureStagingAssessment.IsDeploymentAuthorized` remains `false`, and the preflight retains `SecureExecutionBoundaryUnavailable`.

### Read-only volume review before bootstrap

The example below uses the **documented** `C:\WinForgeSecurityLab` path. If C: fails the contract, stop; another volume is usable only if it already meets the same checks. Never repair/replace the volume-root ACL or create a volume to make this guide succeed.

```powershell
[IO.DriveInfo]::new('C:\') | Select-Object Name, DriveType, DriveFormat
Get-Item -LiteralPath 'C:\' -Force | Select-Object FullName, Attributes
Get-Acl -LiteralPath 'C:\' | Format-List Owner, Sddl
Test-Path -LiteralPath 'C:\WinForgeSecurityLab'
```

Required: Fixed/NTFS; no root reparse; lab does not already exist. The root owner must be SYSTEM (`S-1-5-18`), Administrators (`S-1-5-32-544`), or TrustedInstaller (`S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464`); DACL must be non-null. Applicable ACEs must be supported, non-callback CommonAce entries. Applicable allowed ACEs outside those administrative principals must not grant the mutation/replacement mask `0x500D0150`. Inherit-only ACEs are skipped for the ancestor check. An Administrators-owned root additionally requires an applicable allowed OWNER RIGHTS (`S-1-3-4`) ACE containing READ_CONTROL (`0x20000`), without forbidden mutation rights. A newly installed Windows VM is **not guaranteed** to meet these conditions. Bootstrap and runtime validators make the authoritative checks; no automatic repair is available.

### Exact existing bootstrap invocation

From the **guest repository root**, after the operator's volume review:

```powershell
$env:WINFORGE_RUN_STAGING_SECURITY_TESTS = '1'
$env:WINFORGE_DISPOSABLE_TEST_VM = '1'
$env:WINFORGE_STAGING_VM_FIXTURE_ROOT = 'C:\WinForgeSecurityLab'
pwsh -File tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1 `
    -FixtureRoot $env:WINFORGE_STAGING_VM_FIXTURE_ROOT -DisposableVmConfirmed
if ($LASTEXITCODE -ne 0) { throw 'Bootstrap failed; retain partial state for inspection and stop.' }
```

Exact repository path on the development copy: `C:\Full\Half\WinForge-dev\tests\WinForge.Platform.Windows.Tests\Security\Prepare-StagingSecurityVmFixture.ps1`. Inside the guest use the corresponding file in the copied repository, as above. Parameters are only mandatory `-FixtureRoot` and switch `-DisposableVmConfirmed` (plus PowerShell common parameters); there are no account, password, repair, cleanup or deployment switches.

The bootstrap refuses an existing lab. It exclusively creates the lab, its `scratch` child, and `disposable-security-fixture.json`, supplying this descriptor **at creation**:

```text
O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)
```

It does not create a permissive tree then repair it. On failure it leaves partial protected resources; inspect/export evidence and revert the clean checkpoint rather than deleting/reusing them. On success inspect the exact three objects, without recursive traversal:

```powershell
Get-Item -LiteralPath @(
    $env:WINFORGE_STAGING_VM_FIXTURE_ROOT,
    (Join-Path $env:WINFORGE_STAGING_VM_FIXTURE_ROOT 'scratch'),
    (Join-Path $env:WINFORGE_STAGING_VM_FIXTURE_ROOT 'disposable-security-fixture.json')
) -Force | Select-Object FullName, Length, Attributes
Get-Acl -LiteralPath $env:WINFORGE_STAGING_VM_FIXTURE_ROOT | Format-List Owner, Sddl
Get-Acl -LiteralPath (Join-Path $env:WINFORGE_STAGING_VM_FIXTURE_ROOT 'scratch') | Format-List Owner, Sddl
Get-Acl -LiteralPath (Join-Path $env:WINFORGE_STAGING_VM_FIXTURE_ROOT 'disposable-security-fixture.json') | Format-List Owner, Sddl
Get-Content -LiteralPath (Join-Path $env:WINFORGE_STAGING_VM_FIXTURE_ROOT 'disposable-security-fixture.json') -Raw
```

Marker must be at most 4096 bytes, valid JSON with exactly four unique properties: `schemaType="WinForge.DisposableSecurityFixture"`, numeric `schemaVersion=1`, boolean `disposableVm=true`, and nonempty GUID `fixtureId`. Objects must have trusted ownership, non-null protected DACLs and no reparse state. Runtime guards independently validate and hold ancestor/lab/marker/scratch handles. Marker and environment strings are operator assertions, **not cryptographic VM attestation**.

### Transfer and verify the exact independent PID/SID

In the same elevated guest shell:

```powershell
$env:WINFORGE_STAGING_STANDARD_USER_PID = Read-Host 'Decimal PID printed by the independent standard-user shell'
$env:WINFORGE_STAGING_STANDARD_USER_SID = Read-Host 'Exact SID printed by that same shell'
$actorPidValue = 0
if (-not [int]::TryParse($env:WINFORGE_STAGING_STANDARD_USER_PID, [ref]$actorPidValue) -or $actorPidValue -le 0) {
    throw 'Invalid process ID; stop preparation.'
}
$expectedActorSid = [Security.Principal.SecurityIdentifier]::new($env:WINFORGE_STAGING_STANDARD_USER_SID)
if ($expectedActorSid.Value -eq ([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value) {
    throw 'Actor and administrator must have different SIDs.'
}
$actorProcess = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $actorPidValue" -ErrorAction Stop
if ($null -eq $actorProcess) { throw 'Actor process is no longer running.' }
$actorOwner = Invoke-CimMethod -InputObject $actorProcess -MethodName GetOwnerSid -ErrorAction Stop
if ($actorOwner.ReturnValue -ne 0 -or $actorOwner.Sid -ne $expectedActorSid.Value) {
    throw 'Exact process owner SID could not be verified; stop preparation.'
}
[pscustomobject]@{ ProcessId = $actorPidValue; OwnerSid = $actorOwner.Sid; MatchesExpectedSid = $true }
```

This reads the selected process owner without retrieving a password or dumping command lines. If it fails, do not substitute the runner's PID. Immediately before each independent-account case, ask the standard session to print `$PID`/SID again and repeat the owner check; process termination/PID reuse invalidates preparation. `GetOwnerSid` proves ownership only: token elevation/groups/integrity and query/duplicate access are still checked by `GetSeparateToken` in the existing tests, without privilege changes. Microsoft documents [Win32_Process.GetOwnerSid](https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/getownersid-method-in-class-win32-process).

## 7. Mandatory stop — confirmation before acceptance execution

**STOP HERE. Do not run section 8 yet.** The agent has only prepared this document and must wait for explicit confirmation that:

1. The identified disposable Windows 11 VM and clean pre-fixture checkpoint exist, and all subsequent test commands will run inside that guest.
2. The existing harness builds, the selected fixed NTFS volume/ancestor passes review, and the manual bootstrap created the protected lab/marker/scratch.
3. The manually elevated administrator context and its ordinary filtered UAC context are prepared; read-only observations have the required values. Actual linked-handle validation remains pending in the harness.
4. The distinct standard user's shell is alive; its real PID/SID and exact process owner match, with no Administrators SID in its observed context. Exact token query/duplicate permission remains subject to the harness check.
5. No installers will be executed, security controls/privileges will not be changed, and deployment authorization stays disabled.

This stop comes from the user's explicit execution boundary. No environment value or elevated token replaces that confirmation. Missing prerequisites mean preparation is incomplete; do not attempt adversarial cases to discover whether a development machine is safe.

## 8. Guest VM — exact commands, only after explicit confirmation

Use the **same already elevated guest PowerShell 7 console**, at the guest repository root, with the five process environment inputs from section 6. All nine cases can run from this console; the first three do not declare elevation as an attribute requirement, but the protected fixture still has to be accessible. Each command selects exactly one existing fully qualified method and writes a separate TRX. The `01`–`09` filenames below are new capture names. Use a fresh results directory per campaign so old output cannot be credited.

Before running the first case:

```powershell
if (Test-Path -LiteralPath 'TestResults/M040A1/vm') {
    throw 'Archive the prior campaign outside the VM and choose a fresh VM campaign; do not mix results.'
}
New-Item -ItemType Directory -Path 'TestResults/M040A1/vm' -ErrorAction Stop | Out-Null
```

Run **one case at a time**. After each, inspect that case's TRX for exactly one `Passed` result and its evidence/cleanup before continuing. Nonzero exit, failure, skip/NotExecuted, missing expected output, or unexpected residual state means stop and preserve evidence. A zero `dotnet` exit alone does not exclude skips. Do not paste all nine commands as an unattended batch.

### 01 — identity and read-pin sharing

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames' --logger 'trx;LogFileName=01.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 01 failed; stop and preserve evidence.' }
```

### 02 — real hardlink metadata

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.RealHardlinkAlias_IsDetectedThroughHandleMetadata' --logger 'trx;LogFileName=02.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 02 failed; stop and preserve evidence.' }
```

### 03 — unsafe writable root rejection

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.RealUserWritableTemporaryRoot_IsRejectedWithoutRepair' --logger 'trx;LogFileName=03.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 03 failed; stop and preserve evidence.' }
```

### 04 — protected creation, revalidation and owned cleanup

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.RealProtectedCreationCopyRevalidationAndOwnedCleanup' --logger 'trx;LogFileName=04.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 04 failed; stop and preserve evidence.' }
```

### 05 — genuine linked limited token against payload and unpinned peer

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories' --logger 'trx;LogFileName=05.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 05 failed; stop and preserve evidence.' }
```

### 06 — real symbolic-link root rejection

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.RealSymlinkedStagingRoot_IsRejected' --logger 'trx;LogFileName=06.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 06 failed; stop and preserve evidence.' }
```

### 07 — independent standard user against payload and unpinned peer

Recheck the selected live PID/SID using section 6 immediately before this case.

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.SeparateStandardUserAccountAdversarialFixture_NotProvisioned' --logger 'trx;LogFileName=07.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 07 failed; stop and preserve evidence.' }
```

### 08 — isolated signer policy, independent standard user

Recheck the selected live PID/SID using section 6 immediately before this case.

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect' --logger 'trx;LogFileName=08.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 08 failed; stop and preserve evidence.' }
```

### 09 — isolated signer policy, genuine linked token / OWNER RIGHTS

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-build -m:1 --filter 'FullyQualifiedName=WinForge.Platform.Windows.Tests.WindowsSecureStagingSecurityIntegrationTests.IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights' --logger 'trx;LogFileName=09.trx' --results-directory TestResults/M040A1/vm
if ($LASTEXITCODE -ne 0) { throw 'Case 09 failed; stop and preserve evidence.' }
```

The report also documents a **whole-suite alternative**. Use it instead of the individual commands for a separately approved fresh campaign, not to overwrite or silently retry failures:

```powershell
dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj `
    --no-build -m:1 --filter 'Category=StagingSecurity' `
    --logger 'trx;LogFileName=vm-security.trx' --results-directory TestResults/M040A1/vm
```

## 9. Per-case pass/fail criteria

All cases require the validated lab/marker/scratch and genuine guest isolation; the attribute skips on missing prerequisites. Later environmental changes fail closed. **Skip is NotExecuted, not pass.** A symbolic-link capability failure during case 06 is an execution/setup failure, not proof that a symlink root was rejected.

| Case / exact method (section 8) | Pass requires the current source's assertions and review below | Failure or incomplete evidence |
| --- | --- | --- |
| 01 `RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames` | Reopened native handles identify the same file, link count is 1; write, delete and rename each fail with sharing error **32** while the read pin is held; identity remains unchanged; inert file/directory cleanup completes. | Any allowed mutation, wrong error/identity/link count, cleanup exception, or skip. This is sharing evidence, not actor ACL proof. |
| 02 `RealHardlinkAlias_IsDetectedThroughHandleMetadata` | Actual hardlink creation succeeds; both handles report the same identity and link count 2; `CheckObject` throws `StagingBoundaryException` with `HardlinkAliasRejected`; alias/file/directory cleanup completes. | Hardlink was never created, identity/count/code mismatch, cleanup failure, or skip. |
| 03 `RealUserWritableTemporaryRoot_IsRejectedWithoutRepair` | Explicit caller-SID-writable isolated root yields status other than `SecureStagingAvailable`, no lease, no entries, and byte-identical security descriptor; exact recorded directory cleanup completes. `C:\not-a-source` is the source's deliberate sentinel, not a path to provision. | Root accepted, descriptor repaired/changed, files left, lease returned, cleanup failure, or skip. |
| 04 `RealProtectedCreationCopyRevalidationAndOwnedCleanup` | Staging/revalidation available; exactly one inert file; `IsDeploymentAuthorized=false`; first opened file owner/DACL equals creation SDDL; inherited-child probe contains inherited ACE; elevated held-parent rename fails with **32**; before/after evidence is consistent; lease and fixture cleanup complete. | Wrong descriptor/inheritance/hash/identity, allowed held rename, wrong denial, authorization true, failed cleanup, or skip. First-handle inspection plus API contract does not sample every creation instant. |
| 05 `RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories` | Valid genuine same-user linked limited token; all 14 operations pass the ACL matrix on both `StagedPayload` and `UnpinnedAclPeer`; additional managed/native WRITE_DAC/WRITE_OWNER, file/parent/child attempts deny; lease revalidates; explicit lease disposal removes payload; fixture cleanup completes. | Synthetic/wrong token, any missing/uncredited matrix operation, changed state, unauthorized success/security access/side effect, lease/cleanup failure, or skip. |
| 06 `RealSymlinkedStagingRoot_IsRejected` | A real directory symbolic link is created inside the fixture; staging via it returns status other than available and no lease; link and owned fixture cleanup complete. | Symlink creation unavailable (including privilege error **1314**), linked root accepted, lease returned, cleanup failure, or skip. Do not enable Developer Mode/change privileges to force it through. |
| 07 `SeparateStandardUserAccountAdversarialFixture_NotProvisioned` | Actual selected process token matches supplied distinct SID and standard-account constraints; all 14 operations pass on both staged payload and unpinned peer; revalidation and cleanup complete. Peer output uses `TestName=IndependentUnpinnedPeer`; retain the enclosing TRX association. | Missing/inaccessible/exited/reused PID, wrong/admin token, incomplete matrix, state change, wrong denial, cleanup failure, or skip. Historical method name does not mean an empty test body. |
| 08 `IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect` | Independent real standard token; isolated test-only policy passes security inspection and loads one valid ephemeral key before/after; 14-operation unpinned policy matrix passes; full bytes/identity/security and trusted key remain unchanged; cleanup completes. | Production policy used, policy invalid/changed, missing/wrong actor or denial, cleanup failure, or skip. |
| 09 `IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights` | Same isolated policy checks as 08, using validated genuine linked limited token; 14-operation matrix also denies WRITE_DAC/WRITE_OWNER; OWNER RIGHTS cannot reopen the boundary; cleanup completes. | Wrong/synthetic actor, owner-derived security write granted, changed bytes/key/security, missing/wrong denial, cleanup failure, or skip. |

For cases 05/07/08/09, each scope must cover exactly these source operations:

```text
OpenWrite, Overwrite, Append, Truncate, Delete, Rename, Replace,
DeleteParent, RenameParent, CreateFile, ChangeDacl, ChangeOwner, Junction, Hardlink
```

Each target attempt follows a **successful corresponding native positive control under the same token** on fresh deliberately writable inert objects. Passing controls do not have their own success JSON rows; the source only reaches/emits the target row after the control succeeds. A failed control emits `Target=PositiveControl`, `Actual=NotExecuted` and fails the scenario. Do not invent missing positive-control logs.

ACL credit requires a reached real native call, error **5**, `Actual=AdversarialAccessTestsPassed`, and unchanged before/after SHA-256, length, volume/file ID, links, owner, DACL, inheritance state, and parent identity/security. The expected successful campaign has **84 target rows** (28 + 28 + 14 + 14) across these four tests. The loop stops on its first failed assertion; missing later rows are not passes. Errors 2/3 (path), 32 (sharing) and 1314 (privilege) are **NotExecuted for ACL proof** and the error-5 assertion fails. Any unauthorized success, side effect, granted security-write access or changed state is `SecurityBoundaryBlocked`, even if a later API fails. A failed positive control is a setup/coverage failure, not by itself a vulnerability.

## 10. Guest VM — capture and review actual evidence

Preserve the complete TRX files, console/exit outcome for each command, three read-only context TRXs, SDK/build/restore diagnostics, bootstrap outcome, marker, root/scratch/marker ACL observations, Windows build, VM/checkpoint IDs, source revision/status/hashes and any incomplete-cleanup observations. Capture only PID/SID/token classification data needed for this run; never passwords, credentials, token handle contents, or process command lines. Review names/paths/SIDs before wider sharing. `TestResults/` is ignored by Git, so it must be exported deliberately before VM rollback.

The nine-case suite does **not** update `docs/MILESTONE_040A1_SECURITY_EVIDENCE.json` or create a standalone JSON report automatically. The existing evidence file is historical NotExecuted evidence; leave it intact. JSON is emitted through xUnit into TRX stdout for the protected fixture/matrix cases; cases 01/02/03/06 do not each emit a complete matrix JSON report. Use their actual test outcome/assertions and cleanup observations, not fabricated JSON.

After each individual case, inspect its TRX (example for case 01; substitute the current number):

```powershell
[xml]$caseTrx = Get-Content -LiteralPath 'TestResults/M040A1/vm/01.trx' -Raw
$caseRows = @($caseTrx.SelectNodes("//*[local-name()='UnitTestResult']"))
$caseRows | Select-Object testName, outcome, duration
if ($caseRows.Count -ne 1 -or $caseRows[0].outcome -ne 'Passed') {
    throw 'Expected exactly one Passed case; stop and review failure/skip details.'
}
$caseTrx.SelectNodes("//*[local-name()='StdOut' or local-name()='Message' or local-name()='StackTrace']") |
    ForEach-Object { $_.InnerText }
```

Only for the **individual-command** campaign after all nine are actually run, collect the outcomes and derive a JSON-lines evidence copy from existing stdout:

```powershell
$caseTrxFiles = @(Get-ChildItem -LiteralPath 'TestResults/M040A1/vm' -Filter '0?.trx' -File | Sort-Object Name)
if ($caseTrxFiles.Count -ne 9) { throw 'Nine separate TRX files are required; campaign incomplete.' }
$outcomes = foreach ($caseFile in $caseTrxFiles) {
    [xml]$caseDocument = Get-Content -LiteralPath $caseFile.FullName -Raw
    foreach ($caseResult in $caseDocument.SelectNodes("//*[local-name()='UnitTestResult']")) {
        [pscustomobject]@{ Trx = $caseFile.Name; TestName = $caseResult.testName; Outcome = $caseResult.outcome }
    }
}
$outcomes | Format-Table -AutoSize
if (@($outcomes).Count -ne 9 -or @($outcomes | Where-Object Outcome -ne 'Passed').Count -ne 0 -or
    @($outcomes.TestName | Sort-Object -Unique).Count -ne 9) {
    throw 'Not nine distinct passed cases; do not credit acceptance.'
}
$evidenceRows = foreach ($caseFile in $caseTrxFiles) {
    [xml]$caseDocument = Get-Content -LiteralPath $caseFile.FullName -Raw
    foreach ($stdout in $caseDocument.SelectNodes("//*[local-name()='StdOut']")) {
        foreach ($line in ($stdout.InnerText -split '\r?\n')) {
            $candidate = $line.Trim()
            if ($candidate.StartsWith('{')) {
                $observed = $candidate | ConvertFrom-Json -ErrorAction Stop
                [pscustomobject]@{ Trx = $caseFile.Name; Evidence = $observed } |
                    ConvertTo-Json -Depth 64 -Compress
            }
        }
    }
}
$evidenceRows | Set-Content -LiteralPath 'TestResults/M040A1/vm/vm-security-evidence.jsonl' -Encoding utf8
Get-ChildItem -LiteralPath 'TestResults/M040A1/vm' -File | Get-FileHash -Algorithm SHA256
```

This extraction records only emitted JSON and its source TRX, and does **not** certify acceptance. Preserve raw TRX even if extraction fails. For the whole-suite alternative, review all nine results/stdout in `vm-security.trx` instead; do not apply the separate-file count check.

Review `WinForge.SecurityContextEvidence.v1` contexts, ancestor owner/DACL/identity, directory ACEs, every `AccessEvidenceRow`, and `OwnedLeaseCleanup` / `OwnedFixtureCleanup` output. Verify actor classification is `IndependentStandardUser` or `SameUserGenuineUacLinkedToken` as appropriate, token fields meet section 5, and `DeploymentExecution=Disabled`. Policy rows use `TestName=IsolatedTrustedSignerPolicy` in both cases; use TRX identity plus token classification to distinguish 08/09. Keep `ChildInheritanceProbe` and creation observations for case 04.

`OwnedLeaseCleanup.Status` is serialized as a numeric enum by the current JSON options: `CleanedUp=1`, `ValidationFailed=11`, `Indeterminate=13`. Require `CleanedUp` with no cleanup diagnostics for leases not previously disposed. Cases 04 and 05 explicitly dispose their lease before fixture cleanup; their later cleanup call can therefore report `ValidationFailed` with only `StagingLeaseClosed` (already released). Credit that result only with the earlier successful case assertions, subsequent owned-root removal, and absence of residual resources; it is not a new successful deletion. Require `ProtectedRootRemoved=true` and `SourceRootRemoved=true` where emitted. `OwnedStagingCleanupFailed`, `InitializationCleanupNotCompleted`, unknown identities/content, or unexpected residual resources block a clean campaign. Do not infer cleanup success just from the absence of an exception.

The context JSON intentionally emits `Acceptance=SecurityBoundaryPartial` even during a successful run. Do not mechanically rewrite it or the historical summary to Proven. All nine passes plus complete reviewed evidence can support a **separate staging-only acceptance review**; staging acceptance never supplies launch authority, proves all DLL-loading vectors safe, or closes 040B/041. Until that review, retain `SecurityBoundaryPartial`; deployment remains Disabled regardless.

## 11. Guest cleanup, evidence export, then host restore

### Guest VM — remove process opt-ins and inspect without recursive deletion

Whether the campaign succeeds or stops, in the elevated guest shell clear the five process environment values (use this in `finally` if wrapping a manually approved command):

```powershell
Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_DISPOSABLE_TEST_VM -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_STAGING_VM_FIXTURE_ROOT -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_PID -ErrorAction SilentlyContinue
Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_SID -ErrorAction SilentlyContinue
```

Individual tests clean their own resources using their implemented cleanup paths. The protected fixture code records file/volume identities, deletes exact owned objects, and leaves unknown/nonempty objects for investigation. The lab root, marker and scratch are **bootstrap-owned** and intentionally survive individual tests. There is no bootstrap cleanup switch. For the C: example, inspect only the immediate levels (no `-Recurse`):

```powershell
Get-ChildItem -LiteralPath 'C:\WinForgeSecurityLab' -Force |
    Select-Object Name, Attributes
Get-ChildItem -LiteralPath 'C:\WinForgeSecurityLab\scratch' -Force |
    Select-Object Name, Attributes
```

After a clean run, only `scratch` and `disposable-security-fixture.json` should remain at lab top level, and scratch should be empty. If another volume was selected, use its exact previously validated lab path. Leave unexpected/reparse entries alone; do not traverse, repair, take ownership, or recursively delete them. Preserve evidence of failure before rollback.

Manually export the evidence to an operator-chosen location **outside the disposable VM**, verify the exported hashes against the guest capture, then close the inert standard process and shut down the guest normally. Do not export inert payloads as executables or import test signer trust. Checkpoint rollback is the cleanup for the bootstrap-owned fixture and partial/untrusted leftovers.

### Hyper-V host — restore the exact clean checkpoint

Only after evidence has been exported and the operator has confirmed discarding the guest's post-checkpoint state, run from an already authorized **host** console. Re-enter the actual VM name if the host shell changed, and compare the displayed IDs with section 2's external record:

```powershell
$acceptanceVmName = Read-Host 'Exact disposable VM name recorded before the campaign'
$acceptanceVm = Get-VM -Name $acceptanceVmName -ErrorAction Stop
$acceptanceVm | Select-Object Name, Id, State
if ($acceptanceVm.State -ne 'Off') { throw 'Shut down the guest normally before restoring.' }
$acceptanceSnapshot = Get-VMSnapshot -VMName $acceptanceVm.Name -Name 'WinForge-M040A1-before-fixture' -ErrorAction Stop
$acceptanceSnapshot | Select-Object VMName, Name, Id, CreationTime
# Verify both IDs against the external record before the next command.
Restore-VMSnapshot -VMSnapshot $acceptanceSnapshot -Confirm -ErrorAction Stop
```

Keep the confirmation prompt; do not use `-Confirm:$false`, force power-off, `Remove-VM`, disk-file deletion, or checkpoint removal as fixture cleanup. Restoring discards later guest state, as described in [Restore-VMSnapshot](https://learn.microsoft.com/en-us/powershell/module/hyper-v/restore-vmsnapshot?view=windowsserver2025-ps). After manually starting the restored VM, confirm the bootstrap lab is absent (the checkpoint predates its creation), all five opt-ins are absent from a fresh shell, and deployment authorization source is unchanged. Reacquire live PID/SID/token observations for every later campaign; never reuse the previous process values.

**Current status: guide prepared; nine VM acceptance tests remain NotExecuted in this preparation. No privileged/adversarial test, bootstrap, user creation, elevation, installer, host/guest security-setting change, or deployment authorization has been performed by preparing this document.**

---

## Addendum 2: Historical Operator Overlay Package (`8641d64` — Superseded, Preserved as Historical Evidence Only)

> **INCOMPATIBLE WITH `540ac03` — DO NOT APPLY TO CURRENT SOURCE.** Prepared on `2026-12-01` from base commit `8641d64fe72d9b1a3497e50915155c907acd5173`. Preserved under `TestResults/m040a1-operator-package/` strictly as historical evidence. For current `540ac03` VM runs, use **Addendum 3** below. Production ACLs, creation descriptors, and `IsDeploymentAuthorized => false` remain completely unchanged.

### 1. Base SHA & Overlay Verification

Generate or inspect the single overlay archive from the dev PC (`TestResults/m040a1-operator-package/m040a1-vm-overlay.zip` + `overlay-manifest.json`), then verify every extracted file hash inside the disposable VM before building:

```powershell
$manifest = Get-Content -LiteralPath .\overlay-manifest.json -Raw | ConvertFrom-Json
foreach ($entry in $manifest.files) {
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $entry.path).Hash
    if ($actual -ne $entry.sha256) { throw "SHA-256 mismatch for $($entry.path): expected $($entry.sha256), got $actual" }
}
```

### 2. Disposable-VM Fixture Preflight (Elevated VM Console Only — Never Run on the Development PC)

Follow Section 2 (pre-fixture Hyper-V checkpoint), Section 5 (split-token admin + independent standard user session), and Section 6 (`Win32_Process.GetOwnerSid` precheck) before running the commands below:

1. Confirm a split-token local administrator account (not built-in `Administrator` with `FilterAdministratorToken=0`) is signed in and running an **elevated** PowerShell 7 console, AND an **independent standard non-admin account** is signed in with an inert PowerShell process (`$PID` and `([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value`).
2. Build without VM opt-ins set:
   ```powershell
   dotnet restore tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --disable-parallel -m:1
   if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed ($LASTEXITCODE)" }
   dotnet build tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj --no-restore -m:1
   if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
   ```
3. Run the fixture preflight bootstrap (explicitly confirming the standard-user PID/SID per Section 6 first):
   ```powershell
   $env:WINFORGE_RUN_STAGING_SECURITY_TESTS = '1'
   $env:WINFORGE_DISPOSABLE_TEST_VM = '1'
   $env:WINFORGE_STAGING_VM_FIXTURE_ROOT = 'C:\WinForgeSecurityLab'
   $env:WINFORGE_STAGING_STANDARD_USER_PID = '<STANDARD_USER_PID>'
   $env:WINFORGE_STAGING_STANDARD_USER_SID = '<STANDARD_USER_SID>'
   pwsh -NoProfile -File tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1 -FixtureRoot $env:WINFORGE_STAGING_VM_FIXTURE_ROOT -DisposableVmConfirmed
   if ($LASTEXITCODE -ne 0) { throw "Fixture bootstrap failed ($LASTEXITCODE)" }
   ```

### 3. Single Execution Command (10 Acceptance Cases + 2 Diagnostic Cases)

```powershell
try {
    dotnet test tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj `
        --no-build -m:1 `
        --filter 'Category=StagingSecurity|Category=StagingSecurityDiagnostic' `
        --logger 'trx;LogFileName=m040a1-vm-combined.trx' `
        --logger 'console;verbosity=detailed' `
        --results-directory TestResults/M040A1-vm-combined
    if ($LASTEXITCODE -ne 0) { throw "Combined VM security suite exited $LASTEXITCODE" }
}
finally {
    Remove-Item Env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ErrorAction SilentlyContinue
    Remove-Item Env:WINFORGE_DISPOSABLE_TEST_VM -ErrorAction SilentlyContinue
    Remove-Item Env:WINFORGE_STAGING_VM_FIXTURE_ROOT -ErrorAction SilentlyContinue
    Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_PID -ErrorAction SilentlyContinue
    Remove-Item Env:WINFORGE_STAGING_STANDARD_USER_SID -ErrorAction SilentlyContinue
}
```

### 4. Read-Only Evidence Collection & Fixture Cleanup

1. Export `TestResults/M040A1-vm-combined/m040a1-vm-combined.trx` back to the dev PC (or inspect in place) and run:
   ```powershell
   pwsh -NoProfile -File scripts/vm-acceptance.ps1 -Mode AnalyzeTrx -TrxDirectory <exported-trx-dir>
   ```
2. Inspect `WinForge.DaclMaskAbExperiment.v1` (Arm A `0x00040000` vs Arm B `0x00060000`, pre/post `READ_CONTROL` DACL observations, direct `SetSecurityInfo` DWORD, and `CleanupVerified`) and `WinForge.LinkedTokenDiagnostic.v1` (`ElevationType`, `SessionId`, `Win32Error`, `HandleDisposedCleanly`).
3. Revert the disposable VM to its clean pre-fixture Hyper-V checkpoint after exporting the raw `.trx` (do not run manual recursive deletion against `C:\WinForgeSecurityLab`).

---

## Addendum 3: Clean `540ac03` Source Package (Supersedes `8641d64` Overlay)

Prepared on `2026-12-07` on development host `AGENT-01` (`C:\Users\agent-01\source\WinForge-dev`) strictly from committed Git revision `540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23` (`main`). Deployment execution remains **Disabled** (`IsDeploymentAuthorized => false`).

### 1. Why Clean Source Packaging Replaces the Partial Overlay

1. **Silent rollback prevention**: The historical `8641d64` partial overlay (`TestResults/m040a1-operator-package/m040a1-vm-overlay.zip`, SHA-256 `2238B104F44027CE2774B2E9E5EF6B3F9BF1A48A5AD13498AB6F9F96D102C762`) contains pre-Batch-2/3 versions of `src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicyProvider.cs` and `src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicySecurityInspector.cs`. Extracting it over `540ac03` would silently revert Batch 2/3 hardening (handle-based security inspection, `JsonSecurityValidator` UTF-8/surrogate validation, `LocalPathSecurityGuard`, `WindowsSystemHealthNative`, invariant UTC date parsing).
2. **Complete transitive dependency closure**: Both hardened files depend on `WinForge.Core.Security` and `WinForge.Platform.Windows.SystemHealth`, and `WinForge.Platform.Windows.Tests.csproj` compiles the complete 4-project closure (`src/WinForge.Core`, `src/WinForge.Modules.Apps`, `src/WinForge.Platform.Windows`, `tests/WinForge.Platform.Windows.Tests`) plus root build files (`.editorconfig`, `Directory.Build.props`, `NuGet.Config`, `global.json`).
3. **Strict provenance & hygiene**: `scripts/vm-acceptance.ps1 -Mode PreparePackage` reads product/test source exclusively from committed Git blobs (`git show <commit>:<path>`), excludes `.git/`, `.agents/`, `.codex/`, `TestResults/`, `publish/`, `bin/`, `obj/`, credentials, executables, installers, and trust material, and records every file's `sourceOrigin` (`committed` vs optional `working-tree-explicit`).

### 2. Verified `540ac03` Clean Source Package Artifacts

- **Package Directory**: `TestResults/m040a1-source-package-540ac03-20261207-145837`
- **Source Commit**: `540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23` (`main`)
- **Archive**: `m040a1-vm-source-package.zip` — SHA-256 `F2C1BB75F36D3C6802953F609F0ABFDFB6799A6E49D6CF9659AB966107792937`
- **Manifest**: `package-manifest.json` (`WinForge.VmAcceptanceSourcePackage` `schemaVersion: 2`, `packageType: CleanSourceBaseline`) — SHA-256 `0597137940CCE261D2C877799C15A75897F502C25A41895687A2E711CBB1E219`
- **Contents**: `149` committed files (`144` transitive closure files across 4 projects + `4` root build config files + `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md`), `0` working-tree overrides
- **Expected Suite Inventory**: `10` `Category=StagingSecurity` acceptance cases + `2` separate `Category=StagingSecurityDiagnostic` diagnostic cases (`12` VM-only tests)

### 3. Pre-Transfer Host Verification & Guest Extraction Verification

Before copying the archive to the disposable Hyper-V VM (e.g., on `YAVUZ` or operator Hyper-V host), verify archive SHA-256 and package contract against repository `HEAD`:

```powershell
pwsh -NoProfile -File scripts/vm-acceptance.ps1 -Mode VerifyPackage `
    -PackagePath TestResults/m040a1-source-package-540ac03-20261207-145837 `
    -ExpectedCommit 540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23 `
    -ExpectedArchiveSha256 F2C1BB75F36D3C6802953F609F0ABFDFB6799A6E49D6CF9659AB966107792937
if ($LASTEXITCODE -ne 0) { throw "VerifyPackage failed ($LASTEXITCODE)" }
```

> **Note on included vs. separate operator files**: `m040a1-vm-source-package.zip` contains the complete `149`-file committed `540ac03` build/test closure **including** `tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1`, `global.json`, `Directory.Build.props`, `NuGet.Config`, `.editorconfig`, and `docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md`. It intentionally omits Git history, credentials, NuGet package binaries, `scripts/vm-acceptance.ps1`, and this runbook (`docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md`). Keep this runbook on the operator host; if you also choose to copy `scripts/vm-acceptance.ps1` into a Git-less VM for standalone `-SkipGitCheck` verification, verify its SHA-256 independently before running it and supply both `-ExpectedCommit` and `-ExpectedArchiveSha256` (an internally consistent manifest alone is not independent provenance).

Inside the disposable Windows 11 VM, verify the archive SHA-256 **before** extracting `m040a1-vm-source-package.zip` into a **brand-new, uniquely named guest-local directory** (never overwrite an existing checkout or reuse a predictable temp directory), then verify the manifest metadata, every extracted file hash, and zero unexpected extra files before restoring or building:

```powershell
$expectedZipSha = 'F2C1BB75F36D3C6802953F609F0ABFDFB6799A6E49D6CF9659AB966107792937'
$expectedManifestSha = '0597137940CCE261D2C877799C15A75897F502C25A41895687A2E711CBB1E219'
$actualZipSha = (Get-FileHash -Algorithm SHA256 -LiteralPath .\m040a1-vm-source-package.zip).Hash
if ($actualZipSha -ne $expectedZipSha) { throw "Archive SHA-256 mismatch before extraction: expected $expectedZipSha, got $actualZipSha" }

$vmExtractRoot = Read-Host 'New unique empty guest-local directory for 540ac03 clean source package'
if (Test-Path -LiteralPath $vmExtractRoot) { throw 'Extract into a brand-new unique directory; never overwrite an existing checkout.' }
Expand-Archive -LiteralPath .\m040a1-vm-source-package.zip -DestinationPath $vmExtractRoot -ErrorAction Stop
Set-Location -LiteralPath $vmExtractRoot -ErrorAction Stop

$actualManifestSha = (Get-FileHash -Algorithm SHA256 -LiteralPath .\package-manifest.json).Hash
if ($actualManifestSha -ne $expectedManifestSha) { throw "Extracted manifest SHA-256 mismatch: expected $expectedManifestSha, got $actualManifestSha" }

$manifest = Get-Content -LiteralPath .\package-manifest.json -Raw | ConvertFrom-Json
if ($manifest.schemaType -ne 'WinForge.VmAcceptanceSourcePackage' -or $manifest.schemaVersion -ne 2) { throw 'Unexpected manifest schema.' }
if ($manifest.sourceCommit -ne '540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23') { throw "Unexpected sourceCommit: $($manifest.sourceCommit)" }
if ($manifest.deploymentExecution -ne 'Disabled') { throw 'Deployment execution must remain Disabled.' }
if ($manifest.provenanceSummary.totalFileCount -ne 149 -or $manifest.provenanceSummary.explicitWorkingTreeFileCount -ne 0 -or @($manifest.files).Count -ne 149) {
    throw 'Unexpected manifest file count or working-tree override count.'
}
$expectedPaths = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $manifest.files) {
    [void]$expectedPaths.Add($entry.path)
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $entry.path).Hash
    if ($actual -ne $entry.sha256) { throw "SHA-256 mismatch for $($entry.path): expected $($entry.sha256), got $actual" }
}
$rootPrefix = (Get-Location).Path.TrimEnd('\') + '\'
foreach ($diskFile in (Get-ChildItem -LiteralPath . -Recurse -File)) {
    $rel = ($diskFile.FullName.Substring($rootPrefix.Length) -replace '\\', '/')
    if ($rel -ne 'package-manifest.json' -and -not $expectedPaths.Contains($rel)) {
        throw "Unexpected extra unmanifested file extracted: $rel"
    }
}
```

### 4. Disposable-VM Build, Preflight, Execution & TRX Analysis

1. Follow Section 2 (clean pre-fixture Hyper-V checkpoint), Section 5 (split-token local admin + independent standard-user inert shell), and Section 6 (`Win32_Process.GetOwnerSid` precheck).
2. With all five `WINFORGE_*` opt-in environment variables absent, restore and build `tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj` (same commands as Addendum 2 §2 step 2).
3. Run `Prepare-StagingSecurityVmFixture.ps1` and the combined `Category=StagingSecurity|Category=StagingSecurityDiagnostic` command (same commands as Addendum 2 §2 step 3 and §3, writing to a fresh `TestResults/M040A1-vm-540ac03` directory and clearing all five env vars in `finally`).
4. Export the raw `.trx` off the VM before restoring the pre-fixture Hyper-V checkpoint, then analyze on the dev PC:
   ```powershell
   pwsh -NoProfile -File scripts/vm-acceptance.ps1 -Mode AnalyzeTrx -TrxDirectory <exported-trx-dir>
   ```
   `AnalyzeTrx` reports the `10` `StagingSecurity` acceptance cases, the `2` `StagingSecurityDiagnostic` diagnostic cases, and any preparation-only observations separately. Deployment execution remains **Disabled** regardless of staging TRX outcomes until separate M040A.1 human evidence sign-off and M040B launch-boundary authorization pass.
