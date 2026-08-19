namespace WinForge.Core.Printing;

/// <summary>
/// Status of a multi-layer diagnostic configuration comparison.
/// </summary>
public enum ComparisonStatus
{
    Consistent = 0,
    Different = 1,
    Unknown = 2,
    Unavailable = 3
}

/// <summary>
/// Represents a structured comparison of a single setting across DEVMODE, Queue Default PrintTicket, and User PrintTicket.
/// </summary>
public sealed record LayerComparisonItem
{
    public required string FeatureName { get; init; }
    public required string DevModeValue { get; init; }
    public required string DefaultPrintTicketValue { get; init; }
    public required string UserPrintTicketValue { get; init; }
    public ComparisonStatus Status { get; init; }
    public string? Notes { get; init; }
}
