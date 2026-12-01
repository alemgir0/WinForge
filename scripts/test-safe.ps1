<#
.SYNOPSIS
    Runs the WinForge safe automated test suite with all live/VM opt-in
    environment variables cleared for the child test execution only.

.DESCRIPTION
    - Never modifies persistent machine or user environment variables.
    - Clears all WinForge live-integration, live-download, and VM-security
      environment variables inside the current process scope and restores
      their prior values in finally.
    - Checks native dotnet exit codes explicitly on every invocation.
    - Writes separate per-project TRX files so multi-project solution runs
      never overwrite each other, and prints an exact per-assembly count and
      skipped-test inventory parsed directly from TRX XML.
#>
[CmdletBinding()]
param(
    [string]$Project,
    [string]$Filter,
    [switch]$NoBuild,
    [switch]$CollectCoverage,
    [string]$ResultsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot 'WinForge.slnx'

$optInVars = @(
    'WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS',
    'WINFORGE_RUN_PACKAGE_DOWNLOAD_TESTS',
    'WINFORGE_RUN_OFFLINE_INSTALL_TESTS',
    'WINFORGE_RUN_STAGING_SECURITY_TESTS',
    'WINFORGE_DISPOSABLE_TEST_VM',
    'WINFORGE_STAGING_VM_FIXTURE_ROOT',
    'WINFORGE_STAGING_STANDARD_USER_PID',
    'WINFORGE_STAGING_STANDARD_USER_SID'
)

if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $ResultsDirectory = Join-Path $repoRoot "TestResults\safe-$stamp"
}
elseif (-not [System.IO.Path]::IsPathRooted($ResultsDirectory)) {
    $ResultsDirectory = Join-Path $repoRoot $ResultsDirectory
}

New-Item -ItemType Directory -Force -Path $ResultsDirectory | Out-Null

# Resolve test projects
$testProjects = @()
if (-not [string]::IsNullOrWhiteSpace($Project)) {
    $resolved = if ([System.IO.Path]::IsPathRooted($Project)) { $Project } else { Join-Path $repoRoot $Project }
    if (-not (Test-Path -LiteralPath $resolved)) {
        throw "Test project not found: $resolved"
    }
    $testProjects = @($resolved)
}
else {
    [xml]$slnx = Get-Content -LiteralPath $solutionPath -Raw
    $paths = @($slnx.SelectNodes("//Project/@Path") | ForEach-Object { $_.Value } | Where-Object { $_ -like 'tests/*' -or $_ -like 'tests\*' })
    if ($paths.Count -eq 0) {
        throw "No test projects found in $solutionPath."
    }
    $testProjects = @($paths | ForEach-Object { Join-Path $repoRoot $_ })
}

# Preserve and clear process-scoped opt-in variables (never touches machine/user env)
$savedEnv = @{}
foreach ($name in $optInVars) {
    $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $null, 'Process')
}

$overallExit = 0
$summaries = New-Object System.Collections.Generic.List[object]
$skippedDetails = New-Object System.Collections.Generic.List[object]

try {
    foreach ($projPath in $testProjects) {
        $projName = [System.IO.Path]::GetFileNameWithoutExtension($projPath)
        $trxName = "$projName.trx"
        $projResultsDir = Join-Path $ResultsDirectory $projName
        New-Item -ItemType Directory -Force -Path $projResultsDir | Out-Null

        $dotnetArgs = @(
            'test',
            $projPath,
            '-m:1',
            '--logger', "trx;LogFileName=$trxName",
            '--results-directory', $projResultsDir
        )
        if ($NoBuild) { $dotnetArgs += '--no-build' }
        if (-not [string]::IsNullOrWhiteSpace($Filter)) {
            $dotnetArgs += @('--filter', $Filter)
        }
        if ($CollectCoverage) {
            $dotnetArgs += @('--collect:XPlat Code Coverage')
        }

        Write-Host "==> Running safe tests: $projName" -ForegroundColor Cyan
        & dotnet @dotnetArgs
        $exitCode = $LASTEXITCODE
        if ($exitCode -ne 0) {
            Write-Host "  [FAIL] dotnet test exited with code $exitCode for $projName" -ForegroundColor Red
            $overallExit = if ($overallExit -eq 0) { $exitCode } else { $overallExit }
        }

        $trxPath = Join-Path $projResultsDir $trxName
        if (-not (Test-Path -LiteralPath $trxPath)) {
            Write-Host "  [WARN] Expected TRX not generated for $projName ($trxPath)" -ForegroundColor Yellow
            $summaries.Add([pscustomobject]@{
                Assembly = $projName
                Passed   = 0
                Failed   = 0
                Skipped  = 0
                Total    = 0
                ExitCode = $exitCode
            })
            if ($exitCode -eq 0 -and [string]::IsNullOrWhiteSpace($Filter)) {
                $overallExit = 1
            }
            continue
        }

        [xml]$trx = Get-Content -LiteralPath $trxPath -Raw
        $results = @($trx.SelectNodes("//*[local-name()='UnitTestResult']"))
        $passed = @($results | Where-Object { $_.outcome -eq 'Passed' }).Count
        $failed = @($results | Where-Object { $_.outcome -eq 'Failed' }).Count
        $skipped = @($results | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'Skipped' }).Count
        $total = $results.Count

        foreach ($row in ($results | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'Skipped' })) {
            $msgNode = $row.SelectSingleNode(".//*[local-name()='Message']")
            $reason = if ($null -ne $msgNode -and -not [string]::IsNullOrWhiteSpace($msgNode.InnerText)) {
                $msgNode.InnerText.Trim()
            } else {
                '(no skip message recorded)'
            }
            $skippedDetails.Add([pscustomobject]@{
                Assembly = $projName
                TestName = $row.testName
                Reason   = $reason
            })
        }

        $summaries.Add([pscustomobject]@{
            Assembly = $projName
            Passed   = $passed
            Failed   = $failed
            Skipped  = $skipped
            Total    = $total
            ExitCode = $exitCode
        })

        if ($failed -gt 0 -and $overallExit -eq 0) {
            $overallExit = 1
        }
    }
}
finally {
    foreach ($name in $optInVars) {
        [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process')
    }
}

Write-Host ''
Write-Host '=== Safe Test Suite Summary (TRX Verified) ===' -ForegroundColor Cyan
$summaries | Format-Table -AutoSize

$totalPassed = ($summaries | Measure-Object -Property Passed -Sum).Sum
$totalFailed = ($summaries | Measure-Object -Property Failed -Sum).Sum
$totalSkipped = ($summaries | Measure-Object -Property Skipped -Sum).Sum
$totalCount = ($summaries | Measure-Object -Property Total -Sum).Sum

Write-Host "TOTAL: Passed=$totalPassed | Failed=$totalFailed | Skipped(NotExecuted)=$totalSkipped | Total=$totalCount"
Write-Host "TRX Results Directory: $ResultsDirectory"

if ($skippedDetails.Count -gt 0) {
    Write-Host ''
    Write-Host '=== Skipped (NotExecuted) Inventory by Reason ===' -ForegroundColor Yellow
    $skippedDetails | Group-Object -Property Reason | Sort-Object -Property Count -Descending | ForEach-Object {
        Write-Host ("  [{0,3}] {1}" -f $_.Count, $_.Name)
    }
}

if ($overallExit -ne 0) {
    Write-Host "Safe test suite FAILED (exit code $overallExit)." -ForegroundColor Red
    exit $overallExit
}

if ($totalCount -eq 0) {
    Write-Host 'Safe test suite executed 0 tests; failing closed.' -ForegroundColor Red
    exit 1
}

Write-Host 'Safe test suite PASSED (dev-PC safe scope; VM-only security tests remain NotExecuted).' -ForegroundColor Green
exit 0
