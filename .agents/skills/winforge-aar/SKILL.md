---
name: winforge-aar
description: >-
  Run a structured After Action Review (AAR) at meaningful WinForge engineering
  checkpoints (completed milestones, failed experiments, or security/build
  incidents), deduplicate concrete checkable lessons into docs/LESSONS.md, and
  propose human-reviewed updates to skills or rules. Do not run after trivial
  tool calls, never promote unconfirmed hypotheses, and never weaken security
  constraints or mandatory acceptance criteria.
license: MIT
metadata:
  origin: coopersimson96/aar-loop
  upstream_commit: a7172d610760ba403af4cf3cb18dc0d895431b2e
---

# WinForge After Action Review (AAR)

Workspace adaptation of `coopersimson96/aar-loop` (MIT, pinned commit `a7172d610760ba403af4cf3cb18dc0d895431b2e`) tailored to WinForge's evidence and safety rules.

## When to Run

Run **only** at meaningful engineering checkpoints:
- After completing a milestone or feature batch.
- After a significant failed experiment, build/test surprise, or native Windows API mismatch.
- After resolving a security finding or VM acceptance investigation.

Do **not** run after trivial edits or routine single tool calls.

## The 4 AAR Questions (Answer Concisely & Honestly)

1. **Expected behavior**: What was supposed to happen?
2. **Actual behavior**: What actually happened (including partial completions, silent gaps, or workarounds)?
3. **Root cause or remaining uncertainty**: What exact mechanism caused the difference? Clearly label unverified hypotheses as *uncertain* rather than fact.
4. **Concrete preventive rule**: What exact rule, check, command, or pattern should be kept or changed next time?

## Required Fields per Entry in `docs/LESSONS.md`

Every persisted lesson must be **concrete and checkable** (naming a specific API, tool, file, flag, error code, or condition — never vague prose like "be more careful"):
- **Expected**
- **Actual**
- **Root Cause / Uncertainty**
- **Preventive Rule**
- **Files / Evidence** (exact file paths, commits, or TRX/log references)
- **Applicable Future Tasks** (comma-separated tags/domains)

## Mandatory Guardrails

1. **Deduplicate first**: Run `python .agents/skills/winforge-aar/scripts/append_lesson.py --list` (or with `--tag <tag>`) before adding a new entry.
2. **No unconfirmed hypotheses as permanent rules**: Unverified theories may be noted under *Uncertainty*, never promoted into permanent rules or skill edits until empirically verified.
3. **Human review before skill/rule changes**: Present any proposed edit to `AGENTS.md`, `SKILL.md`, or hooks as a short numbered Fix Plan (exact target file + exact edit) and wait for operator approval.
4. **Security & acceptance floor is immutable**: An AAR reflection must **never** weaken Windows security invariants, bypass sandboxing, relax fail-closed checks, or redefine mandatory VM acceptance criteria.

## Helper Script Usage (Stdlib Only)

```powershell
# Inspect existing lessons before recording
python .agents/skills/winforge-aar/scripts/append_lesson.py --list
python .agents/skills/winforge-aar/scripts/append_lesson.py --list --tag security

# Append a verified lesson to docs/LESSONS.md
python .agents/skills/winforge-aar/scripts/append_lesson.py `
  --rule "Request FILE_LIST_DIRECTORY (0x20081) on staging directory guard handles." `
  --expected "Directory guard without FILE_SHARE_DELETE blocks parent rename with Win32 error 32." `
  --actual "Metadata-only open (0x20080) allowed unpinned directory rename." `
  --root-cause "Windows share-access check requires data/list access, not metadata-only attributes." `
  --evidence "src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs; docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md" `
  --tasks "win32-staging,security-guards,m040a1"
```
