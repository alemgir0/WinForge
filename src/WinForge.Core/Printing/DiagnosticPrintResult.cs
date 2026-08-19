namespace WinForge.Core.Printing;

/// <summary>
/// Result of submitting a diagnostic print job to a print queue.
/// </summary>
public sealed record DiagnosticPrintResult
{
    public required string PrinterName { get; init; }
    public required string JobName { get; init; }
    public bool IsSuccess { get; init; }
    public string? ErrorMessage { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public DiagnosticPrintValidationResult? ValidationResult { get; init; }
}
