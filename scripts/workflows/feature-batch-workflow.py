"""WinForge v2 Multi-Agent Feature Batch Dynamic Workflow (Antigravity /run-workflow).

Orchestrates up to 3 concurrent write-enabled feature tasks (or serial fallback)
with exclusive Lead ownership of shared files, diff capture prior to worktree
cleanup, independent read-only code + security reviews over the actual diff,
and solution-wide safe validation.

Usage via Antigravity CLI / App:
  /run-workflow Run scripts/workflows/feature-batch-workflow.py with Args:
  {
    "baseline_approved": false,
    "serial_fallback": true,
    "tasks": [
      {
        "id": "T1",
        "title": "Example feature slice",
        "agent_type": "module-developer",
        "owned_paths": ["src/WinForge.Modules.Apps/...", "tests/WinForge.Modules.Apps.Tests/..."],
        "acceptance_criteria": ["Unit tests pass", "0 warnings"],
        "security_sensitive": false
      }
    ]
  }

Safety Policy:
- Parallel write-enabled worktrees (workspace="branch") are HARD-BLOCKED unless
  args["baseline_approved"] is explicitly True AND serial_fallback is False.
- Maximum concurrent write-enabled workers per wave is capped at 3.
- Shared files (WinForge.Core, WinForge.slnx, Directory.Build.props, NuGet.Config,
  App.xaml.cs, MainWindow.xaml, MainWindowViewModel.cs, shared WPF resources)
  remain exclusively owned by the Lead Engineer/Integrator.
"""

import json
import subprocess

MAX_PARALLEL_WRITERS = 3

SHARED_FILE_PREFIXES = (
    "src/WinForge.Core/",
    "WinForge.slnx",
    "Directory.Build.props",
    "Directory.Packages.props",
    "NuGet.Config",
    "global.json",
    "src/WinForge.App/App.xaml",
    "src/WinForge.App/App.xaml.cs",
    "src/WinForge.App/MainWindow.xaml",
    "src/WinForge.App/MainWindow.xaml.cs",
    "src/WinForge.App/ViewModels/MainWindowViewModel.cs",
)

WORKER_SCHEMA = {
    "type": "object",
    "properties": {
        "task_id": {"type": "string"},
        "status": {"type": "string", "enum": ["completed", "blocked", "needs_shared_contract"]},
        "modified_files": {"type": "array", "items": {"type": "string"}},
        "shared_contract_requests": {"type": "array", "items": {"type": "string"}},
        "focused_test_summary": {"type": "string"},
        "diff_patch": {"type": "string"},
        "notes": {"type": "string"},
    },
    "required": ["task_id", "status", "modified_files", "focused_test_summary", "diff_patch"],
}

REVIEW_SCHEMA = {
    "type": "object",
    "properties": {
        "reviewer": {"type": "string"},
        "verdict": {"type": "string", "enum": ["APPROVE", "APPROVE_WITH_NOTES", "CHANGES_REQUESTED"]},
        "findings": {
            "type": "array",
            "items": {
                "type": "object",
                "properties": {
                    "severity": {"type": "string", "enum": ["Critical", "High", "Medium", "Low"]},
                    "location": {"type": "string"},
                    "category": {"type": "string"},
                    "detail": {"type": "string"},
                    "fix": {"type": "string"},
                },
                "required": ["severity", "location", "category", "detail", "fix"],
            },
        },
        "residual_risks": {"type": "array", "items": {"type": "string"}},
    },
    "required": ["reviewer", "verdict", "findings"],
}


def check_git_baseline_clean() -> tuple[bool, str]:
    res = subprocess.run(
        ["git", "status", "--porcelain"],
        capture_output=True,
        text=True,
        check=False,
    )
    if res.returncode != 0:
        return False, f"git status failed: {res.stderr.strip()}"
    dirty = [line for line in res.stdout.splitlines() if line.strip()]
    return len(dirty) == 0, f"{len(dirty)} uncommitted path(s)"


def validate_tasks(tasks: list[dict]) -> None:
    seen_paths: dict[str, str] = {}
    for task in tasks:
        tid = task["id"]
        for path in task.get("owned_paths", []):
            norm = path.replace("\\", "/")
            for shared in SHARED_FILE_PREFIXES:
                if norm == shared or norm.startswith(shared):
                    raise ValueError(
                        f"Task {tid} claims shared file '{norm}'. "
                        "Shared files must remain exclusively owned by the Lead Engineer."
                    )
            if norm in seen_paths:
                raise ValueError(
                    f"Overlapping ownership on '{norm}' between {seen_paths[norm]} and {tid}."
                )
            seen_paths[norm] = tid


phase("Preflight & Baseline Gate")
tasks = args.get("tasks", [])
if not tasks:
    raise ValueError("Provide a non-empty 'tasks' list in workflow Args.")

validate_tasks(tasks)

baseline_approved = bool(args.get("baseline_approved", False))
serial_fallback = bool(args.get("serial_fallback", not baseline_approved))
is_clean, dirty_summary = check_git_baseline_clean()

if not serial_fallback:
    if not baseline_approved:
        raise RuntimeError(
            "BLOCKED: Parallel write worktrees require baseline_approved=True after operator Git checkpoint."
        )
    if not is_clean:
        raise RuntimeError(
            f"BLOCKED: Working tree is not clean ({dirty_summary}). "
            "Establish the approved Git baseline commit or run with serial_fallback=True."
        )

workspace_mode = "inherit" if serial_fallback else "branch"
log(
    f"Mode: {'SERIAL FALLBACK (inherit)' if serial_fallback else 'PARALLEL WORKTREES (branch)'}; "
    f"tasks={len(tasks)}; max_writers={MAX_PARALLEL_WRITERS}; git_clean={is_clean} ({dirty_summary})"
)


def build_worker_prompt(task: dict) -> str:
    owned = "\n".join(f"- {p}" for p in task.get("owned_paths", []))
    criteria = "\n".join(f"- {c}" for c in task.get("acceptance_criteria", []))
    return (
        f"Task {task['id']}: {task['title']}\n\n"
        f"Owned paths (ONLY edit these):\n{owned}\n\n"
        f"Acceptance criteria:\n{criteria}\n\n"
        "Rules:\n"
        "1. Do NOT edit shared files (WinForge.Core, WinForge.slnx, App.xaml.cs, MainWindow.xaml, "
        "MainWindowViewModel.cs, Directory.Build.props). Report any needed shared changes in shared_contract_requests.\n"
        "2. Do NOT set VM security opt-in env vars or run mutating OS/printer/installer operations.\n"
        "3. Run focused safe verification (pwsh -NoProfile -File scripts/test-safe.ps1 ...) and include results.\n"
        "4. Capture the exact unified diff (`git diff` + list of untracked files you created) into diff_patch "
        "BEFORE finishing so independent reviewers inspect your real diff before any worktree cleanup.\n"
        "5. Do NOT commit, push, or reset Git state."
    )


async def run_task_and_review(task: dict) -> dict:
    worker_type = task.get("agent_type", "module-developer")
    worker_result = await agent(
        build_worker_prompt(task),
        schema=WORKER_SCHEMA,
        role=f"Implement {task['id']} ({worker_type})",
        type_name=worker_type,
        workspace=workspace_mode,
        model="inherit",
    )

    review_prompt = (
        f"Independently review task {task['id']} ({task['title']}).\n"
        f"Modified files: {json.dumps(worker_result['modified_files'])}\n"
        f"Focused test summary: {worker_result['focused_test_summary']}\n"
        f"Proposed diff:\n```diff\n{worker_result['diff_patch'][:60000]}\n```\n"
        "Cite exact file:line locations for every finding. Do not edit files."
    )

    reviewers = [("independent-code-reviewer", "Code Review")]
    if task.get("security_sensitive", False):
        reviewers.append(("security-reviewer", "Security Review"))

    reviews = await parallel(
        reviewers,
        lambda pair: agent(
            review_prompt,
            schema=REVIEW_SCHEMA,
            role=f"{pair[1]} {task['id']}",
            type_name=pair[0],
            workspace="inherit",
            model="pro",
        ),
    )

    return {
        "task_id": task["id"],
        "worker": worker_result,
        "reviews": reviews,
    }


phase("Implementation & Independent Review")
results = []
if serial_fallback:
    results = await pipeline(tasks, run_task_and_review)
else:
    for start in range(0, len(tasks), MAX_PARALLEL_WRITERS):
        wave = tasks[start : start + MAX_PARALLEL_WRITERS]
        log(f"Launching wave {start // MAX_PARALLEL_WRITERS + 1}: {[t['id'] for t in wave]}")
        wave_results = await parallel(wave, run_task_and_review)
        results.extend(wave_results)

phase("Summary & Integration Handoff")
for item in results:
    verdicts = ", ".join(f"{r['reviewer']}={r['verdict']} ({len(r['findings'])} findings)" for r in item["reviews"])
    log(f"{item['task_id']}: worker={item['worker']['status']} | reviews=[{verdicts}]")

print(json.dumps({"mode": workspace_mode, "results": results}, indent=2))
