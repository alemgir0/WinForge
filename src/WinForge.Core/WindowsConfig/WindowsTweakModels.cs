using WinForge.Core.Remediation;

namespace WinForge.Core.WindowsConfig;

public enum TweakRiskLevel
{
    Safe = 0,
    Advanced = 1
}

public enum TweakScope
{
    User = 0,
    Machine = 1
}

public enum RegistryHiveScope
{
    CurrentUser = 0,
    LocalMachine = 1
}

public enum TweakRegistryValueKind
{
    DWord = 0,
    String = 1
}

public enum TweakRevertMode
{
    RestorePrevious = 0,
    UseDefaultValue = 1,
    DeleteValue = 2,
    DeleteKeyIfCreated = 3
}

public enum TweakComplianceStatus
{
    Applied = 0,
    NotApplied = 1,
    PartiallyApplied = 2,
    Unsupported = 3,
    AccessDenied = 4
}

public sealed record TweakRegistryAction(
    RegistryHiveScope Hive,
    string KeyPath,
    string ValueName,
    TweakRegistryValueKind ValueKind,
    string DesiredSerializedValue,
    TweakRevertMode RevertMode,
    string? DefaultSerializedValue = null);

public sealed record WindowsTweakDefinition(
    string Id,
    string Name,
    string Description,
    string Category,
    TweakRiskLevel RiskLevel,
    TweakScope Scope,
    bool EnabledByDefault,
    int MinBuild,
    int MaxBuild,
    IReadOnlyList<string> SupportedEditions,
    bool RequiresAdmin,
    bool RequiresExplorerRestart,
    bool RequiresReboot,
    IReadOnlyList<TweakRegistryAction> Actions);

public sealed record WindowsTweakPreset(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> TweakIds);

public sealed record RegistryValueSnapshot(
    RegistryHiveScope Hive,
    string KeyPath,
    string ValueName,
    bool KeyExists,
    bool ValueExists,
    string? SerializedValue,
    TweakRegistryValueKind ValueKind,
    bool AccessDenied = false);

public sealed record TweakDetectionState(
    WindowsTweakDefinition Definition,
    TweakComplianceStatus ComplianceStatus,
    bool IsApplicable,
    string? InapplicableReason,
    IReadOnlyList<RegistryValueSnapshot> ObservedSnapshots);

public sealed record WindowsEnvironmentContext(
    int OsBuild,
    string OsEdition,
    bool IsAdministrator);

public sealed record WindowsConfigDiagnostic(
    string Code,
    string Message,
    string? Target = null,
    int? ErrorCode = null);

public sealed record WindowsTweakDetectionResult(
    WindowsEnvironmentContext Environment,
    IReadOnlyList<TweakDetectionState> Tweaks,
    bool IsPartial,
    IReadOnlyList<WindowsConfigDiagnostic> Diagnostics,
    DateTimeOffset DetectedAtUtc);

public sealed record WindowsTweakBackup(
    string TweakId,
    string TweakName,
    IReadOnlyList<RegistryValueSnapshot> PreviousSnapshots,
    DateTimeOffset CapturedAtUtc);

public sealed record WindowsTweakPlan(
    IReadOnlyList<string> RequestedTweakIds,
    WindowsEnvironmentContext Environment,
    bool CanApply,
    bool RequiresElevation,
    bool RequiresExplorerRestart,
    bool RequiresReboot,
    IReadOnlyList<string> ValidationErrors,
    IReadOnlyList<RemediationPlanItem> PlanItems,
    IReadOnlyList<WindowsTweakBackup> BackupPreviews,
    string Summary);

public sealed record WindowsTweakApplyResult(
    bool Succeeded,
    RemediationVerificationStatus VerificationStatus,
    IReadOnlyList<WindowsTweakBackup> Backups,
    IReadOnlyList<TweakDetectionState> PostApplyStates,
    IReadOnlyList<WindowsConfigDiagnostic> Diagnostics,
    string Summary,
    DateTimeOffset CompletedAtUtc);

public sealed record WindowsTweakRollbackResult(
    bool Succeeded,
    RemediationVerificationStatus VerificationStatus,
    RemediationRollbackStatus RollbackStatus,
    IReadOnlyList<TweakDetectionState> PostRollbackStates,
    IReadOnlyList<WindowsConfigDiagnostic> Diagnostics,
    string Summary,
    DateTimeOffset CompletedAtUtc);

public interface IWindowsRegistryStore
{
    WindowsEnvironmentContext GetEnvironmentContext();

    RegistryValueSnapshot ReadValue(RegistryHiveScope hive, string keyPath, string valueName, TweakRegistryValueKind expectedKind);

    void WriteValue(RegistryHiveScope hive, string keyPath, string valueName, TweakRegistryValueKind kind, string serializedValue);

    void DeleteValue(RegistryHiveScope hive, string keyPath, string valueName);

    void DeleteSubKeyTreeIfCreated(RegistryHiveScope hive, string keyPath);
}

public interface IWindowsTweakProvider
{
    Task<WindowsTweakDetectionResult> DetectAsync(
        IReadOnlyList<WindowsTweakDefinition> catalog,
        CancellationToken cancellationToken = default);

    Task<WindowsTweakPlan> PlanAsync(
        IReadOnlyList<WindowsTweakDefinition> selectedTweaks,
        CancellationToken cancellationToken = default);

    Task<WindowsTweakApplyResult> ApplyAsync(
        WindowsTweakPlan plan,
        IReadOnlyList<WindowsTweakDefinition> selectedTweaks,
        CancellationToken cancellationToken = default);

    Task<WindowsTweakRollbackResult> RollbackAsync(
        IReadOnlyList<WindowsTweakBackup> backups,
        IReadOnlyList<WindowsTweakDefinition> catalog,
        CancellationToken cancellationToken = default);
}
