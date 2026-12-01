# Upstream Skills & Toolchain Provenance Manifest

This file records the exact upstream repositories, verified Git commits or release tags, licenses, and installed workspace paths for curated third-party skills and adaptations in `.agents/skills/`.

## Curated Official .NET Skills (`dotnet/skills`)

- **Repository**: `https://github.com/dotnet/skills`
- **Pinned Commit**: `a273ceb823340c260b796ef49113b399430472a9` (2026-11-25)
- **License**: MIT License (Copyright .NET Foundation and Contributors)
- **Collections Used**: `dotnet`, `dotnet-test`, `dotnet-msbuild`, `dotnet-nuget`, `dotnet-diag`, `dotnet-advanced` (`dotnet-pinvoke` only)
- **Excluded**: `.NET 11`, `MAUI`, `Blazor`, `ASP.NET Core`, `EF Core`, `WinForms`, `dotnet-test-migration`, `writing-mstest-tests`, `mtp-hot-reload`, `microbenchmarking`, `android/apple symbolication`, `clr-activation-debugging`, host-specific `.claude-plugin` / `.cursor-plugin` / `.agent.md` manifests.

| Installed Skill | Upstream Path |
| --- | --- |
| `csharp-refactoring` | `plugins/dotnet/skills/csharp-refactoring` |
| `dotnet-breaking-changes` | `plugins/dotnet/skills/dotnet-breaking-changes` |
| `msbuild` | `plugins/dotnet/skills/msbuild` *(bundles binlog generation, binlog failure analysis, build perf, incremental build, and MSBuild antipatterns)* |
| `directory-build-organization` | `plugins/dotnet-msbuild/skills/directory-build-organization` |
| `run-tests` | `plugins/dotnet-test/skills/run-tests` |
| `filter-syntax` | `plugins/dotnet-test/skills/filter-syntax` |
| `code-testing` | `plugins/dotnet-test/skills/code-testing` |
| `coverage-analysis` | `plugins/dotnet-test/skills/coverage-analysis` |
| `test-anti-patterns` | `plugins/dotnet-test/skills/test-anti-patterns` |
| `testability-obstacle` | `plugins/dotnet-test/skills/testability-obstacle` |
| `convert-to-cpm` | `plugins/dotnet-nuget/skills/convert-to-cpm` |
| `analyzing-dotnet-performance` | `plugins/dotnet-diag/skills/analyzing-dotnet-performance` |
| `dotnet-trace-collect` | `plugins/dotnet-diag/skills/dotnet-trace-collect` |
| `dump-collect` | `plugins/dotnet-diag/skills/dump-collect` |
| `dotnet-pinvoke` | `plugins/dotnet-advanced/skills/dotnet-pinvoke` |

## Official Windows UI Automation Skill (`microsoft/winappCli`)

- **Repository**: `https://github.com/microsoft/winappCli`
- **Pinned Commit**: `7be4c9559209c2806585fdd7ec06fc6470b6bab8` (2026-11-29)
- **License**: MIT License (Copyright Microsoft Corporation and Contributors)
- **Installed Skill**: `winapp-ui-automation` (`plugins/winapp/skills/winapp-ui-automation`)
- **Local CLI Compatibility**: Verified against installed `winapp 0.8.0` via `winapp ui --help`.

## Selective External Methodology Adaptations

| Installed Skill / Target | Upstream Repository | Pinned Commit | License | Integration Mode |
| --- | --- | --- | --- | --- |
| `iterative-retrieval` | `https://github.com/affaan-m/ecc` | `4adeee6732a12d1540f49a4d50a38ce8c97f9a53` | MIT | Selective import (`skills/iterative-retrieval`), adapted for Antigravity subagents without ECC hooks/daemons |
| `strategic-compact` | `https://github.com/affaan-m/ecc` | `4adeee6732a12d1540f49a4d50a38ce8c97f9a53` | MIT | Selective adaptation (`skills/strategic-compact` + `context-budget` concepts) for Antigravity `/compact` & `/context`; Claude hooks/external MCPs excluded |
| `winforge-aar` | `https://github.com/coopersimson96/aar-loop` | `a7172d610760ba403af4cf3cb18dc0d895431b2e` | MIT | Workspace adaptation of `SKILL.md` & `scripts/append_lesson.py` with WinForge security/evidence guardrails |
| `winforge-security` (supplement) | `https://github.com/BehiSecc/VibeSec-Skill` | `1d5b2af0cbb52fe6867df3919d0597d90f1fedf6` | Apache-2.0 | Selective desktop-relevant secure-coding rules integrated; Microsoft Learn & native Win32 docs take precedence |
| `winforge-feature-development` & `AGENT_WORKFLOW.md` (principles) | `https://github.com/robonuggets/be-ambitious`, `https://github.com/Leonxlnx/unlazy` | `dc116a3ebd8cf772e4d0930626f67369bd60399d`, `16671491f6679ad9378f52604d3bc2415b4120c7` | MIT / MIT | Non-recursive completion & observable gate principles integrated; Claude stop-hooks & unbounded recursion excluded |

## Evaluated External Tools (Not Auto-Installed)

| Tool | Upstream Repository | Pinned Revision / Release | License | Status |
| --- | --- | --- | --- | --- |
| Elephant Goldfish Model (EGM) | `https://github.com/google/elephant-goldfish-model` | `46933754e63c0424daa9c270d7e0734245d79560` | Apache-2.0 | Already installed as Antigravity plugin (`egm-*` subagents active) |
| Sentrux | `https://github.com/sentrux/sentrux` | Release `v0.5.7` (`sentrux-windows-x86_64.exe` SHA-256 `40dd2e47804bf9f006015eb742abfe178a824f42d4a19eb00478a7d705697cac`) | MIT | Evaluated; awaiting operator approval & SHA-256 verified install for pilot |
| Understand-Anything | `https://github.com/Egonex-AI/Understand-Anything` | `b232f356446295e4eaa05b9b285e08ce5cd5e8a0` | MIT | Evaluated; blocked from auto-install (no `.xaml`/`.slnx` support, `pnpm` build + global App-folder junction installer) |
| CLI-Anything | `https://github.com/HKUDS/CLI-Anything` | `34f519533bc175d2fe287ab8316b0dd99bb9cc43` | Apache-2.0 | Architectural reference only (future native WinForge CLI design) |
| Microsoft SkillOpt | `https://github.com/microsoft/skillopt` | `6836eb22fdf3d0fe43f8988fbaa18e0349fc14c9` | MIT | Future optimization reference; local WinForge eval corpus prepared |
