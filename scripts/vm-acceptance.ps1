<#
.SYNOPSIS
    Operator-only helper scaffold for Milestone 040A.1 disposable-VM acceptance
    overlay manifests and returned TRX evidence analysis.

.DESCRIPTION
    STRICT SAFETY BOUNDARY:
      - This script NEVER executes Prepare-StagingSecurityVmFixture.ps1.
      - This script NEVER sets VM security opt-in environment variables.
      - This script NEVER runs Category=StagingSecurity tests on the dev PC.
      - This script NEVER modifies docs/MILESTONE_040A1_SECURITY_EVIDENCE.json.

    Supported read-only modes:
      - PrepareOverlay: Computes exact Git HEAD/status + SHA-256 manifest of the
        M040A.1 production and test harness files into TestResults/vm-overlay-<stamp>/
        (and optional ZIP archive when -CreateZip is passed).
      - AnalyzeTrx: Parses returned VM .trx files per individual UnitTestResult,
        checks all 10 Category=StagingSecurity methods, verifies 0 failures and
        0 skips, extracts emitted JSON evidence lines, and reports honest
        classification without fabricating acceptance.
#>
[CmdletBinding()]
param(
    [ValidateSet('PrepareOverlay', 'AnalyzeTrx')]
    [string]$Mode = 'PrepareOverlay',

    [string]$OutputDirectory,
    [string]$TrxDirectory,
    [switch]$CreateZip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

$expectedStagingTests = @(
    'RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames',
    'RealHardlinkAlias_IsDetectedThroughHandleMetadata',
    'RealUserWritableTemporaryRoot_IsRejectedWithoutRepair',
    'RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose',
    'RealProtectedCreationCopyRevalidationAndOwnedCleanup',
    'RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories',
    'RealSymlinkedStagingRoot_IsRejected',
    'SeparateStandardUserAccountAdversarialFixture_NotProvisioned',
    'IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect',
    'IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights'
)

$m040a1KeyFiles = @(
    'global.json',
    'src/WinForge.Core/Apps/OfflineDeploymentSecurityModels.cs',
    'src/WinForge.Core/Apps/SecureDeploymentStagingModels.cs',
    'src/WinForge.Modules.Apps/OfflineDeploymentSecurityPreflight.cs',
    'src/WinForge.Modules.Apps/SecureOfflinePackageStagingService.cs',
    'src/WinForge.Platform.Windows/Apps/SecureStagingFileSystem.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsSecureDeploymentStagingProvider.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicyProvider.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicySecurityInspector.cs',
    'tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj',
    'tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs',
    'tests/WinForge.Platform.Windows.Tests/StagingSecurityHarnessDecisionTests.cs',
    'tests/WinForge.Platform.Windows.Tests/Security/Prepare-StagingSecurityVmFixture.ps1',
    'tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityVmEnvironment.cs',
    'tests/WinForge.Platform.Windows.Tests/Security/StagingSecurityTestNative.cs',
    'tests/WinForge.Platform.Windows.Tests/Security/StagingAccessEvidence.cs',
    'docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md',
    'docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md'
)

if ($Mode -eq 'PrepareOverlay') {
    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $OutputDirectory = Join-Path $repoRoot "TestResults\vm-overlay-$stamp"
    }
    elseif (-not [System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $OutputDirectory = Join-Path $repoRoot $OutputDirectory
    }
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

    $branch = (& git -C $repoRoot branch --show-current).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'git branch failed.' }
    $head = (& git -C $repoRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'git rev-parse HEAD failed.' }

    $entries = @()
    foreach ($rel in $m040a1KeyFiles) {
        $abs = Join-Path $repoRoot ($rel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $abs)) {
            throw "Required M040A.1 file missing: $rel"
        }
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $abs).Hash
        $size = (Get-Item -LiteralPath $abs).Length
        $entries += [ordered]@{
            path   = $rel
            bytes  = $size
            sha256 = $hash
        }
    }

    $manifest = [ordered]@{
        schemaType          = 'WinForge.VmAcceptanceOverlayManifest'
        schemaVersion       = 1
        generatedUtc        = (Get-Date).ToUniversalTime().ToString('o')
        branch              = $branch
        headCommit          = $head
        deploymentExecution = 'Disabled'
        expectedCaseCount   = $expectedStagingTests.Count
        files               = $entries
    }

    $manifestPath = Join-Path $OutputDirectory 'overlay-manifest.json'
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    Write-Host "[OK] Wrote SHA-256 manifest ($($entries.Count) files): $manifestPath" -ForegroundColor Green

    if ($CreateZip) {
        $stagingDir = Join-Path $OutputDirectory 'staging'
        New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
        foreach ($rel in $m040a1KeyFiles) {
            $src = Join-Path $repoRoot ($rel -replace '/', '\')
            $dst = Join-Path $stagingDir ($rel -replace '/', '\')
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
            Copy-Item -LiteralPath $src -Destination $dst -Force
        }
        Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $stagingDir 'overlay-manifest.json') -Force
        $zipPath = Join-Path $OutputDirectory 'm040a1-vm-overlay.zip'
        if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        Compress-Archive -Path (Join-Path $stagingDir '*') -DestinationPath $zipPath -Force
        Remove-Item -LiteralPath $stagingDir -Recurse -Force
        $zipHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash
        Write-Host "[OK] Created overlay ZIP: $zipPath (SHA-256: $zipHash)" -ForegroundColor Green
    }

    Write-Host 'Next operator step: follow docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md inside the disposable Hyper-V VM.' -ForegroundColor Cyan
    exit 0
}

if ($Mode -eq 'AnalyzeTrx') {
    if ([string]::IsNullOrWhiteSpace($TrxDirectory)) {
        throw 'Mode=AnalyzeTrx requires -TrxDirectory <path-to-exported-vm-trx-folder>.'
    }
    $resolvedDir = if ([System.IO.Path]::IsPathRooted($TrxDirectory)) { $TrxDirectory } else { Join-Path $repoRoot $TrxDirectory }
    if (-not (Test-Path -LiteralPath $resolvedDir)) {
        throw "TRX directory not found: $resolvedDir"
    }

    $trxFiles = @(Get-ChildItem -LiteralPath $resolvedDir -Filter '*.trx' -File | Sort-Object Name)
    if ($trxFiles.Count -eq 0) {
        throw "No .trx files found in $resolvedDir."
    }

    $outcomes = New-Object System.Collections.Generic.List[object]
    $jsonEvidenceCount = 0
    $blockedRows = 0

    foreach ($file in $trxFiles) {
        [xml]$doc = Get-Content -LiteralPath $file.FullName -Raw
        foreach ($res in $doc.SelectNodes("//*[local-name()='UnitTestResult']")) {
            $outcomes.Add([pscustomobject]@{
                Trx      = $file.Name
                TestName = $res.testName
                Outcome  = $res.outcome
                Duration = $res.duration
            })
        }
        foreach ($stdout in $doc.SelectNodes("//*[local-name()='StdOut']")) {
            foreach ($line in ($stdout.InnerText -split '\r?\n')) {
                $trimmed = $line.Trim()
                if ($trimmed.StartsWith('{') -and $trimmed.EndsWith('}')) {
                    $jsonEvidenceCount++
                    if ($trimmed -match 'SecurityBoundaryBlocked') { $blockedRows++ }
                }
            }
        }
    }

    Write-Host '=== Returned VM TRX Outcome Inventory ===' -ForegroundColor Cyan
    $outcomes | Format-Table -AutoSize

    $missing = @()
    $notPassed = @()
    foreach ($expected in $expectedStagingTests) {
        $matches = @($outcomes | Where-Object { $_.TestName -eq $expected -or $_.TestName -like "*.$expected" })
        if ($matches.Count -eq 0) {
            $missing += $expected
        }
        elseif (@($matches | Where-Object { $_.Outcome -ne 'Passed' }).Count -gt 0) {
            $notPassed += "$expected ($(($matches.Outcome | Sort-Object -Unique) -join ','))"
        }
    }

    Write-Host "JSON evidence lines observed: $jsonEvidenceCount | SecurityBoundaryBlocked mentions: $blockedRows"
    if ($missing.Count -gt 0 -or $notPassed.Count -gt 0 -or $blockedRows -gt 0) {
        if ($missing.Count -gt 0) { Write-Host "Missing expected cases: $($missing -join ', ')" -ForegroundColor Red }
        if ($notPassed.Count -gt 0) { Write-Host "Non-passed cases (Skip is NotExecuted): $($notPassed -join '; ')" -ForegroundColor Red }
        if ($blockedRows -gt 0) { Write-Host "SecurityBoundaryBlocked detected in stdout evidence." -ForegroundColor Red }
        Write-Host 'Classification: INCOMPLETE / NOT ACCEPTED (retain SecurityBoundaryPartial; deployment remains Disabled).' -ForegroundColor Yellow
        exit 1
    }

    Write-Host 'All 10 expected Category=StagingSecurity cases reported Passed with 0 skips and 0 SecurityBoundaryBlocked rows.' -ForegroundColor Green
    Write-Host 'NOTE: Automated TRX parsing supports operator review; human evidence sign-off & separate M040B launch review remain mandatory.' -ForegroundColor Cyan
    exit 0
}
