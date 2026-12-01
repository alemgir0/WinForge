# Legacy PowerShell v1 Feature Parity Map

Verified directly from `WinForge.ps1`, `modules/*.ps1`, and `data/*.psd1`.

| Legacy Source | Capability | Target v2 Module | Parity / Disposition |
| --- | --- | --- | --- |
| `modules/Invoke-PreflightCheck.ps1` | OS info, admin elevation check, internet/winget presence & source health | `WinForge.App` (Dashboard) + `WinForge.Platform.Windows` | Planned (`NotStarted` in v2 Dashboard) |
| `modules/Install-Applications.ps1` + `data/AppCatalog.psd1` | Catalog-driven app install & status check via `winget` | `WinForge.Modules.Apps` | Partially migrated with stricter security model (M035 inventory, M036 WinGet COM catalog, M037 offline inventory, M038 offline builder, M039 verification/signing, M040/040A/040A.1 preflight & staging; execution `Blocked` pending VM acceptance & M040B) |
| `modules/Set-WindowsTweaks.ps1` + `data/TweakCatalog.psd1` | Safe registry & power-plan tweaks with pre-mutation snapshots & rollback (17 safe/risky tweaks) | `WinForge.Modules.Windows` / Tweaks (future) | Planned (`NotStarted` in v2; see `docs/ROADMAP_V2.md`) |
| `data/TweakCatalog.psd1` (`DisableWindowsDefenderRealtime`) | Disable Windows Defender real-time protection | None | **Excluded** — violates mandatory WinForge security rules (`AGENTS.md`) |
| `modules/Invoke-Maintenance.ps1` | Temp cleanup, `winget upgrade`, Disk Cleanup, SFC, DISM, old log cleanup | `WinForge.Modules.System` / Maintenance (future) | Planned (`NotStarted` in v2; requires safe lifecycle & explicit confirmation) |
| `modules/Invoke-BackupRestore.ps1` | Registry backup, full snapshot backup, inventory, restore | `WinForge.Core` / `WinForge.Modules.System` (future) | Planned (`NotStarted` in v2; must align with `IRemediationLifecycle`) |
| `WinForge.ps1` / `Launch-WinForge.bat` | Interactive PowerShell 5.1 menu & UAC launcher | `WinForge.App` (WPF shell) + future native CLI (if approved) | Preserved as stable v1; v2 runs least-privilege without auto-elevation |
