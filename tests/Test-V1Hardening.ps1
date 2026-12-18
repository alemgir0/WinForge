<#
.SYNOPSIS
    Offline regression tests for the v1 (frozen-legacy) PowerShell security patches.

.DESCRIPTION
    Covers the Faz 0 v1 hardening fixes without touching real registry values or real Temp folders:
      1. Import-WFDataFile (WinForge.ps1): catalogs are read as data only. 'using' is rejected before parsing,
         and the whole AST must consist of literal data nodes (UTF-8 safe on PS 5.1).
      2. Undo-WFSingleTweak (Set-WindowsTweaks.ps1): rollback snapshot JSON is allowlisted against the catalog,
         schema-validated before any write, and refused when the snapshot store is writable by untrusted
         accounts. Registry writers are mocked and must not be called on rejection.
      3. Temp cleanup (Invoke-Maintenance.ps1): root and ancestor reparse points are rejected, junctions are
         never followed, every child is opened relative to its verified parent handle, and the root and directory
         handles are held without FILE_SHARE_DELETE (rename/junction-swap race during deletion is simulated).

    Functions are extracted from the v1 sources via the PowerShell AST, so WinForge.ps1's interactive main loop
    never runs. Compatible with Windows PowerShell 5.1 and PowerShell 7. Exit code 0 = all PASS, 1 = any FAIL.

.EXAMPLE
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\Test-V1Hardening.ps1
    pwsh -NoProfile -File tests\Test-V1Hardening.ps1
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$script:Results = New-Object System.Collections.Generic.List[object]

function Get-V1FunctionText {
    param([Parameter(Mandatory = $true)][string]$File, [Parameter(Mandatory = $true)][string]$Name)
    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot $File), [ref]$tokens, [ref]$parseErrors)
    if (@($parseErrors).Count -gt 0) { throw "Parse error in ${File}: $($parseErrors[0].Message)" }
    $fd = $ast.Find({ param($a) $a -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $a.Name -eq $Name }, $true)
    if ($null -eq $fd) { throw "Function '$Name' not found in $File" }
    return $fd.Extent.Text
}

function Import-V1Function {
    param([Parameter(Mandatory = $true)][string]$File, [Parameter(Mandatory = $true)][string[]]$Name)
    foreach ($n in $Name) {
        . ([scriptblock]::Create((Get-V1FunctionText -File $File -Name $n)))
        Set-Item -Path "function:script:$n" -Value (Get-Item "function:$n").ScriptBlock
    }
}

function Invoke-Case {
    param([string]$Id, [string]$Name, [scriptblock]$Body)
    try {
        & $Body
        $script:Results.Add([pscustomobject]@{ Id = $Id; Status = 'PASS'; Name = $Name; Error = '' })
        Write-Host ("[PASS] {0,-6} {1}" -f $Id, $Name)
    }
    catch {
        $script:Results.Add([pscustomobject]@{ Id = $Id; Status = 'FAIL'; Name = $Name; Error = $_.Exception.Message })
        Write-Host ("[FAIL] {0,-6} {1}" -f $Id, $Name) -ForegroundColor Red
        Write-Host ("       ERROR: {0}" -f $_.Exception.Message) -ForegroundColor Red
    }
}

function Assert-True { param($Condition, [string]$Message) if (-not $Condition) { throw "ASSERT_TRUE FAILED: $Message" } }
function Assert-Equal { param($Expected, $Actual, [string]$Message) if ($Expected -ne $Actual) { throw "ASSERT_EQUAL FAILED ($Message): Expected='$Expected', Actual='$Actual'" } }

function Assert-Rejected {
    # Data file must be rejected with an error message matching $Pattern, and $Marker must not be created.
    param([string]$Content, [string]$Pattern, [string]$Marker = $null, [string]$Label)
    $file = Join-Path $workRoot ('df_' + [guid]::NewGuid().ToString('N') + '.psd1')
    [System.IO.File]::WriteAllText($file, $Content)
    $msg = $null
    try { $null = Import-WFDataFile -Path $file } catch { $msg = $_.Exception.Message }
    Assert-True ($null -ne $msg) "$Label rejected"
    Assert-True ($msg -match $Pattern) "$Label message matches '$Pattern' (got: $msg)"
    if ($Marker) { Assert-True (-not (Test-Path -LiteralPath $Marker)) "$Label did not execute code" }
}

function New-Junction {
    # Creates a directory junction (no admin needed) and fails loudly if it was not created.
    param([string]$Link, [string]$Target)
    $out = & cmd.exe /c mklink /J "$Link" "$Target" 2>&1
    $code = $LASTEXITCODE
    $item = Get-Item -LiteralPath $Link -Force -ErrorAction SilentlyContinue
    if ($code -ne 0 -or $null -eq $item -or (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -eq 0)) {
        throw "Junction fixture NOT created ($Link -> $Target), mklink exit $code : $out"
    }
}

function Remove-Junction {
    param([string]$Link)
    if (Test-Path -LiteralPath $Link) { $null = & cmd.exe /c rmdir "$Link" 2>&1 }
}

# ---- Load v1 functions under test -------------------------------------------------------------
Import-V1Function -File 'WinForge.ps1' -Name 'Import-WFDataFile'
Import-V1Function -File 'modules\Set-WindowsTweaks.ps1' -Name 'Get-WFSnapshotField', 'Test-WFSnapshotAgainstCatalog', 'Test-WFJsonInteger', 'Test-WFSnapshotSchema', 'Get-WFSnapshotTrust', 'Test-WFAclTrusted', 'Get-WFSnapshotMask', 'Test-WFSnapshotStoreSecure', 'Test-WFDirectoryPresent', 'Test-WFSnapshotStoreChainSecure', 'Get-WFSnapshotLookup', 'Read-WFSnapshotSecure', 'Undo-WFSingleTweak', 'Get-WFRegistryParentPath'
Import-V1Function -File 'modules\Invoke-Maintenance.ps1' -Name 'Initialize-WFSafeTempDelete', 'Invoke-WFTempTreeClean', 'Clear-WFTempFiles'

# Real Remove-WFRegistryKeyTree under another name (the mock below keeps the original name for Undo tests).
$realKeyTreeText = (Get-V1FunctionText -File 'modules\Set-WindowsTweaks.ps1' -Name 'Remove-WFRegistryKeyTree') -replace '^function Remove-WFRegistryKeyTree', 'function Remove-WFRegistryKeyTreeReal'
. ([scriptblock]::Create($realKeyTreeText))

# ---- Mocks (registry writers record calls; logging is silent) -------------------------------
$script:RegistryCalls = New-Object System.Collections.Generic.List[string]
function Write-WFLog { param($Message, $Level, $Source) }
$script:RegistryValues = New-Object System.Collections.Generic.List[object]
function Set-WFRegistryValue { param($Path, $Property, $ValueType, $Value) $script:RegistryCalls.Add("SET|$Path|$Property|$ValueType|$Value"); $script:RegistryValues.Add($Value) }
function Remove-WFRegistryValue { param($Path, $Property) $script:RegistryCalls.Add("REMOVEVALUE|$Path|$Property") }
function Remove-WFRegistryKeyTree { param($Path) $script:RegistryCalls.Add("REMOVEKEYTREE|$Path") }

$workRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("WinForge_V1Hardening_{0}" -f [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workRoot -Force | Out-Null
$Script:WF_BackupTweaks = Join-Path $workRoot 'backups\tweaks'
New-Item -ItemType Directory -Path $Script:WF_BackupTweaks -Force | Out-Null

# A secure snapshot store, as required in production: no inherited ACEs (the user %TEMP% may carry e.g. sandbox
# capability-SID write grants), only SYSTEM, Administrators and the current user.
$secureAcl = New-Object System.Security.AccessControl.DirectorySecurity
$secureAcl.SetAccessRuleProtection($true, $false)
$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
foreach ($sidValue in @('S-1-5-18', 'S-1-5-32-544', $me.Value)) {
    $secureAcl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
        (New-Object System.Security.Principal.SecurityIdentifier($sidValue)),
        [System.Security.AccessControl.FileSystemRights]::FullControl,
        ([System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [System.Security.AccessControl.InheritanceFlags]::ObjectInherit),
        [System.Security.AccessControl.PropagationFlags]::None,
        [System.Security.AccessControl.AccessControlType]::Allow)))
}
Set-Acl -LiteralPath (Join-Path $workRoot 'backups') -AclObject $secureAcl
$tweaksAcl = Get-Acl -LiteralPath $Script:WF_BackupTweaks
$tweaksAcl.SetAccessRuleProtection($false, $false)
Set-Acl -LiteralPath $Script:WF_BackupTweaks -AclObject $tweaksAcl
# Production checks the ancestor chain up to the volume root. The user %TEMP% can legitimately grant untrusted
# principals DeleteChild (sandbox capability SIDs), so the fixture stops the chain at $workRoot; RB-15 builds its own
# insecure ancestor to cover the ancestor check deterministically.
$Script:WF_SnapshotChainStop = $workRoot

function New-SnapshotFile {
    param([string]$TweakId, [object[]]$Actions, [string]$SnapshotTweakId = $null)
    Get-ChildItem -LiteralPath $Script:WF_BackupTweaks -File | Remove-Item -Force
    $idInFile = if ($SnapshotTweakId) { $SnapshotTweakId } else { $TweakId }
    $data = [ordered]@{ TweakId = $idInFile; Actions = $Actions }
    $path = Join-Path $Script:WF_BackupTweaks ("{0}_20261217_120000.json" -f $TweakId)
    ($data | ConvertTo-Json -Depth 10) | Out-File -LiteralPath $path -Encoding UTF8
}

$syntheticTweak = @{
    Id = 'SyntheticRollback'; SupportsRollback = $true; RequiresExplorerRestart = $false; RequiresReboot = $false
    Actions = @(
        @{ Type = 'Registry'; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; ValueType = 'DWord'; DesiredValue = 0; RevertMode = 'RestorePrevious'; DefaultValue = 1 }
        @{ Type = 'Registry'; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value2'; ValueType = 'DWord'; DesiredValue = 0; RevertMode = 'UseDefaultValue'; DefaultValue = 7 }
        @{ Type = 'Registry'; Path = 'HKCU:\Software\WinForgeTest\Created'; Property = 'Value3'; ValueType = 'String'; DesiredValue = 'x'; RevertMode = 'DeleteKeyIfCreated' }
    )
}

try {
    Write-Host '=========================================================================='
    Write-Host ("WinForge v1 Hardening Tests | PS {0} | Culture {1}" -f $PSVersionTable.PSVersion, [System.Globalization.CultureInfo]::CurrentCulture.Name)
    Write-Host '=========================================================================='

    # ---- 1. Import-WFDataFile ----------------------------------------------------------------
    Invoke-Case 'DF-01' 'TweakCatalog.psd1 loads as data with UTF-8 Turkish text intact' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        Assert-True ($cat -is [hashtable]) 'Catalog is a hashtable'
        Assert-Equal 18 @($cat.Tweaks).Count 'Tweak count'
        $dotlessI = [string][char]0x0131
        $hit = @($cat.Tweaks | Where-Object { ([string]$_.Name).Contains($dotlessI) })
        Assert-True ($hit.Count -ge 1) 'At least one Name keeps U+0131 (no ANSI mojibake)'
    }

    Invoke-Case 'DF-02' 'AppCatalog.psd1 loads as data' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\AppCatalog.psd1')
        Assert-True ($cat -is [hashtable] -and $cat.ContainsKey('Categories')) 'Catalog has Categories'
    }

    Invoke-Case 'DF-03' 'Data file with embedded command is rejected and never executed' {
        $marker = Join-Path $workRoot 'df03-marker.txt'
        Assert-Rejected -Content "@{ A = `$(New-Item -ItemType File -Path '$marker') }" -Pattern 'literal|SubExpression' -Marker $marker -Label 'subexpression'
    }

    Invoke-Case 'DF-04' 'Data file with statements before the hashtable is rejected' {
        $marker = Join-Path $workRoot 'df04-marker.txt'
        Assert-Rejected -Content "New-Item -ItemType File -Path '$marker'`n@{ A = 1 }" -Pattern 'literal' -Marker $marker -Label 'leading command'
    }

    Invoke-Case 'DF-05' "'using' statements are rejected before parsing (module code never loads)" {
        $marker = Join-Path $workRoot 'df05-marker.txt'
        $mod = Join-Path $workRoot 'df05evil.psm1'
        [System.IO.File]::WriteAllText($mod, "New-Item -ItemType File -Path '$marker' | Out-Null")
        Assert-Rejected -Content "using module '$mod'`n@{ A = 1 }" -Pattern "'using'" -Marker $marker -Label 'using module'
        Assert-Rejected -Content "USING namespace System.Text`n@{ A = 1 }" -Pattern "'using'" -Label 'USING namespace (case-insensitive)'
        Assert-Rejected -Content "@{ A = 'x' } ; Using assembly System.Xml" -Pattern "'using'" -Label 'using after statement'
    }

    Invoke-Case 'DF-06' 'Non-literal AST nodes are rejected (param, trap, redirection, variables, types, scriptblocks)' {
        $marker = Join-Path $workRoot 'df06-marker.txt'
        Assert-Rejected -Content "param(`$x)`n@{ A = 1 }" -Pattern 'param' -Label 'param block'
        Assert-Rejected -Content "begin { }`n@{ A = 1 }" -Pattern 'param|begin|ayristirilamadi' -Label 'begin block'
        Assert-Rejected -Content "#requires -Version 5.1`n@{ A = 1 }" -Pattern 'requires' -Label '#requires'
        Assert-Rejected -Content "trap { New-Item -ItemType File -Path '$marker' }`n@{ A = 1 }" -Pattern 'literal' -Marker $marker -Label 'trap'
        Assert-Rejected -Content "@{ A = 1 } > '$marker'" -Pattern 'literal' -Marker $marker -Label 'redirection'
        Assert-Rejected -Content "@{ A = `$env:USERNAME }" -Pattern 'literal' -Label 'environment variable'
        Assert-Rejected -Content "@{ A = `"x`$(1)`" }" -Pattern 'literal' -Label 'expandable string'
        Assert-Rejected -Content "@{ A = { 1 } }" -Pattern 'literal' -Label 'scriptblock literal'
        Assert-Rejected -Content "@{ A = [System.IO.File] }" -Pattern 'literal' -Label 'type literal'
        Assert-Rejected -Content "@{ A = (Get-Date) }" -Pattern 'literal' -Label 'paren command'
        Assert-Rejected -Content "@{ A = 1 + 1 }" -Pattern 'literal' -Label 'binary expression'
        Assert-Rejected -Content "@{ A = `$global:true }" -Pattern 'literal' -Label 'scoped variable'
    }

    Invoke-Case 'DF-07' 'Missing data block is rejected with an explicit message (StrictMode safe)' {
        Assert-Rejected -Content "end { }" -Pattern 'hashtable|literal' -Label 'named end block without data'
        Assert-Rejected -Content "" -Pattern 'hashtable' -Label 'empty file'
        Assert-Rejected -Content "# only a comment" -Pattern 'hashtable' -Label 'comment only'
        Assert-Rejected -Content "process { }" -Pattern 'param|begin|process' -Label 'process block only'
    }

    # ---- 2. Rollback allowlist, schema and store ACL ----------------------------------------
    Invoke-Case 'RB-01' 'Snapshot with non-catalog registry path is rejected with zero writes' {
        $script:RegistryCalls.Clear()
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(
            @{ Index = 0; Path = 'HKLM:\SOFTWARE\Microsoft\Windows Defender'; Property = 'DisableAntiSpyware'; RevertMode = 'RestorePrevious'; ValueExisted = $true; KeyExisted = $true; PreviousValue = 1; PreviousValueType = 'DWord'; Applied = $true }
        )
        $r = Undo-WFSingleTweak -Tweak $syntheticTweak
        Assert-Equal 'Failed' $r.Result 'Result'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls'
    }

    Invoke-Case 'RB-02' 'DeleteKeyIfCreated on a non-catalog key is rejected (no recursive delete)' {
        $script:RegistryCalls.Clear()
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(
            @{ Index = 2; Path = 'HKLM:\SYSTEM\CurrentControlSet\Services'; Property = 'Value3'; RevertMode = 'DeleteKeyIfCreated'; KeyExisted = $false; Applied = $true }
        )
        $r = Undo-WFSingleTweak -Tweak $syntheticTweak
        Assert-Equal 'Failed' $r.Result 'Result'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls'
    }

    Invoke-Case 'RB-03' 'TweakId mismatch, out-of-range index and duplicate index are rejected' {
        $script:RegistryCalls.Clear()
        $ok = @{ Index = 0; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord'; Applied = $true }
        New-SnapshotFile -TweakId 'SyntheticRollback' -SnapshotTweakId 'OtherTweak' -Actions @($ok)
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'TweakId mismatch'
        $bad = $ok.Clone(); $bad.Index = 9
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @($bad)
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Index out of range'
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @($ok, $ok)
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Duplicate index'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls'
    }

    Invoke-Case 'RB-04' 'One tampered action rejects the whole rollback (no partial apply)' {
        $script:RegistryCalls.Clear()
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(
            @{ Index = 0; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord'; Applied = $true }
            @{ Index = 1; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value2'; RevertMode = 'DeleteKeyIfCreated'; KeyExisted = $false; Applied = $true }
        )
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'RevertMode tamper'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls'
    }

    Invoke-Case 'RB-05' 'Valid snapshot restores catalog targets; UseDefaultValue ignores tampered JSON value' {
        $script:RegistryCalls.Clear()
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(
            @{ Index = 0; Path = 'hkcu:\software\winforgetest\allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord'; Applied = $true }
            @{ Index = 1; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value2'; RevertMode = 'UseDefaultValue'; DefaultValue = 999; PreviousValueType = 'QWord'; Applied = $true }
            @{ Index = 2; Path = 'HKCU:\Software\WinForgeTest\Created'; Property = 'Value3'; RevertMode = 'DeleteKeyIfCreated'; KeyExisted = $false; Applied = $true }
        )
        $r = Undo-WFSingleTweak -Tweak $syntheticTweak
        Assert-Equal 'Success' $r.Result 'Result'
        Assert-Equal 3 $script:RegistryCalls.Count 'Registry calls'
        Assert-Equal 'SET|HKCU:\Software\WinForgeTest\Allowed|Value1|DWord|5' $script:RegistryCalls[0] 'RestorePrevious writes the catalog path'
        Assert-Equal 'SET|HKCU:\Software\WinForgeTest\Allowed|Value2|DWord|7' $script:RegistryCalls[1] 'UseDefaultValue uses catalog DefaultValue (7) and ValueType, not JSON (999/QWord)'
        Assert-Equal 'REMOVEKEYTREE|HKCU:\Software\WinForgeTest\Created' $script:RegistryCalls[2] 'DeleteKeyIfCreated on catalog key'
    }

    Invoke-Case 'RB-06' 'Real catalog tweak (DisableTelemetry) accepts its own genuine snapshot shape' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        $tw = @($cat.Tweaks | Where-Object { $_.Id -eq 'DisableTelemetry' })[0]
        $a = @($tw.Actions)[0]
        $snap = [pscustomobject]@{ TweakId = 'DisableTelemetry'; Actions = @([pscustomobject]@{ Index = 0; Path = $a.Path; Property = $a.Property; RevertMode = $a.RevertMode; Applied = $true; ValueExisted = $false; KeyExisted = $true }) }
        Assert-Equal $null (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $snap) 'No catalog mismatch'
        Assert-Equal $null (Test-WFSnapshotSchema -Tweak $tw -Snapshot $snap) 'No schema mismatch'
    }

    Invoke-Case 'RB-07' 'Powercfg catalog action with an injected registry Path is rejected' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        $tw = @($cat.Tweaks | Where-Object { $_.Id -eq 'SetPowerHighPerformance' })[0]
        $snap = [pscustomobject]@{ TweakId = 'SetPowerHighPerformance'; Actions = @([pscustomobject]@{ Index = 0; Type = 'Powercfg'; Path = 'HKLM:\SYSTEM\CurrentControlSet'; RevertMode = 'DeleteKeyIfCreated'; Applied = $true }) }
        Assert-True ($null -ne (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $snap)) 'Mismatch reported'
        $clean = [pscustomobject]@{ TweakId = 'SetPowerHighPerformance'; Actions = @([pscustomobject]@{ Index = 0; Type = 'Powercfg'; Applied = $false }) }
        Assert-Equal $null (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $clean) 'Genuine Powercfg snapshot accepted'
        Assert-Equal $null (Test-WFSnapshotSchema -Tweak $tw -Snapshot $clean) 'Genuine Powercfg snapshot schema accepted'
    }

    Invoke-Case 'RB-08' 'Every catalog tweak accepts a genuine snapshot after JSON round-trip' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        foreach ($tw in @($cat.Tweaks)) {
            $acts = @(); $i = 0
            foreach ($a in @($tw.Actions)) {
                if ($null -ne $a.Type -and $a.Type -eq 'Powercfg') { $acts += @{ Index = $i; Type = 'Powercfg'; Applied = $true } }
                else {
                    $acts += @{ Index = $i; Path = $a.Path; Property = $a.Property; RevertMode = $a.RevertMode; Applied = $true
                        KeyExisted = $true; ValueExisted = $true; PreviousValue = $(if ($a.ValueType -eq 'String') { 'prev' } else { 1 }); PreviousValueType = $a.ValueType }
                }
                $i++
            }
            $snap = ([ordered]@{ TweakId = $tw.Id; Actions = $acts } | ConvertTo-Json -Depth 10) | ConvertFrom-Json
            Assert-Equal $null (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $snap) "Catalog $($tw.Id)"
            Assert-Equal $null (Test-WFSnapshotSchema -Tweak $tw -Snapshot $snap) "Schema $($tw.Id)"
        }
    }

    Invoke-Case 'RB-09' "Missing 'Applied' is rejected before any write (no StrictMode crash)" {
        $script:RegistryCalls.Clear()
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(
            @{ Index = 0; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord'; Applied = $true }
            @{ Index = 1; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value2'; RevertMode = 'UseDefaultValue' }
        )
        $r = Undo-WFSingleTweak -Tweak $syntheticTweak
        Assert-Equal 'Failed' $r.Result 'Result'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls (valid first action not applied either)'
    }

    Invoke-Case 'RB-10' 'Schema violations (types, missing flags, bad previous values) reject the whole rollback' {
        $script:RegistryCalls.Clear()
        $base = @{ Index = 0; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; Applied = $true }
        $cases = @(
            @{ Label = 'ValueExisted missing'; Extra = @{ PreviousValue = 5; PreviousValueType = 'DWord' } }
            @{ Label = 'ValueExisted not bool'; Extra = @{ ValueExisted = 'yes'; PreviousValue = 5; PreviousValueType = 'DWord' } }
            @{ Label = 'unknown value type'; Extra = @{ ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'Evil' } }
            @{ Label = 'DWord with string value'; Extra = @{ ValueExisted = $true; PreviousValue = 'cmd /c calc'; PreviousValueType = 'DWord' } }
            @{ Label = 'DWord out of range'; Extra = @{ ValueExisted = $true; PreviousValue = 99999999999; PreviousValueType = 'DWord' } }
            @{ Label = 'String with number'; Extra = @{ ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'String' } }
            @{ Label = 'MultiString with number'; Extra = @{ ValueExisted = $true; PreviousValue = @('a', 1); PreviousValueType = 'MultiString' } }
            @{ Label = 'Binary out of byte range'; Extra = @{ ValueExisted = $true; PreviousValue = @(1, 300); PreviousValueType = 'Binary' } }
            @{ Label = 'Applied not bool'; Extra = @{ Applied = 'true'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord' } }
        )
        foreach ($c in $cases) {
            $a = $base.Clone(); foreach ($k in $c.Extra.Keys) { $a[$k] = $c.Extra[$k] }
            New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @($a)
            Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result $c.Label
        }
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(@{ Index = 2; Path = 'HKCU:\Software\WinForgeTest\Created'; Property = 'Value3'; RevertMode = 'DeleteKeyIfCreated'; Applied = $true })
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'KeyExisted missing'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls'
    }

    Invoke-Case 'RB-11' 'Snapshot store writable by an untrusted account (BUILTIN\Users) is refused' {
        $script:RegistryCalls.Clear()
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @(
            @{ Index = 0; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord'; Applied = $true }
        )
        Assert-Equal $null (Test-WFSnapshotStoreSecure -Paths @($Script:WF_BackupTweaks)) 'Fixture store starts secure'
        $usersSid = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-545')
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($usersSid, [System.Security.AccessControl.FileSystemRights]::Write, [System.Security.AccessControl.AccessControlType]::Allow)
        $acl = Get-Acl -LiteralPath $Script:WF_BackupTweaks
        $acl.AddAccessRule($rule)
        Set-Acl -LiteralPath $Script:WF_BackupTweaks -AclObject $acl
        try {
            $r = Undo-WFSingleTweak -Tweak $syntheticTweak
            Assert-Equal 'Failed' $r.Result 'Result with Users:Write on store'
            Assert-True ($r.Reason -match 'deposu') 'Reason names the snapshot store'
            Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls'
        }
        finally {
            $acl = Get-Acl -LiteralPath $Script:WF_BackupTweaks
            $null = $acl.RemoveAccessRule($rule)
            Set-Acl -LiteralPath $Script:WF_BackupTweaks -AclObject $acl
        }
        Assert-Equal 'Success' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Secure store accepted again'
    }

    Invoke-Case 'RB-12' 'Registry parent path is computed without Split-Path (PS 5.1 parameter-set bug)' {
        Assert-Equal 'HKCU:\Software\A' (Get-WFRegistryParentPath -Path 'HKCU:\Software\A\B') 'Nested key'
        Assert-Equal 'HKCU:\Software' (Get-WFRegistryParentPath -Path 'HKCU:\Software\A\') 'Trailing backslash'
        Assert-Equal $null (Get-WFRegistryParentPath -Path 'HKCU:\Software') 'Hive child has no parent key'
        Assert-Equal $null (Get-WFRegistryParentPath -Path 'HKCU:\') 'Hive root'
        # Non-existent key under a GUID-shaped parent: exercises the former Split-Path line without any write.
        $missing = 'HKCU:\Software\WinForgeTest_{0}\{{00000000-0000-0000-0000-000000000000}}\Sub' -f [guid]::NewGuid().ToString('N')
        $threw = $null
        try { Remove-WFRegistryKeyTreeReal -Path $missing } catch { $threw = $_.Exception.Message }
        Assert-Equal $null $threw 'Remove-WFRegistryKeyTree does not throw on PS 5.1/7'
    }

    Invoke-Case 'RB-15' 'Store errors fail closed: listing denied, insecure ancestor and insecure snapshot file never fall back' {
        $okAction = @{ Index = 0; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value1'; RevertMode = 'RestorePrevious'; ValueExisted = $true; PreviousValue = 5; PreviousValueType = 'DWord'; Applied = $true }
        $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
        # a) verified absence (store present, no snapshot) -> catalog fallback runs
        Get-ChildItem -LiteralPath $Script:WF_BackupTweaks -File | Remove-Item -Force
        $script:RegistryCalls.Clear()
        $r = Undo-WFSingleTweak -Tweak $syntheticTweak
        Assert-True ($script:RegistryCalls.Count -gt 0) 'Fallback runs only for a verified missing snapshot'
        Assert-True ($r.Reason -match 'Snapshot yok') 'Fallback reason'

        # b) listing denied -> Failed, zero writes (old code: SilentlyContinue -> fallback)
        $deny = New-Object System.Security.AccessControl.FileSystemAccessRule($me, [System.Security.AccessControl.FileSystemRights]::ListDirectory, [System.Security.AccessControl.AccessControlType]::Deny)
        $acl = Get-Acl -LiteralPath $Script:WF_BackupTweaks; $acl.AddAccessRule($deny); Set-Acl -LiteralPath $Script:WF_BackupTweaks -AclObject $acl
        try {
            $script:RegistryCalls.Clear()
            $r = Undo-WFSingleTweak -Tweak $syntheticTweak
            Assert-Equal 'Failed' $r.Result 'Listing denied'
            Assert-Equal 0 $script:RegistryCalls.Count 'No fallback writes when listing fails'
        }
        finally { $acl = Get-Acl -LiteralPath $Script:WF_BackupTweaks; $null = $acl.RemoveAccessRule($deny); Set-Acl -LiteralPath $Script:WF_BackupTweaks -AclObject $acl }

        # c) insecure ancestor: BUILTIN\Users may delete/rename children of a directory above 'backups'
        $savedStore = $Script:WF_BackupTweaks
        $insecure = Join-Path $workRoot 'insecure_parent'
        $altBackups = Join-Path $insecure 'backups'
        $altStore = Join-Path $altBackups 'tweaks'
        New-Item -ItemType Directory -Path $altStore -Force | Out-Null
        Set-Acl -LiteralPath $altBackups -AclObject $secureAcl
        $insAcl = Get-Acl -LiteralPath $insecure
        $insAcl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
            (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-545')), [System.Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles, [System.Security.AccessControl.AccessControlType]::Allow)))
        Set-Acl -LiteralPath $insecure -AclObject $insAcl
        try {
            $Script:WF_BackupTweaks = $altStore
            $script:RegistryCalls.Clear()
            $r = Undo-WFSingleTweak -Tweak $syntheticTweak
            Assert-Equal 'Failed' $r.Result 'Insecure ancestor, no snapshot: no fallback'
            New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @($okAction)
            Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Insecure ancestor with snapshot'
            Assert-Equal 0 $script:RegistryCalls.Count 'No writes under an insecure ancestor'
            Assert-True ($null -ne (Test-WFSnapshotStoreChainSecure -StorePath $altStore).Issue) 'Chain check names the ancestor'
        }
        finally { $Script:WF_BackupTweaks = $savedStore }

        # d) snapshot FILE writable by BUILTIN\Users (ACL read from the open handle) -> Failed
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @($okAction)
        $snapPath = @(Get-ChildItem -LiteralPath $Script:WF_BackupTweaks -File)[0].FullName
        $fAcl = Get-Acl -LiteralPath $snapPath
        $fAcl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule((New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-545')), [System.Security.AccessControl.FileSystemRights]::Write, [System.Security.AccessControl.AccessControlType]::Allow)))
        Set-Acl -LiteralPath $snapPath -AclObject $fAcl
        $script:RegistryCalls.Clear()
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Insecure snapshot file'
        Assert-Equal 0 $script:RegistryCalls.Count 'No writes from an insecure snapshot file'
        New-SnapshotFile -TweakId 'SyntheticRollback' -Actions @($okAction)
        Assert-Equal 'Success' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Secure snapshot accepted again'
    }

    $arrayTweak = @{
        Id = 'SyntheticArrays'; SupportsRollback = $true; RequiresExplorerRestart = $false; RequiresReboot = $false
        Actions = @(
            @{ Type = 'Registry'; Path = 'HKCU:\Software\WinForgeTest\Arrays'; Property = 'Bin'; ValueType = 'Binary'; DesiredValue = [byte[]]@(9); RevertMode = 'RestorePrevious' }
            @{ Type = 'Registry'; Path = 'HKCU:\Software\WinForgeTest\Arrays'; Property = 'Multi'; ValueType = 'MultiString'; DesiredValue = @('z'); RevertMode = 'RestorePrevious' }
        )
    }
    function Set-RawSnapshot {
        param([string]$TweakId, [string]$Json)
        Get-ChildItem -LiteralPath $Script:WF_BackupTweaks -File | Remove-Item -Force
        [System.IO.File]::WriteAllText((Join-Path $Script:WF_BackupTweaks ("{0}_20261218_120000.json" -f $TweakId)), $Json)
    }

    Invoke-Case 'RB-13' 'Binary/MultiString previous values keep their shape (empty, one, many) through JSON and restore' {
        $shapes = @(
            @{ Label = 'empty';  Bin = '[]';        Multi = '[]';            BinCount = 0; MultiCount = 0 }
            @{ Label = 'single'; Bin = '[7]';       Multi = '["a"]';         BinCount = 1; MultiCount = 1 }
            @{ Label = 'many';   Bin = '[1,2,255]'; Multi = '["a","b","c"]'; BinCount = 3; MultiCount = 3 }
        )
        foreach ($s in $shapes) {
            $script:RegistryCalls.Clear(); $script:RegistryValues.Clear()
            $json = '{"TweakId":"SyntheticArrays","Actions":[' +
                '{"Index":0,"Path":"HKCU:\\Software\\WinForgeTest\\Arrays","Property":"Bin","RevertMode":"RestorePrevious","Applied":true,"ValueExisted":true,"PreviousValueType":"Binary","PreviousValue":' + $s.Bin + '},' +
                '{"Index":1,"Path":"HKCU:\\Software\\WinForgeTest\\Arrays","Property":"Multi","RevertMode":"RestorePrevious","Applied":true,"ValueExisted":true,"PreviousValueType":"MultiString","PreviousValue":' + $s.Multi + '}]}'
            Set-RawSnapshot -TweakId 'SyntheticArrays' -Json $json
            $r = Undo-WFSingleTweak -Tweak $arrayTweak
            Assert-Equal 'Success' $r.Result "$($s.Label): result"
            Assert-Equal 2 $script:RegistryValues.Count "$($s.Label): two writes"
            $bin = $script:RegistryValues[0]; $multi = $script:RegistryValues[1]
            Assert-True ($bin -is [byte[]]) "$($s.Label): Binary written as byte[] (got $(if ($null -eq $bin) { 'null' } else { $bin.GetType().Name }))"
            Assert-Equal $s.BinCount $bin.Length "$($s.Label): Binary length"
            Assert-True ($multi -is [string[]]) "$($s.Label): MultiString written as string[]"
            Assert-Equal $s.MultiCount $multi.Length "$($s.Label): MultiString length"
        }
        Assert-Equal 255 $bin[2] 'Binary byte values preserved'
    }

    Invoke-Case 'RB-14' 'Single-element JSON array in a scalar field is rejected (no [x] -> x unrolling)' {
        $ok = '"Index":0,"Path":"HKCU:\\Software\\WinForgeTest\\Allowed","Property":"Value1","RevertMode":"RestorePrevious","Applied":true,"ValueExisted":true,"PreviousValueType":"DWord","PreviousValue":5'
        $variants = @(
            @{ Label = 'PreviousValue [5] for DWord'; Body = $ok.Replace('"PreviousValue":5', '"PreviousValue":[5]') }
            @{ Label = 'Applied [true]';              Body = $ok.Replace('"Applied":true', '"Applied":[true]') }
            @{ Label = 'ValueExisted [true]';         Body = $ok.Replace('"ValueExisted":true', '"ValueExisted":[true]') }
            @{ Label = 'PreviousValueType ["DWord"]'; Body = $ok.Replace('"PreviousValueType":"DWord"', '"PreviousValueType":["DWord"]') }
            @{ Label = 'Index [0]';                   Body = $ok.Replace('"Index":0', '"Index":[0]') }
            @{ Label = 'Path [..]';                   Body = $ok.Replace('"Path":"HKCU:\\Software\\WinForgeTest\\Allowed"', '"Path":["HKCU:\\Software\\WinForgeTest\\Allowed"]') }
            @{ Label = 'String value ["x"]';          Body = $ok.Replace('"PreviousValueType":"DWord","PreviousValue":5', '"PreviousValueType":"String","PreviousValue":["x"]') }
        )
        $script:RegistryCalls.Clear()
        Set-RawSnapshot -TweakId 'SyntheticRollback' -Json ('{"TweakId":"SyntheticRollback","Actions":[{' + $ok + '}]}')
        Assert-Equal 'Success' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Scalar baseline accepted'
        $script:RegistryCalls.Clear()
        foreach ($v in $variants) {
            Set-RawSnapshot -TweakId 'SyntheticRollback' -Json ('{"TweakId":"SyntheticRollback","Actions":[{' + $v.Body + '}]}')
            Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result $v.Label
        }
        Set-RawSnapshot -TweakId 'SyntheticRollback' -Json ('{"TweakId":["SyntheticRollback"],"Actions":[{' + $ok + '}]}')
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'TweakId ["..."]'
        Set-RawSnapshot -TweakId 'SyntheticRollback' -Json ('{"TweakId":"SyntheticRollback","Actions":{' + $ok + '}}')
        Assert-Equal 'Failed' (Undo-WFSingleTweak -Tweak $syntheticTweak).Result 'Actions object instead of array'
        Assert-Equal 0 $script:RegistryCalls.Count 'Registry calls for rejected variants'
    }

    # ---- 3. Temp cleanup: handle chain (root + directories held without FILE_SHARE_DELETE) ------
    $tempRoot = Join-Path $workRoot 'temp_root'
    $outside = Join-Path $workRoot 'outside_target'
    $junction = Join-Path $tempRoot 'link_to_outside'
    $cutoff = (Get-Date).AddDays(-7)

    function Initialize-TempFixture {
        Remove-Junction $junction
        Remove-Item -LiteralPath $tempRoot, $outside -Recurse -Force -ErrorAction SilentlyContinue
        foreach ($d in @($tempRoot, (Join-Path $tempRoot 'sub'), $outside)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
        $old = (Get-Date).AddDays(-30)
        foreach ($f in @((Join-Path $tempRoot 'old.txt'), (Join-Path $tempRoot 'sub\old2.txt'), (Join-Path $outside 'victim.txt'), (Join-Path $outside 'old2.txt'))) {
            [System.IO.File]::WriteAllText($f, 'x')
            (Get-Item -LiteralPath $f).LastWriteTime = $old
        }
        [System.IO.File]::WriteAllText((Join-Path $tempRoot 'new.txt'), 'x')
    }

    Invoke-Case 'TMP-01' 'Junction inside Temp is not followed; old files outside root survive' {
        Initialize-TempFixture
        New-Junction -Link $junction -Target $outside
        $r = Invoke-WFTempTreeClean -RootPath $tempRoot -Cutoff $cutoff
        Assert-True (-not $r.RootRejected) 'Plain root accepted'
        Assert-True ($r.SkippedReparse -ge 1) 'Junction counted as skipped'
        Assert-Equal 2 $r.Deleted 'old.txt and sub\old2.txt deleted'
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'victim.txt')) 'Victim outside root still exists'
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'old2.txt')) 'Outside old2.txt still exists'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'old.txt'))) 'Old file in root deleted'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'sub\old2.txt'))) 'Old file in subdir deleted'
        Assert-True (Test-Path -LiteralPath (Join-Path $tempRoot 'new.txt')) 'Recent file kept'
        Assert-True (Test-Path -LiteralPath $junction) 'Junction itself left in place'
        # Clear-WFTempFiles wrapper on the same tree (nothing left to delete; must not throw)
        $null = Clear-WFTempFiles -Targets @([ordered]@{ Label = 'Test Temp'; Path = $tempRoot }) 6>$null
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'victim.txt')) 'Victim survives the wrapper'
    }

    Invoke-Case 'TMP-02' 'Temp root that is itself a junction is rejected' {
        Initialize-TempFixture
        $rootLink = Join-Path $workRoot 'root_link'
        New-Junction -Link $rootLink -Target $outside
        $r = Invoke-WFTempTreeClean -RootPath $rootLink -Cutoff $cutoff
        Assert-True $r.RootRejected 'Root rejected'
        Assert-Equal 0 $r.Deleted 'Nothing deleted'
        $null = Clear-WFTempFiles -Targets @([ordered]@{ Label = 'Junction Root'; Path = $rootLink }) 6>$null
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'victim.txt')) 'Victim behind root junction still exists'
    }

    Invoke-Case 'TMP-03' 'Scope does not depend on path text: case-variant root with trailing separator gives the same result' {
        Initialize-TempFixture
        $variant = $tempRoot.ToUpperInvariant() + '\'
        $r = Invoke-WFTempTreeClean -RootPath $variant -Cutoff $cutoff
        Assert-True (-not $r.RootRejected) "Case-variant root accepted ($($r.RootReason))"
        Assert-Equal 2 $r.Deleted 'Same two old files deleted'
        Assert-Equal 0 $r.Rejected 'No rejections'
        Assert-True (Test-Path -LiteralPath (Join-Path $tempRoot 'new.txt')) 'Recent file kept'
    }

    Invoke-Case 'TMP-04' 'Temp root below an ancestor junction is rejected (ancestor walk)' {
        Initialize-TempFixture
        $realParent = Join-Path $workRoot 'real_parent'
        $child = Join-Path $realParent 'temp_child'
        New-Item -ItemType Directory -Path $child -Force | Out-Null
        $survivor = Join-Path $child 'old.txt'
        [System.IO.File]::WriteAllText($survivor, 'x'); (Get-Item -LiteralPath $survivor).LastWriteTime = (Get-Date).AddDays(-30)
        $ancLink = Join-Path $workRoot 'anc_link'
        New-Junction -Link $ancLink -Target $realParent
        $viaAncestor = Join-Path $ancLink 'temp_child'
        Assert-True ((Invoke-WFTempTreeClean -RootPath $viaAncestor -Cutoff $cutoff).RootRejected) 'Root via ancestor junction rejected'
        $null = Clear-WFTempFiles -Targets @([ordered]@{ Label = 'Ancestor Junction'; Path = $viaAncestor }) 6>$null
        Assert-True (Test-Path -LiteralPath $survivor) 'Nothing deleted through ancestor junction'
    }

    Invoke-Case 'TMP-05' 'Race during deletion: root/subdir cannot be renamed or swapped for a junction; outside files survive' {
        Initialize-TempFixture
        $sub = Join-Path $tempRoot 'sub'
        $race = @{ SubRenamed = $null; RootRenamed = $null; Hooked = 0 }
        $hook = [System.Action[string]] {
            param($displayPath)
            if ($displayPath -notlike '*\sub\old2.txt') { return }
            $race.Hooked++
            # 1) rename the directory being processed (needed to swap it for a junction)
            try { [System.IO.Directory]::Move($sub, (Join-Path $tempRoot 'sub_moved')); $race.SubRenamed = $true } catch { $race.SubRenamed = $false }
            # 2) rename the root itself
            try { [System.IO.Directory]::Move($tempRoot, (Join-Path $workRoot 'temp_root_moved')); $race.RootRenamed = $true } catch { $race.RootRenamed = $false }
        }
        $r = Invoke-WFTempTreeClean -RootPath $tempRoot -Cutoff $cutoff -BeforeDelete $hook
        Assert-Equal 1 $race.Hooked 'Race hook ran before deleting sub\old2.txt'
        Assert-Equal $false $race.SubRenamed 'Subdirectory held open cannot be renamed'
        Assert-Equal $false $race.RootRenamed 'Root held open cannot be renamed'
        Assert-Equal 2 $r.Deleted 'Files deleted inside the verified tree'
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'old2.txt')) 'Same-named file outside root survives the race'
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'victim.txt')) 'Victim outside root survives the race'
        # After the run (handles closed) the directory can be renamed again: the lock was only held during cleanup.
        [System.IO.Directory]::Move($sub, (Join-Path $tempRoot 'sub_after'))
        Assert-True (Test-Path -LiteralPath (Join-Path $tempRoot 'sub_after')) 'Rename succeeds after cleanup'
    }

    Invoke-Case 'TMP-06' 'Read-only old file is deleted through the handle' {
        Initialize-TempFixture
        $ro = Join-Path $tempRoot 'readonly.txt'
        [System.IO.File]::WriteAllText($ro, 'x')
        (Get-Item -LiteralPath $ro).LastWriteTime = (Get-Date).AddDays(-30)
        Set-ItemProperty -LiteralPath $ro -Name IsReadOnly -Value $true
        $r = Invoke-WFTempTreeClean -RootPath $tempRoot -Cutoff $cutoff
        Assert-Equal 0 $r.Errors 'No errors'
        Assert-True (-not (Test-Path -LiteralPath $ro)) 'Read-only file gone'
    }
}
finally {
    # Remove junctions first (rmdir removes the link, not the target), then the work tree.
    foreach ($j in @((Join-Path $workRoot 'temp_root\link_to_outside'), (Join-Path $workRoot 'temp_root\sub'), (Join-Path $workRoot 'root_link'), (Join-Path $workRoot 'anc_link'))) {
        $it = Get-Item -LiteralPath $j -Force -ErrorAction SilentlyContinue
        if ($null -ne $it -and (($it.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)) { Remove-Junction $j }
    }
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
}

$failed = @($script:Results | Where-Object { $_.Status -ne 'PASS' }).Count
Write-Host ''
Write-Host ("TOTAL: {0} | Passed={1} | Failed={2}" -f $script:Results.Count, ($script:Results.Count - $failed), $failed)
if ($failed -gt 0 -or $script:Results.Count -eq 0) { exit 1 }
exit 0
