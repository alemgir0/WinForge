# Vertical Slice Delivery Checklist

Use this checklist before marking any WinForge v2 feature slice ready for integration.

## 1. Domain Contracts (`WinForge.Core`)
- [ ] Strongly typed models and result types (no raw `Dictionary<string, object>` bags for domain state).
- [ ] Zero direct Win32 or WPF dependencies.
- [ ] Explicit status enums distinguishing `Unknown`, `Unavailable`, `Ambiguous`, `Denied`, `Failed`, and `Succeeded` where relevant.
- [ ] `CancellationToken` threaded through all I/O or potentially blocking operations.

## 2. Platform Adapter (`WinForge.Platform.Windows`)
- [ ] Managed .NET API -> Windows API -> CIM/PS -> isolated P/Invoke (`LibraryImport` / `SafeHandle`).
- [ ] Win32 error codes captured immediately and preserved in structured diagnostics.
- [ ] Narrow internal seam/interface enabling deterministic unit testing without mutating the dev machine.
- [ ] No silent fallback, no automatic UAC elevation, no blind writes.

## 3. Feature Service (`WinForge.Modules.*`)
- [ ] Pure orchestration/decision logic decoupled from direct OS mutations.
- [ ] Mutating actions preserve `Detect -> Plan -> Backup -> Apply -> Verify -> Rollback` concepts.
- [ ] Partial failures stop safely, verify resulting state, and preserve diagnostics.

## 4. Presentation (`WinForge.App`)
- [ ] Composition root wired cleanly in `App.xaml.cs` (no heavy DI/MVVM framework added without justification).
- [ ] ViewModel handles loading, empty, partial, error, and cancellation states off the UI dispatcher.
- [ ] Interactive controls expose stable `AutomationId` values for safe `winapp ui` verification.
- [ ] UI communicates user intent, not raw Win32 API calls or unhandled exception stack traces.

## 5. Verification & State Tracking
- [ ] Focused unit, ViewModel, and failure-path tests pass (`scripts/validate.ps1 -Level Fast` / `Module`).
- [ ] Zero compiler warnings, zero formatting/whitespace errors (`git diff --check`).
- [ ] `docs/FEATURE_INVENTORY.md`, `docs/DEVELOPMENT_TRACKER.md`, and `docs/ACCEPTANCE_MATRIX.md` reflect separate Implementation vs Acceptance status accurately.
