# Troubleshooting Guide

This guide provides diagnostic steps and solutions for common issues across the **Modern .NET 10 / WPF application** and the **Legacy PowerShell v1 tooling**.

---

## 1. Modern .NET 10 / WPF Printer Management Troubleshooting

### Access Denied / Administrator Permission Required
- **Symptom**: Mutating operations (e.g. Add Printer Queue, Delete Queue, Create TCP/IP Port, Delete Port, or Set Default Printer) fail with `Access Denied` (Win32 Error 5 / `ERROR_ACCESS_DENIED`).
- **Cause**: WinForge does not automatically elevate privileges or invoke UAC popups during runtime. Modifying Print Spooler configuration or system-wide print defaults requires an elevated security token.
- **Solution**: Close the application, open PowerShell / Terminal as **Administrator**, and re-launch:
  ```powershell
  dotnet run --project src/WinForge.App/WinForge.App.csproj
  ```

### Port or Queue Already Exists
- **Symptom**: Attempting to create a port or printer queue fails with an error indicating the resource is already present (e.g., Win32 `ERROR_PRINTER_ALREADY_EXISTS` or `ERROR_PORT_ALREADY_EXISTS`).
- **Cause**: Windows requires port names and printer queue names to be unique across the Print Spooler.
- **Solution**:
  - In the **Add Network Printer** workflow, WinForge automatically checks for existing ports and reuses an existing matching TCP/IP port rather than failing.
  - When creating a standalone port or queue, choose a unique name or verify whether the existing resource can be used directly.

### Port Removal Blocked by Referencing Queues
- **Symptom**: Attempting to remove a TCP/IP port fails with a notification indicating that active printer queues are referencing the port.
- **Cause**: The Windows Print Spooler enforces referential integrity; a port cannot be deleted while any printer queue is assigned to it.
- **Solution**: Inspect the printer inventory, re-assign referencing printer queues to another port (or delete the unused queues), then re-run the port removal action.

### Installed Driver Requirement
- **Symptom**: The Add Printer Queue dialog reports that the specified driver name is invalid or not found.
- **Cause**: WinForge v1 requires that the target printer driver is already installed on the Windows system. It does not install, stage, or provision printer driver packages or INF files.
- **Solution**: Ensure the appropriate printer driver (or built-in Microsoft in-box driver such as "Microsoft Print to PDF" or "Generic / Text Only") is installed in Windows (`Settings > Bluetooth & devices > Printers & scanners`) prior to creating the queue.

### Standard TCP/IP Port Classification
- **Symptom**: A custom port (e.g., USB, WSD, local file port) cannot be removed via the TCP/IP Port Removal dialog.
- **Cause**: Port creation and removal workflows in WinForge v1 specifically manage **Standard TCP/IP** ports (IPv4 / RAW protocol via `TCPMON.DLL`).
- **Solution**: Non-TCP/IP ports (such as `USB001`, `FILE:`, or `WSD-*` ports) are managed by their respective driver monitors and are excluded from v1 TCP/IP port actions.

---

## 2. Legacy PowerShell v1 Troubleshooting

### Winget Preflight Warning / Degraded Mode
- **Symptom**: Preflight check reports winget is in "Degraded" mode.
- **Cause**: Microsoft Store source licenses require interactive acceptance, or network filtering is slowing winget response times.
- **Solution**: Open a separate PowerShell window and execute:
  ```powershell
  winget list
  ```
  Accept any pending license terms when prompted, then re-launch WinForge.

### Winget Source Health Issues
- **Symptom**: Winget packages fail to search or download in the legacy app installer.
- **Solution**: In an elevated PowerShell window, reset the winget sources:
  ```powershell
  winget source reset --force
  ```

### Virtual Machine Power / Hibernation Notices
- **Symptom**: Tweak application reports "Not Supported" for hibernation settings on virtual machines.
- **Cause**: Virtualization hypervisors typically disable ACPI hibernation states. This is expected and non-critical.
