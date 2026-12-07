---
name: winforge-harness-iteration
description: Use when repeated WinForge review, handoff, validation or worker-routing failures justify testing one change to agent instructions on a fixed safe case. Inspired by Google Research Harness².
---

# WinForge harness iteration

Use an observed development failure to improve the next run. Read AGENTS.md and the relevant tracker, handoff and previous verification.

1. **Record the baseline.** Identify one repeatable failure. Use a current scoped diff, an existing safe case from `docs/SKILLOPT_EVAL_CORPUS.md`, or a small synthetic fixture. Record the base SHA or diff identity, model, settings, inputs and expected outcome.
2. **Propose one change.** Choose one small change to task framing, agent routing, skill instructions or the evidence record. During a read-only session, express the candidate in a prompt or report. Keep the same model and test input for both comparisons.
3. **Probe once.** Reuse comparable baseline evidence where possible. Run at most one bounded candidate probe and compare correct findings, missing evidence, false positives and available usage. Use existing safe checks. Record actual output and count. Mark the probe deferred if the model, quota or required fixture is unavailable.
4. **Adopt with evidence.** Keep a candidate only when it improves the chosen check without regressing safeguards or other required behavior. Write a concise lesson to `docs/LESSONS.md` when working in an authorized development session. Submit persistent changes to prompts, skills or role files for explicit operator review before applying them.

Scope this loop to improvements in the WinForge development workflow. Existing permission, sandbox, reviewer independence and release rules govern both runs. Repo and account permissions, hooks, MCP trust, deployment execution and VM gates are outside the experiment. Use stock Codex runtime and existing repository tools. See `docs/WINFORGE_CODEX_HARNESS.md` for the upstream reference and the verified offline example.
