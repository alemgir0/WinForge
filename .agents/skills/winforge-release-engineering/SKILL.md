---
name: winforge-release-engineering
description: >-
  Prepare reproducible .NET 10 / WPF builds, dependency and NuGet vulnerability
  audits, version metadata, portable publish bundles, SHA-256 release
  manifests, overlay archives, and release-readiness assessments for WinForge.
  Use for release/packaging preparation; never execute installers, publish
  publicly, push Git tags, or conflate build success with production readiness.
---

# WinForge Release Engineering

Separate **build/package success** from **production release readiness**. Compiling and publishing cleanly never overrides unmet security, integration, or VM acceptance gates.

## Mandatory Release Checks

1. **Reproducible build baseline**:
   - Honor `global.json` (`10.0.303`, `latestPatch`, `allowPrerelease: false`), `Directory.Build.props` (`Deterministic=true`, `EnableNETAnalyzers=true`), and `NuGet.Config` (cleared official `nuget.org`).
   - Run `dotnet restore WinForge.slnx --disable-parallel -m:1` and `dotnet build WinForge.slnx --no-restore -m:1` expecting **0 warnings, 0 errors**.
2. **Dependency & vulnerability auditing**:
   - Run `scripts/security-audit.ps1` (`dotnet package list --vulnerable --include-transitive` and `--deprecated`, plus secret scan).
   - Never disable NuGet Audit (`NuGetAudit=false` is forbidden). If the vulnerability feed is offline/unreachable, report the audit status explicitly as **Unavailable**, never **Passed**.
3. **Publish & runtime payload integrity**:
   - Keep `publish/` and `dist/` excluded from Git staging.
   - Verify architecture-matched `Microsoft.Management.Deployment.dll`, `Microsoft.Management.Deployment.winmd`, and `WinGet-NOTICE.txt` accompany `WinForge.App` publish output for the chosen RID (`win-x64`, `win-x86`, `win-arm64`).
   - Generate deterministic SHA-256 manifests (`Get-FileHash -Algorithm SHA256`) for every portable distribution archive, VM overlay ZIP, and release artifact.
4. **Versioning & documentation hygiene**:
   - Verify `CHANGELOG.md`, `KNOWN_ISSUES.md`, `docs/RELEASE_CHECKLIST.md`, `docs/ACCEPTANCE_MATRIX.md`, and `MainWindowViewModel.AppVersion` match the release candidate scope honestly.
   - Keep legacy PowerShell v1 packaging (`tools/package-release.ps1`) separate and compatible with PowerShell 5.1.
5. **Authorization boundaries**:
   - Never execute installers, sign with production keys, create Git tags, commit, push, or upload release assets without explicit operator authorization.
