<#
.SYNOPSIS
    Negative-control test for the repo-relative gitleaks allowlist in .gitleaks.toml.

.DESCRIPTION
    Builds a throw-away fixture repository under %TEMP% whose PARENT folder is named 'bin', plants a
    synthetic (runtime-generated) token in source and generated-output paths, and runs gitleaks exactly
    like scripts/security-audit.ps1 does (from the root, '--source .', repo .gitleaks.toml).

    Expected: every source path is reported (including src/TestResults and scripts/bin), and only the
    generated output paths (TestResults/, src|tests/<project>/bin|obj/) are excluded.

    Exit codes: 0 = PASS, 1 = FAIL, 2 = BLOCKED (gitleaks not installed). PS 5.1 and PS 7.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$gitleaks = Get-Command gitleaks -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $gitleaks) {
    Write-Host 'BLOCKED: gitleaks not found on PATH.' -ForegroundColor Yellow
    exit 2
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('WinForge_GitleaksScope_' + [guid]::NewGuid().ToString('N'))
$fixtureRoot = Join-Path $work 'bin\repo'
$report = Join-Path $work 'report.json'

# Synthetic GitHub-PAT-shaped value built at runtime so this source file itself never contains a token literal.
$token = 'ghp_' + 'R7kP2xQ9mW4vT8nB3cY6' + 'hJ5sL1dF0gA2zU7eX4'
$line = 'token = "' + $token + '"'

$mustDetect = @('src/leakdir/b.cs', 'src/TestResults/d.cs', 'scripts/bin/f.ps1', 'e.ps1')
$mustSkip = @('TestResults/x/c.txt', 'src/P/bin/Debug/a.txt', 'tests/T/obj/g.txt')

$exitCode = 1
try {
    foreach ($rel in ($mustDetect + $mustSkip)) {
        $full = Join-Path $fixtureRoot ($rel -replace '/', '\')
        [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($full))
        [System.IO.File]::WriteAllText($full, $line)
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot '.gitleaks.toml') -Destination (Join-Path $fixtureRoot '.gitleaks.toml')

    Push-Location -LiteralPath $fixtureRoot
    $previousEap = $ErrorActionPreference
    try {
        # PS 5.1 turns native stderr into terminating errors under 'Stop'; gitleaks logs to stderr.
        $ErrorActionPreference = 'Continue'
        & $gitleaks.Source detect --source . --no-git --redact --config .gitleaks.toml --report-format json --report-path $report 2>$null | Out-Null
        $glExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousEap
        Pop-Location
    }

    $found = @()
    if (Test-Path -LiteralPath $report) {
        $found = @((Get-Content -LiteralPath $report -Raw | ConvertFrom-Json) | ForEach-Object { ([string]$_.File) -replace '\\', '/' })
    }

    $failures = New-Object System.Collections.Generic.List[string]
    if ($glExit -ne 1) { $failures.Add("gitleaks exit code $glExit (expected 1 = leaks found)") }
    foreach ($p in $mustDetect) { if ($found -notcontains $p) { $failures.Add("NOT detected (must scan): $p") } }
    foreach ($p in $mustSkip) { if ($found -contains $p) { $failures.Add("detected (must be excluded): $p") } }

    Write-Host ("Gitleaks scope test | parent folder 'bin' | detected={0}" -f $found.Count)
    if ($failures.Count -eq 0) {
        Write-Host ("PASS: {0} source paths detected, {1} generated-output paths excluded." -f $mustDetect.Count, $mustSkip.Count) -ForegroundColor Green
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
