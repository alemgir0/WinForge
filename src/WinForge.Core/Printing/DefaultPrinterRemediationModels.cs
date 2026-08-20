using WinForge.Core.Remediation;

namespace WinForge.Core.Printing;

/// <summary>
/// A read-only pre-execution remediation plan outlining changes required to set a printer as the default queue.
/// </summary>
public sealed record DefaultPrinterRemediationPlan
{
    public required string TargetPrinterName { get; init; }
    public string? CurrentDefaultPrinterName { get; init; }
    public bool IsAlreadyDefault { get; init; }
    public bool CanApply { get; init; }
    public IReadOnlyList<RemediationPlanItem> PlannedChanges { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Assessment { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Captured pre-change state used to restore previous default printer configuration upon rollback.
/// </summary>
public sealed record DefaultPrinterRemediationBackup
{
    public required string TargetPrinterName { get; init; }
    public string? PreviousDefaultPrinterName { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Result of applying a default printer remediation plan, including verification status and captured rollback backup.
/// </summary>
public sealed record DefaultPrinterApplyResult
{
    private readonly RemediationRollbackStatus? _rollbackStatus;

    public bool Success { get; init; }
    public required string TargetPrinterName { get; init; }
    public string? PreviousDefaultPrinterName { get; init; }
    public string? ActiveDefaultPrinterName { get; init; }
    public DefaultPrinterRemediationBackup? Backup { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;

    public RemediationRollbackStatus RollbackStatus
    {
        get => _rollbackStatus ?? ((Success && Backup != null && !string.IsNullOrWhiteSpace(Backup.PreviousDefaultPrinterName))
            ? RemediationRollbackStatus.Available
            : RemediationRollbackStatus.Unavailable);
        init => _rollbackStatus = value;
    }

    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
    public bool CanRollback => Success && Backup != null && !string.IsNullOrWhiteSpace(Backup.PreviousDefaultPrinterName);
}

/// <summary>
/// Result of executing a rollback operation to restore previous default printer configuration.
/// </summary>
public sealed record DefaultPrinterRollbackResult
{
    public bool Success { get; init; }
    public required string TargetPrinterName { get; init; }
    public string? RestoredPrinterName { get; init; }
    public string? ActiveDefaultPrinterName { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;
    public RemediationRollbackStatus RollbackStatus { get; init; } = RemediationRollbackStatus.Unavailable;
    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Defines the contract for planning, applying, and rolling back default printer configuration on Windows.
/// </summary>
public interface IDefaultPrinterRemediationProvider
{
    Task<DefaultPrinterRemediationPlan> PlanSetDefaultAsync(string printerName, CancellationToken cancellationToken = default);
    Task<DefaultPrinterApplyResult> ApplySetDefaultAsync(DefaultPrinterRemediationPlan plan, CancellationToken cancellationToken = default);
    Task<DefaultPrinterRollbackResult> RollbackSetDefaultAsync(DefaultPrinterRemediationBackup backup, CancellationToken cancellationToken = default);
}
