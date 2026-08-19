namespace WinForge.Core.Printing;

/// <summary>
/// Composite model containing queue inventory, current DEVMODE configuration, supported capabilities,
/// PrintTicket diagnostics, and multi-layer configuration comparison.
/// </summary>
public sealed record PrinterDetailsSnapshot
{
    public required PrinterQueueInfo QueueInfo { get; init; }
    public required PrinterConfigurationSnapshot Configuration { get; init; }
    public required PrinterCapabilitiesSnapshot Capabilities { get; init; }
    public PrintTicketDiagnosticsSnapshot? PrintTicketDiagnostics { get; init; }
    public IReadOnlyList<LayerComparisonItem> ComparisonItems { get; init; } = Array.Empty<LayerComparisonItem>();
}
