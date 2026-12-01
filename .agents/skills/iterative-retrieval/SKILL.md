---
name: iterative-retrieval
description: >-
  Progressively refine codebase context retrieval across at most three bounded
  passes (Dispatch -> Evaluate -> Refine -> Loop). Use when a subagent or lead
  agent starts a task with incomplete knowledge of relevant files, symbols, or
  module terminology and needs focused high-signal context without flooding the
  context window.
license: MIT
metadata:
  origin: affaan-m/ecc
  upstream_commit: 4adeee6732a12d1540f49a4d50a38ce8c97f9a53
  upstream_path: skills/iterative-retrieval/SKILL.md
---

# Iterative Retrieval

Solve the subagent context problem by refining search scope progressively instead of reading entire directories up front.

## When to Activate

- Starting a delegated subagent task in an unfamiliar WinForge module.
- Discovering where a contract, provider, ViewModel, or test seam lives before editing.
- Avoiding context bloat when broad searches return too many candidate files.

## 4-Phase Bounded Loop (Max 3 Cycles)

1. **DISPATCH**: Run a broad keyword/path search targeting the expected layer (`src/WinForge.Core/`, `src/WinForge.Modules.*/`, `src/WinForge.Platform.Windows/`, `src/WinForge.App/`, `tests/`).
2. **EVALUATE**: Score each candidate file by relevance:
   - **High (0.8-1.0)**: Directly defines or implements the contract, behavior, or test under change.
   - **Medium (0.5-0.7)**: Adjacent pattern, shared model, or composition root wiring (`App.xaml.cs`, `MainWindowViewModel.cs`).
   - **Low/None (<0.5)**: Exclude immediately; do not read further.
   - Explicitly list what context is still missing (interface definition, native P/Invoke wrapper, existing fake, test fixture).
3. **REFINE**: Update keywords using exact codebase identifiers found in cycle 1 (for example, `IRemediationLifecycle`, `StagingSecurityVmEnvironment`, `AsyncRelayCommand`) and exclude low-relevance folders (`bin/`, `obj/`, `TestResults/`, `publish/`).
4. **LOOP**: Stop as soon as you hold the high-relevance files covering every missing gap, or after **3 cycles** maximum.

## Guardrails

- Prefer 3-5 exact high-relevance files over 15 tangentially related files.
- Never load generated binaries, `TestResults/*.trx`, or unrelated modules during discovery.
- Record the exact resolved file paths in the handoff or task summary so reviewers inspect the same files.
