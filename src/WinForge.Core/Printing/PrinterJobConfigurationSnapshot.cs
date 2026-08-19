namespace WinForge.Core.Printing;

/// <summary>
/// Immutable snapshot of the spool-level DEVMODE configuration attached to a specific print job.
/// </summary>
public sealed record PrinterJobConfigurationSnapshot
{
    public string? Paper { get; init; }
    public short? PaperCode { get; init; }
    public string? FormName { get; init; }
    public string? MediaType { get; init; }
    public uint? MediaTypeCode { get; init; }
    public string? InputSource { get; init; }
    public short? InputSourceCode { get; init; }
    public PrinterOrientation Orientation { get; init; } = PrinterOrientation.Unknown;
    public PrinterDuplex Duplex { get; init; } = PrinterDuplex.Unknown;
    public PrinterColorMode Color { get; init; } = PrinterColorMode.Unknown;
    public int? Copies { get; init; }
    public int? Scale { get; init; }
    public DevModeFields Fields { get; init; } = DevModeFields.None;
    public int PublicDevModeSize { get; init; }
    public int DriverPrivateDataSize { get; init; }
    public bool HasDevMode { get; init; }
}
