namespace WinForge.Core.Printing;

/// <summary>
/// A single planned setting modification or preservation within an A4 remediation plan.
/// </summary>
public sealed record A4SettingPlanItem
{
    public required string Layer { get; init; }
    public required string SettingName { get; init; }
    public required string CurrentValue { get; init; }
    public required string TargetValue { get; init; }
    public bool WillChange { get; init; }
    public string ActionLabel { get; init; } = "Preserve";
    public string? Notes { get; init; }
}

/// <summary>
/// A read-only pre-execution remediation plan outlining changes required to configure A4 printing defaults.
/// </summary>
public sealed record A4RemediationPlan
{
    public required string PrinterName { get; init; }
    public bool IsA4Supported { get; init; }
    public bool IsAlreadyA4 { get; init; }
    public bool CanApply { get; init; }
    public string DetectedPaperSize { get; init; } = "Unknown";
    public short? DetectedPaperCode { get; init; }
    public string TargetPaperSize { get; init; } = "A4 (210 × 297 mm)";
    public string? DetectedInputSource { get; init; }
    public short? DetectedInputSourceCode { get; init; }
    public string? DetectedMediaType { get; init; }
    public uint? DetectedMediaTypeCode { get; init; }
    public string? DetectedDuplex { get; init; }
    public IReadOnlyList<A4SettingPlanItem> PlannedChanges { get; init; } = Array.Empty<A4SettingPlanItem>();
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Captured pre-change state used to restore previous user/queue printing configuration upon rollback.
/// </summary>
public sealed record A4RemediationBackup
{
    public required string PrinterName { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public byte[]? PreviousDevModeBytes { get; init; }
    public string? PreviousUserPrintTicketXml { get; init; }
    public string? PreviousDefaultPrintTicketXml { get; init; }
    public string PreviousPaperSummary { get; init; } = string.Empty;
}

/// <summary>
/// Result of applying an A4 remediation plan, including verification status and captured rollback backup.
/// </summary>
public sealed record A4RemediationApplyResult
{
    public bool Success { get; init; }
    public required string PrinterName { get; init; }
    public IReadOnlyList<string> AppliedLayers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> FailedLayers { get; init; } = Array.Empty<string>();
    public A4RemediationBackup? Backup { get; init; }
    public bool IsVerified { get; init; }
    public IReadOnlyList<A4SettingPlanItem> VerificationDetails { get; init; } = Array.Empty<A4SettingPlanItem>();
    public string Message { get; init; } = string.Empty;
    public bool CanRollback => Success && Backup != null;
}

/// <summary>
/// Result of executing a rollback operation to restore previous configuration state.
/// </summary>
public sealed record A4RemediationRollbackResult
{
    public bool Success { get; init; }
    public required string PrinterName { get; init; }
    public IReadOnlyList<string> RestoredLayers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> FailedLayers { get; init; } = Array.Empty<string>();
    public bool IsVerified { get; init; }
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Defines the contract for planning, applying, and rolling back A4 default configuration on a printer queue.
/// </summary>
public interface IPrinterA4RemediationProvider
{
    Task<A4RemediationPlan> PlanA4RemediationAsync(string printerName, CancellationToken cancellationToken = default);
    Task<A4RemediationApplyResult> ApplyA4RemediationAsync(A4RemediationPlan plan, CancellationToken cancellationToken = default);
    Task<A4RemediationRollbackResult> RollbackA4RemediationAsync(A4RemediationBackup backup, CancellationToken cancellationToken = default);
}
