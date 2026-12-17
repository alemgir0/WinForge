# WinForge v2 Development Environment

Observed environment configuration, verified capabilities, sandbox boundaries, MCP connectivity, curated external tool evaluations, and missing machine-level tool install commands for active development host `AGENT-01` (with historical `YAVUZ` bootstrap observations preserved below).

> **Update 2026-12-17**: Active development now happens on host `YAVUZ` at `C:\Dev\active\winforge` (Windows PowerShell 5.1 + PowerShell 7, culture `tr-TR`). `Agent-01` is the Hyper-V **test VM** managed from this host with `C:\IT-Workspace\Scripts\Set-TestVMNetworkMode.ps1` (`Status|Offline|IsolatedSwitch|Online`) and the in-guest `Set-TestVMProdBlock.ps1` (`-Mode Enable -BlockedCidrs <prod CIDRs>` is mandatory before any `Online` test). Hyper-V cmdlets need membership in Administrators / Hyper-V Administrators. Section 0 below is historical.

## 0. Active Development Host (`AGENT-01`, Verified 2026-12-07)

- **Computer / User**: `AGENT-01` / `agent-01` (historical source & Hyper-V host: `YAVUZ`)
- **Repository Path**: `C:\Users\agent-01\source\WinForge-dev`
- **Operating Mode**: **Antigravity-only** temporary development mode using existing Gemini model entitlement and native Antigravity agents/workflows exclusively. Codex CLI (`0.174.0`) is installed but temporarily unavailable due to quota; do not invoke Codex or OpenAI API resources.
- **Loaded Agents & Skills (Observed Runtime)**:
  - **7 custom Antigravity agents** loaded (`.agents/agents/*/agent.md`: `independent-code-reviewer`, `module-developer`, `release-engineer`, `security-reviewer`, `test-engineer`, `windows-security-engineer`, `wpf-engineer`)
  - **32 workspace skill directories** in `.agents/skills/`, **31 model-invocable workspace skills** (plus `filter-syntax`, reference-only with `user-invocable: false` and `disable-model-invocation: true`)
  - **MCP servers**: **Not loaded** in the active `AGENT-01` runtime *(distinguished from historical `YAVUZ` live verification in §3 and from configuration intention)*
  - **Lifecycle hooks**: Disabled (`hooks.proposed.json` only)

| Tool / Runtime (`AGENT-01`) | Verified Version / Path | Sandbox Behavior (Observed) |
| --- | --- | --- |
| Windows OS | Windows 11 (`10.0.26200.0`, Build `26200.9974`, DisplayVersion `25H2`) | Terminal sandbox enabled (workspace read/write works for standard .NET/Git/Python; no network; WindowsApps MSIX aliases blocked) |
| Git | `2.56.1.windows.2` (`core.autocrlf=true`) | Local repo read/diff/ls-tree/show works in sandbox; remote network requires operator shell |
| .NET SDK / Runtimes | SDK `10.0.303` (Runtimes `10.0.11`: `NETCore`, `WindowsDesktop`, `AspNetCore`) | `dotnet --version` / `--list-sdks` work in sandbox; latest `FullSafe` (`TestResults/safe-20261207-141343`) passed `1100P / 0F / 57S (1157T)` across 9 assemblies (`44` Windows opt-in + `10` `StagingSecurity` + `2` `StagingSecurityDiagnostic` + `1` live download) |
| Windows PowerShell 5.1 | `5.1.26100.9818` (`Desktop`) | Default sandbox shell; note `PSModulePath` lists Store PowerShell 7.7.0 `WindowsApps\...\Modules` ahead of WindowsPowerShell 5.1, blocking `Get-FileHash`/`Compress-Archive`/`Get-ExecutionPolicy` autoloading in sandbox (`scripts/vm-acceptance.ps1` uses .NET BCL SHA-256 and `ZipArchive` directly to avoid module dependency) |
| PowerShell 7 (Store MSIX) | `7.7.0` (`AppData\Local\Microsoft\WindowsApps\Microsoft.PowerShell_8wekyb3d8bbwe\pwsh.exe`) | **Blocked inside sandbox** (MSIX AppExecutionAlias); MSI `C:\Program Files\PowerShell\7\pwsh.exe` is **not installed** on `AGENT-01`. Operator runs `pwsh` directly outside sandbox |
| WinApp CLI | `AppData\Local\Microsoft\WindowsApps\winapp.exe` | **Blocked inside sandbox** (MSIX AppExecutionAlias); run `winapp ui` only in operator shell outside sandbox |
| Antigravity CLI | `1.5.25` (`C:\Users\agent-01\AppData\Local\agy\bin\agy.exe`) | Active session runtime; all `7` workspace custom agents loaded |
| Python | `3.13.17` | Executable inside sandbox |
| Node.js / npm | Node `v26.14.0` / npm `11.21.3` | `node` and `npm.cmd` executable inside sandbox; `npm.ps1` blocked by PS execution policy |
| Codex CLI | `0.174.0` (`AppData\Roaming\npm\codex.ps1`) | Installed; **temporarily unavailable due to quota** (do not invoke) |

## 1. Historical Local Toolchain Snapshot (`YAVUZ`, 2026-11-30)

> Historical reference preserved from the original `YAVUZ` bootstrap (`C:\Full\Half\WinForge-dev`). `YAVUZ` remains the historical source and Hyper-V host context where applicable.

| Tool / Runtime | Verified Version / Path | Sandbox Behavior |
| --- | --- | --- |
| Windows OS | Windows 11 (`10.0.26300.0`, Build `26300.9974`) | Terminal sandbox enabled (`accept-edits`, `proceed-in-sandbox`) |
| Git | `2.55.0.windows.3` (`C:\Program Files\Git\cmd\git.exe`) | Local repo read/diff works in sandbox; HTTPS fetch requires unsandboxed network approval |
| .NET SDK | `10.0.303` (pinned via `global.json`, Runtime `10.0.11`, x64) | Sandboxed shell `run_command` has read-only workspace access (`bin/`/`obj/`/`TestResults/` writes fail with `Access is denied`) and blocks `mklink /J` junctions & HTTPS; unsandboxed operator shell passes restore, build (`0 warnings / 0 errors`), full safe tests (`856/856`), and live NuGet audit (`0 vulnerabilities`). `dotnet --info` workload SCM check logs expected sandbox Access Denied |
| PowerShell 7 (MSI) | `7.6.10` (`C:\Program Files\PowerShell\7\pwsh.exe`) | Directly executable inside sandbox |
| PowerShell 7 (Store MSIX) | `7.7.0` (`AppData\Local\Microsoft\WindowsApps\...\pwsh.exe`) | MSIX execution alias blocked inside sandbox; usable directly by operator |
| Windows PowerShell 5.1 | `5.1.26100.9818` (`Desktop`) | Default `run_command` shell in sandbox; preserved for legacy v1 validation |
| Node.js / npm | Node `v24.13.0` / npm `11.6.2` | Executable inside sandbox |
| Python | `3.14.2` (`C:\Python314\python.exe`) | Executable inside sandbox; Antigravity CLI also embeds Python for `run_workflow` |
| WinApp CLI | `0.8.0` (`AppData\Local\Microsoft\WindowsApps\winapp.exe`) | MSIX alias blocked in sandbox; verified `0.8.0` & full `winapp ui --help` outside sandbox |
| Antigravity CLI | `1.5.20` (`C:\Users\yavuz\.gemini\bin\agy.exe`) | Active session runtime; `.agents/` is write-protected against sandboxed `run_command` (edits go through audited file tools) |
| Codex CLI | `C:\Users\yavuz\AppData\Local\Programs\OpenAI\Codex\bin` on PATH | Outside sandbox read scope (access denied in sandbox) |
| .NET Local / Global Tools | None installed (`dotnet tool list` & `-g` empty) | Repo-local configuration preferred over global tools |
| PowerShell Dev Modules | `Pester 3.4.0` (legacy built-in), `PowerShellGet`, `Microsoft.PowerShell.PSResourceGet 1.3.1` | `Pester 5.x` and `PSScriptAnalyzer` are not installed |

## 2. Repository Build & Quality Configuration (Preserved)

- `global.json`: SDK `10.0.303`, `rollForward: latestPatch`, `allowPrerelease: false`.
- `Directory.Build.props`: `Nullable=enable`, `ImplicitUsings=enable`, `Deterministic=true`, `EnableNETAnalyzers=true` (NuGet Audit remains enabled by default).
- `.editorconfig`: UTF-8, CRLF for C#/XAML/csproj/props, 4-space C#/XAML indent, 2-space JSON/MD/YAML indent, file-scoped namespaces & explicit `var` suggestions.
- `NuGet.Config`: Cleared package sources, HTTPS-only `nuget.org` (`protocolVersion="3"`).
- `WinForge.slnx`: 5 `src/` projects + 5 `tests/` projects (`xunit 2.9.3`, `xunit.runner.visualstudio 3.1.4`, `Microsoft.NET.Test.Sdk 17.14.1`, `coverlet.collector 6.0.4`).

### Verified Local Baseline (2026-11-30, Operator-Approved Unsandboxed Run)

- **Restore**: `dotnet restore WinForge.slnx --disable-parallel -m:1 -nr:false` — **PASSED**.
- **Build**: `dotnet build WinForge.slnx --no-restore -m:1` — **PASSED** (`0 Warning(s)`, `0 Error(s)`, `3.14s`).
- **Architecture Boundaries**: **PASSED** (0 cycles, strict layer direction).
- **Safe Unit Tests (`scripts/test-safe.ps1 -NoBuild`)**: **856 Passed | 0 Failed | 54 Skipped (`NotExecuted`) | 910 Total**
  - `WinForge.App.Tests`: 164 / 0 / 0 (164)
  - `WinForge.Core.Tests`: 21 / 0 / 0 (21)
  - `WinForge.Modules.Printers.Tests`: 189 / 0 / 0 (189)
  - `WinForge.Modules.Apps.Tests`: 166 / 0 / 0 (166) *(note: inside the Windows sandbox only, `VerifyPackageAsync_DirectoryJunctionReparsePointEscape_RejectedAsCorrupted` fails because `mklink /J` cannot create an NTFS junction in sandbox; passes outside sandbox)*
  - `WinForge.Platform.Windows.Tests`: 316 / 0 / 54 (370) — 43 opt-in Windows integration tests, 10 VM-only `Category=StagingSecurity` tests (`NotExecuted`), 1 opt-in live package download test
- **Live NuGet Vulnerability Audit (`scripts/security-audit.ps1 -FailOnAuditUnavailable`)**: **PASSED** (`0` known vulnerabilities across all 10 projects via `https://api.nuget.org/v3/index.json`).
- **Secret Scan & Invariants**: **PASSED** (`0` secret hits across 388 text/source files; `IsDeploymentAuthorized => false`; 10 VM-only staging cases gated).

## 3. MCP Connectivity Verification (Historical `YAVUZ` vs Active `AGENT-01`)

> **Observed runtime on `AGENT-01` (2026-12-07)**: **No MCP servers are currently loaded** in the active Antigravity runtime. The table below preserves the historical live verification from `YAVUZ` (`2026-11-30`) as configuration intention / historical evidence only.

| MCP Server | Endpoint / Type | Historical `YAVUZ` Verification (`2026-11-30`) | Queries Tested |
| --- | --- | --- | --- |
| `microsoft-learn` | `https://learn.microsoft.com/api/mcp` | **Connected & Verified** | `SetSecurityInfo` (`aclapi.h`), `TOKEN_LINKED_TOKEN` / `GetTokenInformation`, WPF `Dispatcher.InvokeAsync` threading model, `.NET 10` xUnit testing docs |
| `context7` | Context7 MCP | **Connected & Verified** | `resolve-library-id` (`xUnit.net` -> `/xunit/xunit`), `query-docs` (`FactAttribute`, `TraitAttribute`, `Skip`) |

> Privacy rule: Never pass private repository code, credentials, machine SIDs, or unredacted diagnostic output to external MCP servers.

## 4. Curated External Toolchain Evaluations

### Elephant Goldfish Model (EGM) — **Active Plugin**
- **Upstream**: `https://github.com/google/elephant-goldfish-model` (Apache-2.0, checked commit `46933754e63c0424daa9c270d7e0734245d79560`).
- **Observed Status**: Already installed and active in Antigravity (`egm-bootstrap-orchestrator`, `egm-codebase-details`, `egm-comprehension`, `egm-design`, `egm-implementation-readiness`, `egm-inventive-catalyst`, `egm-structural`, `egm-style`, `egm-synthesizer`, `egm-zoom-out` subagents available).
- **Approved Usage**: Use non-interactive read-only review/audit commands selectively (`/egm:egm-review <doc>`, `/egm:egm-drift-report docs/`, `/egm:egm-review-loop`) for architecture specs, roadmap-vs-implementation drift, M040B security design review, and cross-module integration review. Avoid auto-launching interactive `/egm:egm-brainstorm` or `/egm:egm-draft` loops unattended. EGM never replaces automated tests or human approval on security-sensitive designs.

### Sentrux — **Evaluated, Ready for Operator-Approved Pilot**
- **Upstream**: `https://github.com/sentrux/sentrux` (MIT License), pinned release **`v0.5.7`** (2026-03-18).
- **Capabilities Verified**: Pure Rust single binary with tree-sitter plugins confirmed for both **`csharp`** and **`powershell`**, computing Modularity, Acyclicity, Depth, Equality (God files), and Redundancy, plus `sentrux check` (`.sentrux/rules.toml`), `sentrux gate --save` / `sentrux gate`, and optional `--mcp`.
- **Integrity-Pinned Official Windows Assets (`v0.5.7`)**:
  - `sentrux-windows-x86_64.exe` — SHA-256: `40dd2e47804bf9f006015eb742abfe178a824f42d4a19eb00478a7d705697cac`
  - `grammars-windows-x86_64.tar.gz` — SHA-256: `6b35c7e4e03203648f189e9852907d48c2cbea570c1413ebb48bf9c8d76efbd9`
- **Pilot Status & Limitation**: Binary was **not** downloaded or executed automatically during bootstrap (per binary-integrity and no-global-install rules). Deterministic local structural baseline was measured instead:
  - 123 C# files + 6 XAML files in `src/`; 0 project cycles; strict layer direction verified by `scripts/validate.ps1`.
  - Largest components to monitor (do not refactor solely for metric chasing): `OfflinePackageVerificationService.cs` (2,460 LOC), `PrintersViewModel.cs` (1,975 LOC), `OfflinePackageBuilderService.cs` (1,376 LOC), `OfflineInventoryService.cs` (1,118 LOC), `WindowsPrinterQueueCreationProvider.cs` (994 LOC).
- **MCP Recommendation**: Keep Sentrux MCP **disabled** initially; run read-only CLI `sentrux check` / `sentrux gate` pilot first (excluding `bin/`, `obj/`, `publish/`, `TestResults/`, `.dotnet*`) before deciding whether MCP adds value.

### Understand-Anything — **Evaluated, Not Auto-Installed (Known Gaps)**
- **Upstream**: `https://github.com/Egonex-AI/Understand-Anything` (MIT License, inspected commit `b232f356446295e4eaa05b9b285e08ce5cd5e8a0`).
- **Installer & Compatibility Audit**:
  - `install.ps1` clones globally to `%USERPROFILE%\.understand-anything\repo`, creates `%USERPROFILE%\.understand-anything-plugin`, and links `antigravity` to `%USERPROFILE%\.gemini\antigravity\skills\understand-anything` (Antigravity **App** folder using nested folder style, not Antigravity CLI `~/.gemini/config/skills/` or workspace `.agents/skills/`).
  - Requires `pnpm` (not installed on `YAVUZ`) and compiling `@understand-anything/core` plus running an LLM multi-agent pipeline over the repository.
  - **WinForge Coverage Gaps (Verified in Source)**:
    - `csharp.ts` parses `.cs` via `tree-sitter-c-sharp` and lists `*.csproj`, `*.sln`, but does **not** recognize `.slnx` (`WinForge.slnx`).
    - `xml.ts` parses `.xml`/`.xsl`/`.xsd`/`.svg`/`.plist` and does **not** include `.xaml` or WPF `DataTemplate` / `x:Class` / `Binding` extraction.
    - Documentation cross-links and ViewModel-to-View WPF bindings would therefore be LLM-inferred rather than deterministically extracted.
- **Bounded Local Structural Pilot Results (Deterministic, Zero External Transmission)**:
  - Solution & project dependencies (`WinForge.slnx` + 10 `.csproj`): 100% acyclic, verified by `scripts/validate.ps1`.
  - WPF ViewModel-to-View mappings (`MainWindow.xaml` L20–L29, `PrintersView.xaml` L489, `PrinterDetailsView.xaml` L411–L1113): 13 `DataTemplate` mappings found; **0 `AutomationId` attributes** currently present in XAML.
  - Zero-byte placeholders: 10 empty `.cs` files identified in Apps/M040B paths.
- **Decision**: Do not install Understand-Anything during bootstrap and never make a knowledge graph a build dependency.

### Deferred Tools (Explicitly Excluded)
Ruflo, OmniRoute, Billion Context, OpenSandbox, jcode, Agent Reach, Strix, BruteForceAI, Shirudo, TimesFM, Taipy, Plane, aria2, ClamAV, Numbat, npxskillui, Stryker.NET, BenchmarkDotNet.

## 5. Missing Optional Machine-Level Tools & Official Install Commands

None of these block safe `.NET 10` development (`coverlet.collector 6.0.4` is already integrated in all 5 test projects). Install only what the operator approves:

```powershell
# 1. Gitleaks (secret scanning — scripts/security-audit.ps1 uses it automatically when present)
winget install --id Gitleaks.Gitleaks --exact --source winget

# 2. PSScriptAnalyzer & Pester v5 (PowerShell 7 script linting & testing, CurrentUser scope)
Install-PSResource -Name PSScriptAnalyzer, Pester -Scope CurrentUser -TrustRepository:$false

# 3. ReportGenerator (HTML/summary coverage reports from existing coverlet.collector Cobertura XML — local tool manifest recommended)
dotnet new tool-manifest
dotnet tool install dotnet-reportgenerator-globaltool --version 5.4.18

# 4. Sentrux v0.5.7 (optional architecture sensor — download & verify official SHA-256 BEFORE executing!)
New-Item -ItemType Directory -Force -Path "$HOME\.local\bin" | Out-Null
curl.exe -fsSL -o "$HOME\.local\bin\sentrux.exe" https://github.com/sentrux/sentrux/releases/download/v0.5.7/sentrux-windows-x86_64.exe
$actual = (Get-FileHash -Algorithm SHA256 "$HOME\.local\bin\sentrux.exe").Hash.ToLowerInvariant()
if ($actual -ne '40dd2e47804bf9f006015eb742abfe178a824f42d4a19eb00478a7d705697cac') { Remove-Item "$HOME\.local\bin\sentrux.exe" -Force; throw "SHA-256 mismatch: $actual" }
```

## 6. Recommended Antigravity CLI Permission Rules (For Operator Review Only)

Do **not** modify `~/.gemini/antigravity-cli/settings.json` automatically. Keep `accept-edits` + `proceed-in-sandbox` + terminal sandbox enabled. Optional operator rules (`Deny > Ask > Allow`):

```json
{
  "permissions": {
    "allow": [
      "mcp(microsoft-learn/*)",
      "mcp(context7/*)"
    ],
    "ask": [
      "command(regex:git\\s+(commit|push|merge|rebase|tag|stash).*)",
      "command(regex:winapp\\s+ui\\s+.*)"
    ],
    "deny": [
      "command(git reset --hard)",
      "command(git clean)",
      "command(git push --force)",
      "write_file(.git/)"
    ]
  }
}
```
