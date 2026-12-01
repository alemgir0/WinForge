# Safe WPF UI Verification Workflow (WinApp CLI 0.8.0)

Verified against `winapp 0.8.0` (`winapp ui --help`) on Windows 11.

## Prerequisites
1. Clean Debug build of `src/WinForge.App/WinForge.App.csproj` (0 errors, 0 warnings).
2. Startup safety confirmed in `src/WinForge.App/App.xaml.cs` and `MainWindowViewModel.cs` (read-only startup only; deployment execution disabled).
3. Run in a **non-elevated** interactive Windows session (outside the terminal sandbox so the `winapp.exe` MSIX alias can execute and access UIA).
4. Fresh artifact directory under `TestResults/ui-verification/<timestamp>/` (gitignored).

## Step-by-Step Read-Only Verification Sequence

```powershell
$outDir = "TestResults/ui-verification/$(Get-Date -Format 'yyyyMMdd-HHmmss')"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString()

# 1. Launch WinForge.App (non-elevated) and capture PID
$proc = Start-Process -FilePath "src/WinForge.App/bin/Debug/net10.0-windows10.0.26100.0/WinForge.exe" -PassThru
try {
    Start-Sleep -Seconds 2

    # 2. Verify connection and discover main window HWND
    winapp ui status -a $proc.Id --json | Set-Content "$outDir/01-status.json"
    winapp ui list-windows -a $proc.Id --json | Set-Content "$outDir/02-windows.json"

    # 3. Inspect interactive UIA tree on initial Printers view
    winapp ui inspect -a $proc.Id --interactive --json | Set-Content "$outDir/03-printers-tree.json"
    winapp ui screenshot -a $proc.Id --output "$outDir/03-printers.png"

    # 4. Navigate to Apps page (prefer AutomationId once added; fallback to exact button text)
    winapp ui invoke "Apps" -a $proc.Id --type Button --json | Set-Content "$outDir/04-nav-apps.json"
    Start-Sleep -Milliseconds 800
    winapp ui inspect -a $proc.Id --interactive --json | Set-Content "$outDir/04-apps-tree.json"
    winapp ui screenshot -a $proc.Id --output "$outDir/04-apps.png"

    # 5. Read-only filter/search & disabled-command checks (NEVER invoke mutating buttons)
    # Example: winapp ui get-property <AutomationId> -a $proc.Id --property IsEnabled --json

    # 6. Navigate to a ComingSoon placeholder page (e.g., Dashboard) to verify shell routing
    winapp ui invoke "Dashboard" -a $proc.Id --type Button --json | Set-Content "$outDir/05-nav-dashboard.json"
    winapp ui screenshot -a $proc.Id --output "$outDir/05-dashboard.png"
} finally {
    winapp ui yield
    Remove-Item Env:WINAPP_UI_WORKFLOW_ID -ErrorAction SilentlyContinue
    if ($proc -and -not $proc.HasExited) {
        $proc.CloseMainWindow() | Out-Null
        Start-Sleep -Seconds 1
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
    }
}
```

## Verification Checks to Record
- Window title (`WinForge`) and non-zero client bounds discovered cleanly.
- All sidebar navigation items present and reachable via UIA.
- Loading, empty, or read-only inventory states render without unhandled exceptions or modal crash dialogs.
- Disabled/blocked controls (such as offline deployment execution) report `IsEnabled = false` (or remain absent from UI).
- Note any missing `AutomationId` controls as UI testability follow-ups for `wpf-engineer`.
