namespace WinForge.Core.Printing;

/// <summary>
/// Immutable snapshot of a captured print job retrieved from the Windows print spooler via JOB_INFO_2.
/// </summary>
public sealed record PrinterJobSnapshot
{
    public required uint JobId { get; init; }
    public required string PrinterName { get; init; }
    public string? DocumentName { get; init; }
    public string? UserName { get; init; }
    public string? MachineName { get; init; }
    public string? DriverName { get; init; }
    public string? DataType { get; init; }
    public string? PrintProcessor { get; init; }
    public DateTimeOffset? SubmittedAt { get; init; }
    public string JobStatus { get; init; } = "Spooling";
    public uint SizeBytes { get; init; }
    public uint TotalPages { get; init; }
    public uint PagesPrinted { get; init; }
    public PrinterJobConfigurationSnapshot? Configuration { get; init; }
    public bool HasJobDevMode => Configuration?.HasDevMode == true;
    public string? CaptureWarning { get; init; }
}
