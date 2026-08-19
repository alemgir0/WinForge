namespace WinForge.Core.Printing;

/// <summary>
/// Immutable representation of a requested diagnostic print job configuration.
/// </summary>
public sealed record DiagnosticPrintRequest
{
    public required string PrinterName { get; init; }
    public string Paper { get; init; } = "ISOA4";
    public PrinterOrientation Orientation { get; init; } = PrinterOrientation.Portrait;
    public PrinterDuplex Duplex { get; init; } = PrinterDuplex.Simplex;
    public string? InputSource { get; init; } = "AutoSelect";
    public string? MediaType { get; init; } = "AutoSelect";
    public int Copies { get; init; } = 1;

    public static DiagnosticPrintRequest CreateStandardA4(string printerName) => new()
    {
        PrinterName = printerName,
        Paper = "ISOA4",
        Orientation = PrinterOrientation.Portrait,
        Duplex = PrinterDuplex.Simplex,
        InputSource = "AutoSelect",
        MediaType = "AutoSelect",
        Copies = 1
    };
}
