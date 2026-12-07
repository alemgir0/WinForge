<#
.SYNOPSIS
    Deterministic quality gate runner for WinForge v2.

.DESCRIPTION
    Supports four verification levels:
      - Fast:            Focused project build, focused safe tests, whitespace/diff check.
      - Module:          Module build, module tests, App tests, architecture boundary checks.
      - FullSafe:        Solution restore, build (0 warnings), full safe test suite + skip inventory,
                         architecture checks, changed-file hygiene check.
      - SecurityRelease: FullSafe + NuGet vulnerability audit, secret scan, security classification,
                         and release integrity summary (via scripts/security-audit.ps1).

    Explicitly checks native exit codes after every command. Never enables VM-only tests.
#>
[CmdletBinding()]
param(
    [ValidateSet('Fast', 'Module', 'FullSafe', 'SecurityRelease')]
    [string]$Level = 'FullSafe',

    [ValidateSet('Core', 'Platform', 'Printers', 'Apps', 'Network', 'System', 'Windows', 'Logs', 'App')]
    [string]$Module,

    [string]$Project,
    [string]$Filter,
    [switch]$SkipRestore,
    [switch]$CollectCoverage,
    [switch]$AllowWarnings
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot 'WinForge.slnx'
$testSafeScript = Join-Path $PSScriptRoot 'test-safe.ps1'
$securityAuditScript = Join-Path $PSScriptRoot 'security-audit.ps1'

function Invoke-CheckedDotnet {
    param(
        [Parameter(Mandatory)][string[]]$Arguments,
        [switch]$FailOnWarnings
    )
    Write-Host ">> dotnet $($Arguments -join ' ')" -ForegroundColor DarkCyan
    $output = & dotnet @Arguments 2>&1
    $code = $LASTEXITCODE
    foreach ($line in $output) { Write-Host $line }
    if ($code -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $code."
    }
    if ($FailOnWarnings) {
        $warnings = @($output | Where-Object { $_ -match ':\s+warning\s+[A-Z]+\d+\s*:' })
        if ($warnings.Count -gt 0) {
            throw "Build produced $($warnings.Count) compiler/analyzer warning(s). Investigate warnings rather than ignoring them."
        }
    }
}

function Test-ArchitectureBoundaries {
    Write-Host '==> Checking WinForge architecture boundaries...' -ForegroundColor Cyan
    $violations = New-Object System.Collections.Generic.List[string]

    # 1. WinForge.Core must not reference Platform.Windows, App, Modules, or WPF
    $coreCsproj = Join-Path $repoRoot 'src\WinForge.Core\WinForge.Core.csproj'
    $coreXml = Get-Content -LiteralPath $coreCsproj -Raw
    if ($coreXml -match 'WinForge\.Platform\.Windows|WinForge\.App|WinForge\.Modules\.|<UseWPF>\s*true\s*</UseWPF>') {
        $violations.Add('WinForge.Core references Platform/App/Modules or enables WPF.')
    }

    # 2. Modules.* must only reference WinForge.Core (never Platform.Windows, App, or sibling Modules.*)
    Get-ChildItem (Join-Path $repoRoot 'src') -Directory -Filter 'WinForge.Modules.*' | ForEach-Object {
        $csproj = Get-ChildItem $_.FullName -Filter '*.csproj' -File | Select-Object -First 1
        if ($csproj) {
            $xml = Get-Content -LiteralPath $csproj.FullName -Raw
            if ($xml -match 'WinForge\.Platform\.Windows|WinForge\.App|WinForge\.Modules\.|<UseWPF>\s*true\s*</UseWPF>') {
                $violations.Add("$($csproj.Name) violates dependency direction (references Platform.Windows/App/Modules.* or WPF).")
            }
        }
    }

    # 3. WinForge.Platform.Windows must not reference App or Modules.*
    $platCsproj = Join-Path $repoRoot 'src\WinForge.Platform.Windows\WinForge.Platform.Windows.csproj'
    $platXml = Get-Content -LiteralPath $platCsproj -Raw
    if ($platXml -match 'WinForge\.App|WinForge\.Modules\.') {
        $violations.Add('WinForge.Platform.Windows references App or Modules.* (circular/inverted dependency).')
    }

    # 4. P/Invoke ([DllImport] / [LibraryImport]) must stay isolated in WinForge.Platform.Windows (or Security test harness)
    $nonPlatformSrc = Get-ChildItem (Join-Path $repoRoot 'src') -Recurse -Filter '*.cs' | Where-Object {
        $_.FullName -notmatch '\\(bin|obj)\\' -and $_.FullName -notmatch '\\WinForge\.Platform\.Windows\\'
    }
    foreach ($file in $nonPlatformSrc) {
        $hit = Select-String -LiteralPath $file.FullName -Pattern '\[(DllImport|LibraryImport)\b' -ErrorAction SilentlyContinue
        if ($hit) {
            $rel = $file.FullName.Substring($repoRoot.Length + 1)
            $violations.Add("P/Invoke declaration found outside WinForge.Platform.Windows: $rel")
        }
    }

    if ($violations.Count -gt 0) {
        foreach ($v in $violations) {
            Write-Host "  [ARCH VIOLATION] $v" -ForegroundColor Red
        }
        throw "Architecture boundary verification failed with $($violations.Count) violation(s)."
    }
    Write-Host '  [OK] Architecture boundaries verified.' -ForegroundColor Green
}

function Test-GitDiffHygiene {
    Write-Host '==> Checking Git whitespace/diff hygiene...' -ForegroundColor Cyan
    & git -C $repoRoot diff --check
    if ($LASTEXITCODE -ne 0) {
        throw "git diff --check reported whitespace/line-ending issues (exit code $LASTEXITCODE)."
    }
    Write-Host '  [OK] git diff --check passed.' -ForegroundColor Green
}

$moduleMap = @{
    Core     = @{ Src = 'src\WinForge.Core\WinForge.Core.csproj';                     Test = 'tests\WinForge.Core.Tests\WinForge.Core.Tests.csproj' }
    Platform = @{ Src = 'src\WinForge.Platform.Windows\WinForge.Platform.Windows.csproj'; Test = 'tests\WinForge.Platform.Windows.Tests\WinForge.Platform.Windows.Tests.csproj' }
    Printers = @{ Src = 'src\WinForge.Modules.Printers\WinForge.Modules.Printers.csproj'; Test = 'tests\WinForge.Modules.Printers.Tests\WinForge.Modules.Printers.Tests.csproj' }
    Apps     = @{ Src = 'src\WinForge.Modules.Apps\WinForge.Modules.Apps.csproj';       Test = 'tests\WinForge.Modules.Apps.Tests\WinForge.Modules.Apps.Tests.csproj' }
    Network  = @{ Src = 'src\WinForge.Modules.Network\WinForge.Modules.Network.csproj'; Test = 'tests\WinForge.Modules.Network.Tests\WinForge.Modules.Network.Tests.csproj' }
    System   = @{ Src = 'src\WinForge.Modules.SystemHealth\WinForge.Modules.SystemHealth.csproj'; Test = 'tests\WinForge.Modules.SystemHealth.Tests\WinForge.Modules.SystemHealth.Tests.csproj' }
    Windows  = @{ Src = 'src\WinForge.Modules.Windows\WinForge.Modules.Windows.csproj'; Test = 'tests\WinForge.Modules.Windows.Tests\WinForge.Modules.Windows.Tests.csproj' }
    Logs     = @{ Src = 'src\WinForge.Modules.Logs\WinForge.Modules.Logs.csproj';       Test = 'tests\WinForge.Modules.Logs.Tests\WinForge.Modules.Logs.Tests.csproj' }
    App      = @{ Src = 'src\WinForge.App\WinForge.App.csproj';                       Test = 'tests\WinForge.App.Tests\WinForge.App.Tests.csproj' }
}

$failWarn = -not $AllowWarnings

switch ($Level) {
    'Fast' {
        $rawProject = if ($Project) { $Project } elseif ($Module) { $moduleMap[$Module].Test } else { $null }
        $resolvedProject = if ($rawProject -and -not [System.IO.Path]::IsPathRooted($rawProject)) { Join-Path $repoRoot $rawProject } else { $rawProject }
        $targetBuild = if ($resolvedProject) { $resolvedProject } else { $solutionPath }
        $buildArgs = @('build', $targetBuild, '-m:1')
        if ($SkipRestore) { $buildArgs += '--no-restore' }
        Invoke-CheckedDotnet -Arguments $buildArgs -FailOnWarnings:$failWarn

        $testArgs = @{ NoBuild = $true }
        if ($resolvedProject) { $testArgs['Project'] = $resolvedProject }
        if ($Filter) { $testArgs['Filter'] = $Filter }
        & $testSafeScript @testArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Test-GitDiffHygiene
    }

    'Module' {
        if (-not $Module) {
            throw 'Level=Module requires -Module <Core|Platform|Printers|Apps|Network|System|Windows|Logs|App>.'
        }
        $m = $moduleMap[$Module]
        $buildTargets = @($m.Test)
        if ($Module -ne 'App') {
            $buildTargets += $moduleMap['App'].Test
        }
        foreach ($target in $buildTargets) {
            $bArgs = @('build', (Join-Path $repoRoot $target), '-m:1')
            if ($SkipRestore) { $bArgs += '--no-restore' }
            Invoke-CheckedDotnet -Arguments $bArgs -FailOnWarnings:$failWarn
        }

        Test-ArchitectureBoundaries

        foreach ($target in $buildTargets) {
            $tArgs = @{ Project = $target; NoBuild = $true }
            if ($Filter -and $target -eq $m.Test) { $tArgs['Filter'] = $Filter }
            & $testSafeScript @tArgs
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }

        Test-GitDiffHygiene
    }

    'FullSafe' {
        if (-not $SkipRestore) {
            Invoke-CheckedDotnet -Arguments @('restore', $solutionPath, '--disable-parallel', '-m:1', '-nr:false')
        }
        Invoke-CheckedDotnet -Arguments @('build', $solutionPath, '--no-restore', '-m:1') -FailOnWarnings:$failWarn
        Test-ArchitectureBoundaries

        $tArgs = @{ NoBuild = $true; CollectCoverage = $CollectCoverage.IsPresent }
        if ($Filter) { $tArgs['Filter'] = $Filter }
        & $testSafeScript @tArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Test-GitDiffHygiene
        Write-Host '==> Changed-file inventory (git status --short):' -ForegroundColor Cyan
        & git -C $repoRoot status --short
        if ($LASTEXITCODE -ne 0) { throw "git status failed with exit code $LASTEXITCODE." }
    }

    'SecurityRelease' {
        if (-not $SkipRestore) {
            Invoke-CheckedDotnet -Arguments @('restore', $solutionPath, '--disable-parallel', '-m:1', '-nr:false')
        }
        Invoke-CheckedDotnet -Arguments @('build', $solutionPath, '--no-restore', '-m:1') -FailOnWarnings:$failWarn
        Test-ArchitectureBoundaries

        & $testSafeScript -NoBuild -CollectCoverage:$CollectCoverage.IsPresent
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Test-GitDiffHygiene

        & $securityAuditScript -SkipRestore:$SkipRestore.IsPresent
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}

Write-Host "Validation level '$Level' completed successfully." -ForegroundColor Green
exit 0
