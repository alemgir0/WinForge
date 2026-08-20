using WinForge.Core.Remediation;

namespace WinForge.Core.Printing;

/// <summary>
/// A read-only pre-execution remediation plan outlining the deletion of a Windows printer queue.
/// </summary>
public sealed record PrinterRemovalPlan
{
    public required string PrinterName { get; init; }
    public string? DriverName { get; init; }
    public string? PortName { get; init; }
    public string? PrintProcessor { get; init; }
    public string? DataType { get; init; }
    public bool IsDefault { get; init; }
    public int ActiveJobCount { get; init; }
    public bool CanApply { get; init; }
    public IReadOnlyList<RemediationPlanItem> PlannedChanges { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Assessment { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Captured pre-removal informational snapshot of printer queue metadata.
/// Note: Automatic rollback/restoration is explicitly unsupported.
/// </summary>
public sealed record PrinterRemovalBackup
{
    public required string PrinterName { get; init; }
    public string? DriverName { get; init; }
    public string? PortName { get; init; }
    public string? PrintProcessor { get; init; }
    public string? DataType { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public string? ConfigurationSummary { get; init; }
}

/// <summary>
/// Result of executing a printer queue deletion, including verification status.
/// </summary>
public sealed record PrinterRemovalApplyResult
{
    public bool Success { get; init; }
    public required string PrinterName { get; init; }
    public PrinterRemovalBackup? Backup { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;
    public RemediationRollbackStatus RollbackStatus => RemediationRollbackStatus.Unavailable;
    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Defines the contract for planning and safely executing Windows printer queue removal.
/// </summary>
public interface IPrinterRemovalProvider
{
    Task<PrinterRemovalPlan> PlanPrinterRemovalAsync(string printerName, CancellationToken cancellationToken = default);
    Task<PrinterRemovalApplyResult> ApplyPrinterRemovalAsync(PrinterRemovalPlan plan, CancellationToken cancellationToken = default);
}
