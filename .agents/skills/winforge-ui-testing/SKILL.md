---
name: winforge-ui-testing
description: >-
  Execute safe, read-only WPF UI Automation verification of WinForge.App using
  installed WinApp CLI 0.8.0 (winapp ui) alongside the official
  winapp-ui-automation skill. Covers startup safety checks, window discovery,
  UIA tree inspection, AutomationId targeting, navigation, read-only data/empty/
  loading/disabled checks, screenshots, and result capture. Never trigger
  mutating printer, installer, or OS actions on the dev PC.
---

# WinForge Safe WPF UI Testing

Pair this skill with the installed official [winapp-ui-automation](../winapp-ui-automation/SKILL.md) skill. WinForge is a **.NET 10 / WPF** desktop app — never convert it to WinUI and never use WinUI-only `winapp devtools` / `winui-devtools`.

## Mandatory Safety Boundary

1. **Startup safety first**: Before launching `WinForge.App`, confirm `App.xaml.cs` and initial ViewModels perform **only** read-only discovery (no automatic mutations, no automatic UAC prompts, no automatic WinGet downloads, no installer launches).
2. **Strictly read-only UI interactions on dev PC**:
   - **Allowed**: Launching built Debug `WinForge.exe`, window discovery (`status`, `list-windows`), UIA tree inspection (`inspect --interactive`, `search`), read-only state queries (`get-value`, `get-property`, `wait-for`), sidebar navigation between pages (`Printers`, `Apps`, `Dashboard`, `Windows`, `Network`, `System`, `Logs`), read-only search/sort/scope filter checks, disabled-command verification, and PNG screenshot capture into `TestResults/ui-verification/`.
   - **Prohibited on dev PC**: Clicking any mutating printer command (A4 apply, set default, add/remove queue, add/remove TCP/IP port, diagnostic print probe), clicking live package download/signing/install actions, or modifying Windows settings.
3. **WinApp CLI 0.8.0 execution note**:
   - Local verified version: `winapp 0.8.0` (`AppData\Local\Microsoft\WindowsApps\winapp.exe` MSIX alias).
   - Inside Antigravity's Windows terminal sandbox, MSIX execution aliases cannot launch directly; running live `winapp ui` commands requires explicit operator approval outside the sandbox (or running by the operator directly in a non-elevated PowerShell 7 terminal).
   - Always chain commands with `;` (not `&&`), set `$env:WINAPP_UI_WORKFLOW_ID` for multi-step runs, finish with `winapp ui yield`, and cleanly terminate the test-launched `WinForge` process in `finally`.

For the step-by-step safe WPF UI verification runbook and result schema, read [references/safe-ui-verification-workflow.md](references/safe-ui-verification-workflow.md).
