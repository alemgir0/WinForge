namespace WinForge.Core.SystemHealth;

public enum TempCleanupScope
{
    UserTemp = 0,
    SystemTemp = 1,
    Both = 2
}

public sealed record TempCleanupPlanRequest(
    TempCleanupScope Scope,
    int MinimumAgeDays = 7);

public sealed record TempCleanupTargetPreview(
    string Label,
    string DirectoryPath,
    bool DirectoryExists,
    bool IsAccessible,
    bool RequiresElevation,
    int EligibleFileCount,
    long EligibleBytes,
    int SkippedReparseOrLockedCount,
    string? DiagnosticMessage = null);

public sealed record TempCleanupPlan(
    TempCleanupScope Scope,
    int MinimumAgeDays,
    DateTimeOffset CutoffUtc,
    bool CanApply,
    IReadOnlyList<string> ValidationErrors,
    IReadOnlyList<TempCleanupTargetPreview> Targets,
    long TotalEligibleBytes,
    int TotalEligibleFiles,
    string Summary);

public sealed record TempCleanupResult(
    bool Succeeded,
    bool IsPartial,
    int DeletedFileCount,
    long FreedBytes,
    int SkippedLockedOrAccessDeniedCount,
    int SkippedReparsePointCount,
    IReadOnlyList<SystemInventoryDiagnostic> Diagnostics,
    string Summary,
    DateTimeOffset CompletedAtUtc);

public enum SystemIntegrityCheckKind
{
    SfcVerifyOnly = 0,
    DismCheckHealth = 1
}

public sealed record SystemIntegrityCheckResult(
    SystemIntegrityCheckKind Kind,
    bool Executed,
    bool Succeeded,
    bool RequiresElevation,
    int? NativeExitCode,
    string Summary,
    string? OutputExcerpt,
    IReadOnlyList<SystemInventoryDiagnostic> Diagnostics,
    DateTimeOffset CompletedAtUtc);

public interface ISystemMaintenanceProvider
{
    Task<TempCleanupPlan> PlanTempCleanupAsync(
        TempCleanupPlanRequest request,
        CancellationToken cancellationToken = default);

    Task<TempCleanupResult> ExecuteTempCleanupAsync(
        TempCleanupPlan plan,
        CancellationToken cancellationToken = default);

    Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(
        SystemIntegrityCheckKind kind,
        CancellationToken cancellationToken = default);
}
