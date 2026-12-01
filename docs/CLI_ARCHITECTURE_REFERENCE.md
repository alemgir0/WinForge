# WinForge Native CLI / Silent Mode — Architectural Reference

Architectural inspiration drawn from `HKUDS/CLI-Anything` (Apache-2.0, inspected commit `34f519533bc175d2fe287ab8316b0dd99bb9cc43`) for a **potential future native WinForge CLI** — **not** an external Python runtime dependency and **not** an expansion of current product scope.

> **Scope Status**: Checking `docs/ROADMAP_V2.md`, `README.md`, and `WinForge.ps1` confirms that neither legacy PowerShell v1 nor approved v2 `ROADMAP_V2.md` currently ships a Silent Mode or headless CLI. Implementation remains **`NotStarted`** pending explicit product approval.

## Target Architectural Principles (If Approved Later)

1. **Shared Application Services (Zero Duplicated Logic)**:
   - A future `src/WinForge.Cli/` console host (`net10.0-windows10.0.26100.0`) composes the exact same `WinForge.Core`, `WinForge.Platform.Windows`, and `WinForge.Modules.*` services used by `src/WinForge.App/` (WPF).
   - Never duplicate Win32 P/Invoke, Registry, Spooler, or package-trust logic in a separate wrapper script or Python harness.
2. **Structured Machine-Readable Read-Only Queries**:
   - Read-only subcommands (e.g., `winforge printers list --json`, `winforge apps inventory --json`, `winforge apps verify-package <path> --json`) emit versioned, deterministic JSON envelopes (`schemaType`, `schemaVersion`, `status`, `data`, `diagnostics`) alongside optional human-readable table output.
   - No silent state mutation or automatic elevation during read-only discovery.
3. **Explicit Authorization & Non-Bypassable Safety Gates for Mutations**:
   - Any state-mutating subcommand preserves `Detect -> Plan -> Backup -> Apply -> Verify -> Rollback`.
   - Default mode for mutations is `--plan` / `--dry-run`; applying changes requires explicit opt-in (`--apply` + explicit confirmation token for irreversible actions).
   - Security gates (such as `OfflineDeploymentSecurityPreflight` and fail-closed signer policy enforcement) live in `WinForge.Modules.*` / `WinForge.Core` so the CLI can never bypass WPF safety invariants.
4. **Stable Exit Codes & Schemas**:
   - `0`: Succeeded (or read-only query clean)
   - `1`: Operation/runtime failure
   - `2`: Invalid arguments / validation error
   - `3`: Denied / unauthorized / missing elevation (`Access Denied`, `IsDeploymentAuthorized=false`)
   - `4`: Partial success / verification mismatch (diagnostics present)
5. **No Arbitrary Shell Execution**:
   - Exposes only typed, allowlisted WinForge domain subcommands — never an arbitrary remote command proxy or shell passthrough.
