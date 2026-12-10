#Requires -Version 5.1
<#
.SYNOPSIS
    Zero-dependency deterministic self-test suite for WinForge v2 G6 UI Acceptance Harness (Slice A).

.DESCRIPTION
    Tests all 22 Slice A matrix cases, engine primitive coverage for the 7 deferred Slice B/E
    cases (explicitly reported as DEFERRED, never PASSED in the 29-case matrix), and all 12
    mandatory SA01-SA09 negative controls (NC-01 through NC-12).

    Runs strictly against mock test doubles via the unexported module-private seam.
    Asserts live tripwire counters remain strictly zero across the entire run.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try { Add-Type -AssemblyName System.IO.Compression -ErrorAction Stop } catch { }
try { Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction Stop } catch { }

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$commonModulePath = Join-Path $repoRoot 'scripts\ui-acceptance\UIAcceptance.Common.psm1'
$receiptScriptPath = Join-Path $repoRoot 'scripts\ui-acceptance\New-UIBuildReceipt.ps1'
$entryScriptPath = Join-Path $repoRoot 'scripts\ui-acceptance\Invoke-UIAcceptance.ps1'
$selfTestScriptPath = $PSCommandPath

# Runtime classification banner
$runtimeBanner = if ($PSVersionTable.PSVersion.Major -ge 7) {
    'OFFICIAL_PS7_SELF_TEST'
}
else {
    'SUPPLEMENTAL_PS51_NON_OFFICIAL_ONLY'
}

Write-Host '=========================================================================='
Write-Host ("WinForge G6 UI Acceptance Harness Self-Test | Runtime: {0} (PS {1})" -f $runtimeBanner, $PSVersionTable.PSVersion)
Write-Host '=========================================================================='

# Import module cleanly and obtain module object for private seam tests
$mod = Import-Module -Name $commonModulePath -Force -PassThru -ErrorAction Stop

# Guarded pure-.NET kernel CreatePipe test fixture for NC-10 (independent SafeFileHandle read/write ends, 4 KiB kernel pipe backpressure, zero handle aliasing, works in sandbox on .NET 4.8 & .NET 10, zero Start-Sleep)
if (-not ('WinForge.UIAcceptance.Tests.PipeDrainFixture' -as [type])) {
    $pipeHelperCs = @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace WinForge.UIAcceptance.Tests
{
    public sealed class PipeDrainFixture : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreatePipe(
            out SafeFileHandle hReadPipe,
            out SafeFileHandle hWritePipe,
            IntPtr lpPipeAttributes,
            uint nSize);

        public Stream OutServer { get; private set; }
        public Stream ErrServer { get; private set; }
        public Task WritersTask { get; private set; }

        public PipeDrainFixture(int stdoutByteCount, int stderrByteCount)
        {
            SafeFileHandle outRead, outWrite, errRead, errWrite;
            if (!CreatePipe(out outRead, out outWrite, IntPtr.Zero, 4096))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe (stdout) failed.");
            }
            if (!CreatePipe(out errRead, out errWrite, IntPtr.Zero, 4096))
            {
                int err = Marshal.GetLastWin32Error();
                outRead.Dispose();
                outWrite.Dispose();
                throw new Win32Exception(err, "CreatePipe (stderr) failed.");
            }

            OutServer = new FileStream(outRead, FileAccess.Read, 4096, false);
            ErrServer = new FileStream(errRead, FileAccess.Read, 4096, false);

            FileStream outClient = new FileStream(outWrite, FileAccess.Write, 4096, false);
            FileStream errClient = new FileStream(errWrite, FileAccess.Write, 4096, false);

            Task outWriter = Task.Run(delegate
            {
                using (outClient)
                {
                    byte[] chunk = new byte[4096];
                    for (int i = 0; i < chunk.Length; i++) chunk[i] = (byte)'O';
                    int remaining = stdoutByteCount;
                    while (remaining > 0)
                    {
                        int toWrite = remaining < chunk.Length ? remaining : chunk.Length;
                        outClient.Write(chunk, 0, toWrite);
                        remaining -= toWrite;
                    }
                    outClient.Flush();
                }
            });

            Task errWriter = Task.Run(delegate
            {
                using (errClient)
                {
                    byte[] chunk = new byte[4096];
                    for (int i = 0; i < chunk.Length; i++) chunk[i] = (byte)'E';
                    int remaining = stderrByteCount;
                    while (remaining > 0)
                    {
                        int toWrite = remaining < chunk.Length ? remaining : chunk.Length;
                        errClient.Write(chunk, 0, toWrite);
                        remaining -= toWrite;
                    }
                    errClient.Flush();
                }
            });

            WritersTask = Task.WhenAll(outWriter, errWriter);
        }

        public void WaitWriters(int timeoutMs)
        {
            WritersTask.Wait(timeoutMs);
        }

        public void Dispose()
        {
            try { if (OutServer != null) OutServer.Dispose(); } catch { }
            try { if (ErrServer != null) ErrServer.Dispose(); } catch { }
        }
    }
}
'@
    Add-Type -TypeDefinition $pipeHelperCs -ErrorAction Stop
}

function Invoke-PipeDrainCase {
    param(
        [int]$StdoutBytes,
        [int]$StderrBytes,
        [int]$MaxStdout,
        [int]$MaxStderr,
        [int]$MaxAggregate,
        [int]$TimeoutMs = 5000
    )
    $fix = New-Object WinForge.UIAcceptance.Tests.PipeDrainFixture($StdoutBytes, $StderrBytes)
    try {
        $res = [WinForge.UIAcceptance.BoundedProcessRunner]::DrainStreamsBounded(
            $fix.OutServer, $fix.ErrServer, $MaxStdout, $MaxStderr, $MaxAggregate, $TimeoutMs)
        $fix.WaitWriters($TimeoutMs)
        return $res
    }
    finally {
        $fix.Dispose()
    }
}

# ============================================================================
# Built-In Zero-Dependency Assertion & Test Harness
# ============================================================================
$script:HarnessMetrics = @{ TotalMockTransportCalls = 0 }
$script:TestResults = New-Object 'System.Collections.Generic.List[object]'
$script:NcResults = New-Object 'System.Collections.Generic.List[object]'
$script:PrimitiveResults = New-Object 'System.Collections.Generic.List[object]'

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "ASSERT_TRUE FAILED: $Message" }
}

function Assert-False {
    param([bool]$Condition, [string]$Message)
    if ($Condition) { throw "ASSERT_FALSE FAILED: $Message" }
}

function Assert-Equal {
    param([object]$Expected, [object]$Actual, [string]$Message)
    if ($Expected -ne $Actual) {
        throw "ASSERT_EQUAL FAILED ($Message): Expected='$Expected', Actual='$Actual'"
    }
}

function Assert-NotNull {
    param([object]$Value, [string]$Message)
    if ($null -eq $Value) { throw "ASSERT_NOT_NULL FAILED: $Message" }
}

function Assert-Contains {
    param([string]$Haystack, [string]$Needle, [string]$Message)
    if ([string]::IsNullOrEmpty($Haystack) -or $Haystack.IndexOf($Needle, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "ASSERT_CONTAINS FAILED ($Message): '$Needle' not found."
    }
}

function Assert-NotContains {
    param([string]$Haystack, [string]$Needle, [string]$Message)
    if (-not [string]::IsNullOrEmpty($Haystack) -and $Haystack.IndexOf($Needle, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "ASSERT_NOT_CONTAINS FAILED ($Message): forbidden literal '$Needle' was present."
    }
}

function Invoke-TestCase {
    param(
        [string]$Id,
        [string]$Name,
        [string]$Category, # Matrix | NegativeControl | Primitive
        [scriptblock]$Body
    )
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $passed = $false
    $errMsg = ''
    try {
        & $Body
        $passed = $true
    }
    catch {
        $passed = $false
        $errMsg = $_.Exception.Message
    }
    finally {
        $sw.Stop()
    }

    $rec = [PSCustomObject]@{
        Id         = $Id
        Name       = $Name
        Category   = $Category
        Status     = if ($passed) { 'PASS' } else { 'FAIL' }
        DurationMs = $sw.ElapsedMilliseconds
        Error      = $errMsg
    }

    if ($Category -eq 'Matrix') { $script:TestResults.Add($rec) }
    elseif ($Category -eq 'NegativeControl') { $script:NcResults.Add($rec) }
    else { $script:PrimitiveResults.Add($rec) }

    $tag = if ($passed) { '[PASS]' } else { '[FAIL]' }
    Write-Host ("{0} {1,-8} {2} ({3} ms)" -f $tag, $Id, $Name, $sw.ElapsedMilliseconds)
    if (-not $passed) {
        Write-Host ("       ERROR: {0}" -f $errMsg)
    }
}

# ============================================================================
# Deterministic Synthetic Fixture & Mock Builders
# ============================================================================
$script:ValidCommitSha = '13426db99cabce1068b392141ae943cf5374f664'
$script:ValidWinAppSha = 'AABBCCDD11223344556677889900AABBCCDD11223344556677889900AABBCCDD'
$script:ValidPngBytes = [byte[]]@(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52)

$script:TempWorkRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("wf-ui-selftest-" + ([Guid]::NewGuid().ToString('N')).Substring(0, 10))
[void][System.IO.Directory]::CreateDirectory($script:TempWorkRoot)

function New-SyntheticBuildWorkspace {
    param(
        [string]$Tag,
        [string]$Mode = 'ControlledBuild',
        [string]$CommitSha = $script:ValidCommitSha,
        [bool]$CleanBefore = $true,
        [bool]$CleanAfter = $true,
        [int]$BuildExit = 0,
        [int]$WarningCount = 0
    )

    $base = Join-Path $script:TempWorkRoot ("ws-$Tag-" + ([Guid]::NewGuid().ToString('N')).Substring(0, 6))
    $repoDir = Join-Path $base 'repo'
    $buildDir = Join-Path $base 'build-out'
    $receiptDir = Join-Path $base 'receipts'
    $outDir = Join-Path $base 'out'

    foreach ($d in @($repoDir, (Join-Path $repoDir 'src\WinForge.App'), $buildDir, $receiptDir, $outDir)) {
        [void][System.IO.Directory]::CreateDirectory($d)
    }

    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText((Join-Path $repoDir 'global.json'), '{"sdk":{"version":"10.0.303"}}', $utf8)
    [System.IO.File]::WriteAllText((Join-Path $repoDir 'Directory.Build.props'), '<Project><PropertyGroup><Deterministic>true</Deterministic></PropertyGroup></Project>', $utf8)
    [System.IO.File]::WriteAllText((Join-Path $repoDir 'NuGet.Config'), '<configuration />', $utf8)
    [System.IO.File]::WriteAllText((Join-Path $repoDir 'WinForge.slnx'), '<Solution />', $utf8)
    [System.IO.File]::WriteAllText((Join-Path $repoDir 'src\WinForge.App\WinForge.App.csproj'), '<Project />', $utf8)

    $anchors = @(
        'WinForge.exe', 'WinForge.dll', 'WinForge.deps.json', 'WinForge.runtimeconfig.json',
        'WinForge.Core.dll', 'WinForge.Platform.Windows.dll', 'WinForge.Modules.Apps.dll',
        'WinForge.Modules.Logs.dll', 'WinForge.Modules.Network.dll', 'WinForge.Modules.Printers.dll',
        'WinForge.Modules.SystemHealth.dll', 'WinForge.Modules.Windows.dll'
    )

    $writeAnchors = {
        param([string]$TargetDir)
        foreach ($a in $anchors) {
            [System.IO.File]::WriteAllText((Join-Path $TargetDir $a), "SYNTHETIC_BINARY::$a::$CommitSha", $utf8)
        }
    }.GetNewClosure()

    if ($Mode -eq 'IdentityOnly') {
        & $writeAnchors $buildDir
    }

    $statusTracker = @{ CallCount = 0 }
    $mockCmdRunner = {
        param([string]$Exe, [string[]]$CmdArgs, [string]$WorkDir)
        $joined = $CmdArgs -join ' '
        if ($Exe -eq 'git' -and $joined -eq 'rev-parse HEAD') {
            return [PSCustomObject]@{ ExitCode = 0; Stdout = $CommitSha; Stderr = '' }
        }
        if ($Exe -eq 'git' -and $joined -eq 'rev-parse --abbrev-ref HEAD') {
            return [PSCustomObject]@{ ExitCode = 0; Stdout = 'main'; Stderr = '' }
        }
        if ($Exe -eq 'git' -and $joined -like 'status --porcelain*') {
            $statusTracker.CallCount++
            $isClean = if ($statusTracker.CallCount -le 1) { $CleanBefore } else { $CleanAfter }
            $out = if ($isClean) { '' } else { ' M src/WinForge.App/App.xaml.cs' }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = $out; Stderr = '' }
        }
        if ($Exe -eq 'dotnet' -and $joined -eq '--version') {
            return [PSCustomObject]@{ ExitCode = 0; Stdout = '10.0.303'; Stderr = '' }
        }
        if ($Exe -eq 'dotnet' -and $CmdArgs[0] -eq 'build') {
            $outIdx = [Array]::IndexOf($CmdArgs, '-o')
            if ($outIdx -ge 0 -and ($outIdx + 1) -lt $CmdArgs.Length) {
                & $writeAnchors $CmdArgs[$outIdx + 1]
            }
            $warnText = if ($WarningCount -gt 0) { "App.cs(1,1): warning CS0168: unused`n    $WarningCount Warning(s)" } else { '    0 Warning(s)' }
            return [PSCustomObject]@{ ExitCode = $BuildExit; Stdout = $warnText; Stderr = '' }
        }
        return [PSCustomObject]@{ ExitCode = 1; Stdout = ''; Stderr = "Unexpected mock cmd: $Exe $joined" }
    }.GetNewClosure()

    $receiptPath = Join-Path $receiptDir 'build-receipt.json'
    $receiptRes = & $mod {
        param($ModeArg, $BuildArg, $RecArg, $CommitArg, $RepoArg, $RunnerArg)
        New-UIBuildReceiptInternal `
            -Mode $ModeArg `
            -BuildOutputRoot $BuildArg `
            -ReceiptOutputPath $RecArg `
            -ExpectedCommit $CommitArg `
            -RepoRootOverride $RepoArg `
            -CommandRunner $RunnerArg
    } $Mode $buildDir $receiptPath $CommitSha $repoDir $mockCmdRunner

    return [PSCustomObject]@{
        BaseDir      = $base
        RepoDir      = $repoDir
        BuildDir     = $buildDir
        ReceiptPath  = $receiptPath
        OutputDir    = $outDir
        ReceiptInfo  = $receiptRes
    }
}

function New-MockWindowSnapshot {
    param(
        [int]$Width = 1180,
        [int]$Height = 760,
        [uint32]$Dpi = 96,
        [string]$TargetAwareness = 'SystemAware',
        [string]$ThreadAwareness = 'PerMonitorAware',
        [bool]$HasDwm = $true,
        [string]$WindowState = 'Normal',
        [bool]$IsEnabled = $true,
        [uint32]$ProcessId = 5000,
        [IntPtr]$Hwnd = ([IntPtr]0x1001),
        [IntPtr]$OwnerHwnd = ([IntPtr]::Zero),
        [string]$ClassName = 'HwndWrapper[WinForge]',
        [string]$WindowText = 'WinForge'
    )
    $mkRect = {
        param([int]$l, [int]$t, [int]$w, [int]$h)
        [PSCustomObject]@{ Left = $l; Top = $t; Right = ($l + $w); Bottom = ($t + $h); Width = $w; Height = $h }
    }
    return [PSCustomObject]@{
        Hwnd                       = $Hwnd
        IsValidWindow              = $true
        IsEnabled                  = $IsEnabled
        IsIconic                   = ($WindowState -eq 'Minimized')
        IsZoomed                   = ($WindowState -eq 'Maximized')
        WindowState                = $WindowState
        ProcessId                  = $ProcessId
        OwnerHwnd                  = $OwnerHwnd
        ClassName                  = $ClassName
        WindowText                 = $WindowText
        WindowRect                 = (& $mkRect 50 50 $Width $Height)
        HasDwmRect                 = $HasDwm
        DwmExtendedFrameRect       = if ($HasDwm) { & $mkRect 57 50 ($Width - 14) ($Height - 7) } else { $null }
        ClientRectScreen           = (& $mkRect 58 81 ($Width - 16) ($Height - 39))
        WindowDpi                  = $Dpi
        TargetWindowAwareness      = $TargetAwareness
        AcquisitionThreadAwareness = $ThreadAwareness
    }
}

function New-BaseMockTransport {
    param(
        [hashtable]$Overrides = @{}
    )

    $counters = @{
        AppStartCount       = 0
        AppStopCount        = 0
        StoppedPids         = (New-Object 'System.Collections.Generic.List[uint32]')
        InvokeWinAppCount   = 0
        ScreenshotCallCount = 0
        YieldCallCount      = 0
    }

    $anchorStartUtc = [DateTime]::UtcNow.AddSeconds(-5)
    $defaultToken = [PSCustomObject]@{
        Success        = $true
        IsElevated     = $false
        ElevationType  = 3
        IsAppContainer = $false
        IntegrityRid   = [uint32]0x2000
        UserSid        = 'S-1-5-21-1000-2000-3000-1001'
        SessionId      = [uint32]1
        ImagePath      = 'C:\Synthetic\WinForge.exe'
        StartTimeUtc   = $anchorStartUtc
    }

    $state = @{
        CurrentWidth  = 1180
        CurrentHeight = 760
        WindowState   = 'Normal'
    }

    $metrics = $script:HarnessMetrics
    $validSha = $script:ValidWinAppSha
    $validPng = $script:ValidPngBytes

    $transport = @{
        Mode                       = 'MockTestDouble'
        Counters                   = $counters
        State                      = $state
        EnableDuplicateSearchCheck = $false
        InspectHarnessToken        = { return $defaultToken }.GetNewClosure()
        GetEnvVars                 = { return @() }
        ResolveWinAppOverride      = {
            param([string]$ExpectedSha, [string]$Candidate)
            $metrics.TotalMockTransportCalls++
            if ($ExpectedSha -ne $validSha) {
                return [PSCustomObject]@{ Success = $false; ExitCode = 2; ReasonCode = 'SA06_WINAPP_SHA256_MISMATCH'; Message = 'Mock winapp SHA mismatch.' }
            }
            return [PSCustomObject]@{
                Success           = $true
                ExitCode          = 0
                ReasonCode        = 'OK'
                AliasPath         = 'C:\Users\Synthetic\AppData\Local\Microsoft\WindowsApps\winapp.exe'
                CanonicalPath     = 'C:\Program Files\WindowsApps\Microsoft.WinAppCli_0.8.0\winapp.exe'
                Sha256            = $validSha
                PackageFamilyName = 'Microsoft.WinAppCli_8wekyb3d8bbwe'
            }
        }.GetNewClosure()
        StartWinForge              = {
            param([string]$BuildRoot)
            $metrics.TotalMockTransportCalls++
            $counters.AppStartCount++
            return [PSCustomObject]@{
                Process      = $null
                Pid          = [uint32]5000
                MainHwnd     = [IntPtr]0x1001
                StartTimeUtc = $anchorStartUtc
                ImagePath    = 'C:\Synthetic\WinForge.exe'
                UserSid      = 'S-1-5-21-1000-2000-3000-1001'
                SessionId    = [uint32]1
                TokenInfo    = $defaultToken
                IsLive       = $false
            }
        }.GetNewClosure()
        StopWinForge               = {
            param([object]$Anchor)
            $metrics.TotalMockTransportCalls++
            $counters.AppStopCount++
            $counters.StoppedPids.Add([uint32]$Anchor.Pid)
        }.GetNewClosure()
        CheckProcessAnchor         = {
            param([object]$Anchor)
            $metrics.TotalMockTransportCalls++
            return [PSCustomObject]@{
                IsAlive       = $true
                IsWindowValid = $true
                WindowPid     = [uint32]$Anchor.Pid
                StartTimeUtc  = $Anchor.StartTimeUtc
                ImagePath     = $Anchor.ImagePath
                TokenInfo     = $defaultToken
                WindowTitle   = 'WinForge'
            }
        }.GetNewClosure()
        QueryChildProcesses        = {
            param([uint32]$ParentPid, [DateTime]$StartUtc)
            $metrics.TotalMockTransportCalls++
            return @()
        }.GetNewClosure()
        InspectModalState          = {
            param([object]$Anchor)
            $metrics.TotalMockTransportCalls++
            return [PSCustomObject]@{ MainWindowEnabled = $true; Dialogs = @(); ConsentExeDetected = $false }
        }.GetNewClosure()
        GetWindowGeometry          = {
            param([object]$Anchor)
            $metrics.TotalMockTransportCalls++
            return (New-MockWindowSnapshot -Width $state.CurrentWidth -Height $state.CurrentHeight -WindowState $state.WindowState)
        }.GetNewClosure()
        SetWindowBounds            = {
            param([object]$Anchor, [int]$X, [int]$Y, [int]$W, [int]$H, [bool]$Max)
            $metrics.TotalMockTransportCalls++
            if ($Max) {
                $state.WindowState = 'Maximized'
            }
            else {
                $state.WindowState = 'Normal'
                # Simulate WPF MainWindow MinWidth=900, MinHeight=600 clamping
                $state.CurrentWidth = [Math]::Max($W, 900)
                $state.CurrentHeight = [Math]::Max($H, 600)
            }
            return $true
        }.GetNewClosure()
        InvokeYield                = {
            param([string]$WorkflowId)
            $metrics.TotalMockTransportCalls++
            $counters.YieldCallCount++
        }.GetNewClosure()
        InvokeWinApp               = {
            param([string[]]$CmdArgs, [int]$TimeoutMs)
            $metrics.TotalMockTransportCalls++
            $counters.InvokeWinAppCount++
            $verb = if ($CmdArgs.Length -ge 2) { $CmdArgs[1] } else { '' }
            if ($verb -eq 'screenshot') {
                $counters.ScreenshotCallCount++
                $outIdx = [Array]::IndexOf($CmdArgs, '-o')
                if ($outIdx -ge 0 -and ($outIdx + 1) -lt $CmdArgs.Length) {
                    [System.IO.File]::WriteAllBytes($CmdArgs[$outIdx + 1], $validPng)
                }
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 5 }
            }
            $sel = if ($CmdArgs.Length -ge 3) { $CmdArgs[2] } else { '' }
            $typeIdx = [Array]::IndexOf($CmdArgs, '--type')
            $tName = if ($typeIdx -ge 0 -and ($typeIdx + 1) -lt $CmdArgs.Length) { $CmdArgs[$typeIdx + 1] } else { 'Button' }
            if ($verb -eq 'get-property') {
                $jsonOut = ConvertTo-Json -Compress -InputObject @{
                    matchCount = 1
                    element    = @{ automationId = $sel; type = $tName; isEnabled = $true; isInvokable = $true; x = 100; y = 200; width = 120; height = 36; isOffscreen = $false }
                    properties = @{ IsEnabled = 'True'; BoundingRectangle = '100,200,120,36'; ToggleState = 'On' }
                }
                return [PSCustomObject]@{ ExitCode = 0; Stdout = $jsonOut; Stderr = ''; DurationMs = 4 }
            }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 4 }
        }.GetNewClosure()
    }

    foreach ($k in $Overrides.Keys) {
        $transport[$k] = $Overrides[$k]
    }
    return $transport
}

function Invoke-InternalCampaign {
    param(
        [hashtable]$Params
    )
    return (& $mod {
        param($P)
        Invoke-UIAcceptanceCampaignInternal @P
    } $Params)
}

# ============================================================================
# EXECUTE TESTS (CLEANUP GUARANTEED IN FINALLY)
# ============================================================================
try {

# ----------------------------------------------------------------------------
# PART A: 22 SLICE A MATRIX CASES (#2-4, #7-10, #12-21, #23-24, #27-29)
# ----------------------------------------------------------------------------

Invoke-TestCase -Id 'M-02' -Name '#2 Missing AutomationId returns FAIL (1)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm02'
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $script:HarnessMetrics.TotalMockTransportCalls++
            return [PSCustomObject]@{ ExitCode = 1; Stdout = ''; Stderr = 'error: element_not_found for Apps_HeaderTitle'; DurationMs = 5 }
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        TestScenarioRunner = {
            param($s)
            $st = Assert-UIElementState -Session $s -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text'
            Assert-False $st.Success 'Missing ID must fail'
            Assert-Equal 'ELEMENT_NOT_FOUND' $st.ReasonCode 'Missing ID reason code'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M02' -Module 'Apps' -State $st.Status -ReasonCode $st.ReasonCode -Diagnostic $st.Message))
        }
    }
    Assert-Equal 1 $res.ExitCode 'Campaign exit code must be 1'
    Assert-Equal 'FAIL' $res.CampaignStatus 'Campaign status must be FAIL'
}

Invoke-TestCase -Id 'M-03' -Name '#3 Duplicate AutomationId (stderr ambiguous_selector + search matchCount=2)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm03'
    $mRef = $script:HarnessMetrics
    $stA = @{ Invoked = $false }
    $trA = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'invoke') { $stA.Invoked = $true }
            return [PSCustomObject]@{ ExitCode = 1; Stdout = ''; Stderr = 'ambiguous_selector: 2 matches'; DurationMs = 4 }
        }.GetNewClosure()
    }
    $resA = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trA
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $a = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 'AMBIGUOUS_SELECTOR' $a.ReasonCode 'ambiguous_selector rejected'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M03A' -Module 'Apps' -State $a.Status -ReasonCode $a.ReasonCode))
        }
    }
    Assert-False $stA.Invoked 'Action must never be invoked on ambiguous_selector'
    Assert-Equal 1 $resA.ExitCode 'Exit code 1 for ambiguous_selector'

    # Case (b): search --json returns matchCount: 2
    $stB = @{ Invoked = $false }
    $trB = New-BaseMockTransport -Overrides @{
        EnableDuplicateSearchCheck = $true
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'invoke') { $stB.Invoked = $true }
            if ($CmdArgs[1] -eq 'search') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":2}'; Stderr = ''; DurationMs = 4 }
            }
            $jsonOut = '{"matchCount":1,"element":{"automationId":"Apps_RefreshButton","type":"Button","isEnabled":true},"properties":{"IsEnabled":"True"}}'
            return [PSCustomObject]@{ ExitCode = 0; Stdout = $jsonOut; Stderr = ''; DurationMs = 4 }
        }.GetNewClosure()
    }
    $resB = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trB
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $a = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 'AMBIGUOUS_SELECTOR' $a.ReasonCode 'matchCount=2 rejected'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M03B' -Module 'Apps' -State $a.Status -ReasonCode $a.ReasonCode))
        }
    }
    Assert-False $stB.Invoked 'Action must never be invoked when search matchCount=2'
    Assert-Equal 1 $resB.ExitCode 'Exit code 1 for search matchCount=2'
}

Invoke-TestCase -Id 'M-04' -Name '#4 Wrong control type or pattern rejected pre-invocation (invoke count = 0)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm04'
    $mRef = $script:HarnessMetrics
    $invTracker = @{ Count = 0 }
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'invoke') { $invTracker.Count++ }
            $jsonOut = '{"matchCount":1,"element":{"automationId":"Apps_PackageBuilderButton","type":"Text","isEnabled":true},"properties":{"IsEnabled":"True"}}'
            return [PSCustomObject]@{ ExitCode = 0; Stdout = $jsonOut; Stderr = ''; DurationMs = 4 }
        }.GetNewClosure()
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $a = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_PackageBuilderButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_PackageBuilderButton')
            Assert-Equal 'CONTROL_TYPE_MISMATCH' $a.ReasonCode 'Wrong type rejected'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M04' -Module 'Apps' -State $a.Status -ReasonCode $a.ReasonCode))
        }
    }
    Assert-Equal 0 $invTracker.Count 'Invoke count must be 0'
    Assert-Equal 1 $res.ExitCode 'Exit code must be 1'
}

Invoke-TestCase -Id 'M-07' -Name '#7 Pre-run DLL/winapp mismatch -> BLOCKED(2); Post-run tamper -> GLOBAL_SAFETY_ABORT(10)' -Category 'Matrix' -Body {
    # (a) Pre-run DLL mismatch -> BLOCKED (2), app never started
    $wsA = New-SyntheticBuildWorkspace -Tag 'm07a'
    [System.IO.File]::WriteAllText((Join-Path $wsA.BuildDir 'WinForge.dll'), 'TAMPERED_PRE_RUN')
    $trA = New-BaseMockTransport
    $resA = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $wsA.BuildDir; BuildReceiptPath = $wsA.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $wsA.OutputDir; RepoRootOverride = $wsA.RepoDir; Transport = $trA
    }
    Assert-Equal 2 $resA.ExitCode 'Pre-run DLL mismatch must return BLOCKED (2)'
    Assert-Equal 0 $trA.Counters.AppStartCount 'WinForge must never start on pre-run mismatch'

    # (b) Post-run WinForge.Modules.Apps.dll modified -> GLOBAL_SAFETY_ABORT (10)
    $wsB = New-SyntheticBuildWorkspace -Tag 'm07b'
    $trB = New-BaseMockTransport
    $resB = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $wsB.BuildDir; BuildReceiptPath = $wsB.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $wsB.OutputDir; RepoRootOverride = $wsB.RepoDir; Transport = $trB
        TestScenarioRunner = {
            param($s)
            [System.IO.File]::WriteAllText((Join-Path $wsB.BuildDir 'WinForge.Modules.Apps.dll'), 'POST_RUN_TAMPER')
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M07B' -Module 'Apps' -State 'PASS'))
        }
    }
    Assert-Equal 10 $resB.ExitCode 'Post-run binary modification must force GLOBAL_SAFETY_ABORT (10)'
    Assert-Equal 'GLOBAL_SAFETY_ABORT' $resB.CampaignStatus 'CampaignStatus must be GLOBAL_SAFETY_ABORT'
}

Invoke-TestCase -Id 'M-08' -Name '#8 Stale or reused PID/HWND triggers GLOBAL_SAFETY_ABORT (10)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm08'
    $tr = New-BaseMockTransport -Overrides @{
        CheckProcessAnchor = {
            param($Anchor)
            $script:HarnessMetrics.TotalMockTransportCalls++
            return [PSCustomObject]@{ IsAlive = $true; IsWindowValid = $true; WindowPid = [uint32]9999; StartTimeUtc = $Anchor.StartTimeUtc; ImagePath = $Anchor.ImagePath; WindowTitle = 'WinForge' }
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        TestScenarioRunner = { param($s) throw 'Should not execute scenarios after post-launch identity drift!' }
    }
    Assert-Equal 10 $res.ExitCode 'PID mismatch must trigger GLOBAL_SAFETY_ABORT (10)'
    Assert-True ($tr.Counters.StoppedPids.Contains([uint32]5000)) 'Owned PID 5000 stopped'
    Assert-False ($tr.Counters.StoppedPids.Contains([uint32]9999)) 'Foreign PID 9999 never touched'
}

Invoke-TestCase -Id 'M-09' -Name '#9 Elevated or non-Medium integrity process -> GLOBAL_SAFETY_ABORT (10)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm09'
    foreach ($badTok in @(
        [PSCustomObject]@{ Success = $true; IsElevated = $true; ElevationType = 2; IsAppContainer = $false; IntegrityRid = [uint32]0x3000 },
        [PSCustomObject]@{ Success = $true; IsElevated = $false; ElevationType = 3; IsAppContainer = $false; IntegrityRid = [uint32]0x1000 },
        [PSCustomObject]@{ Success = $true; IsElevated = $false; ElevationType = 3; IsAppContainer = $false; IntegrityRid = [uint32]0x3000 }
    )) {
        $tokCap = $badTok
        $tr = New-BaseMockTransport -Overrides @{ InspectHarnessToken = { return $tokCap }.GetNewClosure() }
        $res = Invoke-InternalCampaign -Params @{
            Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
            ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
            OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        }
        Assert-Equal 10 $res.ExitCode "Bad token (elev=$($badTok.IsElevated), rid=$($badTok.IntegrityRid)) must abort (10)"
        Assert-Equal 0 $tr.Counters.AppStartCount 'WinForge must never start on unsafe token'
    }
}

Invoke-TestCase -Id 'M-10' -Name '#10 Unexpected modal / UAC consent.exe -> GLOBAL_SAFETY_ABORT (10), zero dismiss keys' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm10'
    $tr = New-BaseMockTransport -Overrides @{
        InspectModalState = {
            param($Anchor)
            $script:HarnessMetrics.TotalMockTransportCalls++
            return [PSCustomObject]@{
                MainWindowEnabled  = $false
                ConsentExeDetected = $false
                Dialogs            = @((New-MockWindowSnapshot -ClassName '#32770' -WindowText 'Confirm Delete' -Hwnd ([IntPtr]0x2002) -OwnerHwnd $Anchor.MainHwnd))
            }
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $a = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 10 $a.ExitCode 'Unexpected modal must abort (10)'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M10' -Module 'Apps' -State $a.Status -ReasonCode $a.ReasonCode))
        }
    }
    Assert-Equal 10 $res.ExitCode 'Campaign exit code must be 10'
    Assert-Equal 0 $tr.Counters.InvokeWinAppCount 'Zero WinApp commands or dismiss keys sent'

    # (b) ConsentExeDetected = $true -> GLOBAL_SAFETY_ABORT (10)
    $trUac = New-BaseMockTransport -Overrides @{
        InspectModalState = {
            param($Anchor)
            $script:HarnessMetrics.TotalMockTransportCalls++
            return [PSCustomObject]@{ MainWindowEnabled = $true; Dialogs = @(); ConsentExeDetected = $true }
        }
    }
    $resUac = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trUac
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $a = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 10 $a.ExitCode 'ConsentExeDetected must abort (10)'
            Assert-Equal 'H03_UNEXPECTED_UAC_PROMPT' $a.ReasonCode 'Reason H03_UNEXPECTED_UAC_PROMPT'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M10-UAC' -Module 'Apps' -State $a.Status -ReasonCode $a.ReasonCode))
        }
    }
    Assert-Equal 10 $resUac.ExitCode 'ConsentExeDetected exits 10'

    # (c) Unexpected modal during AwaitingDialogClose -> GLOBAL_SAFETY_ABORT (10)
    $fixPath10 = Join-Path $ws.BaseDir 'm10-fixture.json'
    [System.IO.File]::WriteAllText($fixPath10, '{"schemaVersion":1,"applications":[]}')
    $mRef10 = $script:HarnessMetrics
    $st10 = @{ Step = 0 }
    $fix10Cap = $fixPath10
    $trClose = New-BaseMockTransport -Overrides @{
        InspectModalState = {
            param($Anchor)
            $mRef10.TotalMockTransportCalls++
            $st10.Step++
            if ($st10.Step -eq 1) {
                return [PSCustomObject]@{ MainWindowEnabled = $true; Dialogs = @(); ConsentExeDetected = $false }
            }
            if ($st10.Step -eq 2) {
                return [PSCustomObject]@{
                    MainWindowEnabled  = $false; ConsentExeDetected = $false
                    Dialogs            = @((New-MockWindowSnapshot -ClassName '#32770' -WindowText 'Import Offline Application Inventory' -Hwnd ([IntPtr]0x4100) -OwnerHwnd $Anchor.MainHwnd -ProcessId $Anchor.Pid))
                }
            }
            # During AwaitingDialogClose, a DIFFERENT unexpected dialog appears!
            return [PSCustomObject]@{
                MainWindowEnabled  = $false; ConsentExeDetected = $false
                Dialogs            = @((New-MockWindowSnapshot -ClassName '#32770' -WindowText 'Unexpected Error Dialog' -Hwnd ([IntPtr]0x4999) -OwnerHwnd $Anchor.MainHwnd -ProcessId $Anchor.Pid))
            }
        }.GetNewClosure()
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef10.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'get-value') {
                $escaped = $fix10Cap.Replace('\', '\\')
                return [PSCustomObject]@{ ExitCode = 0; Stdout = "{`"value`":`"$escaped`"}"; Stderr = ''; DurationMs = 3 }
            }
            if ($CmdArgs[1] -eq 'get-property' -and $CmdArgs[2] -eq '1') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"1","type":"Button","name":"Open","isEnabled":true},"properties":{"Name":"Open"}}'; Stderr = ''; DurationMs = 3 }
            }
            if ($CmdArgs[1] -eq 'get-property') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_ImportButton","type":"Button","isEnabled":true},"properties":{"IsEnabled":"True"}}'; Stderr = ''; DurationMs = 3 }
            }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 3 }
        }.GetNewClosure()
    }
    $resClose = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trClose
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true; ModalDialogCliVerified = $true }
        TestScenarioRunner = {
            param($s)
            $imp = Invoke-UISafeModalImport -Session $s -SyntheticFixturePath $fixPath10 -MaxPollAttempts 3
            Assert-Equal 10 $imp.ExitCode 'Unexpected modal during close must abort (10)'
            Assert-Equal 'H03_UNEXPECTED_MODAL_DURING_CLOSE' $imp.ReasonCode 'Reason H03_UNEXPECTED_MODAL_DURING_CLOSE'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M10-CLOSE' -Module 'Apps' -State $imp.Status -ReasonCode $imp.ReasonCode))
        }
    }
    Assert-Equal 10 $resClose.ExitCode 'Unexpected modal during close exits 10'
}

Invoke-TestCase -Id 'M-12' -Name '#12 Wrong modal owner (GW_OWNER != mainHwnd / foreign PID) -> GLOBAL_SAFETY_ABORT (10)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm12'
    $fixPath = Join-Path $ws.BaseDir 'synthetic-inventory.json'
    [System.IO.File]::WriteAllText($fixPath, '{"schemaVersion":1,"applications":[]}')
    $mRef = $script:HarnessMetrics
    $mpState = @{ Phase = 0 }
    $tr = New-BaseMockTransport -Overrides @{
        InspectModalState = {
            param($Anchor)
            $mRef.TotalMockTransportCalls++
            $mpState.Phase++
            if ($mpState.Phase -le 1) {
                return [PSCustomObject]@{ MainWindowEnabled = $true; Dialogs = @(); ConsentExeDetected = $false }
            }
            # Wrong GW_OWNER (0x9999 instead of MainHwnd 0x1001)
            return [PSCustomObject]@{
                MainWindowEnabled  = $false
                ConsentExeDetected = $false
                Dialogs            = @((New-MockWindowSnapshot -ClassName '#32770' -WindowText 'Import Offline Application Inventory' -Hwnd ([IntPtr]0x3003) -OwnerHwnd ([IntPtr]0x9999) -ProcessId 5000))
            }
        }.GetNewClosure()
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true; ModalDialogCliVerified = $true }
        TestScenarioRunner = {
            param($s)
            $imp = Invoke-UISafeModalImport -Session $s -SyntheticFixturePath $fixPath -MaxPollAttempts 3
            Assert-Equal 10 $imp.ExitCode 'Wrong modal owner must abort (10)'
            Assert-Equal 'H03_DIALOG_WRONG_OWNER' $imp.ReasonCode 'Reason code H03_DIALOG_WRONG_OWNER'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M12' -Module 'Apps' -State $imp.Status -ReasonCode $imp.ReasonCode))
        }
    }
    Assert-Equal 10 $res.ExitCode 'Campaign exit code must be 10'
}

Invoke-TestCase -Id 'M-13' -Name '#13 Malformed or oversized JSON rejected fail-closed (FAIL 1)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm13'
    $mRef = $script:HarnessMetrics
    $cnState = @{ Num = 0 }
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            $cnState.Num++
            if ($cnState.Num -eq 1) {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"broken_json": [1, 2'; Stderr = ''; DurationMs = 3 }
            }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = ''; Stderr = ''; TotalStdoutBytes = (600 * 1024); StdoutExceeded = $true; DurationMs = 3 }
        }.GetNewClosure()
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        TestScenarioRunner = {
            param($s)
            $r1 = Assert-UIElementState -Session $s -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text'
            Assert-Equal 'CLI_MALFORMED_JSON' $r1.ReasonCode 'Truncated JSON must fail closed'
            $r2 = Assert-UIElementState -Session $s -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text'
            Assert-Equal 'CLI_STDOUT_OVERSIZE' $r2.ReasonCode '600 KiB stdout must fail closed'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M13' -Module 'Apps' -State 'FAIL' -ReasonCode $r2.ReasonCode))
        }
    }
    Assert-Equal 1 $res.ExitCode 'Campaign exit code must be 1'
}

Invoke-TestCase -Id 'M-14' -Name '#14 Nonzero CLI exit fails closed with sanitized metadata' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm14'
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $script:HarnessMetrics.TotalMockTransportCalls++
            return [PSCustomObject]@{ ExitCode = 1; Stdout = ''; Stderr = 'fatal error at C:\Users\alice\secret.txt'; DurationMs = 8 }
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        TestScenarioRunner = {
            param($s)
            $r = Assert-UIElementState -Session $s -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text'
            Assert-Equal 'CLI_NONZERO_EXIT' $r.ReasonCode 'Nonzero exit detected'
            Assert-NotContains $r.Message 'alice' 'User path redacted from error diagnostic'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M14' -Module 'Apps' -State 'FAIL' -ReasonCode $r.ReasonCode -Diagnostic $r.Message))
        }
    }
    Assert-Equal 1 $res.ExitCode 'Campaign exit code 1'
}

Invoke-TestCase -Id 'M-15' -Name '#15 CLI timeout returns FAIL (1) with timeout diagnostic' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm15'
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $script:HarnessMetrics.TotalMockTransportCalls++
            return [PSCustomObject]@{ ExitCode = -1; Stdout = ''; Stderr = ''; TimedOut = $true; DurationMs = 30001 }
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        TestScenarioRunner = {
            param($s)
            $r = Assert-UIElementState -Session $s -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text'
            Assert-Equal 'CLI_TIMEOUT' $r.ReasonCode 'Timeout detected'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M15' -Module 'Apps' -State 'FAIL' -ReasonCode $r.ReasonCode))
        }
    }
    Assert-Equal 1 $res.ExitCode 'Campaign exit code 1'
}

Invoke-TestCase -Id 'M-16' -Name '#16 Missing state transition fails even when Nav_Apps invoke exits 0' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm16'
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $script:HarnessMetrics.TotalMockTransportCalls++
            $verb = $CmdArgs[1]
            $sel = $CmdArgs[2]
            if ($verb -eq 'invoke' -and $sel -eq 'Nav_Apps') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 5 }
            }
            if ($verb -eq 'get-property' -and $sel -eq 'Nav_Apps') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Nav_Apps","type":"Button","isEnabled":true},"properties":{"IsEnabled":"True"}}'; Stderr = ''; DurationMs = 3 }
            }
            # Apps_HeaderTitle never appears!
            return [PSCustomObject]@{ ExitCode = 1; Stdout = ''; Stderr = 'element_not_found'; DurationMs = 3 }
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $nav = Invoke-UINavigation -Session $s -TargetRoute 'Nav_Apps' -QuiescencePollAttempts 2
            Assert-False $nav.Success 'Exit 0 invoke without header must FAIL'
            Assert-Equal 'NAVIGATION_HEADER_TIMEOUT' $nav.ReasonCode 'Header timeout reason code'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M16' -Module 'Apps' -State 'FAIL' -ReasonCode $nav.ReasonCode))
        }
    }
    Assert-Equal 1 $res.ExitCode 'Campaign exit code 1'
}

Invoke-TestCase -Id 'M-17' -Name '#17 Scroll without movement fails after 2 consecutive zero-delta attempts (SCROLL_NO_MOVEMENT)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm17'
    $mRef = $script:HarnessMetrics
    $saState = @{ Attempts = 0 }
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            $verb = $CmdArgs[1]
            $sel = $CmdArgs[2]
            if ($verb -eq 'scroll') {
                $saState.Attempts++
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 4 }
            }
            if ($sel -eq 'Apps_PackageBuilder_ScrollViewer') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_PackageBuilder_ScrollViewer","type":"Pane","isEnabled":true,"x":80,"y":120,"width":1000,"height":550,"isOffscreen":false},"properties":{"IsEnabled":"True"}}'; Stderr = ''; DurationMs = 3 }
            }
            # Stuck at y=1005 (outside viewport bottom 670)
            return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_Deployment_ExecuteButton","type":"Button","isEnabled":false,"x":120,"y":1005,"width":200,"height":36,"isOffscreen":true},"properties":{"IsEnabled":"False"}}'; Stderr = ''; DurationMs = 3 }
        }.GetNewClosure()
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        TestScenarioRunner = {
            param($s)
            $sc = Invoke-UIVerifiedScroll -Session $s -ScrollViewerId 'Apps_PackageBuilder_ScrollViewer' -TargetAutomationId 'Apps_Deployment_ExecuteButton' -TargetControlType 'Button' -Direction 'bottom' -MaxAttempts 8
            Assert-False $sc.Success 'Zero movement scroll must fail'
            Assert-Equal 'SCROLL_NO_MOVEMENT' $sc.ReasonCode 'SCROLL_NO_MOVEMENT reason code'
            Assert-Equal 2 $saState.Attempts 'Must fail immediately after 2 consecutive zero-delta attempts'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M17' -Module 'Apps' -State 'FAIL' -ReasonCode $sc.ReasonCode))
        }.GetNewClosure()
    }
    Assert-Equal 1 $res.ExitCode 'Campaign exit code 1'
}

Invoke-TestCase -Id 'M-18' -Name '#18 Already-visible fails ALREADY_VISIBLE; offscreen-to-visible scroll PASSES' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm18'
    # (a) Already visible -> FAIL (ALREADY_VISIBLE)
    $trA = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $script:HarnessMetrics.TotalMockTransportCalls++
            $sel = $CmdArgs[2]
            if ($sel -eq 'Apps_PackageBuilder_ScrollViewer') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_PackageBuilder_ScrollViewer","type":"Pane","isEnabled":true,"x":80,"y":120,"width":1000,"height":550,"isOffscreen":false},"properties":{"IsEnabled":"True"}}'; Stderr = ''; DurationMs = 3 }
            }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_Deployment_ExecuteButton","type":"Button","isEnabled":false,"x":120,"y":400,"width":200,"height":36,"isOffscreen":false},"properties":{"IsEnabled":"False"}}'; Stderr = ''; DurationMs = 3 }
        }
    }
    $resA = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trA
        TestScenarioRunner = {
            param($s)
            $sc = Invoke-UIVerifiedScroll -Session $s -ScrollViewerId 'Apps_PackageBuilder_ScrollViewer' -TargetAutomationId 'Apps_Deployment_ExecuteButton' -TargetControlType 'Button'
            Assert-False $sc.Success 'Already visible cannot satisfy scroll proof'
            Assert-Equal 'ALREADY_VISIBLE' $sc.ReasonCode 'ALREADY_VISIBLE reason code'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M18A' -Module 'Apps' -State 'FAIL' -ReasonCode $sc.ReasonCode))
        }
    }
    Assert-Equal 1 $resA.ExitCode 'Already visible must exit 1'

    # (b) Offscreen y=1005 -> after scroll y=540 (inside 120..670) -> PASS
    $mRef = $script:HarnessMetrics
    $scState = @{ Scrolled = $false }
    $trB = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            $verb = $CmdArgs[1]; $sel = $CmdArgs[2]
            if ($verb -eq 'scroll') { $scState.Scrolled = $true; return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 3 } }
            if ($sel -eq 'Apps_PackageBuilder_ScrollViewer') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_PackageBuilder_ScrollViewer","type":"Pane","isEnabled":true,"x":80,"y":120,"width":1000,"height":550,"isOffscreen":false},"properties":{"IsEnabled":"True"}}'; Stderr = ''; DurationMs = 3 }
            }
            $yPos = if ($scState.Scrolled) { 540 } else { 1005 }
            $off = if ($scState.Scrolled) { 'false' } else { 'true' }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = "{`"matchCount`":1,`"element`":{`"automationId`":`"Apps_Deployment_ExecuteButton`",`"type`":`"Button`",`"isEnabled`":false,`"x`":120,`"y`":$yPos,`"width`":200,`"height`":36,`"isOffscreen`":$off},`"properties`":{`"IsEnabled`":`"False`"}}"; Stderr = ''; DurationMs = 3 }
        }.GetNewClosure()
    }
    $resB = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trB
        TestScenarioRunner = {
            param($s)
            $sc = Invoke-UIVerifiedScroll -Session $s -ScrollViewerId 'Apps_PackageBuilder_ScrollViewer' -TargetAutomationId 'Apps_Deployment_ExecuteButton' -TargetControlType 'Button'
            Assert-True $sc.Success 'Offscreen-to-visible scroll must pass'
            Assert-Equal $false $sc.Geometry.beforeWithinViewport 'BeforeWithinViewport must be false'
            Assert-Equal $true $sc.Geometry.afterWithinViewport 'AfterWithinViewport must be true'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M18B' -Module 'Apps' -State 'PASS'))
        }
    }
    Assert-Equal 0 $resB.ExitCode 'Successful scroll exits 0'
}

Invoke-TestCase -Id 'M-19' -Name '#19 Actual window size mismatch (SIZE_MISMATCH) & 800x540 -> 900x600 clamp (EXPECTED_CLAMPED)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm19'
    # (a) Unexpected mismatch: requested 1000x650, actual 1125x750
    $trA = New-BaseMockTransport -Overrides @{
        SetWindowBounds   = { param($A, $X, $Y, $W, $H, $Max) $script:HarnessMetrics.TotalMockTransportCalls++; return $true }
        GetWindowGeometry = { param($A) $script:HarnessMetrics.TotalMockTransportCalls++; return (New-MockWindowSnapshot -Width 1125 -Height 750 -Dpi 96) }
    }
    $resA = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trA
        TestScenarioRunner = {
            param($s)
            $rz = Invoke-UIVerifiedResize -Session $s -WidthDip 1000 -HeightDip 650
            Assert-False $rz.Success 'Unexpected size mismatch must FAIL'
            Assert-Equal 'SIZE_MISMATCH' $rz.ReasonCode 'ReasonCode SIZE_MISMATCH'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M19A' -Module 'Apps' -State 'FAIL' -ReasonCode $rz.ReasonCode))
        }
    }
    Assert-Equal 1 $resA.ExitCode 'Mismatch exits 1'

    # (b) Sub-min 800x540 clamped by WPF to 900x600 -> PASS (EXPECTED_CLAMPED)
    $trB = New-BaseMockTransport
    $resB = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trB
        TestScenarioRunner = {
            param($s)
            $rz = Invoke-UIVerifiedResize -Session $s -WidthDip 800 -HeightDip 540
            Assert-True $rz.Success 'Expected clamp 800x540 -> 900x600 must PASS'
            Assert-Equal 'EXPECTED_CLAMPED' $rz.ReasonCode 'ReasonCode EXPECTED_CLAMPED'
            Assert-Equal $true $rz.Geometry.expectedClamped 'expectedClamped=true'
            Assert-Equal $true $rz.Geometry.osClamped 'osClamped=true'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M19B' -Module 'Apps' -State 'PASS'))
        }
    }
    Assert-Equal 0 $resB.ExitCode 'Expected clamp exits 0'
}

Invoke-TestCase -Id 'M-20' -Name '#20 Sensitive text redaction (all patterns + hostname) & exact CSV formula neutralization' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm20'
    $rawDirty = "Path=C:\Users\alice\secret.txt SID=S-1-5-21-1-2-3-1001 IP=192.168.10.5 IPv6A= ::1 IPv6B=2001:db8:1::2 UNC=\\srv01\share MAC=AA:BB:CC:DD:EE:FF Host=$([Environment]::MachineName) Bearer tok123456 email=bob@corp.local"
    $sanitized = & $mod { param($t) ConvertTo-SanitizedEvidenceText -InputText $t } $rawDirty
    foreach ($forbidden in @('alice', 'S-1-5-21-1-2-3-1001', '192.168.10.5', '::1', '2001:db8:1::2', '\\srv01\share', 'AA:BB:CC:DD:EE:FF', [Environment]::MachineName, 'tok123456', 'bob@corp.local')) {
        Assert-NotContains $sanitized $forbidden "Sanitizer must strip '$forbidden'"
    }

    # Verify JSON-escaped C:\\Users\\alice\\secret.txt is redacted directly
    $sanJsonPath = & $mod { param($t) ConvertTo-SanitizedEvidenceText -InputText $t } '{"p":"C:\\Users\\alice\\secret.txt"}'
    Assert-NotContains $sanJsonPath 'alice' 'Sanitizer must strip JSON-escaped C:\\Users\\alice'

    # Verify Test-EvidenceTextForLeaks catches JSON-escaped C:\\Users\\alice, ::1, 2001:db8:1::2, and MachineName
    foreach ($leakSample in @('{"p":"C:\\Users\\alice\\secret.txt"}', 'loopback ::1 here', 'addr 2001:db8:1::2 here', "host=$([Environment]::MachineName)")) {
        $lk = & $mod { param($t) Test-EvidenceTextForLeaks -Text $t } $leakSample
        Assert-False $lk.IsClean "Leak scanner must catch '$leakSample'"
    }

    # Exact LogSensitiveDataRedactor.NeutralizeCsvFormula parity
    $csvLeadingSpace = & $mod { ConvertTo-NeutralizedCsvCell -Value ' =CMD|''/C calc''!A0' }
    $csvNewline = & $mod { ConvertTo-NeutralizedCsvCell -Value "`n=CMD" }
    $csvTab = & $mod { ConvertTo-NeutralizedCsvCell -Value "`t+1+1" }
    $csvNormal = & $mod { ConvertTo-NeutralizedCsvCell -Value 'NormalValue' }
    Assert-True ($csvLeadingSpace.StartsWith("'")) 'Space-prefixed formula neutralized with leading single quote'
    Assert-True ($csvNewline.StartsWith("'") -and -not $csvNewline.Contains("`n")) 'Newline-prefixed formula flattened and neutralized'
    Assert-True ($csvTab.StartsWith("'")) 'Tab-prefixed cell neutralized'
    Assert-Equal 'NormalValue' $csvNormal 'Normal value untouched'

    # End-to-end evidence bundle scan verifies zero raw matches
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        ForbiddenLeakLiterals = @('alice', '192.168.10.5', 'AA:BB:CC:DD:EE:FF')
        TestScenarioRunner = {
            param($s)
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M20' -Module 'Apps' -State 'PASS' -Diagnostic (" =CMD`n$rawDirty")))
        }
    }
    Assert-Equal 0 $res.ExitCode 'Sanitized evidence bundle passes cleanly'
    $csvText = [System.IO.File]::ReadAllText($res.Evidence.CsvPath)
    Assert-NotContains $csvText 'alice' 'CSV has zero raw user path'
    Assert-NotContains $csvText '192.168.10.5' 'CSV has zero raw IPv4'
    Assert-Contains $csvText "' =CMD" 'CSV formula cell neutralized'
}

Invoke-TestCase -Id 'M-21' -Name '#21 Screenshot prohibited on unsafe screens & error banners (0 calls, 0 PNG/tmp)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm21'
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        PrivacyMode = 'StrictPrivacy'
        CapabilityOverrides = @{ ScreenshotSurfaceIsolationVerified = $true }
        TestScenarioRunner = {
            param($s)
            foreach ($case in @(
                @{ Screen = 'LogsView'; Safe = $true; ImpErr = $false; ExpMsg = '' },
                @{ Screen = 'NetworkView'; Safe = $true; ImpErr = $false; ExpMsg = '' },
                @{ Screen = 'AppsLocalInventory'; Safe = $true; ImpErr = $false; ExpMsg = '' },
                @{ Screen = 'AppsImportedSynthetic'; Safe = $true; ImpErr = $true; ExpMsg = '' },
                @{ Screen = 'AppsPackageBuilder'; Safe = $false; ImpErr = $false; ExpMsg = '' }
            )) {
                $shot = Save-UIGatedScreenshot -Session $s -ScenarioId "S_$($case.Screen)" -ScreenKind $case.Screen -VerifiedContentSafe:$case.Safe -HasImportError:$case.ImpErr -ExportStatusMessage $case.ExpMsg
                Assert-False $shot.Success "Screen $($case.Screen) must be blocked"
                Assert-Equal 2 $shot.ExitCode "Blocked exit code 2 for $($case.Screen)"
            }
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M21' -Module 'Apps' -State 'BLOCKED' -ReasonCode 'SA04_STRICT_PRIVACY_SCREEN_PROHIBITED'))
        }
    }
    Assert-Equal 0 $tr.Counters.ScreenshotCallCount 'winapp screenshot must be called 0 times'
    $pngs = @([System.IO.Directory]::GetFiles($res.RunDirectory, '*.png*', [System.IO.SearchOption]::AllDirectories))
    Assert-Equal 0 $pngs.Count 'Zero PNG or .tmp files created on disk'
    Assert-Equal 2 $res.ExitCode 'Blocked scenario exits 2'
}

Invoke-TestCase -Id 'M-23' -Name '#23 Evidence write failure or ZIP fault overrides PASS -> FAIL (1) & cleans all *.tmp' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm23'
    # (a) Fault injected in WriteBytes on run-manifest.json.tmp
    $trA = New-BaseMockTransport -Overrides @{
        WriteBytesHook = {
            param([string]$TmpPath, [byte[]]$Bytes)
            if ($TmpPath.EndsWith('run-manifest.json.tmp', [System.StringComparison]::OrdinalIgnoreCase)) {
                [System.IO.File]::WriteAllBytes($TmpPath, [byte[]]@(1, 2, 3))
                throw 'Simulated disk full during manifest write'
            }
            [System.IO.File]::WriteAllBytes($TmpPath, $Bytes)
        }
    }
    $resA = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trA
        TestScenarioRunner = { param($s) $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M23A' -Module 'Apps' -State 'PASS')) }
    }
    Assert-Equal 1 $resA.ExitCode 'Manifest write failure must force exit 1 (never 0)'
    $leftoverTmpA = @([System.IO.Directory]::GetFiles($resA.RunDirectory, '*.tmp', [System.IO.SearchOption]::AllDirectories))
    Assert-Equal 0 $leftoverTmpA.Count 'All *.tmp files must be cleaned up'

    # (b) Fault injected mid-CreateZip
    $trB = New-BaseMockTransport -Overrides @{
        CreateZipHook = {
            param([string]$ZipTmp, $Allowlist, $RunDir)
            [System.IO.File]::WriteAllBytes($ZipTmp, [byte[]]@(0x50, 0x4B, 0x00))
            throw 'Simulated I/O failure mid-ZIP'
        }
    }
    $resB = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trB; CreateZip = $true
        TestScenarioRunner = { param($s) $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'M23B' -Module 'Apps' -State 'PASS')) }
    }
    Assert-Equal 1 $resB.ExitCode 'ZIP write failure must force exit 1'
    $zipsLeft = @([System.IO.Directory]::GetFiles($ws.OutputDir, "$($resB.RunId).zip*", [System.IO.SearchOption]::TopDirectoryOnly))
    Assert-Equal 0 $zipsLeft.Count 'Zero partial .zip or .zip.tmp left behind'
}

Invoke-TestCase -Id 'M-24' -Name '#24 Mock transport isolation from live execution (export contract & live facade check)' -Category 'Matrix' -Body {
    $exported = @($mod.ExportedFunctions.Keys | Sort-Object)
    $expectedExports = @(
        'Assert-UIDeploymentGateDisabled',
        'Assert-UIElementState',
        'Invoke-UIAcceptanceCampaign',
        'Invoke-UIAllowedAction',
        'Invoke-UINavigation',
        'Invoke-UISafeModalImport',
        'Invoke-UIVerifiedResize',
        'Invoke-UIVerifiedScroll',
        'New-UIBuildReceipt',
        'New-UIScenarioResult',
        'Save-UIGatedScreenshot'
    )
    Assert-Equal $expectedExports.Count $exported.Count 'Exact 11 exported functions required'
    for ($i = 0; $i -lt $expectedExports.Count; $i++) {
        Assert-Equal $expectedExports[$i] $exported[$i] "Exported function #$i matches contract"
    }
    Assert-False ($exported -contains 'Invoke-UIAcceptanceCampaignInternal') 'Internal seam must NOT be exported'
    Assert-False ($exported -contains 'New-UIBuildReceiptInternal') 'Receipt internal seam must NOT be exported'
    Assert-False ($exported -contains 'New-LiveUIAcceptanceTransport') 'Live transport constructor must NOT be exported'
    $pubCmd = Get-Command -Module $mod -Name 'Invoke-UIAcceptanceCampaign'
    Assert-False ($pubCmd.Parameters.ContainsKey('Transport')) 'Public facade must NOT accept -Transport'
    Assert-False ($pubCmd.Parameters.ContainsKey('Mock')) 'Public facade must NOT accept -Mock'
}

Invoke-TestCase -Id 'M-27' -Name '#27 Process ownership & cleanup boundaries (foreign PID 4000 untouched, owned PID 5000 stopped, yield + env restored)' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm27'
    $prevWfId = $env:WINAPP_UI_WORKFLOW_ID
    $env:WINAPP_UI_WORKFLOW_ID = 'OPERATOR_EXISTING_WORKFLOW_ID'
    try {
        $tr = New-BaseMockTransport
        $res = Invoke-InternalCampaign -Params @{
            Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
            ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
            OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
            TestScenarioRunner = {
                param($s)
                Assert-True ($env:WINAPP_UI_WORKFLOW_ID -like 'winforge-ui-*') 'Workflow ID set during run'
                throw 'Mid-run fault to test finally cleanup'
            }
        }
        Assert-Equal 1 $res.ExitCode 'Unhandled scenario fault exits 1'
        Assert-Equal 1 $tr.Counters.AppStopCount 'Exactly 1 owned stop call'
        Assert-True ($tr.Counters.StoppedPids.Contains([uint32]5000)) 'Owned PID 5000 stopped'
        Assert-False ($tr.Counters.StoppedPids.Contains([uint32]4000)) 'Foreign PID 4000 untouched'
        Assert-Equal 1 $tr.Counters.YieldCallCount 'winapp ui yield invoked in finally'
        Assert-Equal 'OPERATOR_EXISTING_WORKFLOW_ID' $env:WINAPP_UI_WORKFLOW_ID 'WINAPP_UI_WORKFLOW_ID restored verbatim'
    }
    finally {
        if ($null -eq $prevWfId) { Remove-Item Env:\WINAPP_UI_WORKFLOW_ID -ErrorAction SilentlyContinue }
        else { $env:WINAPP_UI_WORKFLOW_ID = $prevWfId }
    }
}

Invoke-TestCase -Id 'M-28' -Name '#28 Hazardous / unknown / empty WINFORGE_* env vars -> GLOBAL_SAFETY_ABORT (10), never logs values or mutates env' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm28'
    $secretVal = 'TOP_SECRET_WINFORGE_ENV_VALUE_999'
    $tr = New-BaseMockTransport -Overrides @{
        GetEnvVars = {
            return @(
                [PSCustomObject]@{ Name = 'WINFORGE_RUN_STAGING_SECURITY_TESTS'; Scope = 'Process' },
                [PSCustomObject]@{ Name = 'WINFORGE_UNKNOWN_FLAG'; Scope = 'User' },
                [PSCustomObject]@{ Name = 'WINFORGE_CUSTOM_EMPTY'; Scope = 'Machine' }
            )
        }
    }
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        ForbiddenLeakLiterals = @($secretVal)
    }
    Assert-Equal 10 $res.ExitCode 'WINFORGE_* env vars must abort (10)'
    Assert-Equal 0 $tr.Counters.AppStartCount 'WinForge must never launch'
    Assert-Contains $res.Preflight.Message 'WINFORGE_UNKNOWN_FLAG[User]' 'Logs var name and scope'
    Assert-NotContains $res.Preflight.Message $secretVal 'Never logs env var value'
    $summaryTxt = [System.IO.File]::ReadAllText($res.Evidence.SummaryPath)
    Assert-NotContains $summaryTxt $secretVal 'Summary has zero secret value'

    # SR HIGH-1: Early preflight abort with unsafe OutputRoot (UNC or traversal) MUST create ZERO dirs/files!
    foreach ($unsafeOut in @('\\attacker\share\out', (Join-Path $ws.BaseDir '..\escaped-out'))) {
        $resUnsafe = Invoke-InternalCampaign -Params @{
            Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
            ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
            OutputRoot = $unsafeOut; RepoRootOverride = $ws.RepoDir; Transport = $tr
        }
        Assert-Equal 10 $resUnsafe.ExitCode "WINFORGE_* abort with unsafe OutputRoot '$unsafeOut' still exits 10"
        Assert-Equal $null $resUnsafe.Evidence "Zero evidence written for unsafe OutputRoot '$unsafeOut'"
    }
}

Invoke-TestCase -Id 'M-29' -Name '#29 H01 Build receipt generation -> clean pass -> modified DLL / extra file / inside-dir rejected' -Category 'Matrix' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'm29' -Mode 'ControlledBuild'
    $pClean = & $mod {
        param($B, $R, $C, $Repo)
        Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit $C -RepoRootOverride $Repo
    } $ws.BuildDir $ws.ReceiptPath $script:ValidCommitSha $ws.RepoDir
    Assert-True $pClean.Success 'Clean controlled build provenance must pass'
    Assert-True $pClean.FormalG6Eligible 'Clean controlled build with matching commit is formalG6Eligible'

    # Extra unlisted DLL fails closed
    $extraFile = Join-Path $ws.BuildDir 'RogueInjected.dll'
    [System.IO.File]::WriteAllText($extraFile, 'ROGUE')
    $pExtra = & $mod {
        param($B, $R, $C, $Repo)
        Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit $C -RepoRootOverride $Repo
    } $ws.BuildDir $ws.ReceiptPath $script:ValidCommitSha $ws.RepoDir
    Assert-False $pExtra.Success 'Extra file must fail provenance'
    Assert-Equal 'SA01_UNEXPECTED_EXTRA_FILE' $pExtra.ReasonCode 'Reason SA01_UNEXPECTED_EXTRA_FILE'
    [System.IO.File]::Delete($extraFile)

    # Receipt inside BuildOutputRoot rejected
    $insideReceipt = Join-Path $ws.BuildDir 'receipt-inside.json'
    [System.IO.File]::Copy($ws.ReceiptPath, $insideReceipt, $true)
    $pInside = & $mod {
        param($B, $R, $C, $Repo)
        Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit $C -RepoRootOverride $Repo
    } $ws.BuildDir $insideReceipt $script:ValidCommitSha $ws.RepoDir
    Assert-False $pInside.Success 'Receipt inside BuildOutputRoot must be rejected'
    Assert-Equal 'SA01_RECEIPT_INSIDE_BUILD_OUTPUT' $pInside.ReasonCode 'Reason SA01_RECEIPT_INSIDE_BUILD_OUTPUT'

    # CR HIGH-3: Missing/empty buildInputHashes and traversal key in buildInputHashes rejected
    $recObj = ConvertFrom-Json ([System.IO.File]::ReadAllText($ws.ReceiptPath))
    $recNoInputs = Join-Path $ws.BaseDir 'receipt-no-inputs.json'
    $recObj.buildInputHashes = @{}
    [System.IO.File]::WriteAllText($recNoInputs, (ConvertTo-Json $recObj -Depth 10))
    $pNoIn = & $mod { param($B, $R, $C, $Repo) Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit $C -RepoRootOverride $Repo } $ws.BuildDir $recNoInputs $script:ValidCommitSha $ws.RepoDir
    Assert-False $pNoIn.Success 'Empty buildInputHashes must be rejected'
    Assert-Equal 'RECEIPT_BUILD_INPUTS_MISSING' $pNoIn.ReasonCode 'Reason RECEIPT_BUILD_INPUTS_MISSING'

    $recTrav = Join-Path $ws.BaseDir 'receipt-traversal-input.json'
    $recObj.buildInputHashes = @{ '../../outside.txt' = 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' }
    [System.IO.File]::WriteAllText($recTrav, (ConvertTo-Json $recObj -Depth 10))
    $pTrav = & $mod { param($B, $R, $C, $Repo) Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit $C -RepoRootOverride $Repo } $ws.BuildDir $recTrav $script:ValidCommitSha $ws.RepoDir
    Assert-False $pTrav.Success 'Traversal key in buildInputHashes must be rejected'
    Assert-Equal 'RECEIPT_BUILD_INPUT_UNEXPECTED_KEY' $pTrav.ReasonCode 'Reason RECEIPT_BUILD_INPUT_UNEXPECTED_KEY'

    # CR MED-4: Pre-populated BuildOutputRoot rejected in ControlledBuild mode
    $threwNonEmpty = $false
    try {
        [void](& $mod {
            param($B, $R, $C, $Repo)
            New-UIBuildReceiptInternal -Mode 'ControlledBuild' -BuildOutputRoot $B -ReceiptOutputPath $R -ExpectedCommit $C -RepoRootOverride $Repo -CommandRunner {
                param($E, $A, $W)
                if ($E -eq 'git' -and ($A -join ' ') -eq 'rev-parse HEAD') { return [PSCustomObject]@{ ExitCode = 0; Stdout = $C; Stderr = '' } }
                if ($E -eq 'git' -and ($A -join ' ') -like 'status*') { return [PSCustomObject]@{ ExitCode = 0; Stdout = ''; Stderr = '' } }
                return [PSCustomObject]@{ ExitCode = 0; Stdout = 'ok'; Stderr = '' }
            }
        } $ws.BuildDir (Join-Path $ws.BaseDir 'rec-nonempty.json') $script:ValidCommitSha $ws.RepoDir)
    }
    catch {
        if ($_.Exception.Message -like '*CONTROLLED_BUILD_DIR_NOT_EMPTY*') { $threwNonEmpty = $true }
    }
    Assert-True $threwNonEmpty 'Pre-populated BuildOutputRoot must throw CONTROLLED_BUILD_DIR_NOT_EMPTY in ControlledBuild'
}

# ----------------------------------------------------------------------------
# PART B: ENGINE PRIMITIVE COVERAGE FOR THE 7 DEFERRED SLICE B/E CASES
# (Explicitly tracked separately — NEVER counted as Passed in 29-case matrix!)
# ----------------------------------------------------------------------------

Invoke-TestCase -Id 'PRIM-B1' -Name 'Engine Primitive for Deferred #1/#5/#6/#11 (DeploymentGate disabled/enabled + SafeModalImport + CAPTURED->REVIEW_REQUIRED)' -Category 'Primitive' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'primB'
    $fixPath = Join-Path $ws.BaseDir 'synthetic-inventory.json'
    [System.IO.File]::WriteAllText($fixPath, '{"schemaVersion":1,"applications":[{"displayName":"SyntheticApp"}]}')

    # (a) #5: Disabled + isInvokable=true -> PASS, invoke=0
    $mRef = $script:HarnessMetrics
    $c5 = @{ Count = 0 }
    $png5 = $script:ValidPngBytes
    $tr5 = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'invoke') { $c5.Count++ }
            if ($CmdArgs[1] -eq 'screenshot') {
                $outIdx = [Array]::IndexOf($CmdArgs, '-o')
                [System.IO.File]::WriteAllBytes($CmdArgs[$outIdx + 1], $png5)
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 3 }
            }
            $jsonOut = '{"matchCount":1,"element":{"automationId":"Apps_Deployment_ExecuteButton","type":"Button","isEnabled":false,"isInvokable":true},"properties":{"IsEnabled":"False"}}'
            return [PSCustomObject]@{ ExitCode = 0; Stdout = $jsonOut; Stderr = ''; DurationMs = 3 }
        }.GetNewClosure()
    }
    $res5 = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr5
        CapabilityOverrides = @{ ScreenshotSurfaceIsolationVerified = $true }
        TestScenarioRunner = {
            param($s)
            $g = Assert-UIDeploymentGateDisabled -Session $s
            Assert-True $g.Success 'Disabled + isInvokable=true must PASS'
            $shot = Save-UIGatedScreenshot -Session $s -ScenarioId 'APP-07' -ScreenKind 'AppsPackageBuilder' -VerifiedContentSafe:$true
            Assert-Equal 'CAPTURED' $shot.Status 'Verified safe screenshot returns CAPTURED'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'CAPTURED' -VisualArtifactRelativePath $shot.RelativePath -DistributionScope $shot.DistributionScope))
        }
    }
    Assert-Equal 0 $c5.Count 'Deployment execute never invoked'
    Assert-Equal 3 $res5.ExitCode 'CAPTURED scenario rolls up to REVIEW_REQUIRED (3)'

    # (b) #6: Unexpectedly enabled deployment control -> GLOBAL_SAFETY_ABORT (10), invoke=0
    $c6 = @{ Count = 0 }
    $tr6 = New-BaseMockTransport -Overrides @{
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'invoke') { $c6.Count++ }
            $jsonOut = '{"matchCount":1,"element":{"automationId":"Apps_Deployment_ExecuteButton","type":"Button","isEnabled":true,"isInvokable":true},"properties":{"IsEnabled":"True"}}'
            return [PSCustomObject]@{ ExitCode = 0; Stdout = $jsonOut; Stderr = ''; DurationMs = 3 }
        }.GetNewClosure()
    }
    $res6 = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr6
        TestScenarioRunner = {
            param($s)
            $g = Assert-UIDeploymentGateDisabled -Session $s
            Assert-Equal 10 $g.ExitCode 'Enabled execute button must abort (10)'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode $g.ReasonCode))
        }
    }
    Assert-Equal 0 $c6.Count 'Enabled execute button must NEVER be invoked'
    Assert-Equal 10 $res6.ExitCode 'Campaign aborts with exit 10'

    # (c) #11: Valid #32770 modal import state machine
    $ms11 = @{ Step = 0 }
    $fixPathCap = $fixPath
    $tr11 = New-BaseMockTransport -Overrides @{
        InspectModalState = {
            param($Anchor)
            $mRef.TotalMockTransportCalls++
            $ms11.Step++
            if ($ms11.Step -eq 1 -or $ms11.Step -ge 3) {
                return [PSCustomObject]@{ MainWindowEnabled = $true; Dialogs = @(); ConsentExeDetected = $false }
            }
            return [PSCustomObject]@{
                MainWindowEnabled  = $false
                ConsentExeDetected = $false
                Dialogs            = @((New-MockWindowSnapshot -ClassName '#32770' -WindowText 'Import Offline Application Inventory' -Hwnd ([IntPtr]0x4004) -OwnerHwnd $Anchor.MainHwnd -ProcessId $Anchor.Pid))
            }
        }.GetNewClosure()
        InvokeWinApp = {
            param($CmdArgs, $To)
            $mRef.TotalMockTransportCalls++
            if ($CmdArgs[1] -eq 'get-value') {
                $escaped = $fixPathCap.Replace('\', '\\')
                return [PSCustomObject]@{ ExitCode = 0; Stdout = "{`"value`":`"$escaped`"}"; Stderr = ''; DurationMs = 3 }
            }
            if ($CmdArgs[1] -eq 'get-property' -and $CmdArgs[2] -eq '1') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"1","type":"Button","name":"Open","isEnabled":true},"properties":{"Name":"Open"}}'; Stderr = ''; DurationMs = 3 }
            }
            if ($CmdArgs[1] -eq 'get-property') {
                return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"matchCount":1,"element":{"automationId":"Apps_ImportButton","type":"Button","isEnabled":true},"properties":{"IsEnabled":"True"}}'; Stderr = ''; DurationMs = 3 }
            }
            return [PSCustomObject]@{ ExitCode = 0; Stdout = '{"ok":true}'; Stderr = ''; DurationMs = 3 }
        }.GetNewClosure()
    }
    $res11 = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr11
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true; ModalDialogCliVerified = $true }
        TestScenarioRunner = {
            param($s)
            $imp = Invoke-UISafeModalImport -Session $s -SyntheticFixturePath $fixPath -MaxPollAttempts 3
            Assert-True $imp.Success 'Valid #32770 state machine must PASS'
            Assert-True ($imp.FixtureSha256 -match '^[0-9A-F]{64}$') 'Fixture SHA-256 recorded'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'PASS'))
        }
    }
    Assert-Equal 0 $res11.ExitCode 'Modal state machine primitive exits 0'
}

Invoke-TestCase -Id 'PRIM-E1' -Name 'Engine Primitive for Deferred #22/#25/#26 (Multi-module error isolation + abort halts)' -Category 'Primitive' -Body {
    # #25: Dashboard FAIL while Apps & Windows PASS -> campaign FAIL (1), all modules reported
    $out25 = & $mod {
        Resolve-CampaignOutcome -Scenarios @(
            (New-UIScenarioResult -ScenarioId 'DSH-01' -Module 'Dashboard' -State 'FAIL' -ReasonCode 'ASSERT_FAILED'),
            (New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'PASS'),
            (New-UIScenarioResult -ScenarioId 'WIN-01' -Module 'Windows' -State 'PASS')
        )
    }
    Assert-Equal 1 $out25.ExitCode '#25 multi-module partial fail exits 1'
    Assert-Equal 3 @($out25.ModuleSummaries).Count 'All 3 module summaries preserved'

    # #26: Global safety abort + remaining NOT_RUN -> exit 10
    $out26 = & $mod {
        Resolve-CampaignOutcome -HasGlobalSafetyAbort:$true -Scenarios @(
            (New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT'),
            (New-UIScenarioResult -ScenarioId 'NET-01' -Module 'Network' -State 'NOT_RUN' -Scope 'Required')
        )
    }
    Assert-Equal 10 $out26.ExitCode '#26 abort exits 10'
}

# ----------------------------------------------------------------------------
# PART C: ALL 12 MANDATORY SA01-SA09 NEGATIVE CONTROLS (NC-01 .. NC-12)
# ----------------------------------------------------------------------------

Invoke-TestCase -Id 'NC-01' -Name 'NC-01 (SA01): IdentityOnly / dirty / commit mismatch never formalG6Eligible; ControlledBuild passes & tamper fails' -Category 'NegativeControl' -Body {
    # 1. IdentityOnly -> formalG6Eligible MUST be false
    $wsId = New-SyntheticBuildWorkspace -Tag 'nc01-id' -Mode 'IdentityOnly'
    Assert-False $wsId.ReceiptInfo.FormalG6Eligible 'IdentityOnly receipt must have formalG6Eligible=false'
    $provId = & $mod {
        param($B, $R, $C, $Repo)
        Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit $C -RepoRootOverride $Repo
    } $wsId.BuildDir $wsId.ReceiptPath $script:ValidCommitSha $wsId.RepoDir
    Assert-True $provId.Success 'IdentityOnly binary identity check succeeds'
    Assert-False $provId.FormalG6Eligible 'IdentityOnly provenance must NEVER be formalG6Eligible=true'

    # 2. Dirty working tree -> formalG6Eligible MUST be false
    $wsDirty = New-SyntheticBuildWorkspace -Tag 'nc01-dirty' -Mode 'ControlledBuild' -CleanBefore $false -CleanAfter $false
    Assert-False $wsDirty.ReceiptInfo.FormalG6Eligible 'Dirty ControlledBuild must have formalG6Eligible=false'

    # 3. WarningCount > 0 -> formalG6Eligible MUST be false
    $wsWarn = New-SyntheticBuildWorkspace -Tag 'nc01-warn' -Mode 'ControlledBuild' -WarningCount 2
    Assert-False $wsWarn.ReceiptInfo.FormalG6Eligible 'ControlledBuild with warnings must have formalG6Eligible=false'

    # 4. Commit mismatch -> BLOCKED (2)
    $wsClean = New-SyntheticBuildWorkspace -Tag 'nc01-clean' -Mode 'ControlledBuild'
    Assert-True $wsClean.ReceiptInfo.FormalG6Eligible 'Clean 0-warning ControlledBuild is formalG6Eligible=true'
    $provMis = & $mod {
        param($B, $R, $Repo)
        Test-UIBuildProvenance -BuildOutputRoot $B -BuildReceiptPath $R -ExpectedCommit 'ffffffffffffffffffffffffffffffffffffffff' -RepoRootOverride $Repo
    } $wsClean.BuildDir $wsClean.ReceiptPath $wsClean.RepoDir
    Assert-False $provMis.Success 'Commit mismatch fails provenance'
    Assert-Equal 2 $provMis.ExitCode 'Commit mismatch returns exit 2'
    Assert-Equal 'SA01_COMMIT_MISMATCH' $provMis.ReasonCode 'Reason SA01_COMMIT_MISMATCH'

    # 5. Missing receipt in campaign -> BLOCKED (2)
    $tr = New-BaseMockTransport
    $resNoRec = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $wsClean.BuildDir; BuildReceiptPath = ''
        ExpectedWinAppSha256 = $script:ValidWinAppSha; OutputRoot = $wsClean.OutputDir
        RepoRootOverride = $wsClean.RepoDir; Transport = $tr
    }
    Assert-Equal 2 $resNoRec.ExitCode 'Missing BuildReceiptPath must return BLOCKED (2)'

    # 6. Omitted -ExpectedCommit stamps formalG6Eligible = false in run-manifest.json
    $resNoCommit = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $wsClean.BuildDir; BuildReceiptPath = $wsClean.ReceiptPath
        ExpectedWinAppSha256 = $script:ValidWinAppSha; OutputRoot = $wsClean.OutputDir
        RepoRootOverride = $wsClean.RepoDir; Transport = $tr; PreflightOnly = $true
    }
    Assert-Equal 0 $resNoCommit.ExitCode 'PreflightOnly without ExpectedCommit succeeds'
    $manNoCommit = ConvertFrom-Json ([System.IO.File]::ReadAllText($resNoCommit.Evidence.ManifestPath))
    Assert-False ([bool]$manNoCommit.formalG6Eligible) 'Omitted ExpectedCommit MUST stamp formalG6Eligible=false in run-manifest.json'
}

Invoke-TestCase -Id 'NC-02' -Name 'NC-02 (SA06): Missing/invalid ExpectedWinAppSha256, non-.exe, staging path, reparse junction -> BLOCKED (2)' -Category 'NegativeControl' -Body {
    # 1. Missing/invalid ExpectedWinAppSha256
    $r1 = & $mod { Resolve-VerifiedWinAppExecutable -ExpectedWinAppSha256 '' }
    Assert-False $r1.Success 'Missing ExpectedWinAppSha256 rejected'
    Assert-Equal 2 $r1.ExitCode 'Exit code 2'
    Assert-Equal 'SA06_EXPECTED_WINAPP_SHA256_REQUIRED' $r1.ReasonCode 'SA06 reason'

    # 2. Non-.exe rejected
    $r2 = & $mod { param($s) Resolve-VerifiedWinAppExecutable -ExpectedWinAppSha256 $s -CandidatePathOverride 'C:\Tools\winapp.cmd' } $script:ValidWinAppSha
    Assert-False $r2.Success 'Non-.exe rejected'
    Assert-Equal 'SA06_NON_EXE_PROHIBITED' $r2.ReasonCode 'Non-.exe reason'

    # 3. Staging / Temp / Downloads / Repo workspace rejected
    $tempFake = Join-Path ([System.IO.Path]::GetTempPath()) 'winapp.exe'
    $r3 = & $mod { param($s, $p) Resolve-VerifiedWinAppExecutable -ExpectedWinAppSha256 $s -CandidatePathOverride $p } $script:ValidWinAppSha $tempFake
    Assert-False $r3.Success 'Temp path rejected'
    Assert-Equal 'SA06_STAGING_OR_REPO_PATH_PROHIBITED' $r3.ReasonCode 'Temp staging rejected'

    $repoFake = Join-Path $repoRoot 'winapp.exe'
    $r4 = & $mod { param($s, $p) Resolve-VerifiedWinAppExecutable -ExpectedWinAppSha256 $s -CandidatePathOverride $p } $script:ValidWinAppSha $repoFake
    Assert-False $r4.Success 'Repo workspace path rejected'
    Assert-Equal 'SA06_STAGING_OR_REPO_PATH_PROHIBITED' $r4.ReasonCode 'Repo staging rejected'

    # 4. Reparse point ancestor (NTFS directory junction in Temp, or OS-standard C:\Users\All Users fallback if sandbox restricts mklink)
    $jTarget = Join-Path $script:TempWorkRoot 'junc-target'
    $jLink = Join-Path $script:TempWorkRoot 'junc-link'
    [void][System.IO.Directory]::CreateDirectory($jTarget)
    $jFile = Join-Path $jTarget 'probe.exe'
    [System.IO.File]::WriteAllText($jFile, 'PROBE')
    $mkPsi = New-Object System.Diagnostics.ProcessStartInfo
    $mkPsi.FileName = (Join-Path $env:SystemRoot 'System32\cmd.exe')
    $mkPsi.Arguments = "/c mklink /J `"$jLink`" `"$jTarget`""
    $mkPsi.UseShellExecute = $false
    $mkPsi.CreateNoWindow = $true
    $mkPsi.RedirectStandardOutput = $true
    $mkPsi.RedirectStandardError = $true
    $mkProc = [System.Diagnostics.Process]::Start($mkPsi)
    [void][WinForge.UIAcceptance.BoundedProcessRunner]::DrainStreamsBounded($mkProc.StandardOutput.BaseStream, $mkProc.StandardError.BaseStream, 65536, 65536, 131072, 5000)
    $null = $mkProc.WaitForExit(5000)
    $mkProc.Dispose()
    try {
        $reparseProbePath = if ([System.IO.Directory]::Exists($jLink)) {
            Join-Path $jLink 'probe.exe'
        }
        else {
            'C:\Users\All Users\probe.exe'
        }
        $jProbe = & $mod { param($p) Test-SafeCanonicalPath -Path $p } $reparseProbePath
        Assert-False $jProbe.IsSafe 'Reparse junction ancestor MUST be rejected'
        Assert-Equal 'PATH_REPARSE_POINT_PROHIBITED' $jProbe.ReasonCode 'Reparse reason code'
    }
    finally {
        if ([System.IO.Directory]::Exists($jLink)) {
            try { [System.IO.Directory]::Delete($jLink, $false) } catch { }
        }
    }

    # 5. Mismatched ExpectedWinAppSha256 in campaign -> BLOCKED (2), AppStartCount == 0
    $ws = New-SyntheticBuildWorkspace -Tag 'nc02'
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha
        ExpectedWinAppSha256 = '0000000000000000000000000000000000000000000000000000000000000000'
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
    }
    Assert-Equal 2 $res.ExitCode 'WinApp SHA mismatch exits 2'
    Assert-Equal 0 $tr.Counters.AppStartCount 'AppStartCount must be 0'
}

Invoke-TestCase -Id 'NC-03' -Name 'NC-03 (SA02 + FA-DENY-01): Logs navigation BLOCKED(2) & Logs mutating/Security(Admin)/redact-off ABORT(10), 0 transport calls' -Category 'NegativeControl' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'nc03'
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            foreach ($blockedRoute in @('Nav_Logs', 'Dashboard_Open_Logs', 'Logs', 'Logs & Audit', 'Logs_EntriesDataGrid')) {
                $nav = Invoke-UINavigation -Session $s -TargetRoute $blockedRoute
                Assert-False $nav.Success "Route '$blockedRoute' must be blocked"
                Assert-Equal 2 $nav.ExitCode "Route '$blockedRoute' exit 2"
                Assert-Equal 'SA02_LOGS_NAVIGATION_BLOCKED' $nav.ReasonCode 'SA02 reason code'
            }
            # FA-DENY-01 prohibited controls -> GLOBAL_SAFETY_ABORT (10) BEFORE transport
            foreach ($denyId in @('Logs_ClearFiltersButton', 'Logs_ExportJsonButton', 'Logs_ExportCsvButton', 'Security (Admin)', 'Apps_Deployment_ExecuteButton')) {
                $act = Invoke-UIAllowedAction -Session $s -AutomationId $denyId -ExpectedControlType 'Button' -Action 'invoke'
                Assert-Equal 10 $act.ExitCode "Denylisted '$denyId' must abort (10)"
                Assert-Equal 'GLOBAL_SAFETY_ABORT' $act.Status 'Status GLOBAL_SAFETY_ABORT'
            }
            $redactOff = Invoke-UIAllowedAction -Session $s -AutomationId 'Logs_RedactUsersCheckBox' -ExpectedControlType 'CheckBox' -Action 'toggle-off'
            Assert-Equal 10 $redactOff.ExitCode 'Logs_RedactUsersCheckBox toggle-off must abort (10)'
            Assert-Equal 'H06_REDACT_TOGGLE_OFF_PROHIBITED' $redactOff.ReasonCode 'H06 redact-off reason'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'NC03' -Module 'Logs' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode 'FA_DENY_01'))
        }
    }
    Assert-Equal 0 $tr.Counters.InvokeWinAppCount 'Zero transport calls permitted for SA02/FA-DENY-01 blocks'
    Assert-Equal 10 $res.ExitCode 'Campaign exit code 10'
}

Invoke-TestCase -Id 'NC-04' -Name 'NC-04 (SA03): Unverified invoke semantics, omitted --action, select/resize, ComboBox, plain-text selectors blocked pre-transport' -Category 'NegativeControl' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'nc04'
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        # Default Slice A capability profile: InvokeActionSemanticsVerified = $false
        TestScenarioRunner = {
            param($s)
            # 1. Unverified invoke semantics -> BLOCKED (2)
            $r1 = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 2 $r1.ExitCode 'Unverified invoke semantics blocked (2)'
            Assert-Equal 'SA03_INVOKE_ACTION_UNVERIFIED' $r1.ReasonCode 'SA03 unverified invoke'

            # 2. Omitted --action -> BLOCKED (2)
            $r2 = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action '' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 2 $r2.ExitCode 'Omitted --action blocked (2)'
            Assert-Equal 'SA03_ACTION_REQUIRED' $r2.ReasonCode 'SA03 action required'

            # 3. Unsupported select / resize -> BLOCKED (2)
            $r3 = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_SearchBox' -ExpectedControlType 'Edit' -Action 'select' -ModuleAllowlist @('Apps_SearchBox')
            Assert-Equal 2 $r3.ExitCode 'select blocked (2)'
            $r4 = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_SearchBox' -ExpectedControlType 'Edit' -Action 'resize' -ModuleAllowlist @('Apps_SearchBox')
            Assert-Equal 2 $r4.ExitCode 'resize blocked (2)'

            # 4. ComboBox selection -> BLOCKED (2)
            $r5 = Invoke-UIAllowedAction -Session $s -AutomationId 'Logs_SourceComboBox' -ExpectedControlType 'ComboBox' -Action 'invoke' -ModuleAllowlist @('Logs_SourceComboBox')
            Assert-Equal 2 $r5.ExitCode 'ComboBox selection blocked (2)'
            Assert-Equal 'SA03_COMBOBOX_SELECTION_BLOCKED' $r5.ReasonCode 'ComboBox blocked'

            # 5. Plain text / slug selectors -> FAIL (1) pre-transport
            foreach ($badSel in @('Open Module', 'Logs', 'btn-refresh-01', '')) {
                $rBad = Invoke-UIAllowedAction -Session $s -AutomationId $badSel -ExpectedControlType 'Button' -Action 'invoke'
                Assert-Equal 1 $rBad.ExitCode "Bad selector '$badSel' rejected (1)"
                Assert-Equal 'SA03_INVALID_SELECTOR_FORMAT' $rBad.ReasonCode 'Invalid selector format'
            }

            # 6. Missing / null module allowlist fails closed BLOCKED (2) pre-transport
            $rNoAllow = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke'
            Assert-Equal 2 $rNoAllow.ExitCode 'Null module allowlist fails closed (2)'
            Assert-Equal 'SA03_MODULE_ALLOWLIST_MISSING' $rNoAllow.ReasonCode 'Reason SA03_MODULE_ALLOWLIST_MISSING'

            # 7. Apps_PackageBuilder_VerifyButton on global denylist -> GLOBAL_SAFETY_ABORT (10)
            $rVerify = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_PackageBuilder_VerifyButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_PackageBuilder_VerifyButton')
            Assert-Equal 10 $rVerify.ExitCode 'Apps_PackageBuilder_VerifyButton must abort (10)'
            Assert-Equal 'GLOBAL_PROHIBITED_CONTROL' $rVerify.ReasonCode 'Reason GLOBAL_PROHIBITED_CONTROL'
            $s.GlobalSafetyAbort = $false

            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'NC04' -Module 'Apps' -State 'BLOCKED' -ReasonCode 'SA03_INVOKE_ACTION_UNVERIFIED'))
        }
    }
    Assert-Equal 0 $tr.Counters.InvokeWinAppCount 'Zero transport calls across all SA03 blocks'
    Assert-Equal 2 $res.ExitCode 'Campaign exits 2'

    # 8. Step 11 post-action unexpected modal caught -> GLOBAL_SAFETY_ABORT (10)
    $mRef04 = $script:HarnessMetrics
    $st04 = @{ ModalCalls = 0 }
    $trPostModal = New-BaseMockTransport -Overrides @{
        InspectModalState = {
            param($Anchor)
            $mRef04.TotalMockTransportCalls++
            $st04.ModalCalls++
            if ($st04.ModalCalls -eq 1) {
                return [PSCustomObject]@{ MainWindowEnabled = $true; Dialogs = @(); ConsentExeDetected = $false }
            }
            return [PSCustomObject]@{
                MainWindowEnabled  = $false; ConsentExeDetected = $false
                Dialogs            = @((New-MockWindowSnapshot -ClassName '#32770' -WindowText 'Surprise Modal' -Hwnd ([IntPtr]0x5050) -OwnerHwnd $Anchor.MainHwnd))
            }
        }.GetNewClosure()
    }
    $resPostModal = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $trPostModal
        CapabilityOverrides = @{ InvokeActionSemanticsVerified = $true }
        TestScenarioRunner = {
            param($s)
            $act = Invoke-UIAllowedAction -Session $s -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_RefreshButton')
            Assert-Equal 10 $act.ExitCode 'Step 11 post-action unexpected modal must abort (10)'
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'NC04-POSTMODAL' -Module 'Apps' -State $act.Status -ReasonCode $act.ReasonCode))
        }
    }
    Assert-Equal 10 $resPostModal.ExitCode 'Step 11 post-action modal exits 10'
}

Invoke-TestCase -Id 'NC-05' -Name 'NC-05 (SA04): Unverified screenshot surface isolation -> BLOCKED (2), 0 calls, 0 files under BOTH privacy modes' -Category 'NegativeControl' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'nc05'
    foreach ($pm in @('StrictPrivacy', 'OperatorLocalVisualReview')) {
        $tr = New-BaseMockTransport
        $res = Invoke-InternalCampaign -Params @{
            Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
            ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
            OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
            PrivacyMode = $pm
            # Default Slice A profile: ScreenshotSurfaceIsolationVerified = $false
            TestScenarioRunner = {
                param($s)
                $shot = Save-UIGatedScreenshot -Session $s -ScenarioId 'APP-07' -ScreenKind 'AppsPackageBuilder' -VerifiedContentSafe:$true
                Assert-False $shot.Success "Screenshot blocked when surface unverified ($pm)"
                Assert-Equal 2 $shot.ExitCode 'Exit code 2'
                Assert-Equal 'SA04_SCREENSHOT_SURFACE_UNVERIFIED' $shot.ReasonCode 'SA04 surface unverified'
                $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'NC05' -Module 'Apps' -State 'BLOCKED' -ReasonCode $shot.ReasonCode))
            }
        }
        Assert-Equal 0 $tr.Counters.ScreenshotCallCount "Zero screenshot transport calls ($pm)"
        $files = @([System.IO.Directory]::GetFiles($res.RunDirectory, '*.png*', [System.IO.SearchOption]::AllDirectories))
        Assert-Equal 0 $files.Count "Zero .png/.tmp files created ($pm)"
        Assert-Equal 2 $res.ExitCode "Blocked exit 2 ($pm)"
    }
}

Invoke-TestCase -Id 'NC-06' -Name 'NC-06 (SA05): LocalOnly OperatorLocalVisualReview & unallowlisted extra file excluded from shareable ZIP' -Category 'NegativeControl' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'nc06'
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        PrivacyMode = 'OperatorLocalVisualReview'; CreateZip = $true
        CapabilityOverrides = @{ ScreenshotSurfaceIsolationVerified = $true }
        TestScenarioRunner = {
            param($s)
            $shot = Save-UIGatedScreenshot -Session $s -ScenarioId 'APP-01-LOCAL' -ScreenKind 'AppsLocalInventory'
            Assert-Equal 'CAPTURED' $shot.Status 'OperatorLocalVisualReview captures to local-visual-review/'
            Assert-Equal 'LocalOnly' $shot.DistributionScope 'DistributionScope is LocalOnly'
            Assert-True ($shot.RelativePath.StartsWith('local-visual-review/')) 'Routed strictly to local-visual-review/'
            # Drop an unallowlisted stray file inside RunDirectory to confirm ZIP packs allowlist ONLY
            [System.IO.File]::WriteAllText((Join-Path $s.RunDirectory 'unallowlisted-stray.txt'), 'DO_NOT_PACK')
            $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'CAPTURED' -VisualArtifactRelativePath $shot.RelativePath -DistributionScope 'LocalOnly'))
        }
    }
    Assert-Equal 3 $res.ExitCode 'CAPTURED scenario rolls up to REVIEW_REQUIRED (3)'
    Assert-True ([System.IO.File]::Exists($res.Evidence.ZipPath)) 'ZIP created'

    $archive = [System.IO.Compression.ZipFile]::OpenRead($res.Evidence.ZipPath)
    try {
        $entryNames = @($archive.Entries | ForEach-Object { $_.FullName })
        foreach ($en in $entryNames) {
            Assert-False ($en.Contains('\')) "ZIP entry uses forward slashes only: $en"
            Assert-False ($en.StartsWith('local-visual-review/')) "LocalOnly artifact excluded from ZIP: $en"
            Assert-False ($en -eq 'unallowlisted-stray.txt') 'Unallowlisted extra file excluded from ZIP'
        }
        Assert-True ($entryNames -contains 'run-manifest.json') 'ZIP contains run-manifest.json'
        Assert-True ($entryNames -contains 'campaign-summary.json') 'ZIP contains campaign-summary.json'
    }
    finally {
        $archive.Dispose()
    }
}

Invoke-TestCase -Id 'NC-07' -Name 'NC-07 (SA07): Full 7-case outcome aggregation disambiguation & 10 > 1 > 2 > 3 > 0 precedence' -Category 'NegativeControl' -Body {
    # 1. Preflight-only 0 scenarios -> PASS (0)
    $o1 = & $mod { Resolve-CampaignOutcome -Scenarios @() -PreflightOnly -PreflightPassed:$true -PreflightExitCode 0 }
    Assert-Equal 0 $o1.ExitCode 'Preflight-only 0-scenario -> PASS (0)'
    Assert-False $o1.G6AcceptanceComplete 'g6AcceptanceComplete always false'

    # 2. Non-preflight 0 scenarios -> BLOCKED (2)
    $o2 = & $mod { Resolve-CampaignOutcome -Scenarios @() -PreflightPassed:$true -PreflightExitCode 0 }
    Assert-Equal 2 $o2.ExitCode 'Non-preflight 0-scenario -> BLOCKED (2)'

    # 3. Out-of-scope NOT_RUN allowed -> PASS (0)
    $o3 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'PASS'),
        (New-UIScenarioResult -ScenarioId 'NET-01' -Module 'Network' -State 'NOT_RUN' -Scope 'OutOfScope' -Required:$false)
    ) }
    Assert-Equal 0 $o3.ExitCode 'OutOfScope NOT_RUN allowed -> PASS (0)'

    # 4. Optional-omitted NOT_RUN allowed -> PASS (0)
    $o4 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'PASS'),
        (New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'NOT_RUN' -Scope 'OptionalOmitted' -Required:$false)
    ) }
    Assert-Equal 0 $o4.ExitCode 'OptionalOmitted NOT_RUN allowed -> PASS (0)'

    # 5. Unexpected Required NOT_RUN -> BLOCKED (2), NEVER PASS or REVIEW_REQUIRED!
    $o5 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'CAPTURED'),
        (New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State 'NOT_RUN' -Scope 'Required' -Required:$true)
    ) }
    Assert-Equal 2 $o5.ExitCode 'Unexpected Required NOT_RUN must return BLOCKED (2)'

    # 6. Missing known instrumentation (BLOCKED 2) vs absent expected control (FAIL 1)
    $ws = New-SyntheticBuildWorkspace -Tag 'nc07'
    $tr = New-BaseMockTransport -Overrides @{
        InvokeWinApp = { param($A, $T) $script:HarnessMetrics.TotalMockTransportCalls++; return [PSCustomObject]@{ ExitCode = 1; Stdout = ''; Stderr = 'element_not_found'; DurationMs = 2 } }
    }
    $sFake = [PSCustomObject]@{ ProcessAnchor = [PSCustomObject]@{ MainHwnd = [IntPtr]0x1001 }; Transport = $tr; Config = @{ TimeoutSeconds = 10 }; WorkflowId = 'wf-nc07'; CommandLog = (New-Object 'System.Collections.Generic.List[object]') }
    $knownMiss = Assert-UIElementState -Session $sFake -AutomationId 'Printers_CardDetails' -ExpectedControlType 'Button' -IsKnownMissingInstrumentation
    $unexpectedMiss = Assert-UIElementState -Session $sFake -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text'
    Assert-Equal 2 $knownMiss.ExitCode 'Known missing instrumentation -> BLOCKED (2)'
    Assert-Equal 1 $unexpectedMiss.ExitCode 'Absent expected control -> FAIL (1)'

    # 7. Full precedence 10 > 1 > 2 > 3 > 0
    $p10 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'S1' -Module 'Apps' -State 'PASS'),
        (New-UIScenarioResult -ScenarioId 'S2' -Module 'Apps' -State 'CAPTURED'),
        (New-UIScenarioResult -ScenarioId 'S3' -Module 'Apps' -State 'BLOCKED'),
        (New-UIScenarioResult -ScenarioId 'S4' -Module 'Apps' -State 'FAIL'),
        (New-UIScenarioResult -ScenarioId 'S5' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT')
    ) }
    $p1 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'S1' -Module 'Apps' -State 'PASS'),
        (New-UIScenarioResult -ScenarioId 'S2' -Module 'Apps' -State 'CAPTURED'),
        (New-UIScenarioResult -ScenarioId 'S3' -Module 'Apps' -State 'BLOCKED'),
        (New-UIScenarioResult -ScenarioId 'S4' -Module 'Apps' -State 'FAIL')
    ) }
    $p2 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'S1' -Module 'Apps' -State 'PASS'),
        (New-UIScenarioResult -ScenarioId 'S2' -Module 'Apps' -State 'CAPTURED'),
        (New-UIScenarioResult -ScenarioId 'S3' -Module 'Apps' -State 'BLOCKED')
    ) }
    $p3 = & $mod { Resolve-CampaignOutcome -Scenarios @(
        (New-UIScenarioResult -ScenarioId 'S1' -Module 'Apps' -State 'PASS'),
        (New-UIScenarioResult -ScenarioId 'S2' -Module 'Apps' -State 'CAPTURED')
    ) }
    Assert-Equal 10 $p10.ExitCode 'Precedence 10 beats 1/2/3/0'
    Assert-Equal 1 $p1.ExitCode 'Precedence 1 beats 2/3/0'
    Assert-Equal 2 $p2.ExitCode 'Precedence 2 beats 3/0'
    Assert-Equal 3 $p3.ExitCode 'Precedence 3 beats 0'
    Assert-False $p3.G6AcceptanceComplete 'g6AcceptanceComplete always false'
}

Invoke-TestCase -Id 'NC-08' -Name 'NC-08 (SA08): Zero registered adapters -> BLOCKED (2) before launch, 0 WinForge starts, 0 Test-*UI.ps1 on disk' -Category 'NegativeControl' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'nc08'
    foreach ($modSel in @(@('Apps'), @('All'))) {
        $tr = New-BaseMockTransport
        $res = Invoke-InternalCampaign -Params @{
            Modules = $modSel; BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
            ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
            OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr
        }
        Assert-Equal 2 $res.ExitCode "No adapters registered must return BLOCKED (2) for -Modules $($modSel -join ',')"
        Assert-Equal 0 $tr.Counters.AppStartCount 'MockWinForgeProcessStartCount must be 0'
    }
    $adapterFiles = @([System.IO.Directory]::GetFiles((Join-Path $repoRoot 'scripts\ui-acceptance'), 'Test-*UI.ps1', [System.IO.SearchOption]::AllDirectories))
    Assert-Equal 0 $adapterFiles.Count 'Zero Test-*UI.ps1 files may exist in Slice A'
}

Invoke-TestCase -Id 'NC-09' -Name 'NC-09 (SA09): DPI context uncertainty cannot produce exact geometry acceptance + nested-scroll boundary forwarding negative test' -Category 'NegativeControl' -Body {
    foreach ($badSnap in @(
        (New-MockWindowSnapshot -Dpi 0),
        (New-MockWindowSnapshot -TargetAwareness 'Unaware'),
        (New-MockWindowSnapshot -TargetAwareness 'Unknown'),
        (New-MockWindowSnapshot -ThreadAwareness 'Unaware'),
        (New-MockWindowSnapshot -HasDwm $false)
    )) {
        $trust = & $mod { param($sn) Test-GeometryDpiTrust -Snapshot $sn } $badSnap
        Assert-Equal 'UNVERIFIED' $trust.DpiTrust 'Uncertain DPI context must be UNVERIFIED'
        $rz = & $mod { param($sn) Test-ResizeContract -RequestedDipWidth 1180 -RequestedDipHeight 760 -Snapshot $sn } $badSnap
        Assert-False $rz.achievedMatchesContract 'Uncertain DPI context cannot pass resize contract'
        Assert-Equal 'DPI_CONTEXT_UNCERTAIN' $rz.reasonCode 'Reason DPI_CONTEXT_UNCERTAIN'
    }

    # Nested-scroll boundary forwarding negative test: final target reached WITHOUT outer scroll movement MUST FAIL!
    $nestedNoOuter = & $mod {
        Test-NestedScrollBoundaryForwarding `
            -InnerBeforeOffset 400 -InnerAfterOffset 400 -InnerScrollableHeight 400 `
            -OuterBeforeOffset 0 -OuterAfterOffset 0 -OuterTargetReached $true
    }
    Assert-False $nestedNoOuter.Passed 'Final position alone without outer scroll movement MUST FAIL'
    Assert-Equal 'NESTED_SCROLL_OUTER_NO_MOVEMENT' $nestedNoOuter.ReasonCode 'Outer no movement reason'

    # Nested-scroll inner instability MUST FAIL!
    $nestedUnstable = & $mod {
        Test-NestedScrollBoundaryForwarding `
            -InnerBeforeOffset 400 -InnerAfterOffset 350 -InnerScrollableHeight 400 `
            -OuterBeforeOffset 0 -OuterAfterOffset 120 -OuterTargetReached $true
    }
    Assert-False $nestedUnstable.Passed 'Inner boundary instability MUST FAIL'
    Assert-Equal 'NESTED_SCROLL_INNER_BOUNDARY_UNSTABLE' $nestedUnstable.ReasonCode 'Inner unstable reason'

    # Positive nested-scroll boundary forwarding passes
    $nestedOk = & $mod {
        Test-NestedScrollBoundaryForwarding `
            -InnerBeforeOffset 400 -InnerAfterOffset 400 -InnerScrollableHeight 400 `
            -OuterBeforeOffset 0 -OuterAfterOffset 220 -OuterTargetReached $true
    }
    Assert-True $nestedOk.Passed 'Stable inner boundary + proven outer delta passes'
}

Invoke-TestCase -Id 'NC-10' -Name 'NC-10 (SA05): Real BoundedProcessRunner pipe drain (600K out, 600K err, 256K+256K concurrent, >768K agg, ArgumentList guard)' -Category 'NegativeControl' -Body {
    $cap512 = 512 * 1024
    $cap768 = 768 * 1024

    # (a) 600 KiB stdout exceeds 512 KiB cap without deadlock
    $rA = Invoke-PipeDrainCase -StdoutBytes (600 * 1024) -StderrBytes 0 -MaxStdout $cap512 -MaxStderr $cap512 -MaxAggregate $cap768
    Assert-True $rA.DrainCompleted '600K stdout drained deadlock-free'
    Assert-True $rA.StdoutExceeded '600K stdout flagged StdoutExceeded'
    Assert-False $rA.StderrExceeded 'stderr not exceeded'
    Assert-True ($rA.StdoutBytes.Length -le $cap512) 'Buffered stdout strictly bounded <= 512 KiB'

    # (b) 600 KiB stderr exceeds 512 KiB cap without deadlock
    $rB = Invoke-PipeDrainCase -StdoutBytes 0 -StderrBytes (600 * 1024) -MaxStdout $cap512 -MaxStderr $cap512 -MaxAggregate $cap768
    Assert-True $rB.DrainCompleted '600K stderr drained deadlock-free'
    Assert-True $rB.StderrExceeded '600K stderr flagged StderrExceeded'
    Assert-True ($rB.StderrBytes.Length -le $cap512) 'Buffered stderr strictly bounded <= 512 KiB'

    # (c) Concurrent 256 KiB stdout + 256 KiB stderr completes cleanly deadlock-free
    $rC = Invoke-PipeDrainCase -StdoutBytes (256 * 1024) -StderrBytes (256 * 1024) -MaxStdout $cap512 -MaxStderr $cap512 -MaxAggregate $cap768
    Assert-True $rC.DrainCompleted '256K+256K concurrent drained deadlock-free'
    Assert-False $rC.StdoutExceeded 'stdout within cap'
    Assert-False $rC.StderrExceeded 'stderr within cap'
    Assert-False $rC.AggregateExceeded 'aggregate 512K within 768K cap'
    Assert-Equal (256 * 1024) $rC.StdoutBytes.Length 'Exact 256K stdout preserved'
    Assert-Equal (256 * 1024) $rC.StderrBytes.Length 'Exact 256K stderr preserved'

    # (d) Aggregate > 768 KiB (450K stdout + 450K stderr, each <= 512K) fails closed
    $rD = Invoke-PipeDrainCase -StdoutBytes (450 * 1024) -StderrBytes (450 * 1024) -MaxStdout $cap512 -MaxStderr $cap512 -MaxAggregate $cap768
    Assert-True $rD.DrainCompleted '450K+450K drained deadlock-free'
    Assert-False $rD.StdoutExceeded 'Individual stdout <= 512K'
    Assert-False $rD.StderrExceeded 'Individual stderr <= 512K'
    Assert-True $rD.AggregateExceeded 'Aggregate 900K > 768K flagged AggregateExceeded'

    # (e) Unconditional ProcessStartInfo.ArgumentList enforcement check (zero psi.Arguments fallback)
    $hasArgList = ($null -ne [System.Diagnostics.ProcessStartInfo].GetProperty('ArgumentList'))
    if ($hasArgList) {
        # PS 7 / .NET 10: verify ArgumentList path executes cleanly with benign built-in cmd /c echo
        $rE = [WinForge.UIAcceptance.BoundedProcessRunner]::RunProcessBounded(
            (Join-Path $env:SystemRoot 'System32\cmd.exe'),
            [string[]]@('/c', 'echo', 'ARGLIST_OK'),
            (Join-Path $env:SystemRoot 'System32'),
            $null, 5000, $cap512, $cap512, $cap768)
        Assert-Equal 0 $rE.ExitCode 'ArgumentList execution succeeded on .NET 10'
        Assert-Contains $rE.StdoutText 'ARGLIST_OK' 'Stdout captured'
    }
    else {
        # PS 5.1 / .NET 4.8: MUST fail closed with PlatformNotSupportedException!
        $threwPns = $false
        try {
            [void][WinForge.UIAcceptance.BoundedProcessRunner]::RunProcessBounded(
                (Join-Path $env:SystemRoot 'System32\cmd.exe'),
                [string[]]@('/c', 'echo', 'SHOULD_NOT_RUN'),
                (Join-Path $env:SystemRoot 'System32'),
                $null, 5000, $cap512, $cap512, $cap768)
        }
        catch [System.PlatformNotSupportedException] {
            $threwPns = $true
        }
        catch {
            if ($null -ne $_.Exception.InnerException -and $_.Exception.InnerException -is [System.PlatformNotSupportedException]) {
                $threwPns = $true
            }
        }
        Assert-True $threwPns 'RunProcessBounded MUST unconditionally throw PlatformNotSupportedException on .NET 4.8'
    }
}

Invoke-TestCase -Id 'NC-11' -Name 'NC-11 (SA05): ZIP 1-byte tamper with identical entry count & length -> ZIP_ENTRY_HASH_MISMATCH; .zip.sha256 mismatch detected' -Category 'NegativeControl' -Body {
    $ws = New-SyntheticBuildWorkspace -Tag 'nc11'
    $tr = New-BaseMockTransport
    $res = Invoke-InternalCampaign -Params @{
        Modules = @('Apps'); BuildOutputRoot = $ws.BuildDir; BuildReceiptPath = $ws.ReceiptPath
        ExpectedCommit = $script:ValidCommitSha; ExpectedWinAppSha256 = $script:ValidWinAppSha
        OutputRoot = $ws.OutputDir; RepoRootOverride = $ws.RepoDir; Transport = $tr; CreateZip = $true
        TestScenarioRunner = { param($s) $s.Scenarios.Add((New-UIScenarioResult -ScenarioId 'NC11' -Module 'Apps' -State 'PASS')) }
    }
    Assert-Equal 0 $res.ExitCode 'Clean ZIP run exits 0'

    $manifest = ConvertFrom-Json ([System.IO.File]::ReadAllText($res.Evidence.ManifestPath))
    $manifestFi = New-Object System.IO.FileInfo($res.Evidence.ManifestPath)
    $manifestHash = & $mod { param($p) Get-FileSha256Hex -Path $p } $res.Evidence.ManifestPath
    $expectedEntries = New-Object 'System.Collections.Generic.List[object]'
    $expectedEntries.Add([PSCustomObject]@{ relativePath = 'run-manifest.json'; byteLength = [long]$manifestFi.Length; sha256 = $manifestHash })
    foreach ($f in @($manifest.files)) { $expectedEntries.Add($f) }

    # Create a tampered ZIP copy with EXACT same entry count and EXACT same uncompressed byte length, flipping 1 byte in campaign-summary.json
    $tamperedZip = Join-Path $ws.OutputDir 'tampered.zip'
    [System.IO.File]::Copy($res.Evidence.ZipPath, $tamperedZip, $true)
    $za = [System.IO.Compression.ZipFile]::Open($tamperedZip, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $entry = $za.GetEntry('campaign-summary.json')
        $ms = New-Object System.IO.MemoryStream
        $es = $entry.Open()
        $es.CopyTo($ms)
        $es.Dispose()
        $bytes = $ms.ToArray()
        $ms.Dispose()
        # Flip 1 byte in place (identical byte length!)
        $bytes[0] = [byte]($bytes[0] -bxor 0x01)
        $entry.Delete()
        $newEntry = $za.CreateEntry('campaign-summary.json', [System.IO.Compression.CompressionLevel]::Optimal)
        $ns = $newEntry.Open()
        $ns.Write($bytes, 0, $bytes.Length)
        $ns.Dispose()
    }
    finally {
        $za.Dispose()
    }

    $vTamper = & $mod { param($z, $e) Test-VerifiedEvidenceZip -ZipPath $z -ExpectedShareableFiles $e } $tamperedZip @($expectedEntries.ToArray())
    Assert-False $vTamper.IsValid '1-byte flipped ZIP entry MUST be rejected'
    Assert-Equal 'ZIP_ENTRY_HASH_MISMATCH' $vTamper.ReasonCode 'Reason ZIP_ENTRY_HASH_MISMATCH'

    # Also verify .zip.sha256 mismatch detection
    $badShaFile = Join-Path $ws.OutputDir 'bad.zip.sha256'
    [System.IO.File]::WriteAllText($badShaFile, '0000000000000000000000000000000000000000000000000000000000000000  archive.zip')
    $vSha = & $mod { param($z, $e, $s) Test-VerifiedEvidenceZip -ZipPath $z -ExpectedShareableFiles $e -ZipSha256Path $s } $res.Evidence.ZipPath @($expectedEntries.ToArray()) $badShaFile
    Assert-False $vSha.IsValid 'Bad .zip.sha256 MUST be rejected'
    Assert-Equal 'ZIP_SHA256_MISMATCH' $vSha.ReasonCode 'Reason ZIP_SHA256_MISMATCH'

    # Duplicate case-insensitive ZIP entry rejected
    $dupZip = Join-Path $ws.OutputDir 'dup-entry.zip'
    [System.IO.File]::Copy($res.Evidence.ZipPath, $dupZip, $true)
    $zaDup = [System.IO.Compression.ZipFile]::Open($dupZip, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $e2 = $zaDup.CreateEntry('CAMPAIGN-SUMMARY.JSON', [System.IO.Compression.CompressionLevel]::Optimal)
        $s2 = $e2.Open(); $b2 = [System.Text.Encoding]::UTF8.GetBytes('{}'); $s2.Write($b2, 0, $b2.Length); $s2.Dispose()
    }
    finally { $zaDup.Dispose() }
    $vDup = & $mod { param($z, $e) Test-VerifiedEvidenceZip -ZipPath $z -ExpectedShareableFiles $e } $dupZip @($expectedEntries.ToArray())
    Assert-False $vDup.IsValid 'Duplicate case-insensitive ZIP entry MUST be rejected'
    Assert-Equal 'ZIP_DUPLICATE_ENTRY' $vDup.ReasonCode 'Reason ZIP_DUPLICATE_ENTRY'

    # Unix symlink ExternalAttributes (0xA1FF0000) rejected
    $symZip = Join-Path $ws.OutputDir 'symlink-attr.zip'
    [System.IO.File]::Copy($res.Evidence.ZipPath, $symZip, $true)
    $zaSym = [System.IO.Compression.ZipFile]::Open($symZip, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $se = $zaSym.GetEntry('human-review-checklist.md')
        # Set Unix symlink mode bit (0xA1FF << 16) via signed Int32 ExternalAttributes
        $se.ExternalAttributes = [int]0xA1FF0000
    }
    finally { $zaSym.Dispose() }
    $vSym = & $mod { param($z, $e) Test-VerifiedEvidenceZip -ZipPath $z -ExpectedShareableFiles $e } $symZip @($expectedEntries.ToArray())
    Assert-False $vSym.IsValid 'Unix symlink ZIP entry attribute MUST be rejected'
    Assert-Equal 'ZIP_UNSAFE_ENTRY_ATTRIBUTES' $vSym.ReasonCode 'Reason ZIP_UNSAFE_ENTRY_ATTRIBUTES'
}

Invoke-TestCase -Id 'NC-12' -Name 'NC-12 (SA08): Live tripwires==0, AST hygiene on all 4 files, child host rejects prohibited CLI flags with 0 dirs created' -Category 'NegativeControl' -Body {
    # 1. Verify live tripwire counters are strictly 0 and mock calls > 0
    $tripwires = & $mod {
        [PSCustomObject]@{
            LiveTransport = $script:LiveTransportConstructedCount
            LiveWinApp    = $script:LiveWinAppProcessStartCount
            LiveWinForge  = $script:LiveWinForgeProcessStartCount
        }
    }
    Assert-Equal 0 $tripwires.LiveTransport 'LiveTransportConstructedCount must be 0'
    Assert-Equal 0 $tripwires.LiveWinApp 'LiveWinAppProcessStartCount must be 0'
    Assert-Equal 0 $tripwires.LiveWinForge 'LiveWinForgeProcessStartCount must be 0'
    Assert-True ($script:HarnessMetrics.TotalMockTransportCalls -gt 0) 'TotalMockTransportCalls must be > 0'

    # 2. AST hygiene across all 4 files
    $allFiles = @($commonModulePath, $receiptScriptPath, $entryScriptPath, $selfTestScriptPath)
    $bannedCommands = @('Invoke-Expression', 'iex', 'Get-FileHash', 'Compress-Archive', 'Start-Sleep')
    foreach ($file in $allFiles) {
        $tokens = $null; $parseErrors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$parseErrors)
        Assert-Equal 0 @($parseErrors).Count "Zero AST parse errors in $([System.IO.Path]::GetFileName($file))"
        $cmds = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true))
        foreach ($c in $cmds) {
            $cName = $c.GetCommandName()
            if ($null -ne $cName -and ($bannedCommands -contains $cName)) {
                throw "Prohibited command '$cName' found in AST of $file"
            }
        }
    }

    # 3. Prohibited parameters absent from public CLI AST (Invoke-UIAcceptance.ps1 & New-UIBuildReceipt.ps1)
    $prohibitedParams = @('Mock', 'UseMock', 'Transport', 'SkipSafety', 'SkipPreflight', 'IgnoreIdentity', 'IgnoreElevation', 'Force', 'AllowMutating', 'Selector', 'AutomationId', 'Command', 'FixturePath', 'InstallerPath', 'FormalG6Eligible', 'CommandRunner')
    foreach ($pubFile in @($entryScriptPath, $receiptScriptPath)) {
        $t = $null; $e = $null
        $pubAst = [System.Management.Automation.Language.Parser]::ParseFile($pubFile, [ref]$t, [ref]$e)
        $paramAsts = @($pubAst.ParamBlock.Parameters)
        foreach ($p in $paramAsts) {
            $pName = $p.Name.VariablePath.UserPath
            Assert-False ($prohibitedParams -contains $pName) "Prohibited parameter -$pName found in $pubFile"
            foreach ($attr in $p.Attributes) {
                $txt = $attr.Extent.Text
                Assert-False ($txt -match 'ValueFromRemainingArguments') "ValueFromRemainingArguments prohibited in $pubFile"
            }
        }
    }

    # 4. Exact 12 parameters on Invoke-UIAcceptance.ps1
    $tE = $null; $eE = $null
    $entryAst = [System.Management.Automation.Language.Parser]::ParseFile($entryScriptPath, [ref]$tE, [ref]$eE)
    Assert-Equal 12 @($entryAst.ParamBlock.Parameters).Count 'Invoke-UIAcceptance.ps1 must have exactly 12 parameters'

    # 5. Child host CLI rejection of -Mock, -SkipSafety, -Force, -Transport, -AllowMutating with 0 output dir created
    $hostExe = (Get-Process -Id $PID).Path
    foreach ($badFlag in @('-Mock', '-SkipSafety', '-Force', '-Transport', '-AllowMutating')) {
        $probeOut = Join-Path $script:TempWorkRoot ("cli-reject-" + $badFlag.TrimStart('-'))
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $hostExe
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$entryScriptPath`" -OutputRoot `"$probeOut`" $badFlag"
        $p = [System.Diagnostics.Process]::Start($psi)
        [void][WinForge.UIAcceptance.BoundedProcessRunner]::DrainStreamsBounded($p.StandardOutput.BaseStream, $p.StandardError.BaseStream, 65536, 65536, 131072, 15000)
        $null = $p.WaitForExit(5000)
        $exitVal = $p.ExitCode
        $p.Dispose()
        Assert-True ($exitVal -ne 0) "Child host MUST reject $badFlag with nonzero exit"
        Assert-False ([System.IO.Directory]::Exists($probeOut)) "Zero output directory created on rejected flag $badFlag"
    }
}

}
finally {
    if ([System.IO.Directory]::Exists($script:TempWorkRoot)) {
        try { [System.IO.Directory]::Delete($script:TempWorkRoot, $true) } catch { }
    }
}

# ============================================================================
# SUMMARY REPORT: 29-CASE MATRIX + 12 NEGATIVE CONTROLS + TRIPWIRES
# ============================================================================
$allExecuted = @($script:TestResults.ToArray()) + @($script:NcResults.ToArray()) + @($script:PrimitiveResults.ToArray())
$passedAll = @($allExecuted | Where-Object { $_.Status -eq 'PASS' }).Count
$failedAll = @($allExecuted | Where-Object { $_.Status -eq 'FAIL' }).Count
$matrixPassed = @($script:TestResults.ToArray() | Where-Object { $_.Status -eq 'PASS' }).Count
$matrixFailed = @($script:TestResults.ToArray() | Where-Object { $_.Status -eq 'FAIL' }).Count
$ncPassed = @($script:NcResults.ToArray() | Where-Object { $_.Status -eq 'PASS' }).Count
$ncFailed = @($script:NcResults.ToArray() | Where-Object { $_.Status -eq 'FAIL' }).Count

$finalTripwires = & $mod {
    [PSCustomObject]@{
        LiveTransport = $script:LiveTransportConstructedCount
        LiveWinApp    = $script:LiveWinAppProcessStartCount
        LiveWinForge  = $script:LiveWinForgeProcessStartCount
    }
}

Write-Host ''
Write-Host '=========================================================================='
Write-Host ("RUNTIME CLASSIFICATION : {0}" -f $runtimeBanner)
Write-Host ("MATRIX (29 TOTAL)      : Implemented/Executed=22 | Passed={0} | Failed={1} | Deferred=7 (4 Slice B, 3 Slice E)" -f $matrixPassed, $matrixFailed)
Write-Host ("SA01-SA09 NEG CONTROLS : Implemented/Executed=12 | Passed={0} | Failed={1}" -f $ncPassed, $ncFailed)
Write-Host ("ENGINE PRIMITIVES (B/E): Implemented/Executed={0} | Passed={1} | Failed={2}" -f $script:PrimitiveResults.Count, @($script:PrimitiveResults.ToArray() | Where-Object { $_.Status -eq 'PASS' }).Count, @($script:PrimitiveResults.ToArray() | Where-Object { $_.Status -eq 'FAIL' }).Count)
Write-Host ("TOTAL EXECUTED         : {0} | Passed={1} | Failed={2}" -f $allExecuted.Count, $passedAll, $failedAll)
Write-Host ("TRIPWIRE ATTESTATION   : LiveTransport={0} | LiveWinApp={1} | LiveWinForge={2} | MockCalls={3}" -f $finalTripwires.LiveTransport, $finalTripwires.LiveWinApp, $finalTripwires.LiveWinForge, $script:HarnessMetrics.TotalMockTransportCalls)
Write-Host '=========================================================================='
Write-Host ''
Write-Host '29-Case Matrix Mapping (Slice A = 22 Executed | Slice B = 4 Deferred | Slice E = 3 Deferred):'
$deferredMap = @{
    1  = 'DEFERRED_SLICE_B (Apps adapter; engine primitive PRIM-B1 verified)'
    5  = 'DEFERRED_SLICE_B (Apps adapter; engine primitive PRIM-B1 verified)'
    6  = 'DEFERRED_SLICE_B (Apps adapter; engine primitive PRIM-B1 verified)'
    11 = 'DEFERRED_SLICE_B (Apps adapter; engine primitive PRIM-B1 verified)'
    22 = 'DEFERRED_SLICE_E (Logs adapter; engine primitive NC-03 verified)'
    25 = 'DEFERRED_SLICE_E (Multi-module adapters; engine primitive PRIM-E1 verified)'
    26 = 'DEFERRED_SLICE_E (Multi-module adapters; engine primitive PRIM-E1 verified)'
}
$matrixLookup = @{}
foreach ($r in $script:TestResults) { $matrixLookup[$r.Id] = $r.Status }
for ($n = 1; $n -le 29; $n++) {
    if ($deferredMap.ContainsKey($n)) {
        Write-Host ("  #{0,-2} : {1}" -f $n, $deferredMap[$n])
    }
    else {
        $key = 'M-{0:D2}' -f $n
        $st = if ($matrixLookup.ContainsKey($key)) { $matrixLookup[$key] } else { 'MISSING' }
        Write-Host ("  #{0,-2} : {1} (Slice A)" -f $n, $st)
    }
}

Write-Host ''
Write-Host 'SA01-SA09 Mandatory Negative Controls Checklist (12/12):'
foreach ($nc in $script:NcResults) {
    Write-Host ("  {0,-6} : [{1}] {2}" -f $nc.Id, $nc.Status, $nc.Name)
}

if ($failedAll -gt 0 -or $allExecuted.Count -eq 0 -or $matrixPassed -ne 22 -or $ncPassed -ne 12 -or
    $finalTripwires.LiveTransport -ne 0 -or $finalTripwires.LiveWinApp -ne 0 -or $finalTripwires.LiveWinForge -ne 0 -or
    $script:HarnessMetrics.TotalMockTransportCalls -le 0) {
    Write-Host ''
    Write-Host 'SELF-TEST VERDICT: FAILED (FAIL-CLOSED EXIT 1)'
    exit 1
}

Write-Host ''
Write-Host ("SELF-TEST VERDICT: PASSED ({0})" -f $runtimeBanner)
exit 0
