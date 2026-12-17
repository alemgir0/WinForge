# WinForge Agent Instructions

## Project

WinForge is a native Windows IT utility suite intended to make common Windows administration, troubleshooting, configuration, and software-management tasks faster, safer, and reversible.

The repository currently contains the stable PowerShell-based v1 implementation. A new .NET 10 / WPF architecture is being introduced incrementally.

## Current Migration Rule

- Treat the existing PowerShell implementation as working v1 code.
- Do not rewrite or migrate existing v1 modules unless the task explicitly requires it.
- New v2 development belongs under `src/` and `tests/`.
- Keep v1 usable while v2 is developed.
- v1 is frozen-legacy (2026-12-17): only security fixes, no new features; verify with `tests/Test-V1Hardening.ps1` on PS 5.1 and PS 7.
- Prefer incremental migration over big-bang rewrites.

## Target Stack

- Windows 11
- .NET 10
- C#
- WPF
- PowerShell 7 for development tooling
- Windows PowerShell 5.1 compatibility for existing v1 code
- Native Windows APIs where appropriate

## Engineering Priorities

In order:

1. Correctness
2. Reversibility
3. Safety
4. Testability
5. Maintainability
6. Performance
7. UI polish

Avoid speculative abstractions and unnecessary framework layers.

## Required Workflow

For non-trivial tasks:

1. Explore the relevant existing code.
2. State assumptions and unknowns.
3. Produce a short implementation plan.
4. Make the smallest coherent change.
5. Build and test.
6. Verify the resulting behavior.
7. Report what changed and any remaining risks.

Do not claim completion if verification failed or was not performed.

## Windows Configuration Actions

Changes to Windows state should follow this conceptual lifecycle whenever applicable:

Detect -> Plan -> Backup -> Apply -> Verify -> Rollback

Examples include:

- Registry changes
- Printer configuration
- Services
- Windows features
- Network configuration
- File associations
- Scheduled tasks
- Policies

Do not perform blind writes when the current state can be detected first.

## Privileged Operations

- Assume administrator privileges are security-sensitive.
- Separate read-only discovery from privileged mutation.
- Do not elevate the entire design merely because one operation needs elevation.
- Prefer least privilege.
- Never weaken Windows security controls merely to make development easier.
- Never disable Defender, UAC, SmartScreen, firewall, or certificate validation as a workaround.

## Destructive Operations

Do not perform these without explicit user approval:

- Delete printers or printer drivers
- Delete registry keys
- Remove Windows features
- Stop or disable critical Windows services
- Delete user data
- Repartition or format disks
- Modify boot configuration
- Push Git commits or tags
- Force-reset or rewrite Git history

## Printer Development Safety

Printer-related development must distinguish between:

- printer queue
- driver
- port
- PrintTicket
- public DEVMODE fields
- driver-private DEVMODE fields
- per-user printing preferences
- machine/queue printing defaults
- physical printer tray/media configuration

Do not assume that changing Windows paper size alone fixes a physical printer prompt.

During automated tests, avoid changing real printers, restarting the Print Spooler, removing drivers, or modifying production queues unless explicitly requested.

## Architecture Boundaries

Target structure:

src/
  WinForge.App/
  WinForge.Core/
  WinForge.Platform.Windows/
  WinForge.Modules.Printers/

tests/

Responsibilities:

- `WinForge.App`: WPF presentation and application composition.
- `WinForge.Core`: domain contracts and shared application logic. No direct Win32/WPF dependency unless justified.
- `WinForge.Platform.Windows`: Windows-specific implementations, Win32 interop, Registry, WMI/CIM, PowerShell integration.
- `WinForge.Modules.*`: feature/domain modules built on Core and Platform abstractions.

Avoid circular project dependencies.

## Dependency Policy

- Prefer the .NET BCL and Windows APIs.
- Add NuGet dependencies only when they provide meaningful value.
- Before introducing a package, explain why built-in functionality is insufficient.
- Do not introduce a framework solely to avoid writing a small amount of straightforward code.

## C# Standards

- Enable nullable reference types.
- Enable implicit usings where appropriate.
- Prefer async APIs for genuinely asynchronous I/O.
- Pass CancellationToken through operations that can block or take significant time.
- Do not use `async void` except UI event handlers.
- Dispose IDisposable/IAsyncDisposable resources correctly.
- Prefer strongly typed models over dictionaries and loosely typed state.
- Keep P/Invoke declarations isolated in the Windows platform layer.
- Handle Win32 errors explicitly and preserve error codes where useful for diagnostics.

## WPF

- Keep business logic out of code-behind.
- Simple view-specific UI behavior may remain in code-behind when abstraction adds no value.
- Do not introduce a large MVVM framework initially.
- Prefer built-in WPF capabilities until project complexity demonstrates a need for additional infrastructure.
- UI operations must not block the dispatcher thread.

## PowerShell v1 Compatibility

When modifying existing PowerShell:

- Preserve Windows PowerShell 5.1 compatibility unless explicitly documented otherwise.
- Do not use PowerShell 7-only syntax in v1 modules.
- Preserve existing behavior unless the task is specifically intended to change it.

## Documentation and API Research

For APIs or framework behavior that may have changed, verify against current documentation.

When available, use Context7 to resolve current documentation before relying on remembered API behavior, particularly for:

- .NET
- WPF
- Windows printing
- Win32 interop
- PowerShell APIs

Prefer Microsoft primary documentation for Windows-specific behavior.

## Verification

For new .NET code, expected verification will normally include:

    dotnet restore
    dotnet build
    dotnet test

Run the narrowest relevant tests first, then the broader suite.

Compiler warnings should be investigated rather than ignored.

## Git

- Work on the current feature branch.
- Keep changes focused.
- Do not mix unrelated cleanup with feature implementation.
- Do not commit, push, merge, tag, rebase, or force-reset unless explicitly requested.
- Never modify `.git` internals.

## Communication

When a task is ambiguous in a way that can materially affect Windows state, ask before applying the risky interpretation.

For routine implementation details with a safe and conventional choice, proceed and document the choice rather than repeatedly asking for confirmation.

## Workspace References

Consult these concise project-local guides rather than duplicating their details here:

- Active state & blockers: [docs/DEVELOPMENT_TRACKER.md](docs/DEVELOPMENT_TRACKER.md)
- Feature status (implementation vs acceptance): [docs/FEATURE_INVENTORY.md](docs/FEATURE_INVENTORY.md)
- Verification & VM acceptance gates: [docs/ACCEPTANCE_MATRIX.md](docs/ACCEPTANCE_MATRIX.md)
- Multi-agent workflow & Dynamic Workflows: [docs/AGENT_WORKFLOW.md](docs/AGENT_WORKFLOW.md)
- Toolchain, MCP, sandbox & optional tools: [docs/DEVELOPMENT_ENVIRONMENT.md](docs/DEVELOPMENT_ENVIRONMENT.md)
- Session handoff & startup checklist: [docs/HANDOFF.md](docs/HANDOFF.md)
- Persistent AAR lessons (read before related work): [docs/LESSONS.md](docs/LESSONS.md)