<#
.SYNOPSIS
    Negative-control test for the repo-relative secret-scan scope (.gitleaks.toml + security-audit.ps1).

.DESCRIPTION
    Builds throw-away fixture repositories under %TEMP% whose PARENT folder is named 'bin' and plants a
    synthetic (runtime-generated) token in source and generated-output paths. Checks:
      1. gitleaks, run exactly like scripts/security-audit.ps1 (repo root, '--source .', repo .gitleaks.toml):
         every source path is reported (incl. src/TestResults, scripts/bin), generated output is excluded.
      2. The security-audit.ps1 BUILT-IN scan (-SecretScanOnly -RepositoryRoot) uses the same repo-relative
         scope: same detections and exclusions, independent of the absolute parent path.
      3. A Git-TRACKED file under a gitleaks-excluded path fails security-audit.ps1 -RequireGitleaks (exit 1);
         the same file untracked passes.

    Exit codes: 0 = PASS, 1 = FAIL, 2 = BLOCKED (gitleaks or git not installed). PS 5.1 and PS 7.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$auditScript = Join-Path $repoRoot 'scripts\security-audit.ps1'
$hostExe = (Get-Process -Id $PID).Path
$gitleaks = Get-Command gitleaks -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$git = Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $gitleaks -or $null -eq $git) {
    Write-Host 'BLOCKED: gitleaks and git must be on PATH.' -ForegroundColor Yellow
    exit 2
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('WinForge_GitleaksScope_' + [guid]::NewGuid().ToString('N'))
$report = Join-Path $work 'report.json'

# Synthetic GitHub-PAT-shaped value (ghp_ + 36) built at runtime so this file never contains a token literal.
$token = 'ghp_' + 'R7kP2xQ9mW4vT8nB3cY6' + 'hJ5sL1dF0gA2zU7e'
$line = 'token = "' + $token + '"'

$mustDetect = @('src/leakdir/b.cs', 'src/TestResults/d.cs', 'scripts/bin/f.ps1', 'e.ps1')
$mustSkip = @('TestResults/x/c.cs', 'src/P/bin/Debug/a.json', 'tests/T/obj/g.cs')

function Invoke-Quiet {
    # Native call with stderr tolerated (PS 5.1 turns native stderr into terminating errors under 'Stop').
    param([string]$File, [string[]]$Arguments, [string]$WorkingDirectory)
    Push-Location -LiteralPath $WorkingDirectory
    $previousEap = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $out = & $File @Arguments 2>&1 | ForEach-Object { "$_" }
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = @($out) }
    }
    finally {
        $ErrorActionPreference = $previousEap
        Pop-Location
    }
}

function New-Fixture {
    param([string]$Root, [string[]]$TokenFiles, [string[]]$PlainFiles = @())
    foreach ($rel in $TokenFiles + $PlainFiles) {
        $full = Join-Path $Root ($rel -replace '/', '\')
        [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($full))
        $content = if ($TokenFiles -contains $rel) { $line } else { 'public static class Report { }' }
        [System.IO.File]::WriteAllText($full, $content)
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot '.gitleaks.toml') -Destination (Join-Path $Root '.gitleaks.toml')
    $null = Invoke-Quiet -File $git.Source -Arguments @('init', '-q') -WorkingDirectory $Root
}

$failures = New-Object System.Collections.Generic.List[string]
$exitCode = 1
try {
    # ---- 1 + 2: both scanners on the same fixture ------------------------------------------------
    $fixtureRoot = Join-Path $work 'bin\repo'
    New-Fixture -Root $fixtureRoot -TokenFiles ($mustDetect + $mustSkip)

    $gl = Invoke-Quiet -File $gitleaks.Source -Arguments @('detect', '--source', '.', '--no-git', '--redact', '--config', '.gitleaks.toml', '--report-format', 'json', '--report-path', $report) -WorkingDirectory $fixtureRoot
    $found = @()
    if (Test-Path -LiteralPath $report) {
        $found = @((Get-Content -LiteralPath $report -Raw | ConvertFrom-Json) | ForEach-Object { ([string]$_.File) -replace '\\', '/' })
    }
    if ($gl.ExitCode -ne 1) { $failures.Add("gitleaks exit code $($gl.ExitCode) (expected 1 = leaks found)") }
    foreach ($p in $mustDetect) { if ($found -notcontains $p) { $failures.Add("gitleaks NOT detected (must scan): $p") } }
    foreach ($p in $mustSkip) { if ($found -contains $p) { $failures.Add("gitleaks detected (must be excluded): $p") } }

    $audit = Invoke-Quiet -File $hostExe -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $auditScript, '-SecretScanOnly', '-RepositoryRoot', $fixtureRoot) -WorkingDirectory $work
    $builtin = @($audit.Output | ForEach-Object { if ($_ -match '\[SECRET HIT\] GitHubPat in (?<p>\S+)') { $Matches.p -replace '\\', '/' } })
    if ($audit.ExitCode -ne 1) { $failures.Add("security-audit exit code $($audit.ExitCode) on the token fixture (expected 1)") }
    foreach ($p in $mustDetect) { if ($builtin -notcontains $p) { $failures.Add("built-in scan NOT detected (must scan): $p") } }
    foreach ($p in $mustSkip) { if ($builtin -contains $p) { $failures.Add("built-in scan detected (must be excluded): $p") } }

    # ---- 3: tracked file under an excluded path ---------------------------------------------------
    $trackedRoot = Join-Path $work 'bin\tracked'
    New-Fixture -Root $trackedRoot -TokenFiles @() -PlainFiles @('src/App/Program.cs', 'TestResults/committed/Report.cs')
    $untracked = Invoke-Quiet -File $hostExe -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $auditScript, '-SecretScanOnly', '-RequireGitleaks', '-RepositoryRoot', $trackedRoot) -WorkingDirectory $work
    if ($untracked.ExitCode -ne 0) { $failures.Add("untracked generated output must pass (exit $($untracked.ExitCode)): $(@($untracked.Output | Where-Object { $_ -match 'FAIL' }) -join ' | ')") }
    $null = Invoke-Quiet -File $git.Source -Arguments @('add', '-f', '--', 'src/App/Program.cs', 'TestResults/committed/Report.cs') -WorkingDirectory $trackedRoot
    $trackedRun = Invoke-Quiet -File $hostExe -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $auditScript, '-SecretScanOnly', '-RequireGitleaks', '-RepositoryRoot', $trackedRoot) -WorkingDirectory $work
    if ($trackedRun.ExitCode -ne 1) { $failures.Add("tracked file under TestResults/ must fail (exit $($trackedRun.ExitCode))") }
    if (@($trackedRun.Output | Where-Object { $_ -match '\[TRACKED-EXCLUDED\] TestResults/committed/Report\.cs' }).Count -ne 1) {
        $failures.Add('tracked-excluded file not named in the audit output')
    }

    Write-Host ("Secret-scan scope test | parent folder 'bin' | gitleaks={0} built-in={1}" -f $found.Count, $builtin.Count)
    if ($failures.Count -eq 0) {
        Write-Host ("PASS: {0} source paths detected and {1} generated-output paths excluded by both scanners; tracked excluded file rejected." -f $mustDetect.Count, $mustSkip.Count) -ForegroundColor Green
        $exitCode = 0
    }
    else {
        foreach ($f in $failures) { Write-Host "FAIL: $f" -ForegroundColor Red }
    }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
exit $exitCode
