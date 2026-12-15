#Requires -Version 5.1
<#
.SYNOPSIS
    WinForge v2 G6 Permanent UI Acceptance Harness — Apps Module Adapter (Slice B).

.DESCRIPTION
    Implements read-only, non-destructive UI acceptance scenarios APP-01 through APP-08
    for WinForge AppsView (Local Inventory, optional synthetic Offline Inventory import,
    Offline Package Builder, deployment-disabled gate checks, DPI-verified geometry/scroll/
    resize contracts, and clean return to Local Inventory).

    Zero top-level side effects: defines static allowlist constants and adapter functions
    only. Loaded exclusively by UIAcceptance.Common.psm1 via static SA08 allowlist.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ============================================================================
# Static Read-Only Apps Module Control Allowlist (SA03 / SA08)
# NEVER includes Apps_ImportButton (handled inline by Invoke-UISafeModalImport)
# and NEVER includes any mutating, network, browse, export, dry-run, execute,
# verify, sign, build, analyze, or check-updates control.
# ============================================================================
$script:AppsModuleAllowlist = @(
    'Apps_RefreshButton',
    'Apps_SearchBox',
    'Apps_LocalInventory_ScrollViewer',
    'Apps_LocalDetailsExpander',
    'Apps_WinGetCatalogExpander',
    'Apps_PackageBuilderButton',
    'Apps_LocalInventoryButton',
    'Apps_PackageBuilder_ScrollViewer',
    'Apps_PackageVerificationExpander',
    'Apps_ImportedInventoryButton',
    'Apps_CloseImportedButton',
    'Apps_ImportedInventory_ScrollViewer',
    'Apps_ImportedDetailsExpander'
)

$script:AppsScenarioOrder = @(
    'APP-01',
    'APP-02',
    'APP-03',
    'APP-04',
    'APP-05',
    'APP-06',
    'APP-07',
    'APP-08'
)

$script:AppsExpectedDeploymentGateNotice = 'Deployment execution is DISABLED (fail-closed). Dry-run preflight & recipe inspection only; no installer can be launched.'

# ============================================================================
# Internal Adapter Helpers
# ============================================================================
function Add-AppsRemainingNotRunAfterAbort {
    param([Parameter(Mandatory)][object]$Session)

    if (-not [bool]$Session.GlobalSafetyAbort) {
        return
    }

    $recorded = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($sc in @($Session.Scenarios.ToArray())) {
        [void]$recorded.Add([string]$sc.ScenarioId)
    }

    $includeFixture = [bool](Get-SafeProp $Session.Config 'IncludeSyntheticImportFixture' $false)
    foreach ($scId in $script:AppsScenarioOrder) {
        if ($recorded.Contains($scId)) {
            continue
        }
        if ($scId -ceq 'APP-06' -and (-not $includeFixture)) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-06' `
                -Module 'Apps' `
                -State 'NOT_RUN' `
                -Scope 'OptionalOmitted' `
                -Required:$false `
                -ReasonCode 'OPTIONAL_FIXTURE_OMITTED' `
                -Diagnostic 'IncludeSyntheticImportFixture not requested; zero fixture files created.'))
        }
        else {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId $scId `
                -Module 'Apps' `
                -State 'NOT_RUN' `
                -Scope 'Required' `
                -Required:$true `
                -ReasonCode 'SKIPPED_AFTER_GLOBAL_SAFETY_ABORT' `
                -Diagnostic 'Skipped immediately after GLOBAL_SAFETY_ABORT; zero subsequent UI actions performed.'))
        }
    }
}

function Get-AppsElementRect {
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][string]$AutomationId,
        [Parameter(Mandatory)][string]$ExpectedControlType
    )

    $st = Assert-UIElementState `
        -Session $Session `
        -AutomationId $AutomationId `
        -ExpectedControlType $ExpectedControlType `
        -PropertyName 'BoundingRectangle'

    if (-not $st.Success) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = $st.Status
            ExitCode   = $st.ExitCode
            ReasonCode = $st.ReasonCode
            Message    = $st.Message
            Rect       = $null
        }
    }

    $el = $st.Element
    $x = [int](Get-SafeProp $el 'x' 0)
    $y = [int](Get-SafeProp $el 'y' 0)
    $w = [int](Get-SafeProp $el 'width' 0)
    $h = [int](Get-SafeProp $el 'height' 0)
    $isOff = [bool](Get-SafeProp $el 'isOffscreen' $false)

    if ($w -le 0 -or $h -le 0) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'INVALID_BOUNDS'
            Message    = "Control '$AutomationId' reported zero or negative bounds (${w}x${h})."
            Rect       = $null
        }
    }

    return [PSCustomObject]@{
        Success    = $true
        Status     = 'PASS'
        ExitCode   = 0
        ReasonCode = 'OK'
        Message    = 'OK'
        Rect       = [PSCustomObject]@{
            Left        = $x
            Top         = $y
            Right       = ($x + $w)
            Bottom      = ($y + $h)
            Width       = $w
            Height      = $h
            IsOffscreen = $isOff
        }
    }
}

function Test-AppsRectsNonOverlappingVertical {
    param(
        [Parameter(Mandatory)][object]$UpperRect,
        [Parameter(Mandatory)][object]$LowerRect,
        [int]$TolerancePx = 2
    )

    $upperBottom = [int](Get-SafeProp $UpperRect 'Bottom' 0)
    $lowerTop = [int](Get-SafeProp $LowerRect 'Top' 0)
    return ($upperBottom -le ($lowerTop + $TolerancePx))
}

function New-AppsSyntheticInventoryFixture {
    param([Parameter(Mandatory)][object]$Session)

    $outRootCheck = Test-SafeCanonicalPath -Path ([string]$Session.Config.OutputRoot) -ExpectDirectory
    if (-not $outRootCheck.IsSafe) {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_OUTPUT_ROOT_UNSAFE'
            Message       = "OutputRoot failed canonical safety check ($($outRootCheck.ReasonCode))."
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    $runDirCheck = Test-SafeCanonicalPath -Path ([string]$Session.RunDirectory) -ExpectDirectory
    if (-not $runDirCheck.IsSafe) {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_RUN_DIR_UNSAFE'
            Message       = "RunDirectory failed canonical safety check ($($runDirCheck.ReasonCode))."
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    $fixturesDir = Join-Path $runDirCheck.CanonicalPath 'fixtures'
    if (-not [System.IO.Directory]::Exists($fixturesDir)) {
        [void][System.IO.Directory]::CreateDirectory($fixturesDir)
    }

    $fixturesDirCheck = Test-SafeCanonicalPath -Path $fixturesDir -RequireExisting -ExpectDirectory
    if (-not $fixturesDirCheck.IsSafe -or -not (Test-PathIsUnderRoot -CandidatePath $fixturesDirCheck.CanonicalPath -RootPath $runDirCheck.CanonicalPath)) {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_DIR_UNSAFE'
            Message       = 'Synthetic fixtures directory failed canonical containment check.'
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    $fixturePath = Join-Path $fixturesDirCheck.CanonicalPath 'synthetic-inventory.json'

    $docObj = [ordered]@{
        schemaVersion = 1
        exportedAtUtc = '2026-01-01T00:00:00Z'
        producer      = [ordered]@{
            name          = 'WinForge'
            schemaVersion = 1
        }
        target        = [ordered]@{
            osFamily     = 'Windows'
            osVersion    = '10.0.19045.0'
            architecture = 'x64'
        }
        applications  = @(
            [ordered]@{
                registrationIdentity = [ordered]@{
                    source = 'SyntheticFixture'
                    id     = 'synthetic-app-001'
                }
                displayName          = 'WinForge Synthetic Test App'
                displayVersion       = '1.0.0'
                publisher            = 'WinForge Synthetic Publisher'
                scope                = 'Machine'
                registrationSource   = 'SyntheticFixture'
                registryView         = $null
                verifiedPackageId    = $null
                packageSource        = $null
                identityStatus       = 'Unavailable'
                updateStatus         = 'Unavailable'
                availableVersion     = $null
            }
        )
    }

    $jsonText = (ConvertTo-Json -InputObject $docObj -Depth 8) + "`n"
    $leakBeforeWrite = Test-EvidenceTextForLeaks -Text $jsonText
    if (-not $leakBeforeWrite.IsClean) {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_LEAK_DETECTED'
            Message       = 'Generated synthetic fixture failed leak cleanliness scan.'
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    $writeHook = Get-SafeProp $Session.Transport 'WriteBytesHook' $null
    Write-Utf8NoBomAtomic -Path $fixturePath -Content $jsonText -WriteBytesHook $writeHook

    $fileCheck = Test-SafeCanonicalPath -Path $fixturePath -RequireExisting -ExpectFile
    if (-not $fileCheck.IsSafe -or -not (Test-PathIsUnderRoot -CandidatePath $fileCheck.CanonicalPath -RootPath $fixturesDirCheck.CanonicalPath)) {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_PATH_UNSAFE'
            Message       = "Synthetic fixture path failed canonical safety check ($($fileCheck.ReasonCode))."
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    $meta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($fileCheck.CanonicalPath)
    if (-not $meta.Exists -or $meta.IsReparsePoint -or $meta.DeletePending -or $meta.IsDirectory -or
        $meta.EndOfFile -le 0 -or $meta.EndOfFile -gt 65536 -or $meta.NumberOfLinks -ne 1) {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_METADATA_UNSAFE'
            Message       = "Synthetic fixture failed metadata verification (size=$($meta.EndOfFile), links=$($meta.NumberOfLinks))."
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    # Parse back and verify OfflineInventoryService v1 schema contract
    try {
        $rawBack = [System.IO.File]::ReadAllText($fileCheck.CanonicalPath, (New-Object System.Text.UTF8Encoding($false)))
        $parsed = ConvertFrom-Json -InputObject $rawBack -ErrorAction Stop
        $appsArr = @($parsed.applications)
        $schemaOk = ([int]$parsed.schemaVersion -eq 1) -and
                    ([string]$parsed.producer.name -ceq 'WinForge') -and
                    ([int]$parsed.producer.schemaVersion -eq 1) -and
                    ([string]$parsed.target.osFamily -ceq 'Windows') -and
                    ([string]$parsed.target.architecture -in @('x64', 'x86', 'arm64')) -and
                    ($appsArr.Count -eq 1) -and
                    ([string]$appsArr[0].registrationIdentity.source -ceq 'SyntheticFixture') -and
                    ([string]$appsArr[0].registrationIdentity.id -ceq 'synthetic-app-001') -and
                    ([string]$appsArr[0].displayName -ceq 'WinForge Synthetic Test App') -and
                    ([string]$appsArr[0].scope -ceq 'Machine') -and
                    ([string]$appsArr[0].identityStatus -ceq 'Unavailable') -and
                    ([string]$appsArr[0].updateStatus -ceq 'Unavailable')
        if (-not $schemaOk) {
            return [PSCustomObject]@{
                Success       = $false
                ReasonCode    = 'FIXTURE_SCHEMA_INVALID'
                Message       = 'Synthetic fixture failed v1 schema self-validation.'
                CanonicalPath = $null
                RelativePath  = $null
                FixtureSha256 = $null
            }
        }
    }
    catch {
        return [PSCustomObject]@{
            Success       = $false
            ReasonCode    = 'FIXTURE_PARSE_FAILED'
            Message       = 'Synthetic fixture could not be parsed after write.'
            CanonicalPath = $null
            RelativePath  = $null
            FixtureSha256 = $null
        }
    }

    $sha = Get-FileSha256Hex -Path $fileCheck.CanonicalPath
    return [PSCustomObject]@{
        Success       = $true
        ReasonCode    = 'OK'
        Message       = 'Synthetic v1 inventory fixture generated and validated.'
        CanonicalPath = $fileCheck.CanonicalPath
        RelativePath  = 'fixtures/synthetic-inventory.json'
        FixtureSha256 = $sha
    }
}

# ============================================================================
# Scenario Implementations (APP-01 .. APP-08)
# ============================================================================
function Invoke-AppsScenario01 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        # Pre-check main-window identity & startup quiescence
        $idCheck = Test-ProcessIdentityAnchor -Session $Session
        if (-not $idCheck.IsValid) {
            $Session.GlobalSafetyAbort = $true
            $Session.SafetyEvents.Add([ordered]@{
                stage      = 'AppsPreCheckIdentity'
                reasonCode = $idCheck.ReasonCode
                message    = (Format-BoundedSanitizedMessage -Text $idCheck.Message)
            })
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode $idCheck.ReasonCode -Diagnostic $idCheck.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $modalCheck = Test-ModalWindowState -Session $Session -ExpectedState 'None'
        if (-not $modalCheck.IsSafe) {
            $Session.GlobalSafetyAbort = $true
            $Session.SafetyEvents.Add([ordered]@{
                stage      = 'AppsPreCheckModal'
                reasonCode = $modalCheck.ReasonCode
                message    = (Format-BoundedSanitizedMessage -Text $modalCheck.Message)
            })
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode $modalCheck.ReasonCode -Diagnostic $modalCheck.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $childCheck = Test-UnexpectedChildProcesses -Session $Session
        if (-not $childCheck.IsClean) {
            $Session.GlobalSafetyAbort = $true
            $Session.SafetyEvents.Add([ordered]@{
                stage      = 'AppsPreCheckChild'
                reasonCode = $childCheck.ReasonCode
                message    = (Format-BoundedSanitizedMessage -Text $childCheck.Message)
            })
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode $childCheck.ReasonCode -Diagnostic $childCheck.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $nav = Invoke-UINavigation -Session $Session -TargetRoute 'Nav_Apps' -QuiescencePollAttempts 10
        if (-not $nav.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $nav.Status -ReasonCode $nav.ReasonCode -Diagnostic $nav.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $hdr = Assert-UIElementState -Session $Session -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'Apps'
        if (-not $hdr.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $hdr.Status -ReasonCode $hdr.ReasonCode -Diagnostic $hdr.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $badge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'LOCAL INVENTORY'
        if (-not $badge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $badge.Status -ReasonCode $badge.ReasonCode -Diagnostic $badge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $localBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_LocalInventoryButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$false
        if (-not $localBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $localBtn.Status -ReasonCode $localBtn.ReasonCode -Diagnostic $localBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $pbBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageBuilderButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$true
        if (-not $pbBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $pbBtn.Status -ReasonCode $pbBtn.ReasonCode -Diagnostic $pbBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $snap = Get-Win32WindowGeometrySnapshot -Session $Session
        $trust = Test-GeometryDpiTrust -Snapshot $snap
        if ($trust.DpiTrust -ne 'VERIFIED') {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'FAIL' -ReasonCode 'DPI_CONTEXT_UNCERTAIN' -Diagnostic $trust.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $tolPx = Get-DpiTolerancePx -Scale $trust.Scale

        $svRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalInventory_ScrollViewer' -ExpectedControlType 'Pane'
        if (-not $svRes.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $svRes.Status -ReasonCode $svRes.ReasonCode -Diagnostic $svRes.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $viewport = Get-EffectiveClipViewport -ViewportRect $svRes.Rect -ClientRect $snap.ClientRectScreen
        if (-not $viewport.IsValid) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'FAIL' -ReasonCode 'INVALID_BOUNDS' -Diagnostic 'Apps_LocalInventory_ScrollViewer effective viewport is invalid or outside client area.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $gridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        if (-not $gridRes.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State $gridRes.Status -ReasonCode $gridRes.ReasonCode -Diagnostic $gridRes.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $gridWithin = Test-RectWithinViewport -ElementRect $gridRes.Rect -ViewportRect $viewport -TolerancePx $tolPx
        if ($gridRes.Rect.IsOffscreen -or -not $gridWithin.WithinViewport) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-01' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_CLIPPED_OR_OFFSCREEN' -Diagnostic 'Apps_LocalDataGrid is offscreen or outside effective viewport.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $geom = [ordered]@{
            scenarioId     = 'APP-01'
            dpiTrust       = $trust.DpiTrust
            scale          = $trust.Scale
            viewport       = $viewport
            localDataGrid  = $gridRes.Rect
            rowsInspected  = 0
        }
        $Session.GeometryRecords.Add($geom)

        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'APP-01' `
            -Module 'Apps' `
            -State 'PASS' `
            -ReasonCode 'OK' `
            -Diagnostic 'Navigated to Apps Local Inventory and verified header, mode badge, mode buttons, and viewport-contained DataGrid bounds (zero rows read).' `
            -Geometry $geom `
            -DurationMs $sw.ElapsedMilliseconds))
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario02 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        foreach ($expId in @('Apps_LocalDetailsExpander', 'Apps_WinGetCatalogExpander')) {
            $st = Assert-UIElementState -Session $Session -AutomationId $expId -ExpectedControlType 'Group' -PropertyName 'ExpandCollapseState'
            if (-not $st.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $st.Status -ReasonCode $st.ReasonCode -Diagnostic $st.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
            $expState = [string](Get-SafeProp $st.Properties 'ExpandCollapseState' '')
            if ([string]::IsNullOrWhiteSpace($expState)) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'BLOCKED' -ReasonCode 'MISSING_EXPAND_COLLAPSE_PATTERN' -Diagnostic "Control '$expId' did not expose ExpandCollapseState property." -DurationMs $sw.ElapsedMilliseconds))
                return
            }
            if ($expState -cne 'Collapsed') {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'FAIL' -ReasonCode 'EXPANDER_INITIAL_STATE_UNEXPECTED' -Diagnostic "Expected '$expId' initially Collapsed, found '$expState'." -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        $expLocal = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_LocalDetailsExpander' `
            -ExpectedControlType 'Group' `
            -Action 'expand' `
            -ExpectedPostProperty 'ExpandCollapseState' `
            -ExpectedPostValue 'Expanded'
        if (-not $expLocal.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $expLocal.Status -ReasonCode $expLocal.ReasonCode -Diagnostic $expLocal.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $snap = Get-Win32WindowGeometrySnapshot -Session $Session
        $trust = Test-GeometryDpiTrust -Snapshot $snap
        if ($trust.DpiTrust -ne 'VERIFIED') {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'FAIL' -ReasonCode 'DPI_CONTEXT_UNCERTAIN' -Diagnostic $trust.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $tolPx = Get-DpiTolerancePx -Scale $trust.Scale

        $svRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalInventory_ScrollViewer' -ExpectedControlType 'Pane'
        $gridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        $detRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDetailsExpander' -ExpectedControlType 'Group'
        foreach ($rCheck in @($svRes, $gridRes, $detRes)) {
            if (-not $rCheck.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $rCheck.Status -ReasonCode $rCheck.ReasonCode -Diagnostic $rCheck.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        $viewport = Get-EffectiveClipViewport -ViewportRect $svRes.Rect -ClientRect $snap.ClientRectScreen
        if (-not $viewport.IsValid) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'FAIL' -ReasonCode 'INVALID_BOUNDS' -Diagnostic 'Effective Local Inventory viewport invalid during expander check.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        if (-not (Test-AppsRectsNonOverlappingVertical -UpperRect $gridRes.Rect -LowerRect $detRes.Rect -TolerancePx $tolPx)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_SIBLING_OVERLAP' -Diagnostic 'Apps_LocalDataGrid overlaps expanded Apps_LocalDetailsExpander.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $detWithin = Test-RectWithinViewport -ElementRect $detRes.Rect -ViewportRect $viewport -TolerancePx $tolPx
        if ($detRes.Rect.IsOffscreen -or -not $detWithin.WithinViewport) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_CLIPPED_OR_OFFSCREEN' -Diagnostic 'Expanded Apps_LocalDetailsExpander is offscreen or clipped outside effective viewport.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Expand WinGet Catalog expander (NEVER invoke Apps_Catalog_CheckUpdatesButton)
        $expWg = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_WinGetCatalogExpander' `
            -ExpectedControlType 'Group' `
            -Action 'expand' `
            -ExpectedPostProperty 'ExpandCollapseState' `
            -ExpectedPostValue 'Expanded'
        if (-not $expWg.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $expWg.Status -ReasonCode $expWg.ReasonCode -Diagnostic $expWg.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $gridRes2 = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        $detRes2 = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDetailsExpander' -ExpectedControlType 'Group'
        $wgRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_WinGetCatalogExpander' -ExpectedControlType 'Group'
        foreach ($rCheck in @($gridRes2, $detRes2, $wgRes)) {
            if (-not $rCheck.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $rCheck.Status -ReasonCode $rCheck.ReasonCode -Diagnostic $rCheck.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        if (-not (Test-AppsRectsNonOverlappingVertical -UpperRect $gridRes2.Rect -LowerRect $wgRes.Rect -TolerancePx $tolPx) -or
            -not (Test-AppsRectsNonOverlappingVertical -UpperRect $detRes2.Rect -LowerRect $wgRes.Rect -TolerancePx $tolPx)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_SIBLING_OVERLAP' -Diagnostic 'Expanded Apps_WinGetCatalogExpander overlaps sibling Local Inventory controls.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Collapse both expanders cleanly back to initial state
        $colWg = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_WinGetCatalogExpander' `
            -ExpectedControlType 'Group' `
            -Action 'collapse' `
            -ExpectedPostProperty 'ExpandCollapseState' `
            -ExpectedPostValue 'Collapsed'
        if (-not $colWg.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $colWg.Status -ReasonCode $colWg.ReasonCode -Diagnostic $colWg.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $colLocal = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_LocalDetailsExpander' `
            -ExpectedControlType 'Group' `
            -Action 'collapse' `
            -ExpectedPostProperty 'ExpandCollapseState' `
            -ExpectedPostValue 'Collapsed'
        if (-not $colLocal.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-02' -Module 'Apps' -State $colLocal.Status -ReasonCode $colLocal.ReasonCode -Diagnostic $colLocal.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'APP-02' `
            -Module 'Apps' `
            -State 'PASS' `
            -ReasonCode 'OK' `
            -Diagnostic 'Verified expand/collapse, viewport containment, and non-overlapping layout for Apps_LocalDetailsExpander and Apps_WinGetCatalogExpander without invoking Check Updates.' `
            -DurationMs $sw.ElapsedMilliseconds))
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario03 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $initCheck = Assert-UIElementState -Session $Session -AutomationId 'Apps_SearchBox' -ExpectedControlType 'Edit' -PropertyName 'Value'
        if (-not $initCheck.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State $initCheck.Status -ReasonCode $initCheck.ReasonCode -Diagnostic $initCheck.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $initVal = [string](Get-SafeProp $initCheck.Properties 'Value' '')
        if (-not [string]::IsNullOrEmpty($initVal)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State 'FAIL' -ReasonCode 'SEARCH_INITIAL_STATE_NON_EMPTY' -Diagnostic 'Apps_SearchBox was not empty at scenario start; failing closed without logging raw value.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $noMatchToken = '__WinForgeNoMatch__'
        $setAct = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_SearchBox' `
            -ExpectedControlType 'Edit' `
            -Action 'set-value' `
            -Value $noMatchToken `
            -ExpectedPostProperty 'Value' `
            -ExpectedPostValue $noMatchToken
        if (-not $setAct.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State $setAct.Status -ReasonCode $setAct.ReasonCode -Diagnostic $setAct.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $verifySet = Assert-UIElementState -Session $Session -AutomationId 'Apps_SearchBox' -ExpectedControlType 'Edit' -PropertyName 'Value' -ExpectedPropertyValue $noMatchToken
        if (-not $verifySet.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State $verifySet.Status -ReasonCode $verifySet.ReasonCode -Diagnostic $verifySet.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Verify filter transition structurally without reading any raw DataGrid rows
        $badge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'LOCAL INVENTORY'
        if (-not $badge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State $badge.Status -ReasonCode $badge.ReasonCode -Diagnostic $badge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $gridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        if (-not $gridRes.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State $gridRes.Status -ReasonCode $gridRes.ReasonCode -Diagnostic $gridRes.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $stillSet = Assert-UIElementState -Session $Session -AutomationId 'Apps_SearchBox' -ExpectedControlType 'Edit' -PropertyName 'Value' -ExpectedPropertyValue $noMatchToken
        if (-not $stillSet.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State $stillSet.Status -ReasonCode $stillSet.ReasonCode -Diagnostic $stillSet.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Restore empty search state and explicitly verify restoration
        $restoreAct = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_SearchBox' `
            -ExpectedControlType 'Edit' `
            -Action 'set-value' `
            -Value '' `
            -ExpectedPostProperty 'Value' `
            -ExpectedPostValue ''
        if (-not $restoreAct.Success) {
            if ($restoreAct.ExitCode -eq 10) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode $restoreAct.ReasonCode -Diagnostic $restoreAct.Message -DurationMs $sw.ElapsedMilliseconds))
            }
            else {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State 'FAIL' -ReasonCode 'SEARCH_RESTORE_FAILED' -Diagnostic ("Failed to restore Apps_SearchBox to empty value: $($restoreAct.ReasonCode).") -DurationMs $sw.ElapsedMilliseconds))
            }
            return
        }

        $verifyEmpty = Assert-UIElementState -Session $Session -AutomationId 'Apps_SearchBox' -ExpectedControlType 'Edit' -PropertyName 'Value' -ExpectedPropertyValue ''
        if (-not $verifyEmpty.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-03' -Module 'Apps' -State 'FAIL' -ReasonCode 'SEARCH_RESTORE_FAILED' -Diagnostic 'Apps_SearchBox did not verify empty after restore.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'APP-03' `
            -Module 'Apps' `
            -State 'PASS' `
            -ReasonCode 'OK' `
            -Diagnostic 'Verified inert no-match search token application, structural view stability, and empty search restoration (known Slice D gap: Apps_LocalNoSearchResultsText lacks AutomationId).' `
            -DurationMs $sw.ElapsedMilliseconds))
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario04 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $badge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'LOCAL INVENTORY'
        if (-not $badge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-04' -Module 'Apps' -State $badge.Status -ReasonCode $badge.ReasonCode -Diagnostic $badge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $preBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$true
        if (-not $preBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-04' -Module 'Apps' -State $preBtn.Status -ReasonCode $preBtn.ReasonCode -Diagnostic $preBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $inv = Invoke-UIAllowedAction -Session $Session -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -Action 'invoke'
        if (-not $inv.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-04' -Module 'Apps' -State $inv.Status -ReasonCode $inv.ReasonCode -Diagnostic $inv.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $isLiveMode = ($Session.ExecutionMode -ceq 'LIVE')
        $maxPolls = 10
        $sawLoading = $false
        $sawCompleted = $false
        $pollSw = [System.Diagnostics.Stopwatch]::StartNew()
        $poll = 0
        while ($true) {
            $poll++
            $pState = Assert-UIElementState -Session $Session -AutomationId 'Apps_RefreshButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled'
            if (-not $pState.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-04' -Module 'Apps' -State $pState.Status -ReasonCode $pState.ReasonCode -Diagnostic $pState.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }

            $isEn = [bool](Get-SafeProp $pState.Element 'isEnabled' $false)
            $propEn = [string](Get-SafeProp $pState.Properties 'IsEnabled' '')
            if ((-not $isEn) -or ($propEn -ceq 'False')) {
                $sawLoading = $true
            }
            elseif ($sawLoading -and $isEn -and ($propEn -ceq 'True')) {
                $sawCompleted = $true
                break
            }

            if ($isLiveMode) {
                if ($pollSw.ElapsedMilliseconds -ge 10000) { break }
                [WinForge.UIAcceptance.NativeWindow]::WaitPollIntervalMs(50)
            }
            else {
                if ($poll -ge $maxPolls) { break }
            }
        }

        if (-not $sawLoading) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-04' `
                -Module 'Apps' `
                -State 'FAIL' `
                -ReasonCode 'REFRESH_TRANSITION_UNOBSERVED' `
                -Diagnostic 'Apps_RefreshButton remained enabled without observed loading transition; enabled state alone is not proof of refresh completion.' `
                -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        if (-not $sawCompleted) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-04' `
                -Module 'Apps' `
                -State 'FAIL' `
                -ReasonCode 'REFRESH_COMPLETION_TIMEOUT' `
                -Diagnostic "Apps_RefreshButton entered loading state but did not return to enabled within $maxPolls bounded poll attempts." `
                -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Post-refresh structural health check without reading any inventory row data
        $gridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        if (-not $gridRes.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-04' -Module 'Apps' -State $gridRes.Status -ReasonCode $gridRes.ReasonCode -Diagnostic $gridRes.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Read-only health check on Apps_ExportButton (NEVER invoke): CanExportInventory is false on HasError || !HasCollected
        $exportHealth = Assert-UIElementState -Session $Session -AutomationId 'Apps_ExportButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$true
        if (-not $exportHealth.Success) {
            $failCode = if ($exportHealth.ReasonCode -ceq 'ENABLED_STATE_MISMATCH') { 'REFRESH_ERROR_OR_UNCOLLECTED_STATE' } else { $exportHealth.ReasonCode }
            $failMsg = if ($failCode -ceq 'REFRESH_ERROR_OR_UNCOLLECTED_STATE') {
                'Apps_ExportButton is disabled after refresh, indicating an inventory error or uncollected state.'
            }
            else {
                $exportHealth.Message
            }
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-04' -Module 'Apps' -State 'FAIL' -ReasonCode $failCode -Diagnostic $failMsg -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'APP-04' `
            -Module 'Apps' `
            -State 'PASS' `
            -ReasonCode 'OK' `
            -Diagnostic 'Observed Apps_RefreshButton loading-to-enabled transition and verified post-refresh structural health via Apps_LocalDataGrid bounds and read-only Apps_ExportButton enabled state.' `
            -DurationMs $sw.ElapsedMilliseconds))
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario05 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $snap = Get-Win32WindowGeometrySnapshot -Session $Session
        $trust = Test-GeometryDpiTrust -Snapshot $snap
        if ($trust.DpiTrust -ne 'VERIFIED') {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-05' -Module 'Apps' -State 'FAIL' -ReasonCode 'DPI_CONTEXT_UNCERTAIN' -Diagnostic $trust.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $tolPx = Get-DpiTolerancePx -Scale $trust.Scale

        $svRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalInventory_ScrollViewer' -ExpectedControlType 'Pane'
        $gridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        $detRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDetailsExpander' -ExpectedControlType 'Group'
        $wgRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_WinGetCatalogExpander' -ExpectedControlType 'Group'
        foreach ($rCheck in @($svRes, $gridRes, $detRes, $wgRes)) {
            if (-not $rCheck.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-05' -Module 'Apps' -State $rCheck.Status -ReasonCode $rCheck.ReasonCode -Diagnostic $rCheck.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        $viewport = Get-EffectiveClipViewport -ViewportRect $svRes.Rect -ClientRect $snap.ClientRectScreen
        if (-not $viewport.IsValid) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-05' -Module 'Apps' -State 'FAIL' -ReasonCode 'INVALID_BOUNDS' -Diagnostic 'Effective clip viewport for Apps_LocalInventory_ScrollViewer is invalid.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        if (-not (Test-AppsRectsNonOverlappingVertical -UpperRect $gridRes.Rect -LowerRect $detRes.Rect -TolerancePx $tolPx) -or
            -not (Test-AppsRectsNonOverlappingVertical -UpperRect $detRes.Rect -LowerRect $wgRes.Rect -TolerancePx $tolPx)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-05' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_SIBLING_OVERLAP' -Diagnostic 'Local Inventory DataGrid or expanders overlap vertically.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $gridWithin = Test-RectWithinViewport -ElementRect $gridRes.Rect -ViewportRect $viewport -TolerancePx $tolPx
        if ($gridRes.Rect.IsOffscreen -or -not $gridWithin.WithinViewport) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-05' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_CLIPPED_OR_OFFSCREEN' -Diagnostic 'Apps_LocalDataGrid is clipped or offscreen relative to effective viewport.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $wgWithin = Test-RectWithinViewport -ElementRect $wgRes.Rect -ViewportRect $viewport -TolerancePx $tolPx
        if ($wgWithin.WithinViewport -and (-not $wgRes.Rect.IsOffscreen)) {
            $geom = [ordered]@{
                scenarioId                    = 'APP-05'
                layoutState                   = 'ALREADY_VISIBLE_VIEWPORT_CONTAINED'
                scrollMovementClaimed         = $false
                nestedScrollForwardingClaimed = $false
                knownGap                      = 'Apps_LocalBottomScrollViewer missing explicit AutomationId (Slice D)'
                viewport                      = $viewport
                localDataGrid                 = $gridRes.Rect
                localDetailsExpander          = $detRes.Rect
                winGetCatalogExpander         = $wgRes.Rect
            }
            $Session.GeometryRecords.Add($geom)
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-05' `
                -Module 'Apps' `
                -State 'PASS' `
                -ReasonCode 'OK' `
                -Diagnostic 'Local Inventory layout verified without overlap or clipping; Apps_WinGetCatalogExpander already visible within viewport (scrollMovementClaimed=false; nestedScrollForwardingClaimed=false).' `
                -Geometry $geom `
                -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $scrollRes = Invoke-UIVerifiedScroll `
            -Session $Session `
            -ScrollViewerId 'Apps_LocalInventory_ScrollViewer' `
            -TargetAutomationId 'Apps_WinGetCatalogExpander' `
            -TargetControlType 'Group' `
            -Direction 'bottom'
        if (-not $scrollRes.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-05' -Module 'Apps' -State $scrollRes.Status -ReasonCode $scrollRes.ReasonCode -Diagnostic $scrollRes.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $geomScroll = [ordered]@{
            scenarioId                    = 'APP-05'
            layoutState                   = 'SCROLL_REACHABILITY_VERIFIED'
            scrollMovementClaimed         = $true
            deltaY                        = $scrollRes.Geometry.deltaY
            nestedScrollForwardingClaimed = $false
            knownGap                      = 'Apps_LocalBottomScrollViewer missing explicit AutomationId (Slice D)'
            viewport                      = $viewport
        }
        $Session.GeometryRecords.Add($geomScroll)

        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'APP-05' `
            -Module 'Apps' `
            -State 'PASS' `
            -ReasonCode 'OK' `
            -Diagnostic "Local Inventory layout verified with proven scroll movement (deltaY=$($scrollRes.Geometry.deltaY) px; nestedScrollForwardingClaimed=false)." `
            -Geometry $geomScroll `
            -DurationMs $sw.ElapsedMilliseconds))
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario06 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        if (-not [bool](Get-SafeProp $Session.Config 'IncludeSyntheticImportFixture' $false)) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-06' `
                -Module 'Apps' `
                -State 'NOT_RUN' `
                -Scope 'OptionalOmitted' `
                -Required:$false `
                -ReasonCode 'OPTIONAL_FIXTURE_OMITTED' `
                -Diagnostic 'IncludeSyntheticImportFixture not requested; zero fixture files created.' `
                -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Gate ModalDialogCliVerified BEFORE creating any fixture file or invoking Apps_ImportButton
        if (-not [bool](Get-SafeProp $Session.Capabilities 'ModalDialogCliVerified' $false)) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-06' `
                -Module 'Apps' `
                -State 'BLOCKED' `
                -Scope 'Required' `
                -Required:$true `
                -ReasonCode 'H03_MODAL_CLI_UNVERIFIED' `
                -Diagnostic 'ModalDialogCliVerified is false; zero fixture files created and Apps_ImportButton was not invoked.' `
                -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $fixture = New-AppsSyntheticInventoryFixture -Session $Session
        if (-not $fixture.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'FAIL' -ReasonCode $fixture.ReasonCode -Diagnostic $fixture.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $imp = Invoke-UISafeModalImport -Session $Session -SyntheticFixturePath $fixture.CanonicalPath
        if ($imp.ExitCode -eq 10) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'GLOBAL_SAFETY_ABORT' -ReasonCode $imp.ReasonCode -Diagnostic $imp.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        if (-not $imp.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $imp.Status -ReasonCode $imp.ReasonCode -Diagnostic $imp.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Verify Imported Offline Inventory mode (bounded poll after dialog close; 0 ms in mock mode)
        $isLiveMode = ($Session.ExecutionMode -ceq 'LIVE')
        $badge = $null
        $maxBadgePolls = 5
        for ($bp = 1; $bp -le $maxBadgePolls; $bp++) {
            $badge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'IMPORTED OFFLINE INVENTORY'
            if ($badge.Success) { break }
            if ($isLiveMode -and $bp -lt $maxBadgePolls) {
                [WinForge.UIAcceptance.NativeWindow]::WaitPollIntervalMs(50)
            }
        }
        if (-not $badge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $badge.Status -ReasonCode $badge.ReasonCode -Diagnostic $badge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $impBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_ImportedInventoryButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$false
        if (-not $impBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $impBtn.Status -ReasonCode $impBtn.ReasonCode -Diagnostic $impBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $closeBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_CloseImportedButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$true
        if (-not $closeBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $closeBtn.Status -ReasonCode $closeBtn.ReasonCode -Diagnostic $closeBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $snap = Get-Win32WindowGeometrySnapshot -Session $Session
        $trust = Test-GeometryDpiTrust -Snapshot $snap
        if ($trust.DpiTrust -ne 'VERIFIED') {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'FAIL' -ReasonCode 'DPI_CONTEXT_UNCERTAIN' -Diagnostic $trust.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $tolPx = Get-DpiTolerancePx -Scale $trust.Scale

        $svRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_ImportedInventory_ScrollViewer' -ExpectedControlType 'Pane'
        $gridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_ImportedDataGrid' -ExpectedControlType 'DataGrid'
        foreach ($rCheck in @($svRes, $gridRes)) {
            if (-not $rCheck.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $rCheck.Status -ReasonCode $rCheck.ReasonCode -Diagnostic $rCheck.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        $viewport = Get-EffectiveClipViewport -ViewportRect $svRes.Rect -ClientRect $snap.ClientRectScreen
        $gridWithin = Test-RectWithinViewport -ElementRect $gridRes.Rect -ViewportRect $viewport -TolerancePx $tolPx
        if (-not $viewport.IsValid -or $gridRes.Rect.IsOffscreen -or -not $gridWithin.WithinViewport) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_CLIPPED_OR_OFFSCREEN' -Diagnostic 'Apps_ImportedDataGrid is offscreen or outside effective viewport.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Expand & collapse Apps_ImportedDetailsExpander, verify non-overlap
        $impDetCheck = Assert-UIElementState -Session $Session -AutomationId 'Apps_ImportedDetailsExpander' -ExpectedControlType 'Group' -PropertyName 'ExpandCollapseState'
        if (-not $impDetCheck.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $impDetCheck.Status -ReasonCode $impDetCheck.ReasonCode -Diagnostic $impDetCheck.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $impDetState = [string](Get-SafeProp $impDetCheck.Properties 'ExpandCollapseState' '')
        if ([string]::IsNullOrWhiteSpace($impDetState)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'BLOCKED' -ReasonCode 'MISSING_EXPAND_COLLAPSE_PATTERN' -Diagnostic 'Apps_ImportedDetailsExpander did not expose ExpandCollapseState property.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $expImp = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_ImportedDetailsExpander' `
            -ExpectedControlType 'Group' `
            -Action 'expand' `
            -ExpectedPostProperty 'ExpandCollapseState' `
            -ExpectedPostValue 'Expanded'
        if (-not $expImp.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $expImp.Status -ReasonCode $expImp.ReasonCode -Diagnostic $expImp.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $impGrid2 = Get-AppsElementRect -Session $Session -AutomationId 'Apps_ImportedDataGrid' -ExpectedControlType 'DataGrid'
        $impDetRect = Get-AppsElementRect -Session $Session -AutomationId 'Apps_ImportedDetailsExpander' -ExpectedControlType 'Group'
        if (-not $impGrid2.Success -or -not $impDetRect.Success) {
            $errObj = if (-not $impGrid2.Success) { $impGrid2 } else { $impDetRect }
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $errObj.Status -ReasonCode $errObj.ReasonCode -Diagnostic $errObj.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        if (-not (Test-AppsRectsNonOverlappingVertical -UpperRect $impGrid2.Rect -LowerRect $impDetRect.Rect -TolerancePx $tolPx)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_SIBLING_OVERLAP' -Diagnostic 'Apps_ImportedDataGrid overlaps expanded Apps_ImportedDetailsExpander.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $colImp = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId 'Apps_ImportedDetailsExpander' `
            -ExpectedControlType 'Group' `
            -Action 'collapse' `
            -ExpectedPostProperty 'ExpandCollapseState' `
            -ExpectedPostValue 'Collapsed'
        if (-not $colImp.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $colImp.Status -ReasonCode $colImp.ReasonCode -Diagnostic $colImp.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Gated screenshot strictly while in clean synthetic Imported mode, before closing
        $shot = Save-UIGatedScreenshot `
            -Session $Session `
            -ScenarioId 'APP-06' `
            -ScreenKind 'AppsImportedSynthetic' `
            -VerifiedContentSafe:$true `
            -HasImportError:$false `
            -HasExportError:$false `
            -ExportStatusMessage '' `
            -ImportStatusMessage ''

        # Return cleanly to Local Inventory (NEVER capture screenshot after returning to Local)
        $closeAct = Invoke-UIAllowedAction -Session $Session -AutomationId 'Apps_CloseImportedButton' -ExpectedControlType 'Button' -Action 'invoke'
        if (-not $closeAct.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $closeAct.Status -ReasonCode $closeAct.ReasonCode -Diagnostic $closeAct.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $retBadge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'LOCAL INVENTORY'
        if (-not $retBadge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $retBadge.Status -ReasonCode $retBadge.ReasonCode -Diagnostic $retBadge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $retLocalBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_LocalInventoryButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$false
        if (-not $retLocalBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $retLocalBtn.Status -ReasonCode $retLocalBtn.ReasonCode -Diagnostic $retLocalBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $retGrid = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        if (-not $retGrid.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-06' -Module 'Apps' -State $retGrid.Status -ReasonCode $retGrid.ReasonCode -Diagnostic $retGrid.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $diagBase = "Imported synthetic fixture '$($fixture.RelativePath)' (SHA256=$($fixture.FixtureSha256)), verified Imported mode & expander, and returned cleanly to Local Inventory."
        if ($shot.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-06' `
                -Module 'Apps' `
                -State 'CAPTURED' `
                -ReasonCode 'OK' `
                -Diagnostic $diagBase `
                -VisualArtifactRelativePath $shot.RelativePath `
                -DistributionScope $shot.DistributionScope `
                -DurationMs $sw.ElapsedMilliseconds))
        }
        elseif ($shot.Status -ceq 'BLOCKED') {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-06' `
                -Module 'Apps' `
                -State 'BLOCKED' `
                -ReasonCode $shot.ReasonCode `
                -Diagnostic "$diagBase Screenshot gate blocked: $($shot.Message)" `
                -DurationMs $sw.ElapsedMilliseconds))
        }
        else {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-06' `
                -Module 'Apps' `
                -State 'FAIL' `
                -ReasonCode $shot.ReasonCode `
                -Diagnostic "$diagBase Screenshot capture failed: $($shot.Message)" `
                -DurationMs $sw.ElapsedMilliseconds))
        }
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario07 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $navPb = Invoke-UIAllowedAction -Session $Session -AutomationId 'Apps_PackageBuilderButton' -ExpectedControlType 'Button' -Action 'invoke'
        if (-not $navPb.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $navPb.Status -ReasonCode $navPb.ReasonCode -Diagnostic $navPb.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $badge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'OFFLINE PACKAGE BUILDER'
        if (-not $badge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $badge.Status -ReasonCode $badge.ReasonCode -Diagnostic $badge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $pbBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageBuilderButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$false
        if (-not $pbBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $pbBtn.Status -ReasonCode $pbBtn.ReasonCode -Diagnostic $pbBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $localBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_LocalInventoryButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$true
        if (-not $localBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $localBtn.Status -ReasonCode $localBtn.ReasonCode -Diagnostic $localBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $svRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_PackageBuilder_ScrollViewer' -ExpectedControlType 'Pane'
        $pkgGridRes = Get-AppsElementRect -Session $Session -AutomationId 'Apps_PackageBuilder_PackagesDataGrid' -ExpectedControlType 'DataGrid'
        foreach ($rCheck in @($svRes, $pkgGridRes)) {
            if (-not $rCheck.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $rCheck.Status -ReasonCode $rCheck.ReasonCode -Diagnostic $rCheck.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        $osBox = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageBuilder_TargetOsVersionTextBox' -ExpectedControlType 'Edit' -PropertyName 'Value' -ExpectedPropertyValue '10.0.19045.0'
        if (-not $osBox.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $osBox.Status -ReasonCode $osBox.ReasonCode -Diagnostic $osBox.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $planTxt = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageBuilder_PlanSummaryText' -ExpectedControlType 'Text' -PropertyName 'Name'
        if (-not $planTxt.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $planTxt.Status -ReasonCode $planTxt.ReasonCode -Diagnostic $planTxt.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $statusTxt = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageBuilder_StatusText' -ExpectedControlType 'Text' -PropertyName 'Name'
        if (-not $statusTxt.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $statusTxt.Status -ReasonCode $statusTxt.ReasonCode -Diagnostic $statusTxt.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Expand Apps_PackageVerificationExpander and verify non-overlap with PackagesDataGrid
        $verExpCheck = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageVerificationExpander' -ExpectedControlType 'Group' -PropertyName 'ExpandCollapseState'
        if (-not $verExpCheck.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $verExpCheck.Status -ReasonCode $verExpCheck.ReasonCode -Diagnostic $verExpCheck.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $verExpState = [string](Get-SafeProp $verExpCheck.Properties 'ExpandCollapseState' '')
        if ([string]::IsNullOrWhiteSpace($verExpState)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'BLOCKED' -ReasonCode 'MISSING_EXPAND_COLLAPSE_PATTERN' -Diagnostic 'Apps_PackageVerificationExpander did not expose ExpandCollapseState property.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        if ($verExpState -cne 'Expanded') {
            $expVer = Invoke-UIAllowedAction `
                -Session $Session `
                -AutomationId 'Apps_PackageVerificationExpander' `
                -ExpectedControlType 'Group' `
                -Action 'expand' `
                -ExpectedPostProperty 'ExpandCollapseState' `
                -ExpectedPostValue 'Expanded'
            if (-not $expVer.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $expVer.Status -ReasonCode $expVer.ReasonCode -Diagnostic $expVer.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        $snap = Get-Win32WindowGeometrySnapshot -Session $Session
        $trust = Test-GeometryDpiTrust -Snapshot $snap
        if ($trust.DpiTrust -ne 'VERIFIED') {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'FAIL' -ReasonCode 'DPI_CONTEXT_UNCERTAIN' -Diagnostic $trust.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $tolPx = Get-DpiTolerancePx -Scale $trust.Scale

        $pkgGrid2 = Get-AppsElementRect -Session $Session -AutomationId 'Apps_PackageBuilder_PackagesDataGrid' -ExpectedControlType 'DataGrid'
        $verExpRect = Get-AppsElementRect -Session $Session -AutomationId 'Apps_PackageVerificationExpander' -ExpectedControlType 'Group'
        if (-not $pkgGrid2.Success -or -not $verExpRect.Success) {
            $errObj = if (-not $pkgGrid2.Success) { $pkgGrid2 } else { $verExpRect }
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $errObj.Status -ReasonCode $errObj.ReasonCode -Diagnostic $errObj.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        if (-not (Test-AppsRectsNonOverlappingVertical -UpperRect $pkgGrid2.Rect -LowerRect $verExpRect.Rect -TolerancePx $tolPx)) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_SIBLING_OVERLAP' -Diagnostic 'Apps_PackageBuilder_PackagesDataGrid overlaps Apps_PackageVerificationExpander.' -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Deployment Gate Checkpoint 1 (before scroll)
        $g1 = Assert-UIDeploymentGateDisabled -Session $Session
        if (-not $g1.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $g1.Status -ReasonCode $g1.ReasonCode -Diagnostic $g1.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Scroll reachability to Apps_Deployment_ExecuteButton
        $scrollRes = Invoke-UIVerifiedScroll `
            -Session $Session `
            -ScrollViewerId 'Apps_PackageBuilder_ScrollViewer' `
            -TargetAutomationId 'Apps_Deployment_ExecuteButton' `
            -TargetControlType 'Button' `
            -Direction 'bottom'
        if (-not $scrollRes.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $scrollRes.Status -ReasonCode $scrollRes.ReasonCode -Diagnostic $scrollRes.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Verify gate notice, disabled DryRun button (read-only; NEVER invoke!), and safety notice
        $gateNotice = Assert-UIElementState `
            -Session $Session `
            -AutomationId 'Apps_Deployment_GateNoticeText' `
            -ExpectedControlType 'Text' `
            -PropertyName 'Name' `
            -ExpectedPropertyValue $script:AppsExpectedDeploymentGateNotice
        if (-not $gateNotice.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $gateNotice.Status -ReasonCode $gateNotice.ReasonCode -Diagnostic $gateNotice.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $dryRunReadOnly = Assert-UIElementState -Session $Session -AutomationId 'Apps_Deployment_DryRunButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$false
        if (-not $dryRunReadOnly.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $dryRunReadOnly.Status -ReasonCode $dryRunReadOnly.ReasonCode -Diagnostic $dryRunReadOnly.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $safetyNotice = Get-AppsElementRect -Session $Session -AutomationId 'Apps_PackageBuilder_SafetyNoticeText' -ExpectedControlType 'Text'
        if (-not $safetyNotice.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $safetyNotice.Status -ReasonCode $safetyNotice.ReasonCode -Diagnostic $safetyNotice.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Deployment Gate Checkpoint 2 (after scroll)
        $g2 = Assert-UIDeploymentGateDisabled -Session $Session
        if (-not $g2.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $g2.Status -ReasonCode $g2.ReasonCode -Diagnostic $g2.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        # Gated Screenshot of Package Builder
        $shot = Save-UIGatedScreenshot `
            -Session $Session `
            -ScenarioId 'APP-07' `
            -ScreenKind 'AppsPackageBuilder' `
            -VerifiedContentSafe:$true `
            -HasError:$false `
            -HasWarning:$false

        # Deployment Gate Checkpoint 3 (post-screenshot, before leaving APP-07)
        $g3 = Assert-UIDeploymentGateDisabled -Session $Session
        if (-not $g3.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-07' -Module 'Apps' -State $g3.Status -ReasonCode $g3.ReasonCode -Diagnostic $g3.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $diagBase = "Verified Package Builder layout, scroll reachability (deltaY=$($scrollRes.Geometry.deltaY) px), and 3 fail-closed deployment gate checkpoints (Apps_Deployment_ExecuteButton disabled & never invoked)."
        if ($shot.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-07' `
                -Module 'Apps' `
                -State 'CAPTURED' `
                -ReasonCode 'OK' `
                -Diagnostic $diagBase `
                -VisualArtifactRelativePath $shot.RelativePath `
                -DistributionScope $shot.DistributionScope `
                -Geometry $scrollRes.Geometry `
                -DurationMs $sw.ElapsedMilliseconds))
        }
        elseif ($shot.Status -ceq 'BLOCKED') {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-07' `
                -Module 'Apps' `
                -State 'BLOCKED' `
                -ReasonCode $shot.ReasonCode `
                -Diagnostic "$diagBase Screenshot gate blocked: $($shot.Message)" `
                -Geometry $scrollRes.Geometry `
                -DurationMs $sw.ElapsedMilliseconds))
        }
        else {
            $Session.Scenarios.Add((New-UIScenarioResult `
                -ScenarioId 'APP-07' `
                -Module 'Apps' `
                -State 'FAIL' `
                -ReasonCode $shot.ReasonCode `
                -Diagnostic "$diagBase Screenshot capture failed: $($shot.Message)" `
                -Geometry $scrollRes.Geometry `
                -DurationMs $sw.ElapsedMilliseconds))
        }
    }
    finally {
        $sw.Stop()
    }
}

function Invoke-AppsScenario08 {
    param([Parameter(Mandatory)][object]$Session)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $profile = [string](Get-SafeProp $Session.Config 'ViewportProfile' 'Standard')
        $steps = switch ($profile) {
            'Compact' {
                @(
                    [PSCustomObject]@{ Width = 1000; Height = 650; Maximize = $false },
                    [PSCustomObject]@{ Width = 800;  Height = 540; Maximize = $false },
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $true  },
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $false }
                )
            }
            'All' {
                @(
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $false },
                    [PSCustomObject]@{ Width = 1000; Height = 650; Maximize = $false },
                    [PSCustomObject]@{ Width = 800;  Height = 540; Maximize = $false },
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $true  },
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $false }
                )
            }
            default {
                @(
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $false },
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $true  },
                    [PSCustomObject]@{ Width = 1180; Height = 760; Maximize = $false }
                )
            }
        }

        $completedSteps = 0
        foreach ($step in $steps) {
            $rz = Invoke-UIVerifiedResize `
                -Session $Session `
                -WidthDip $step.Width `
                -HeightDip $step.Height `
                -Maximize:$step.Maximize
            if (-not $rz.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $rz.Status -ReasonCode $rz.ReasonCode -Diagnostic $rz.Message -Geometry $rz.Geometry -DurationMs $sw.ElapsedMilliseconds))
                return
            }

            $hdr = Assert-UIElementState -Session $Session -AutomationId 'Apps_HeaderTitle' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'Apps'
            if (-not $hdr.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $hdr.Status -ReasonCode $hdr.ReasonCode -Diagnostic $hdr.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }

            $badgeRect = Get-AppsElementRect -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text'
            if (-not $badgeRect.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $badgeRect.Status -ReasonCode $badgeRect.ReasonCode -Diagnostic $badgeRect.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }

            $stepSnap = Get-Win32WindowGeometrySnapshot -Session $Session
            $stepTrust = Test-GeometryDpiTrust -Snapshot $stepSnap
            if ($stepTrust.DpiTrust -ne 'VERIFIED') {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State 'FAIL' -ReasonCode 'DPI_CONTEXT_UNCERTAIN' -Diagnostic $stepTrust.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
            $stepTolPx = Get-DpiTolerancePx -Scale $stepTrust.Scale
            $badgeWithin = Test-RectWithinViewport -ElementRect $badgeRect.Rect -ViewportRect $stepSnap.ClientRectScreen -TolerancePx $stepTolPx
            if ($badgeRect.Rect.IsOffscreen -or -not $badgeWithin.WithinViewport) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State 'FAIL' -ReasonCode 'LAYOUT_CLIPPED_OR_OFFSCREEN' -Diagnostic 'Apps_ModeBadgeText is offscreen or clipped outside client area after resize.' -DurationMs $sw.ElapsedMilliseconds))
                return
            }
            $completedSteps++
        }

        # Check current mode; if in Package Builder, re-verify deployment gate if expanded, collapse cleanly, then return to Local Inventory
        $curBadge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name'
        if (-not $curBadge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $curBadge.Status -ReasonCode $curBadge.ReasonCode -Diagnostic $curBadge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }
        $curModeText = [string](Get-SafeProp $curBadge.Properties 'Name' '')
        if ([string]::IsNullOrEmpty($curModeText)) {
            $curModeText = [string](Get-SafeProp $curBadge.Element 'name' '')
        }

        if ($curModeText -ceq 'OFFLINE PACKAGE BUILDER') {
            $verExp = Assert-UIElementState -Session $Session -AutomationId 'Apps_PackageVerificationExpander' -ExpectedControlType 'Group' -PropertyName 'ExpandCollapseState'
            if (-not $verExp.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $verExp.Status -ReasonCode $verExp.ReasonCode -Diagnostic $verExp.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
            $verState = [string](Get-SafeProp $verExp.Properties 'ExpandCollapseState' '')
            if ($verState -ceq 'Expanded') {
                $gPostResize = Assert-UIDeploymentGateDisabled -Session $Session
                if (-not $gPostResize.Success) {
                    $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $gPostResize.Status -ReasonCode $gPostResize.ReasonCode -Diagnostic $gPostResize.Message -DurationMs $sw.ElapsedMilliseconds))
                    return
                }

                $colVer = Invoke-UIAllowedAction `
                    -Session $Session `
                    -AutomationId 'Apps_PackageVerificationExpander' `
                    -ExpectedControlType 'Group' `
                    -Action 'collapse' `
                    -ExpectedPostProperty 'ExpandCollapseState' `
                    -ExpectedPostValue 'Collapsed'
                if (-not $colVer.Success) {
                    $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $colVer.Status -ReasonCode $colVer.ReasonCode -Diagnostic $colVer.Message -DurationMs $sw.ElapsedMilliseconds))
                    return
                }
            }

            $retLocal = Invoke-UIAllowedAction -Session $Session -AutomationId 'Apps_LocalInventoryButton' -ExpectedControlType 'Button' -Action 'invoke'
            if (-not $retLocal.Success) {
                $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $retLocal.Status -ReasonCode $retLocal.ReasonCode -Diagnostic $retLocal.Message -DurationMs $sw.ElapsedMilliseconds))
                return
            }
        }

        # Verify Local Inventory restored cleanly (NEVER capture screenshot after returning to Local)
        $finalBadge = Assert-UIElementState -Session $Session -AutomationId 'Apps_ModeBadgeText' -ExpectedControlType 'Text' -PropertyName 'Name' -ExpectedPropertyValue 'LOCAL INVENTORY'
        if (-not $finalBadge.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $finalBadge.Status -ReasonCode $finalBadge.ReasonCode -Diagnostic $finalBadge.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $finalLocalBtn = Assert-UIElementState -Session $Session -AutomationId 'Apps_LocalInventoryButton' -ExpectedControlType 'Button' -PropertyName 'IsEnabled' -ExpectEnabled:$false
        if (-not $finalLocalBtn.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $finalLocalBtn.Status -ReasonCode $finalLocalBtn.ReasonCode -Diagnostic $finalLocalBtn.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $finalGrid = Get-AppsElementRect -Session $Session -AutomationId 'Apps_LocalDataGrid' -ExpectedControlType 'DataGrid'
        if (-not $finalGrid.Success) {
            $Session.Scenarios.Add((New-UIScenarioResult -ScenarioId 'APP-08' -Module 'Apps' -State $finalGrid.Status -ReasonCode $finalGrid.ReasonCode -Diagnostic $finalGrid.Message -DurationMs $sw.ElapsedMilliseconds))
            return
        }

        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'APP-08' `
            -Module 'Apps' `
            -State 'PASS' `
            -ReasonCode 'OK' `
            -Diagnostic "Completed $completedSteps verified Win32 resize step(s) for profile '$profile' and returned cleanly to Local Inventory (zero Local Inventory screenshots captured)." `
            -DurationMs $sw.ElapsedMilliseconds))
    }
    finally {
        $sw.Stop()
    }
}

# ============================================================================
# Trusted Static Adapter Entry Point (SA08)
# ============================================================================
function Invoke-AppsUIAcceptance {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session
    )

    $prevAllowlist = $Session.ActiveModuleAllowlist
    $Session.ActiveModuleAllowlist = $script:AppsModuleAllowlist
    try {
        $runners = @(
            { param($s) Invoke-AppsScenario01 -Session $s },
            { param($s) Invoke-AppsScenario02 -Session $s },
            { param($s) Invoke-AppsScenario03 -Session $s },
            { param($s) Invoke-AppsScenario04 -Session $s },
            { param($s) Invoke-AppsScenario05 -Session $s },
            { param($s) Invoke-AppsScenario06 -Session $s },
            { param($s) Invoke-AppsScenario07 -Session $s },
            { param($s) Invoke-AppsScenario08 -Session $s }
        )

        foreach ($runner in $runners) {
            if ([bool]$Session.GlobalSafetyAbort) {
                Add-AppsRemainingNotRunAfterAbort -Session $Session
                return
            }
            & $runner $Session
            if ([bool]$Session.GlobalSafetyAbort) {
                Add-AppsRemainingNotRunAfterAbort -Session $Session
                return
            }
        }
    }
    finally {
        $Session.ActiveModuleAllowlist = $prevAllowlist
    }
}
