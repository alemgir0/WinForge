# WinForge Test Gating & Categories Reference

Discovered directly from `tests/WinForge.Platform.Windows.Tests/` source files.

## Environment-Variable Gates (Keep Unset on Dev PC by Default)

| Environment Variable | Source File | What It Gates | Dev-PC Policy |
| --- | --- | --- | --- |
| `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS` | `WindowsIntegrationFactAttribute.cs` | Live Windows integration tests (read-only + elevated printer mutations) | Unset by default; opt-in only for explicit narrow read-only categories |
| `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS` | `WindowsOfflinePackageBuilderPlatformTests.cs` | Live `winget.exe download` network test (`Category=LivePackageDownload`) | Unset by default |
| `WINFORGE_RUN_STAGING_SECURITY_TESTS` | `WindowsSecureStagingSecurityIntegrationTests.cs` | All 10 `Category=StagingSecurity` adversarial filesystem/token tests | **NEVER set on dev PC** (disposable VM only) |
| `WINFORGE_DISPOSABLE_TEST_VM` | `Security/StagingSecurityVmEnvironment.cs` | Operator disposable-VM assertion | **NEVER set on dev PC** |
| `WINFORGE_STAGING_VM_FIXTURE_ROOT` | `Security/StagingSecurityVmEnvironment.cs` | Protected `<drive>:\WinForgeSecurityLab` path | **NEVER set on dev PC** |
| `WINFORGE_STAGING_STANDARD_USER_PID` | `Security/StagingSecurityVmEnvironment.cs` | Live independent standard-user process PID | **NEVER set on dev PC** |
| `WINFORGE_STAGING_STANDARD_USER_SID` | `Security/StagingSecurityVmEnvironment.cs` | Expected SID of independent standard account | **NEVER set on dev PC** |
| `WINFORGE_RUN_OFFLINE_INSTALL_TESTS` | Historical defensive clear (`MILESTONE_040A1_REPORT.md`) | Reserved/cleared defensively by safe test runner | Always unset |

## Observed xUnit Trait Categories

- `Category=ReadOnlySecurityContext` (`StagingSecurityHarnessDecisionTests.cs` — safe read-only current-token observation; runs by default)
- `Category=ReadOnlyAppsInventory` (`WindowsInstalledApplicationInventoryProviderIntegrationTests.cs` — read-only HKLM/HKCU scan; requires `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1`)
- `Category=ReadOnlyWinGetCatalog` (`WindowsWinGetCatalogProviderIntegrationTests.cs` — live WinGet COM catalog query; touches WinGet cache; requires `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1`)
- `Category=ReadOnlyOfflineInventory` (`WindowsOfflineInventoryIntegrationTests.cs` — read-only export/import round-trip; requires `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1`)
- `Category=ReadOnlyPackageVerification` (`WindowsOfflinePackageVerificationPlatformTests.cs` — read-only offline package verification; requires `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1`)
- `Category=ReadOnlyDeploymentSecurity` (`WindowsTrustedSignerPolicySecurityTests.cs` — read-only policy security check; requires `WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS=1`)
- `Category=LivePackageDownload` (`WindowsOfflinePackageBuilderPlatformTests.cs` — live network download; requires `WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS=1`)
- `Category=StagingSecurity` (`WindowsSecureStagingSecurityIntegrationTests.cs` — **10 VM-only adversarial cases**; requires disposable VM + elevated runner + 5 env vars)

## Safe Verification Commands

```powershell
# Safe default full suite (recommended)
pwsh -NoProfile -File scripts/test-safe.ps1

# Focused filter on a single project
pwsh -NoProfile -File scripts/test-safe.ps1 -Project tests/WinForge.Modules.Apps.Tests/WinForge.Modules.Apps.Tests.csproj -Filter "FullyQualifiedName~OfflinePackageVerification"
```
