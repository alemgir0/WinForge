namespace WinForge.Core.Printing;

/// <summary>
/// Immutable snapshot of the current driver/DEVMODE configuration for a printer queue.
/// </summary>
public sealed record PrinterConfigurationSnapshot
{
    public required string PrinterName { get; init; }
    public PrinterOrientation Orientation { get; init; } = PrinterOrientation.Unknown;
    public PrinterPaperSize? Paper { get; init; }
    public PrinterInputSource? InputSource { get; init; }
    public PrinterMediaType? MediaType { get; init; }
    public PrinterDuplex Duplex { get; init; } = PrinterDuplex.Unknown;
    public PrinterColorMode Color { get; init; } = PrinterColorMode.Unknown;
    public int? Copies { get; init; }
    public int? Scale { get; init; }
    public string? PrintQuality { get; init; }
    public int? YResolution { get; init; }
    public string? FormName { get; init; }
    public DevModeFields Fields { get; init; } = DevModeFields.None;
    public int PublicDevModeSize { get; init; }
    public int DriverPrivateDataSize { get; init; }
    public bool HasDevMode { get; init; }
    public IReadOnlyList<string> DiagnosticWarnings { get; init; } = Array.Empty<string>();
}
