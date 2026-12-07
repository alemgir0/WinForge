namespace WinForge.Core.Apps;

public enum InstallerLaunchKind
{
    MsiExec,
    DirectExecutable,
    Unsupported
}

public enum OfflineDeploymentPlanItemStatus
{
    EligibleForDryRunOnly,
    RecipeNotApproved,
    UnsupportedInstallerType,
    PackageNotTrusted,
    BlockedExecutionDisabled
}

public sealed record ApprovedInstallerRecipe(
    string PackageId,
    string DisplayName,
    string ApprovedInstallerType,
    InstallerLaunchKind LaunchKind,
    IReadOnlyList<string> QuietArguments,
    IReadOnlyList<int> ExpectedSuccessExitCodes,
    bool RequiresElevation,
    bool AllowsRollback,
    string SecurityReviewNotes)
{
    public bool IsExecutionEnabled => false;
}

public sealed record OfflineDeploymentDryRunItem(
    string PackageId,
    string DisplayName,
    string? PinnedVersion,
    string? InstallerType,
    string? RelativeFilePath,
    string? ExpectedSha256,
    ApprovedInstallerRecipe? MatchedRecipe,
    OfflineDeploymentPlanItemStatus Status,
    bool WouldRequireElevation,
    bool RollbackSupported,
    IReadOnlyList<string> Blockers,
    string Summary);

public sealed record OfflineDeploymentDryRunPlan(
    string PackagePath,
    DateTimeOffset PlannedAtUtc,
    OfflineDeploymentSecurityPreflightResult SecurityPreflight,
    IReadOnlyList<OfflineDeploymentDryRunItem> Items,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics,
    string ExecutionGateReason)
{
    public bool CanApply => false;
    public bool IsDeploymentAuthorized => false;
    public int RecipeMatchedCount => Items.Count(i => i.MatchedRecipe is not null);
    public int BlockedItemCount => Items.Count;
}

public sealed record OfflineDeploymentExecutionAttemptResult(
    bool Executed,
    bool IsDeploymentAuthorized,
    string BlockCode,
    string Message,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics);

public interface IOfflineDeploymentRecipeRegistry
{
    IReadOnlyList<ApprovedInstallerRecipe> GetAllRecipes();

    ApprovedInstallerRecipe? FindApprovedRecipe(string packageId, string? installerType);
}
