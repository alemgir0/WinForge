---
name: winforge-engineering
description: Guides implementation and architecture work inside WinForge, including new modules, migration from PowerShell v1 to .NET 10, action workflows, rollback, diagnostics, testing, and module boundaries. Use for WinForge feature development, refactoring, architecture, and module design.
---

# WinForge Engineering

## Goal

Extend WinForge as a modular native Windows IT utility suite without destabilizing the existing PowerShell v1 implementation.

## Before Editing

1. Inspect the affected files and nearby architecture.
2. Determine whether the task belongs to:
   - existing PowerShell v1
   - new .NET v2
   - shared migration/infrastructure
3. Identify Windows state that could be affected.
4. Identify a verification method.
5. For substantial changes, describe the implementation plan before editing.

## Change Strategy

Prefer:

- narrow changes
- explicit contracts
- observable state
- reversible operations
- deterministic behavior
- testable platform boundaries

Avoid:

- repository-wide rewrites
- speculative plugin systems
- unnecessary dependency injection frameworks
- premature generic abstractions
- duplicated Windows access logic
- silent fallback behavior

## Action Model

Operations that mutate Windows state should conceptually expose:

### Detect
Read current state.

### Plan
Determine exactly what would change.

### Backup
Capture enough state to restore the previous configuration where practical.

### Apply
Perform the smallest required mutation.

### Verify
Read the state again and verify the requested result.

### Rollback
Restore the captured state when supported.

Not every operation needs six public methods, but implementations should preserve this lifecycle concept.

## Result Model

Windows operations should return structured diagnostic information rather than only true/false.

Useful information may include:

- operation name
- success/failure
- previous state
- resulting state
- Win32/PowerShell error
- human-readable diagnostic
- whether rollback is available
- whether elevation is required

Do not expose raw implementation exceptions directly to normal UI users.

## Architecture

Prefer dependency direction:

WinForge.App
    ->
WinForge.Modules.*
    ->
WinForge.Core
    <-
WinForge.Platform.Windows

Core should contain abstractions and domain models that are useful independent of a specific Windows implementation.

Platform.Windows owns operating-system integrations.

Feature modules compose those integrations into useful IT workflows.

## UI

The UI should expose intent, not API implementation details.

Prefer:

"Configure A4"
"Restart Print Spooler"
"Add TCP/IP Printer"

over:

"Set dmPaperSize field"
"Call SetPrinter level 2"

Advanced diagnostic views may expose underlying technical detail separately.

## Failure Handling

Windows administration frequently produces partial success.

Do not assume an operation is atomic.

When multiple mutations occur:

1. Track completed steps.
2. Stop safely on failure when appropriate.
3. Verify actual resulting state.
4. Offer rollback when safe.
5. Preserve useful diagnostic information.

## Testing

Separate code that decides *what should happen* from code that actually mutates Windows.

Unit tests should cover decision and transformation logic without requiring changes to the developer machine.

Integration tests that alter Windows state must be clearly marked and opt-in.

## Definition of Done

A feature is not complete until:

- it builds
- relevant tests pass
- failure paths have been considered
- privileged behavior is explicit
- Windows state changes are verified
- documentation is updated when behavior or architecture meaningfully changes
