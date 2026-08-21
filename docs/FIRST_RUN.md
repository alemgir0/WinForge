# First Run Guide (Getting Started)

WinForge includes both the **Modern .NET 10 / WPF desktop application** and the **Legacy PowerShell v1 CLI tooling**.

---

## 1. Modern .NET 10 / WPF Desktop Application (Recommended)

The modern application provides a native graphical interface for system diagnostics, printer management, and configuration remediation.

### Prerequisites
- **Operating System**: Windows 11 or Windows 10 (Build 17763 or higher)
- **Runtime / SDK**: .NET 10 SDK (or .NET 10 Desktop Runtime)

### Launching the Modern Application
From the repository root in a PowerShell terminal:

```powershell
# Run the WPF desktop application
dotnet run --project src/WinForge.App/WinForge.App.csproj
```

> **Administrative Privileges Note**: Read-only inventory and diagnostics run in standard user mode without elevation. If you plan to execute system mutations (e.g., adding/removing printer queues, provisioning TCP/IP ports, or remediating machine-wide print defaults), open your terminal or IDE as **Administrator** before launching.

### Key Workflows in the Modern Interface
1. **Printer Inventory**: View all installed printer queues, online/offline status flags, and default printer status.
2. **Detailed Diagnostics**: Select any printer to inspect user `DEVMODE`, machine-default `DEVMODE`, and active print spooler jobs.
3. **Remediation & Management**:
   - Remediation actions (such as **Configure A4 Defaults** or **Set as Default**) preview changes and offer rollback.
   - Provisioning actions (**Add TCP/IP Port**, **Add Printer Queue**, or **Add Network Printer**) guide you through validated multi-step workflows.

---

## 2. Legacy PowerShell v1 CLI Tooling

The repository retains the PowerShell 5.1 CLI tool for scripted post-install setup and tweak application.

### Prerequisites
- **Operating System**: Windows 10 / 11
- **PowerShell**: Windows PowerShell 5.1 (`powershell.exe`)
- **winget**: Windows Package Manager (for application catalog installations)

### Launching the Legacy CLI
1. Double-click **`Launch-WinForge.bat`** in the repository root (or launch via `powershell.exe -ExecutionPolicy Bypass -NoProfile -File WinForge.ps1` as Administrator).
2. Accept the UAC prompt if prompted.
3. The interactive console menu will display preflight status (`Admin`, `Internet`, `winget`).
