# SPEC (Design Only) — Slice C: SA03 / SA04 Runtime Capability Qualification

- **Status**: Design. No code in Faz 0. Implemented on a separate `fix/` branch before Faz 1.
- **Why the live Apps campaign is BLOCKED today**: `Capabilities.InvokeActionSemanticsVerified` is hard-coded `$false` (`scripts/ui-acceptance/UIAcceptance.Common.psm1`, baseline near the top, `InvokeActionFlagStatus = 'HELP_CONFIRMED_CURRENT_RUNTIME_UNVERIFIED'`). Overrides are honored only in `MOCK_SELF_TEST`. A LIVE run therefore always stops at the `APPS-CAPABILITY-GATE` pre-launch gate with `BLOCKED (ExitCode=2, SA03_INVOKE_ACTION_UNVERIFIED)` and never launches `WinForge.exe`. This is fail-closed by design, not an environment defect.

## Glossary (from script comments; previously undocumented)

| Term | Meaning |
| --- | --- |
| Slice A | Engine (`UIAcceptance.Common.psm1`) |
| Slice B | Apps adapter (`Test-AppsUI.ps1`, APP-01..08) |
| Slice C | Runtime capability qualification (this spec) |
| Slice D | Known AutomationId instrumentation gaps |
| Slice E | Logs and multi-module adapters (deferred) |
| SA01 | Build provenance; only `ControlledBuild` can be `formalG6Eligible` |
| SA02 | Logs navigation blocked |
| SA03 | `winapp ui invoke --action` semantics verified (Invoke / ExpandCollapse / Toggle patterns, no fallback) |
| SA04 | Screenshot surface isolation verified |
| SA05 | Evidence and pipe limits |
| SA06 | `winapp` SHA-256 provenance |
| SA07 | Exit-code precedence `10 > 1 > 2 > 3 > 0` |
| SA08 | Static adapter allowlist |
| SA09 | DPI |

## Requirements

1. **Operator qualification procedure** (Agent-01 VM, non-elevated desktop session, network `Offline`):
   - For `winapp 0.8.0` (pinned SHA-256), prove that `ui invoke --action invoke|expand|collapse|toggle-on|toggle-off` uses exactly the requested UIA pattern and never falls back to click/focus/keyboard (use a synthetic WPF fixture window, not WinForge).
   - SA04: prove that `--capture-screen` output contains only the target window surface (no other windows, no desktop).
   - If the import fixture is used: verify `#32770` Edit(1148) / Button(1) handling (`ModalDialogCliVerified`).
2. **Trusted qualification record**: a JSON record bound to the `winapp` SHA-256, the OS build and the qualification date; stored outside caller control (not a CLI flag, not an environment variable). LIVE mode reads it to set the capability flags; any mismatch keeps the flags `$false`.
3. **Negative controls**: a missing, tampered or SHA-mismatched record → BLOCKED (2); MOCK overrides are never honored in LIVE.
4. **Acceptance**: the live Apps campaign returns `REVIEW_REQUIRED (3)` or `PASS (0)` on Agent-01 with `formalG6Eligible: True` (ControlledBuild); the harness self-test stays green on PS 7 and PS 5.1.

## Faz 0 Evidence Required Instead

- `-PreflightOnly` → `PASS (ExitCode=0)`
- LIVE Apps → `BLOCKED (ExitCode=2, SA03_INVOKE_ACTION_UNVERIFIED)`, `WinForge.exe was not launched`
