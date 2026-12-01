---
name: winforge-code-review
description: >-
  Conduct independent, read-only engineering code reviews of WinForge diffs
  covering architecture boundaries, Windows security, correctness, native API
  usage, race conditions, resource lifetime, regression risks, test
  completeness, error handling, and scope control. Use before integrating any
  feature or fix; always cite exact file paths and line numbers.
---

# WinForge Independent Code Review

Review the **actual proposed diff** (working tree, branch diff, or worktree diff), never only `HEAD` or an outdated summary. Operate read-only by default.

## Mandatory Review Dimensions

1. **Architecture & Dependencies**: Verify strict layering (`App -> Modules.* -> Core <- Platform.Windows`). Flag any Win32/WPF leakage into `WinForge.Core`, circular references, speculative frameworks, or unauthorized edits to shared files.
2. **Security & Fail-Closed Behavior**: Verify untrusted input validation, path/reparse/ADS/ZIP checks, `ArgumentList` process execution, creation-time ACLs, fail-closed error paths, and zero weakening of deployment-disabled or VM-only boundaries.
3. **Correctness & Native API Usage**: Check Win32 P/Invoke signatures, Unicode entry points, `SetLastError`, error code capture, structure layouts, sharing vs ACL semantics, and verify unfamiliar Windows APIs against Microsoft Learn MCP.
4. **Concurrency, Races & TOCTOU**: Check check-then-act filesystem races, UI dispatcher blocking (`.Result`/`.Wait()`), `async void`, missing `CancellationToken` propagation, and re-entrant commands.
5. **Resource Lifetime**: Verify deterministic disposal (`using` / `try-finally`) for `SafeHandle`, `FileStream`, `RegistryKey`, `CancellationTokenSource`, COM wrappers, and owned temp/staging leases.
6. **Error Handling & Diagnostics**: Ensure partial failures stop safely, preserve structured diagnostics, and never leak raw unhandled exceptions or secrets to UI/logs.
7. **Test Completeness & Evidence**: Verify failure paths, boundary values, cancellation, cleanup assertions, and that skipped/VM-only tests are never misrepresented as passing proof.
8. **Scope & Hygiene**: Flag unintended edits to unrelated modules, PowerShell v1 compatibility breaks (no PS 7-only syntax in v1), dead placeholders, or unrequested refactors.

## Required Finding Format

Order findings by severity (`Critical`, `High`, `Medium`, `Low`). Every finding **must** include:
- Exact path and line range (`path/to/File.cs:L42-L58`)
- Category (Security, Correctness, Architecture, Concurrency, Lifetime, Tests, Scope)
- Concrete defect / failure mechanism (not vague style commentary)
- Minimal actionable fix and required verification check

If no defects are found, explicitly state what diff/files were inspected, what verification checks were reviewed, and any residual risks or untested target-environment boundaries.
