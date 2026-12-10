#Requires -Version 5.1
<#
.SYNOPSIS
    Live non-elevated operator entry point for WinForge v2 G6 UI Acceptance Harness.

.DESCRIPTION
    Executes preflight safety/provenance checks and read-only UI acceptance campaigns
    with strict allowlisted CLI parameters only (zero mock, transport, or safety-bypass
    switches). Exits with deterministic precedence:
      10 = GLOBAL_SAFETY_ABORT
       1 = FAIL
       2 = BLOCKED
       3 = REVIEW_REQUIRED
       0 = PASS (Programmatic Only; g6AcceptanceComplete is always false in Slice A)
#>

[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateNotNullOrEmpty()]
    [ValidateSet('All', 'Dashboard', 'Printers', 'Apps', 'Network', 'System', 'Windows', 'Logs')]
    [string[]]$Modules = @('All'),

    [string]$BuildOutputRoot,

    [string]$BuildReceiptPath,

    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$ExpectedCommit,

    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string]$ExpectedWinAppSha256,

    [string]$OutputRoot,

    [switch]$PreflightOnly,

    [ValidateSet('Standard', 'Compact', 'All')]
    [string]$ViewportProfile = 'Standard',

    [ValidateSet('StrictPrivacy', 'OperatorLocalVisualReview')]
    [string]$PrivacyMode = 'StrictPrivacy',

    [switch]$IncludeSyntheticImportFixture,

    [switch]$CreateZip,

    [ValidateRange(5, 120)]
    [int]$TimeoutSeconds = 30
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Reject duplicate modules and incompatible parameter combinations before importing/running
$seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($m in @($Modules)) {
    if (-not $seen.Add($m)) {
        throw "Duplicate module '$m' in -Modules is not permitted."
    }
}
if ($seen.Contains('All') -and $seen.Count -gt 1) {
    throw "'All' cannot be combined with specific module names in -Modules."
}
if ($IncludeSyntheticImportFixture) {
    if ($PreflightOnly) {
        throw '-IncludeSyntheticImportFixture cannot be combined with -PreflightOnly.'
    }
    if (-not $seen.Contains('All') -and -not $seen.Contains('Apps')) {
        throw "-IncludeSyntheticImportFixture requires 'Apps' or 'All' in -Modules."
    }
}

$modulePath = Join-Path $PSScriptRoot 'UIAcceptance.Common.psm1'
Import-Module -Name $modulePath -Force -ErrorAction Stop

$callParams = @{
    Modules         = $Modules
    ViewportProfile = $ViewportProfile
    PrivacyMode     = $PrivacyMode
    TimeoutSeconds  = $TimeoutSeconds
}
if ($PSBoundParameters.ContainsKey('BuildOutputRoot') -and -not [string]::IsNullOrWhiteSpace($BuildOutputRoot)) {
    $callParams['BuildOutputRoot'] = $BuildOutputRoot
}
if ($PSBoundParameters.ContainsKey('BuildReceiptPath') -and -not [string]::IsNullOrWhiteSpace($BuildReceiptPath)) {
    $callParams['BuildReceiptPath'] = $BuildReceiptPath
}
if ($PSBoundParameters.ContainsKey('ExpectedCommit') -and -not [string]::IsNullOrWhiteSpace($ExpectedCommit)) {
    $callParams['ExpectedCommit'] = $ExpectedCommit
}
if ($PSBoundParameters.ContainsKey('ExpectedWinAppSha256') -and -not [string]::IsNullOrWhiteSpace($ExpectedWinAppSha256)) {
    $callParams['ExpectedWinAppSha256'] = $ExpectedWinAppSha256
}
if ($PSBoundParameters.ContainsKey('OutputRoot') -and -not [string]::IsNullOrWhiteSpace($OutputRoot)) {
    $callParams['OutputRoot'] = $OutputRoot
}
if ($PreflightOnly) {
    $callParams['PreflightOnly'] = $true
}
if ($IncludeSyntheticImportFixture) {
    $callParams['IncludeSyntheticImportFixture'] = $true
}
if ($CreateZip) {
    $callParams['CreateZip'] = $true
}

$campaignResult = Invoke-UIAcceptanceCampaign @callParams
Write-Output ("CampaignStatus={0} ExitCode={1} RunId={2}" -f $campaignResult.CampaignStatus, $campaignResult.ExitCode, $campaignResult.RunId)
exit ([int]$campaignResult.ExitCode)
