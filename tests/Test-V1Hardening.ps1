<#
.SYNOPSIS
    Offline regression tests for the v1 (frozen-legacy) PowerShell security patches.

.DESCRIPTION
    Covers the three Faz 0 v1 hardening fixes without touching the real registry or real Temp folders:
      1. Import-WFDataFile (WinForge.ps1): catalogs are read as data only (no code execution), UTF-8 safe on PS 5.1.
      2. Undo-WFSingleTweak / Test-WFSnapshotAgainstCatalog (Set-WindowsTweaks.ps1): rollback snapshot JSON is
         allowlisted against the catalog; registry writers are mocked and must not be called on rejection.
      3. Get-WFTempCandidateFiles / Clear-WFTempFiles (Invoke-Maintenance.ps1): directory junctions are never followed.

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

function Import-V1Function {
    param([Parameter(Mandatory = $true)][string]$File, [Parameter(Mandatory = $true)][string[]]$Name)
    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $repoRoot $File), [ref]$tokens, [ref]$parseErrors)
    if (@($parseErrors).Count -gt 0) { throw "Parse error in ${File}: $($parseErrors[0].Message)" }
    foreach ($n in $Name) {
        $fd = $ast.Find({ param($a) $a -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $a.Name -eq $n }, $true)
        if ($null -eq $fd) { throw "Function '$n' not found in $File" }
        # Define in script scope (functions are called from this script only)
        . ([scriptblock]::Create($fd.Extent.Text))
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

# ---- Load v1 functions under test -------------------------------------------------------------
Import-V1Function -File 'WinForge.ps1' -Name 'Import-WFDataFile'
Import-V1Function -File 'modules\Set-WindowsTweaks.ps1' -Name 'Get-WFSnapshotField', 'Test-WFSnapshotAgainstCatalog', 'Undo-WFSingleTweak', 'Get-WFLatestSnapshotFile'
Import-V1Function -File 'modules\Invoke-Maintenance.ps1' -Name 'Get-WFTempCandidateFiles', 'Test-WFPathHasNoReparseAncestor', 'Clear-WFTempFiles'

# ---- Mocks (registry writers record calls; logging is silent) -------------------------------
$script:RegistryCalls = New-Object System.Collections.Generic.List[string]
function Write-WFLog { param($Message, $Level, $Source) }
function Set-WFRegistryValue { param($Path, $Property, $ValueType, $Value) $script:RegistryCalls.Add("SET|$Path|$Property|$ValueType|$Value") }
function Remove-WFRegistryValue { param($Path, $Property) $script:RegistryCalls.Add("REMOVEVALUE|$Path|$Property") }
function Remove-WFRegistryKeyTree { param($Path) $script:RegistryCalls.Add("REMOVEKEYTREE|$Path") }

$workRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("WinForge_V1Hardening_{0}" -f [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workRoot -Force | Out-Null
$Script:WF_BackupTweaks = Join-Path $workRoot 'backups_tweaks'
New-Item -ItemType Directory -Path $Script:WF_BackupTweaks -Force | Out-Null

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
        $evil = Join-Path $workRoot 'evil.psd1'
        [System.IO.File]::WriteAllText($evil, "@{ A = `$(New-Item -ItemType File -Path '$marker') }")
        $threw = $false
        try { $null = Import-WFDataFile -Path $evil } catch { $threw = $true }
        Assert-True $threw 'Import throws on non-constant value'
        Assert-True (-not (Test-Path -LiteralPath $marker)) 'Embedded command did not run'
    }

    Invoke-Case 'DF-04' 'Data file with statements before the hashtable is rejected' {
        $marker = Join-Path $workRoot 'df04-marker.txt'
        $evil = Join-Path $workRoot 'evil2.psd1'
        [System.IO.File]::WriteAllText($evil, "New-Item -ItemType File -Path '$marker'`n@{ A = 1 }")
        $threw = $false
        try { $null = Import-WFDataFile -Path $evil } catch { $threw = $true }
        Assert-True $threw 'Import throws on multiple statements'
        Assert-True (-not (Test-Path -LiteralPath $marker)) 'Leading command did not run'
    }

    # ---- 2. Rollback allowlist ----------------------------------------------------------------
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
            @{ Index = 0; Path = 'HKLM:\SYSTEM\CurrentControlSet\Services'; Property = 'Value1'; RevertMode = 'DeleteKeyIfCreated'; KeyExisted = $false; Applied = $true }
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
            @{ Index = 1; Path = 'HKCU:\Software\WinForgeTest\Allowed'; Property = 'Value2'; RevertMode = 'UseDefaultValue'; DefaultValue = 999; PreviousValueType = 'DWord'; Applied = $true }
        )
        $r = Undo-WFSingleTweak -Tweak $syntheticTweak
        Assert-Equal 'Success' $r.Result 'Result'
        Assert-Equal 2 $script:RegistryCalls.Count 'Registry calls'
        Assert-Equal 'SET|hkcu:\software\winforgetest\allowed|Value1|DWord|5' $script:RegistryCalls[0] 'RestorePrevious write'
        Assert-Equal 'SET|HKCU:\Software\WinForgeTest\Allowed|Value2|DWord|7' $script:RegistryCalls[1] 'UseDefaultValue uses catalog DefaultValue (7), not JSON (999)'
    }

    Invoke-Case 'RB-06' 'Real catalog tweak (DisableTelemetry) accepts its own genuine snapshot shape' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        $tw = @($cat.Tweaks | Where-Object { $_.Id -eq 'DisableTelemetry' })[0]
        $a = @($tw.Actions)[0]
        $snap = [pscustomobject]@{ TweakId = 'DisableTelemetry'; Actions = @([pscustomobject]@{ Index = 0; Path = $a.Path; Property = $a.Property; RevertMode = $a.RevertMode }) }
        Assert-Equal $null (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $snap) 'No mismatch'
    }

    Invoke-Case 'RB-07' 'Powercfg catalog action with an injected registry Path is rejected' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        $tw = @($cat.Tweaks | Where-Object { $_.Id -eq 'SetPowerHighPerformance' })[0]
        $snap = [pscustomobject]@{ TweakId = 'SetPowerHighPerformance'; Actions = @([pscustomobject]@{ Index = 0; Type = 'Powercfg'; Path = 'HKLM:\SYSTEM\CurrentControlSet'; RevertMode = 'DeleteKeyIfCreated' }) }
        Assert-True ($null -ne (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $snap)) 'Mismatch reported'
        $clean = [pscustomobject]@{ TweakId = 'SetPowerHighPerformance'; Actions = @([pscustomobject]@{ Index = 0; Type = 'Powercfg'; Applied = $false }) }
        Assert-Equal $null (Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $clean) 'Genuine Powercfg snapshot accepted'
    }

    Invoke-Case 'RB-08' 'Every catalog tweak accepts a genuine snapshot after JSON round-trip' {
        $cat = Import-WFDataFile -Path (Join-Path $repoRoot 'data\TweakCatalog.psd1')
        foreach ($tw in @($cat.Tweaks)) {
            $acts = @(); $i = 0
            foreach ($a in @($tw.Actions)) {
                if ($null -ne $a.Type -and $a.Type -eq 'Powercfg') { $acts += @{ Index = $i; Type = 'Powercfg'; Applied = $false } }
                else { $acts += @{ Index = $i; Path = $a.Path; Property = $a.Property; RevertMode = $a.RevertMode; Applied = $false } }
                $i++
            }
            $snap = ([ordered]@{ TweakId = $tw.Id; Actions = $acts } | ConvertTo-Json -Depth 10) | ConvertFrom-Json
            $m = Test-WFSnapshotAgainstCatalog -Tweak $tw -Snapshot $snap
            Assert-Equal $null $m "Tweak $($tw.Id)"
        }
    }

    # ---- 3. Temp cleanup never follows junctions ----------------------------------------------
    $tempRoot = Join-Path $workRoot 'temp_root'
    $outside = Join-Path $workRoot 'outside_target'
    $junction = Join-Path $tempRoot 'link_to_outside'

    function Initialize-TempFixture {
        foreach ($d in @($tempRoot, (Join-Path $tempRoot 'sub'), $outside)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
        $old = (Get-Date).AddDays(-30)
        foreach ($f in @((Join-Path $tempRoot 'old.txt'), (Join-Path $tempRoot 'sub\old2.txt'), (Join-Path $outside 'victim.txt'))) {
            [System.IO.File]::WriteAllText($f, 'x')
            (Get-Item -LiteralPath $f).LastWriteTime = $old
        }
        [System.IO.File]::WriteAllText((Join-Path $tempRoot 'new.txt'), 'x')
    }

    Invoke-Case 'TMP-01' 'Junction inside Temp is not followed; old files outside root survive' {
        Initialize-TempFixture
        $null = & cmd.exe /c mklink /J "$junction" "$outside" 2>&1
        Assert-True ((Get-Item -LiteralPath $junction -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint) 'Junction fixture created'
        $scan = Get-WFTempCandidateFiles -RootPath $tempRoot -Cutoff (Get-Date).AddDays(-7)
        Assert-True ($scan.SkippedReparse -ge 1) 'Junction counted as skipped'
        Assert-True (@($scan.Files | Where-Object { $_.FullName -like "$outside*" -or $_.FullName -like "$junction*" }).Count -eq 0) 'No candidate under junction'

        $null = Clear-WFTempFiles -Targets @([ordered]@{ Label = 'Test Temp'; Path = $tempRoot }) 6>$null
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'victim.txt')) 'Victim outside root still exists'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'old.txt'))) 'Old file in root deleted'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'sub\old2.txt'))) 'Old file in subdir deleted'
        Assert-True (Test-Path -LiteralPath (Join-Path $tempRoot 'new.txt')) 'Recent file kept'
        Assert-True (Test-Path -LiteralPath $junction) 'Junction itself left in place'
    }

    Invoke-Case 'TMP-03' 'Pre-delete ancestor check rejects a path that traverses a junction' {
        Initialize-TempFixture
        if (-not (Test-Path -LiteralPath $junction)) { $null = & cmd.exe /c mklink /J "$junction" "$outside" 2>&1 }
        $viaJunction = Join-Path $junction 'victim.txt'
        Assert-True (Test-Path -LiteralPath $viaJunction) 'Fixture path through junction resolves'
        Assert-True (-not (Test-WFPathHasNoReparseAncestor -RootPath $tempRoot -FilePath $viaJunction)) 'Path via junction rejected'
        Assert-True (Test-WFPathHasNoReparseAncestor -RootPath $tempRoot -FilePath (Join-Path $tempRoot 'new.txt')) 'Plain path accepted'
        Assert-True (-not (Test-WFPathHasNoReparseAncestor -RootPath $tempRoot -FilePath (Join-Path $outside 'victim.txt'))) 'Path outside root rejected'
    }

    Invoke-Case 'TMP-02' 'Temp root that is itself a junction is rejected' {
        $rootLink = Join-Path $workRoot 'root_link'
        $null = & cmd.exe /c mklink /J "$rootLink" "$outside" 2>&1
        $scan = Get-WFTempCandidateFiles -RootPath $rootLink -Cutoff (Get-Date).AddDays(-7)
        Assert-True $scan.RootRejected 'Root rejected'
        $null = Clear-WFTempFiles -Targets @([ordered]@{ Label = 'Junction Root'; Path = $rootLink }) 6>$null
        Assert-True (Test-Path -LiteralPath (Join-Path $outside 'victim.txt')) 'Victim behind root junction still exists'
    }
}
finally {
    # Remove junctions first (rmdir removes the link, not the target), then the work tree.
    foreach ($j in @((Join-Path $workRoot 'temp_root\link_to_outside'), (Join-Path $workRoot 'root_link'))) {
        if (Test-Path -LiteralPath $j) { $null = & cmd.exe /c rmdir "$j" 2>&1 }
    }
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
}

$failed = @($script:Results | Where-Object { $_.Status -ne 'PASS' }).Count
Write-Host ''
Write-Host ("TOTAL: {0} | Passed={1} | Failed={2}" -f $script:Results.Count, ($script:Results.Count - $failed), $failed)
if ($failed -gt 0 -or $script:Results.Count -eq 0) { exit 1 }
exit 0
