#Requires -Version 5.1
<#
.SYNOPSIS
    Deterministic H01/SA01 build receipt generator for WinForge v2 UI Acceptance.

.DESCRIPTION
    Generates a deterministic UTF-8 (no-BOM) build-receipt.json strictly outside
    -BuildOutputRoot, .git, and src. Supports ControlledBuild (clean isolated build
    eligible for formalG6Eligible when working tree is clean before/after and build
    exits 0 with 0 warnings) and IdentityOnly (binary identity only; formalG6Eligible
    is unconditionally false).
#>

[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('ControlledBuild', 'IdentityOnly')]
    [string]$Mode = 'ControlledBuild',

    [string]$BuildOutputRoot,

    [Parameter(Mandatory)]
    [string]$ReceiptOutputPath,

    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$ExpectedCommit,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [string]$TargetFramework = 'net10.0-windows10.0.26100.0',

    [switch]$NoRestore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Mode -eq 'IdentityOnly' -and [string]::IsNullOrWhiteSpace($BuildOutputRoot)) {
    throw 'IdentityOnly mode requires -BuildOutputRoot.'
}

$modulePath = Join-Path $PSScriptRoot 'UIAcceptance.Common.psm1'
Import-Module -Name $modulePath -Force -ErrorAction Stop

$callParams = @{
    Mode              = $Mode
    ReceiptOutputPath = $ReceiptOutputPath
    Configuration     = $Configuration
    TargetFramework   = $TargetFramework
}
if ($PSBoundParameters.ContainsKey('BuildOutputRoot') -and -not [string]::IsNullOrWhiteSpace($BuildOutputRoot)) {
    $callParams['BuildOutputRoot'] = $BuildOutputRoot
}
if ($PSBoundParameters.ContainsKey('ExpectedCommit') -and -not [string]::IsNullOrWhiteSpace($ExpectedCommit)) {
    $callParams['ExpectedCommit'] = $ExpectedCommit
}
if ($NoRestore) {
    $callParams['NoRestore'] = $true
}

$result = New-UIBuildReceipt @callParams
Write-Output $result
exit 0
