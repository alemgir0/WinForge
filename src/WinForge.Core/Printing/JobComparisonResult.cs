namespace WinForge.Core.Printing;

/// <summary>
/// Status of a comparison between a captured print job and the known-good A4 baseline.
/// </summary>
public enum JobComparisonStatus
{
    Same = 0,
    Different = 1,
    Unknown = 2,
    Unavailable = 3
}

/// <summary>
/// Structured comparison item comparing a captured print job setting against the known-good A4 baseline.
/// </summary>
public sealed record JobComparisonResult
{
    public required string SettingName { get; init; }
    public required string KnownGoodA4Value { get; init; }
    public required string CapturedJobValue { get; init; }
    public JobComparisonStatus Status { get; init; }
    public string? Notes { get; init; }
}

/// <summary>
/// Overall result of an application job capture and baseline comparison session.
/// </summary>
public sealed record CapturedJobInspectionResult
{
    public PrinterJobSnapshot? Job { get; init; }
    public IReadOnlyList<JobComparisonResult> Comparisons { get; init; } = Array.Empty<JobComparisonResult>();
    public bool IsCaptured => Job != null;
    public bool IsCancelled { get; init; }
    public string? ErrorMessage { get; init; }
}
