"""WinForge Read-Only Diff Review Dynamic Workflow (Antigravity /run-workflow).

Safe to run BEFORE or AFTER the baseline Git checkpoint. Captures the current
working-tree or target-path diff and runs read-only Independent Code Reviewer
and Security Reviewer agents in parallel against the actual proposed diff.

Optional Args:
  {
    "paths": ["src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs"],
    "include_security_review": true,
    "code_reviewer_type": "independent-code-reviewer",
    "security_reviewer_type": "security-reviewer"
  }
"""

import json
import subprocess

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
        "files_reviewed": {"type": "array", "items": {"type": "string"}},
        "residual_risks": {"type": "array", "items": {"type": "string"}},
    },
    "required": ["reviewer", "verdict", "findings", "files_reviewed"],
}

phase("Collect Actual Diff")
target_paths = args.get("paths", [])
include_security = bool(args.get("include_security_review", True))

diff_cmd = ["git", "diff", "--"] + target_paths if target_paths else ["git", "diff"]
diff_proc = subprocess.run(diff_cmd, capture_output=True, text=True, check=False)
status_proc = subprocess.run(["git", "status", "--short"], capture_output=True, text=True, check=False)

diff_text = diff_proc.stdout
status_text = status_proc.stdout
log(f"Collected diff ({len(diff_text)} chars); target_paths={target_paths or ['<working-tree>']}")

ALLOWED_CODE_REVIEWERS = {"independent-code-reviewer", "winforge-code-reviewer-ro"}
ALLOWED_SECURITY_REVIEWERS = {"security-reviewer", "winforge-security-reviewer-ro"}

phase("Parallel Read-Only Review")
code_reviewer_type = str(args.get("code_reviewer_type") or "independent-code-reviewer")
security_reviewer_type = str(args.get("security_reviewer_type") or "security-reviewer")
if code_reviewer_type not in ALLOWED_CODE_REVIEWERS:
    raise ValueError(f"Disallowed code_reviewer_type '{code_reviewer_type}'; must be a read-only reviewer.")
if security_reviewer_type not in ALLOWED_SECURITY_REVIEWERS:
    raise ValueError(f"Disallowed security_reviewer_type '{security_reviewer_type}'; must be a read-only reviewer.")
review_specs = [(code_reviewer_type, "Independent Code Review")]
if include_security:
    review_specs.append((security_reviewer_type, "Independent Security Review"))

prompt = (
    "Inspect the actual WinForge changes below (read full files with read_file as needed; "
    "do NOT edit files or run commands).\n\n"
    f"Target paths filter: {json.dumps(target_paths)}\n"
    f"Git status summary:\n```text\n{status_text[:8000]}\n```\n\n"
    f"Tracked unified diff (truncated at 60k chars if large):\n```diff\n{diff_text[:60000]}\n```\n\n"
    "Cite exact path:line for every finding and verify fail-closed boundaries."
)

reviews = await parallel(
    review_specs,
    lambda spec: agent(
        prompt,
        schema=REVIEW_SCHEMA,
        role=spec[1],
        type_name=spec[0],
        workspace="inherit",
        model="pro",
    ),
)

phase("Aggregate Verdicts")
for r in reviews:
    log(f"{r['reviewer']}: {r['verdict']} ({len(r['findings'])} finding(s))")

print(json.dumps({"reviews": reviews}, indent=2))
