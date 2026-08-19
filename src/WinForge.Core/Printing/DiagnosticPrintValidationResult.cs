namespace WinForge.Core.Printing;

/// <summary>
/// Status indicating whether the printer driver accepted, modified, or dropped a requested setting.
/// </summary>
public enum DiagnosticSettingAcceptanceStatus
{
    Accepted = 0,
    Modified = 1,
    Unsupported = 2,
    Unknown = 3
}

/// <summary>
/// Status of conflict resolution reported by PrintQueue.MergeAndValidatePrintTicket.
/// </summary>
public enum DiagnosticConflictStatus
{
    NoConflict = 0,
    ConflictResolved = 1,
    ValidationFailed = 2
}

/// <summary>
/// Comparison of a single setting between requested and driver-validated PrintTicket.
/// </summary>
public sealed record DiagnosticSettingComparison
{
    public required string SettingName { get; init; }
    public required string RequestedValue { get; init; }
    public required string ValidatedValue { get; init; }
    public DiagnosticSettingAcceptanceStatus Status { get; init; }
    public string? Notes { get; init; }
}

/// <summary>
/// Result of merging and validating a diagnostic print request against a print queue.
/// </summary>
public sealed record DiagnosticPrintValidationResult
{
    public required string PrinterName { get; init; }
    public bool IsValid { get; init; }
    public DiagnosticConflictStatus ConflictStatus { get; init; }
    public required DiagnosticPrintRequest Requested { get; init; }
    public DiagnosticPrintRequest? Validated { get; init; }
    public IReadOnlyList<DiagnosticSettingComparison> SettingComparisons { get; init; } = Array.Empty<DiagnosticSettingComparison>();
    public IReadOnlyList<string> ValidationWarnings { get; init; } = Array.Empty<string>();

    public bool HasModifiedOrUnsupportedSettings =>
        SettingComparisons.Any(s => s.Status is DiagnosticSettingAcceptanceStatus.Modified or DiagnosticSettingAcceptanceStatus.Unsupported);
}
