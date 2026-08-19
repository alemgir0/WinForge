namespace WinForge.Core.Printing;

/// <summary>
/// Immutable, strongly-typed representation of a Windows printer queue.
/// </summary>
public sealed record PrinterQueueInfo
{
    public required string Name { get; init; }
    public string? ServerName { get; init; }
    public string? ShareName { get; init; }
    public string? PortName { get; init; }
    public string? DriverName { get; init; }
    public string? Location { get; init; }
    public string? Comment { get; init; }
    public string? PrintProcessor { get; init; }
    public string? DataType { get; init; }
    public bool IsDefault { get; init; }
    public bool IsShared { get; init; }
    public bool IsNetwork { get; init; }
    public bool IsLocal { get; init; }
    public PrinterQueueStatus Status { get; init; }
    public int JobCount { get; init; }
}
