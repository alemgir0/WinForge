namespace WinForge.Core.Printing;

/// <summary>
/// Immutable snapshot of hardware and driver capabilities for a printer device.
/// </summary>
public sealed record PrinterCapabilitiesSnapshot
{
    public required string PrinterName { get; init; }
    public IReadOnlyList<PrinterPaperSize> SupportedPaperSizes { get; init; } = Array.Empty<PrinterPaperSize>();
    public IReadOnlyList<PrinterInputSource> SupportedInputSources { get; init; } = Array.Empty<PrinterInputSource>();
    public IReadOnlyList<PrinterMediaType> SupportedMediaTypes { get; init; } = Array.Empty<PrinterMediaType>();
    public IReadOnlyList<string> ReadyMediaForms { get; init; } = Array.Empty<string>();
    public bool? SupportsDuplex { get; init; }
    public bool? SupportsColor { get; init; }
    public bool? SupportsCollate { get; init; }
    public int? MaxCopies { get; init; }
    public IReadOnlyList<string> DiagnosticWarnings { get; init; } = Array.Empty<string>();
}
