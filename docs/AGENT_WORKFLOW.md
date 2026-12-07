# WinForge v2 Multi-Agent Development Workflow

Defines how the **Gemini 4 Neon Orchestrator** (Lead Engineer & Integrator) coordinates custom subagents, Antigravity Dynamic Workflows (`/run-workflow`), Elephant Goldfish Model (EGM) reviews, and serial fallback execution.

## 1. Roles & Workspace Custom Subagents (`.agents/agents/`)

| Agent Name | Mode | Model Tier | Command Policy | Responsibility |
| --- | --- | --- | --- | --- |
| Lead Engineer / Integrator (Primary Session) | Read/Write | Gemini 4 Neon Orchestrator | `sandbox` | Scoping, shared-file ownership, wave dispatch, integration, final validation, tracker updates |
| `module-developer` | Read/Write | `inherit` | `sandbox` | End-to-end assigned module feature + unit tests within assigned paths |
| `windows-security-engineer` | Read/Write | `pro` | `sandbox` | Native Win32 security, ACL/token analysis, secure staging, Authenticode, M040A.1/M040B security work |
| `wpf-engineer` | Read/Write | `inherit` | `sandbox` | WPF Views/ViewModels, navigation, responsiveness, accessibility, `AutomationId`, safe UI verification |
| `test-engineer` | Read/Write | `inherit` | `sandbox` | xUnit v2 test suites, regression/failure paths, TRX analysis, `ACCEPTANCE_MATRIX.md` |
| `security-reviewer` | **Read-Only** | `pro` | `off` | Independent security audit of actual proposed diffs; no file edits, no shell execution |
| `independent-code-reviewer` | **Read-Only** | `pro` | `off` | Independent correctness, architecture, lifetime, test, and scope review; no file edits, no shell execution |
| `release-engineer` | Read/Write (prep only) | `inherit` | `sandbox` | Reproducible builds, dependency audits, overlay manifests, SHA-256 hashes (no deploy/install/tag/push) |

> **Discovery & Restart Note**: Antigravity CLI discovers `.agents/agents/<name>/agent.md` when starting a session or refreshing `/agents`. Restart `agy` after edits and verify all 7 roles appear under `/agents` (`agy agents`). Tool allowlists use verified CLI 1.5.20 identifiers (`read_file`, `write_file`, `edit_file`, `run_command`, `search_web` — MCP tool aliases `call_mcp_tool`/`list_resources`/`read_resource` are not in the subagent component registry and remain orchestrator-scoped). If opening in Antigravity IDE/App where editor tool names differ (`view_file`, `replace_file_content`), keep that surface difference in mind per `antigravity.google/docs/subagents`.

## 2. Standard 13-Step Feature Batch Sequence

1. **Discover approved requirements** from `docs/ROADMAP_V2.md`, `docs/FEATURE_INVENTORY.md`, and `docs/LESSONS.md`.
2. **Resolve shared contracts first** (Lead owns `WinForge.Core`, `WinForge.slnx`, `App.xaml.cs`, `MainWindow.xaml`, `MainWindowViewModel.cs`, shared resources, `Directory.Build.props`).
3. **Confirm clean committed Git baseline** before enabling any parallel write worktrees.
4. **Assign up to 3 independent tasks** with strictly disjoint `owned_paths` and explicit observable acceptance criteria + stopping conditions.
5. **Create isolated worktrees (`workspace="branch"`)** ONLY after baseline approval.
6. **Implement complete vertical slices** (no placeholders, no unrelated edits).
7. **Run focused safe tests** (`scripts/validate.ps1 -Level Fast` / `Module`) inside each worker's workspace and capture exact `git diff` + untracked file list BEFORE the worktree closes.
8. **Conduct independent read-only review** (`independent-code-reviewer`, plus `security-reviewer` for security-sensitive work) against the **actual captured diff**, never old `main`.
9. **Resolve all Critical/High/accepted findings** and re-verify.
10. **Integrate approved changes** into the primary working tree (Lead resolves any escalated shared-file wiring). Never delete a worker worktree before its changes and review evidence are preserved.
11. **Run solution-wide safe validation** (`pwsh -NoProfile -File scripts/validate.ps1 -Level FullSafe`).
12. **Update trackers & run AAR when warranted** (`docs/FEATURE_INVENTORY.md`, `docs/DEVELOPMENT_TRACKER.md`, `docs/ACCEPTANCE_MATRIX.md`, `docs/HANDOFF.md`; `winforge-aar` -> `docs/LESSONS.md` at meaningful checkpoints).
13. **Compact strategically (`/compact`)** before launching the next feature batch.

## 3. Dynamic Workflow Scripts (`scripts/workflows/`)

- **Feature Batch Orchestrator**: [feature-batch-workflow.py](../scripts/workflows/feature-batch-workflow.py)
  - Hard-blocks `workspace="branch"` unless `baseline_approved=True` AND `git status --porcelain` is clean.
  - Enforces `MAX_PARALLEL_WRITERS = 3` (project policy, not an Antigravity product limit).
  - Rejects tasks claiming Lead-owned shared files or overlapping paths.
  - Runs independent read-only reviewers over each worker's actual `diff_patch`.
- **Read-Only Diff Review** (safe immediately, even pre-checkpoint): [review-diff-workflow.py](../scripts/workflows/review-diff-workflow.py)
  - Runs `independent-code-reviewer` and `security-reviewer` in `parallel()` over the current working-tree diff or target file subset.

## 4. Serial Fallback Workflow (Zero Worktrees / Zero Custom Subagents Required)

Use whenever:
- The Git baseline checkpoint commit has **not** yet been created, OR
- Worktrees or custom subagents are unavailable, OR
- A task touches shared files across multiple layers.

Execution steps:
1. Run `feature-batch-workflow.py` with `"serial_fallback": true` (uses `pipeline()` with `workspace="inherit"`), **OR** execute tasks sequentially in the primary Orchestrator session:
   - Complete Task 1 -> run `scripts/validate.ps1 -Level Module` -> run read-only review (`review-diff-workflow.py` or fresh-context EGM `/egm:egm-review`) -> resolve findings -> update `docs/DEVELOPMENT_TRACKER.md`.
   - Proceed to Task 2 only after Task 1 passes all local gates.
2. Run `scripts/validate.ps1 -Level FullSafe` at the end of the batch.

## 5. Selective EGM & Swarm Policy

- **EGM (Elephant Goldfish Model)**: Use `/egm:egm-review <spec>` and `/egm:egm-drift-report docs/` selectively for architecture specs, M040B security design review, and roadmap drift audits. Never substitute EGM prose for automated tests or human security sign-off.
- **Swarm (`/swarm`)**: Avoid quota-heavy Swarm mode unless explicitly requested by the operator for a justified broad investigation. Prefer Dynamic Workflows and scoped subagents.
