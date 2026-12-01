---
name: winforge-legacy-migration
description: >-
  Discover, evaluate, and incrementally migrate approved legacy PowerShell 5.1
  v1 WinForge features (modules/*.ps1, data/*.psd1) into the modern .NET 10 /
  WPF v2 architecture while preserving v1 compatibility and excluding unsafe
  legacy behaviors. Use only when a task explicitly involves v1 discovery,
  parity tracking, or approved migration.
---

# WinForge Legacy Migration (PowerShell v1 -> .NET 10 v2)

Treat `WinForge.ps1`, `Launch-WinForge.bat`, `modules/*.ps1`, and `data/*.psd1` as **working, stable v1 code**. Migrate incrementally only when explicitly approved in the roadmap or task scope.

## Rules

1. **Preserve v1 usability**: Do not break or rewrite v1 modules unless explicitly requested. Any touched v1 script must preserve **Windows PowerShell 5.1** compatibility (no PS 7-only syntax like `??`, `&&`, `||`, or ternary `?:`).
2. **Redesign safely for v2 — never port unsafe v1 idioms**:
   - Replace automatic UAC relaunch (`Launch-WinForge.bat`) with least-privilege discovery and explicit operator elevation only when needed.
   - Replace raw shell/CLI text scraping (`winget` stdout parsing) with official structured APIs (`Microsoft.Management.Deployment` COM API, native Win32/CIM APIs) or strict `ProcessStartInfo.ArgumentList` invocations.
   - Replace ad-hoc registry writes with strongly typed models and `Detect -> Plan -> Backup -> Apply -> Verify -> Rollback`.
   - Replace hardcoded Turkish/UI console strings with typed diagnostic codes and clean WPF presentation models.
3. **Explicitly exclude unsafe legacy capabilities**:
   - **Never migrate** `DisableWindowsDefenderRealtime` (found in `data/TweakCatalog.psd1`) or any feature that weakens Defender, UAC, SmartScreen, firewall, or certificate validation. Mark such items `Excluded` in `docs/FEATURE_INVENTORY.md`.
4. **Track parity explicitly**: Map each v1 capability to its v2 module, requirement source, implementation status, and acceptance status in `docs/FEATURE_INVENTORY.md`.

For the verified inventory of legacy PowerShell v1 modules, catalogs, and parity/exclusion decisions, read [references/v1-parity-map.md](references/v1-parity-map.md).
