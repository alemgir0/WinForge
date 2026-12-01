---
name: winforge-feature-development
description: >-
  Deliver complete vertical features in WinForge v2 across domain contracts,
  Windows platform adapters, module services, WPF ViewModels/Views, automated
  tests, and documentation with observable acceptance gates. Use when
  implementing an approved v2 feature or milestone slice; do not use for
  bootstrap-only tasks or speculative unrequested abstractions.
---

# WinForge Feature Development

Implement complete, integrated vertical slices rather than disconnected skeletons, zero-byte placeholders, or speculative frameworks.

## Core Discipline

Adapted from `karpathy-guidelines`, `be-ambitious` (MIT, `dc116a3e`), and `unlazy` (MIT, `16671491`) without recursive loops or excessive fan-out:

1. **Better, not bigger**: Raise correctness, safety, and verification rigor — never add unrequested features, settings, or layers.
2. **Define observable acceptance gates before editing**: List concrete runnable checks (build 0 warnings/errors, unit tests, failure-path tests, architecture boundary check, UI/read-only verification) and an explicit stopping condition before writing code.
3. **Complete the vertical slice**: Wire Core contracts -> Platform adapter -> Module service -> App composition/ViewModel/View -> automated tests -> tracker/docs. Do not leave empty placeholder files or dead interfaces.
4. **Outside judge decides completion**: Never self-certify via prose. Pass deterministic build, analyzer, test, and independent review gates. Separate local verification from target/VM acceptance honestly.
5. **Respect ownership boundaries**: Report needed changes to shared files (`WinForge.Core`, `WinForge.slnx`, `Directory.Build.props`, `App.xaml.cs`, `MainWindow.xaml`, `MainWindowViewModel.cs`) to the Lead Engineer/Integrator when running in parallel.

## Execution Workflow

1. **Confirm approved scope**: Verify the feature's requirement source and status in [FEATURE_INVENTORY.md](../../../docs/FEATURE_INVENTORY.md) and [ROADMAP_V2.md](../../../docs/ROADMAP_V2.md). Check [LESSONS.md](../../../docs/LESSONS.md) for relevant prior lessons.
2. **Resolve contracts first**: Confirm strongly typed models, result diagnostics, `CancellationToken`, and `Detect -> Plan -> Backup -> Apply -> Verify -> Rollback` semantics for any state-mutating workflow.
3. **Four-pass implementation on each slice**:
   - Pass 1: Implement complete vertical functionality with zero placeholders.
   - Pass 2: Expert review of edge cases, native API contracts (verify via Microsoft Learn / Context7 MCP), cancellation, disposal, and error diagnostics.
   - Pass 3: Add deterministic unit/ViewModel/failure-path tests and run focused verification (`scripts/validate.ps1 -Level Module`).
   - Pass 4: Remove orphans/unused code, verify `git diff --check`, and update tracker/docs.
4. **Independent review & honest reporting**: Submit diff to read-only review (`independent-code-reviewer`, plus `security-reviewer` for security-sensitive code). Never report complete if any required gate is unmet, skipped, or awaiting VM validation.

For the layer-by-layer delivery checklist, read [references/vertical-slice-checklist.md](references/vertical-slice-checklist.md).
