<#
.SYNOPSIS
    Runs WinForge security and release-integrity checks without disabling
    NuGet Audit or enabling VM-only security tests.

.DESCRIPTION
    Performs:
      1. NuGet vulnerability & transitive dependency audit (reports UNAVAILABLE
         instead of PASSED if the remote advisory feed cannot be reached).
      2. Secret & sensitive-data scan (gitleaks from the repo root with the repo-relative
         .gitleaks.toml, plus a deterministic built-in pattern scan across source, scripts,
         and docs). With -RequireGitleaks (validate.ps1 -Level SecurityRelease) a missing
         gitleaks is BLOCKED, never PASSED by the built-in scan alone. The built-in scan uses the same
         repo-relative exclusions as .gitleaks.toml, and any Git-TRACKED file under a gitleaks-excluded
         path is a hard failure (excluded paths may only hold generated, untracked output).
      3. Security-test gating & fail-closed invariant verification.
      4. Release reproducibility & integrity configuration checks.
#>
[CmdletBinding()]
param(
    [switch]$SkipRestore,
    [switch]$FailOnAuditUnavailable,
    [switch]$RequireGitleaks,
    [string]$VmPackagePath,
    # Test hooks (tests/Test-GitleaksScope.ps1): scan another repository root and run only section 2.
    [string]$RepositoryRoot,
    [switch]$SecretScanOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = if ($RepositoryRoot) { (Resolve-Path -LiteralPath $RepositoryRoot).Path.TrimEnd('\') } else { Split-Path -Parent $PSScriptRoot }

function Get-GitleaksAllowlistPathRegexes {
    # Reads the allowlist path regexes (single-line TOML arrays of ''' literals) from .gitleaks.toml.
    param([string]$ConfigPath)
    $result = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) { return ,$result.ToArray() }
    $text = [System.IO.File]::ReadAllText($ConfigPath)
    foreach ($m in [regex]::Matches($text, "(?m)^\s*paths\s*=\s*\[\s*(?<items>(?:'''.*?'''\s*,?\s*)+)\]\s*$")) {
        foreach ($item in [regex]::Matches($m.Groups['items'].Value, "'''(?<re>.*?)'''")) { $result.Add($item.Groups['re'].Value) }
    }
    return ,$result.ToArray()
}

function Get-GitTrackedPaths {
    # NUL-separated, UTF-8 'git ls-files' (repo-relative, '/' separators). Returns $null when git fails.
    param([string]$Root)
    $git = Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $git) { return $null }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $git.Source
    $psi.Arguments = '-C "' + $Root + '" ls-files -z'
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $p = [System.Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $null = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { return $null }
    # char[] overload: .NET Framework (PS 5.1) has no Split(char, StringSplitOptions); it would bind Split(params char[]).
    return ,@($stdout.Result.Split([char[]]@([char]0), [System.StringSplitOptions]::RemoveEmptyEntries))
}
$solutionPath = Join-Path $repoRoot 'WinForge.slnx'

$auditStatus = 'UNKNOWN'
$secretStatus = 'PASSED'
$invariantStatus = 'PASSED'
$integrityStatus = 'PASSED'
$vmPackageStatus = 'NOT_CHECKED'
$hardFailures = New-Object System.Collections.Generic.List[string]

if ($SecretScanOnly) { $auditStatus = 'SKIPPED' } else {
Write-Host '=== 1. NuGet Vulnerability & Transitive Dependency Audit ===' -ForegroundColor Cyan
$vulnOutput = & dotnet package list --project $solutionPath --vulnerable --include-transitive --format json 2>&1
$vulnExit = $LASTEXITCODE
$vulnText = ($vulnOutput | Out-String)

if ($vulnExit -ne 0 -or $vulnText -match 'NU1301|Unable to load the service index|error|timed out|SEC_E_UNTRUSTED_ROOT|Name or service not known|No such host') {
    $auditStatus = 'UNAVAILABLE'
    Write-Host '  [UNAVAILABLE] NuGet vulnerability advisory endpoint could not be reached or queried cleanly.' -ForegroundColor Yellow
    Write-Host '  (Audit is explicitly reported as UNAVAILABLE, NOT PASSED. Re-run with approved network access.)' -ForegroundColor Yellow
    if ($FailOnAuditUnavailable) {
        $hardFailures.Add('NuGet vulnerability audit unavailable and -FailOnAuditUnavailable was set.')
    }
}
else {
    try {
        $parsed = $vulnText | ConvertFrom-Json -ErrorAction Stop
        $problems = @()
        if ($parsed.PSObject.Properties['problems'] -and $parsed.problems) {
            $problems = @($parsed.problems)
        }
        $sources = @()
        if ($parsed.PSObject.Properties['sources'] -and $parsed.sources) {
            $sources = @($parsed.sources)
        }
        $projects = @()
        if ($parsed.PSObject.Properties['projects'] -and $parsed.projects) {
            $projects = @($parsed.projects)
        }

        if ($problems.Count -gt 0 -or $sources.Count -eq 0 -or $projects.Count -eq 0) {
            $auditStatus = 'UNAVAILABLE'
            foreach ($prob in $problems) {
                $probText = if ($prob.PSObject.Properties['text']) { $prob.text } else { "$prob" }
                Write-Host "  [UNAVAILABLE] NuGet audit problem: $probText" -ForegroundColor Yellow
            }
            if ($sources.Count -eq 0) {
                Write-Host '  [UNAVAILABLE] No NuGet package sources were reported by dotnet package list.' -ForegroundColor Yellow
            }
            if ($FailOnAuditUnavailable) {
                $hardFailures.Add('NuGet vulnerability audit reported source/evaluation problems.')
            }
        }
        else {
            $foundVulns = @()
            foreach ($proj in $projects) {
                if (-not $proj.PSObject.Properties['frameworks'] -or -not $proj.frameworks) {
                    continue
                }
                foreach ($fw in @($proj.frameworks)) {
                    if ($fw.PSObject.Properties['topLevelPackages'] -and $fw.topLevelPackages) {
                        foreach ($pkg in @($fw.topLevelPackages)) {
                            if ($pkg.PSObject.Properties['vulnerabilities'] -and @($pkg.vulnerabilities).Count -gt 0) {
                                $foundVulns += "$($proj.path): $($pkg.id) $($pkg.resolvedVersion) (top-level)"
                            }
                        }
                    }
                    if ($fw.PSObject.Properties['transitivePackages'] -and $fw.transitivePackages) {
                        foreach ($pkg in @($fw.transitivePackages)) {
                            if ($pkg.PSObject.Properties['vulnerabilities'] -and @($pkg.vulnerabilities).Count -gt 0) {
                                $foundVulns += "$($proj.path): $($pkg.id) $($pkg.resolvedVersion) (transitive)"
                            }
                        }
                    }
                }
            }
            if ($foundVulns.Count -gt 0) {
                $auditStatus = 'VULNERABILITIES_FOUND'
                foreach ($v in $foundVulns) { Write-Host "  [VULN] $v" -ForegroundColor Red }
                $hardFailures.Add("NuGet audit reported $($foundVulns.Count) vulnerable package(s).")
            }
            else {
                $auditStatus = 'PASSED'
                Write-Host "  [OK] Zero known NuGet vulnerabilities across $($projects.Count) project(s) via $($sources -join ', ')." -ForegroundColor Green
            }
        }
    }
    catch {
        $auditStatus = 'UNAVAILABLE'
        Write-Host "  [UNAVAILABLE] Could not parse dotnet package list JSON output: $($_.Exception.Message)" -ForegroundColor Yellow
        if ($FailOnAuditUnavailable) {
            $hardFailures.Add('NuGet vulnerability audit output unparseable.')
        }
    }
}
} # end -not $SecretScanOnly

Write-Host ''
Write-Host '=== 2. Secret & Sensitive-Data Scan ===' -ForegroundColor Cyan
$gitleaksCmd = Get-Command gitleaks -ErrorAction SilentlyContinue
if ($gitleaksCmd) {
    Write-Host "  Running gitleaks ($($gitleaksCmd.Source))..." -ForegroundColor DarkCyan
    # Scan from the repo root with '--source .' so finding paths are repo-relative; the allowlist in
    # .gitleaks.toml is anchored to repo-relative paths (an absolute --source under a parent folder
    # named bin/obj/TestResults would otherwise exclude the whole repository).
    $gitleaksArgs = @('detect', '--source', '.', '--no-git', '--redact')
    $gitleaksConfig = Join-Path $repoRoot '.gitleaks.toml'
    if (Test-Path -LiteralPath $gitleaksConfig -PathType Leaf) {
        $gitleaksArgs += @('--config', $gitleaksConfig)
    }
    Push-Location -LiteralPath $repoRoot
    $previousEap = $ErrorActionPreference
    try {
        # Windows PowerShell 5.1 turns native stderr (gitleaks banner/log) into terminating errors under 'Stop'.
        $ErrorActionPreference = 'Continue'
        & $gitleaksCmd.Source @gitleaksArgs
        $gitleaksExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousEap
        Pop-Location
    }
    if ($gitleaksExit -ne 0) {
        $secretStatus = 'FINDINGS'
        $hardFailures.Add("gitleaks detected potential secrets or failed (exit code $gitleaksExit).")
    }
}
elseif ($RequireGitleaks) {
    $secretStatus = 'BLOCKED'
    Write-Host '  [BLOCKED] gitleaks is required at this level but was not found; the built-in scan alone cannot PASS.' -ForegroundColor Red
    $hardFailures.Add('gitleaks is required (-RequireGitleaks) but is not installed or not on PATH.')
}
else {
    $secretStatus = 'BUILTIN_ONLY'
    Write-Host '  gitleaks not installed; running built-in deterministic regex secret scan only (status BUILTIN_ONLY, not PASSED).' -ForegroundColor Yellow
}

$secretPatterns = @(
    @{ Name = 'PrivateKeyBlock';    Regex = '-----BEGIN (RSA |EC |DSA |OPENSSH |ENCRYPTED )?PRIVATE KEY-----' },
    @{ Name = 'AwsAccessKey';       Regex = '\bAKIA[0-9A-Z]{16}\b' },
    @{ Name = 'GitHubPat';          Regex = '\b(ghp_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{22,})\b' },
    @{ Name = 'SlackToken';         Regex = '\bxox[baprs]-[0-9A-Za-z-]{10,}\b' },
    @{ Name = 'PersonalUserSid';    Regex = '\bS-1-5-21-\d{6,}-\d{6,}-\d{6,}-\d+\b' }
)

# Exclusions are evaluated on the REPO-RELATIVE path ('/' separators), never on the absolute path: a checkout
# below a folder named bin/obj/TestResults must not exclude the whole repository. Scope = .gitleaks.toml
# allowlist (case-sensitive, like gitleaks) + .git and root-level local tool caches/publish output.
$allowlistRegexes = Get-GitleaksAllowlistPathRegexes -ConfigPath (Join-Path $repoRoot '.gitleaks.toml')
$builtinRootExclude = '^(?:\.git|\.dotnet|\.dotnet-home|\.dotnet_cli|publish|dist)/'
$scanExtensions = @('.cs', '.csproj', '.xaml', '.json', '.md', '.ps1', '.psm1', '.psd1', '.py', '.xml', '.config', '.props', '.targets', '.yml', '.yaml', '.bat', '.cmd', '.slnx')
$scanFiles = New-Object System.Collections.Generic.List[object]
foreach ($f in (Get-ChildItem -LiteralPath $repoRoot -Recurse -File -Force -ErrorAction SilentlyContinue)) {
    if ($scanExtensions -notcontains $f.Extension) { continue }
    $relPath = $f.FullName.Substring($repoRoot.Length + 1).Replace('\', '/')
    if ([regex]::IsMatch($relPath, $builtinRootExclude)) { continue }
    $excluded = $false
    foreach ($re in $allowlistRegexes) { if ([regex]::IsMatch($relPath, $re)) { $excluded = $true; break } }
    if (-not $excluded) { $scanFiles.Add([pscustomobject]@{ FullName = $f.FullName; Rel = $relPath }) }
}

$secretHits = New-Object System.Collections.Generic.List[string]
foreach ($file in $scanFiles) {
    $rel = $file.Rel
    # Exclude the scanner itself and security-audit pattern definitions
    if ($rel -eq 'scripts/security-audit.ps1' -or $rel -eq '.agents/hooks/pre_tool_guard.py') { continue }
    $content = Get-Content -LiteralPath $file.FullName -Raw -ErrorAction SilentlyContinue
    if ([string]::IsNullOrEmpty($content)) { continue }
    foreach ($pat in $secretPatterns) {
        if ($content -match $pat.Regex) {
            # Allow synthetic test SIDs in unit test fixtures (e.g., 100-200-300 / 123456789)
            if ($pat.Name -eq 'PersonalUserSid' -and $rel -match '^tests/') { continue }
            $secretHits.Add("$($pat.Name) in $rel")
        }
    }
}

if ($secretHits.Count -gt 0) {
    $secretStatus = 'FINDINGS'
    foreach ($hit in $secretHits) { Write-Host "  [SECRET HIT] $hit" -ForegroundColor Red }
    $hardFailures.Add("Built-in secret scan reported $($secretHits.Count) hit(s).")
}
else {
    Write-Host "  [OK] Built-in secret scan clean across $($scanFiles.Count) text/source files." -ForegroundColor Green
}

# Gitleaks-excluded paths may only contain generated, UNTRACKED output. A tracked file there would be
# skipped by both scanners, so it fails closed.
if ($allowlistRegexes.Count -eq 0) {
    if ($RequireGitleaks) {
        $secretStatus = 'BLOCKED'
        $hardFailures.Add('.gitleaks.toml allowlist paths could not be read; tracked-file scope check cannot run.')
    }
}
else {
    $tracked = Get-GitTrackedPaths -Root $repoRoot
    if ($null -eq $tracked) {
        if ($RequireGitleaks) {
            $secretStatus = 'BLOCKED'
            $hardFailures.Add('git ls-files failed; tracked-file scope check for gitleaks exclusions cannot run.')
        }
        else { Write-Host '  [NOTE] git ls-files unavailable; tracked-file scope check skipped.' -ForegroundColor Yellow }
    }
    else {
        $trackedExcluded = @($tracked | Where-Object { $p = $_; @($allowlistRegexes | Where-Object { [regex]::IsMatch($p, $_) }).Count -gt 0 })
        if ($trackedExcluded.Count -gt 0) {
            $secretStatus = 'FINDINGS'
            foreach ($p in ($trackedExcluded | Select-Object -First 20)) { Write-Host "  [TRACKED-EXCLUDED] $p" -ForegroundColor Red }
            $hardFailures.Add("$($trackedExcluded.Count) Git-tracked file(s) under a gitleaks-excluded path (would never be secret-scanned).")
        }
        else {
            Write-Host "  [OK] No Git-tracked file under gitleaks-excluded paths ($($tracked.Count) tracked)." -ForegroundColor Green
        }
    }
}

if ($SecretScanOnly) {
    Write-Host "  Secret Scan               : $secretStatus"
    if ($hardFailures.Count -gt 0) {
        foreach ($f in $hardFailures) { Write-Host "  [FAIL] $f" -ForegroundColor Red }
        exit 1
    }
    exit 0
}

Write-Host ''
Write-Host '=== 3. Security Test Gating & Fail-Closed Invariant Checks ===' -ForegroundColor Cyan
$vmVars = @(
    'WINFORGE_RUN_STAGING_SECURITY_TESTS',
    'WINFORGE_DISPOSABLE_TEST_VM',
    'WINFORGE_STAGING_VM_FIXTURE_ROOT',
    'WINFORGE_STAGING_STANDARD_USER_PID',
    'WINFORGE_STAGING_STANDARD_USER_SID'
)
$activeVmVars = @($vmVars | Where-Object { -not [string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_, 'Process')) })
if ($activeVmVars.Count -gt 0) {
    $invariantStatus = 'FAILED'
    $hardFailures.Add("VM-only security environment variable(s) active in dev shell: $($activeVmVars -join ', ')")
}

$stagingTestsPath = Join-Path $repoRoot 'tests\WinForge.Platform.Windows.Tests\WindowsSecureStagingSecurityIntegrationTests.cs'
if (Test-Path -LiteralPath $stagingTestsPath) {
    $stagingContent = Get-Content -LiteralPath $stagingTestsPath -Raw
    $stagingCases = ([regex]::Matches($stagingContent, '\[Trait\("Category",\s*"StagingSecurity"\)\]')).Count
    $diagnosticCases = ([regex]::Matches($stagingContent, '\[Trait\("Category",\s*"StagingSecurityDiagnostic"\)\]')).Count
    Write-Host "  Observed Category=StagingSecurity acceptance tests     : $stagingCases (VM-only; remain NotExecuted on dev PC)." -ForegroundColor DarkGray
    Write-Host "  Observed Category=StagingSecurityDiagnostic tests      : $diagnosticCases (VM-only diagnostics; separate from acceptance)." -ForegroundColor DarkGray
    if ($stagingCases -ne 10) {
        $invariantStatus = 'FAILED'
        $hardFailures.Add("Expected 10 Category=StagingSecurity acceptance cases, observed $stagingCases.")
    }
    if ($diagnosticCases -ne 2) {
        $invariantStatus = 'FAILED'
        $hardFailures.Add("Expected 2 Category=StagingSecurityDiagnostic cases, observed $diagnosticCases.")
    }
}
else {
    $invariantStatus = 'FAILED'
    $hardFailures.Add("Required staging security test file missing: $stagingTestsPath")
}

$stagingModelsPath = Join-Path $repoRoot 'src\WinForge.Core\Apps\SecureDeploymentStagingModels.cs'
if (Test-Path -LiteralPath $stagingModelsPath) {
    $modelsContent = Get-Content -LiteralPath $stagingModelsPath -Raw
    if ($modelsContent -match 'IsDeploymentAuthorized\s*=>\s*false') {
        Write-Host '  [OK] Deployment execution gate verified disabled (IsDeploymentAuthorized => false).' -ForegroundColor Green
    }
    else {
        $invariantStatus = 'FAILED'
        $hardFailures.Add('Fail-closed deployment gate invariant missing (expected IsDeploymentAuthorized => false).')
    }
}
else {
    $invariantStatus = 'FAILED'
    $hardFailures.Add("Required deployment staging model file missing: $stagingModelsPath")
}

Write-Host ''
Write-Host '=== 4. Reproducible Build & Release Integrity Checks ===' -ForegroundColor Cyan
$propsContent = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
if ($propsContent -notmatch '<Deterministic>\s*true\s*</Deterministic>' -or $propsContent -notmatch '<EnableNETAnalyzers>\s*true\s*</EnableNETAnalyzers>') {
    $integrityStatus = 'WARN'
    Write-Host '  [WARN] Directory.Build.props missing Deterministic=true or EnableNETAnalyzers=true.' -ForegroundColor Yellow
}
elseif ($propsContent -match '<NuGetAudit>\s*false\s*</NuGetAudit>') {
    $integrityStatus = 'FAILED'
    $hardFailures.Add('Directory.Build.props globally disables NuGetAudit.')
}
else {
    Write-Host '  [OK] Directory.Build.props enables Deterministic builds, .NET analyzers, and preserves NuGet Audit.' -ForegroundColor Green
}

$nugetCfg = Get-Content -LiteralPath (Join-Path $repoRoot 'NuGet.Config') -Raw
if ($nugetCfg -match 'http://') {
    $integrityStatus = 'FAILED'
    $hardFailures.Add('NuGet.Config contains an insecure http:// package source.')
}
else {
    Write-Host '  [OK] NuGet.Config uses HTTPS-only official package source.' -ForegroundColor Green
}

if (Test-Path -LiteralPath (Join-Path $repoRoot 'publish')) {
    Write-Host '  [NOTE] Untracked publish/ directory exists; keep excluded from Git staging allowlist.' -ForegroundColor Yellow
}

Write-Host ''
Write-Host '=== 5. Disposable-VM Transfer Package Provenance Check ===' -ForegroundColor Cyan
$currentHead = (& git -C $repoRoot rev-parse HEAD 2>$null)
if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($currentHead)) {
    $currentHead = $currentHead.Trim()
}
else {
    $currentHead = $null
}

$historicalOverlayManifest = Join-Path $repoRoot 'TestResults\m040a1-operator-package\overlay-manifest.json'
if (Test-Path -LiteralPath $historicalOverlayManifest) {
    try {
        $histObj = Get-Content -LiteralPath $historicalOverlayManifest -Raw | ConvertFrom-Json -ErrorAction Stop
        $histCommit = if ($histObj.PSObject.Properties['headCommit']) { "$($histObj.headCommit)" } else { 'unknown' }
        if ($currentHead -and ($histCommit.ToLowerInvariant() -ne $currentHead.ToLowerInvariant())) {
            Write-Host "  [NOTE] Historical 8641d64 overlay preserved at TestResults\m040a1-operator-package (headCommit=$histCommit != HEAD=$currentHead). Incompatible with current baseline; DO NOT apply to HEAD." -ForegroundColor Yellow
        }
    }
    catch {
        Write-Host "  [WARN] Could not parse historical overlay manifest: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

$vmAcceptScript = Join-Path $PSScriptRoot 'vm-acceptance.ps1'
$packageTarget = $null
if (-not [string]::IsNullOrWhiteSpace($VmPackagePath)) {
    $packageTarget = $VmPackagePath
}
else {
    $testResultsRoot = Join-Path $repoRoot 'TestResults'
    if (Test-Path -LiteralPath $testResultsRoot) {
        $latestCleanPkg = $null
        if ($currentHead -and $currentHead.Length -ge 7) {
            $headPrefix = "m040a1-source-package-$($currentHead.Substring(0, 7))-*"
            $latestCleanPkg = Get-ChildItem -LiteralPath $testResultsRoot -Directory -Filter $headPrefix -ErrorAction SilentlyContinue |
                Sort-Object -Property @{ Expression = 'LastWriteTimeUtc'; Descending = $true }, @{ Expression = 'Name'; Descending = $true } |
                Select-Object -First 1
        }
        if (-not $latestCleanPkg) {
            $latestCleanPkg = Get-ChildItem -LiteralPath $testResultsRoot -Directory -Filter 'm040a1-source-package-*' -ErrorAction SilentlyContinue |
                Sort-Object -Property @{ Expression = 'LastWriteTimeUtc'; Descending = $true }, @{ Expression = 'Name'; Descending = $true } |
                Select-Object -First 1
        }
        if ($latestCleanPkg) {
            $packageTarget = $latestCleanPkg.FullName
        }
    }
}

if ($packageTarget) {
    Write-Host "  Verifying VM transfer package: $packageTarget" -ForegroundColor DarkCyan
    & $vmAcceptScript -Mode VerifyPackage -PackagePath $packageTarget
    if ($LASTEXITCODE -eq 0) {
        $vmPackageStatus = 'VERIFIED'
    }
    else {
        $vmPackageStatus = 'REJECTED'
        $hardFailures.Add("VM transfer package verification failed for: $packageTarget")
    }
}
else {
    $vmPackageStatus = 'NOT_GENERATED'
    Write-Host '  [NOTE] No clean source package (TestResults\m040a1-source-package-*) found for current HEAD; generate one via scripts/vm-acceptance.ps1 -Mode PreparePackage.' -ForegroundColor Yellow
}

Write-Host ''
Write-Host '=== Security & Release Audit Summary ===' -ForegroundColor Cyan
Write-Host "  NuGet Vulnerability Audit : $auditStatus"
Write-Host "  Secret Scan               : $secretStatus"
Write-Host "  Security Invariants       : $invariantStatus"
Write-Host "  Release Integrity         : $integrityStatus"
Write-Host "  VM Transfer Package       : $vmPackageStatus"

if ($hardFailures.Count -gt 0) {
    Write-Host ''
    foreach ($f in $hardFailures) { Write-Host "  [FAIL] $f" -ForegroundColor Red }
    exit 1
}

exit 0
