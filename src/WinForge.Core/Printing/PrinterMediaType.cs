namespace WinForge.Core.Printing;

/// <summary>
/// Immutable representation of a printer media type (paper type),
/// distinguishing Win32 standard semantic names, raw DWORD IDs, and driver-reported display names.
/// </summary>
public sealed record PrinterMediaType
{
    public required uint RawId { get; init; }
    public required string StandardName { get; init; }
    public string? DriverName { get; init; }
    public bool IsStandard { get; init; }

    /// <summary>
    /// Preferred display name: uses driver-provided name if available, otherwise falls back to standard semantic name.
    /// </summary>
    public string DisplayName => !string.IsNullOrWhiteSpace(DriverName) ? DriverName : StandardName;
}
