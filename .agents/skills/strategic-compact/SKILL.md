---
name: strategic-compact
description: >-
  Manage session context intentionally in Antigravity CLI/App using native
  context checks (/context, /usage) and phase-boundary compaction (/compact)
  after persisting durable state to workspace files. Use when switching
  development phases, after long debugging runs, or when context pressure rises.
license: MIT
metadata:
  origin: affaan-m/ecc
  upstream_commit: 4adeee6732a12d1540f49a4d50a38ce8c97f9a53
  upstream_path: skills/strategic-compact/SKILL.md
---

# Strategic Compaction & Context Budget

Preserve reasoning quality across long WinForge sessions by compacting at logical phase boundaries rather than mid-edit.

## Live Context Checks

- Do not estimate live token consumption by scanning files or running scripts.
- Direct the operator to Antigravity's native commands:
  - `/context` — inspect live context usage breakdown.
  - `/usage` — inspect current model quota usage.
  - `/compact [focus summary]` — compact conversation history intentionally.

## Phase-Boundary Decision Table

| Phase Transition | Compact? | Required Action Before Compacting |
| --- | --- | --- |
| Exploration -> Implementation | Yes | Record approved plan, file ownership, and acceptance gates in `docs/DEVELOPMENT_TRACKER.md` or task artifact |
| Debugging -> Next Feature | Yes | Record verified root cause/lesson in `docs/LESSONS.md` if applicable |
| Completed Feature Batch -> Next Batch | Yes | Update `docs/FEATURE_INVENTORY.md`, `docs/DEVELOPMENT_TRACKER.md`, and `docs/HANDOFF.md` |
| Mid-implementation / Active Multi-File Edit | No | Finish coherent slice and run focused build/tests first |
| After Failed Approach | Yes | Note why the approach failed so it is not repeated, then compact |

## What Survives Compaction

- **Persists**: `AGENTS.md`, repository files (`docs/DEVELOPMENT_TRACKER.md`, `docs/HANDOFF.md`, `docs/LESSONS.md`, `docs/ACCEPTANCE_MATRIX.md`), Git working-tree state.
- **Lost**: Transient file reads, raw terminal logs, intermediate hypotheses, unrecorded verbal decisions.

## Rules

- Always persist active plan state, open risks, and next exact verification commands to disk before recommending `/compact`.
- Offload heavy fan-out reviews or multi-module exploration to subagents or Dynamic Workflows so bulky tool outputs stay out of the coordinator's main context.
- Never install unreviewed global hooks or external token-proxy MCPs.
