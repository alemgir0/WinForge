namespace WinForge.Core.Printing;

/// <summary>
/// Defines an asynchronous, read-only contract for retrieving printer configuration, capabilities, and PrintTicket diagnostics.
/// </summary>
public interface IPrinterConfigurationProvider
{
    /// <summary>
    /// Asynchronously retrieves the current driver DEVMODE configuration snapshot for the specified printer.
    /// </summary>
    Task<PrinterConfigurationSnapshot> GetConfigurationAsync(string printerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously queries the driver hardware and feature capabilities for the specified printer and port.
    /// </summary>
    Task<PrinterCapabilitiesSnapshot> GetCapabilitiesAsync(string printerName, string? portName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously retrieves the read-only PrintTicket diagnostics (Queue Default, User PrintTicket, PrintCapabilities) for the specified printer.
    /// </summary>
    Task<PrintTicketDiagnosticsSnapshot> GetPrintTicketDiagnosticsAsync(string printerName, CancellationToken cancellationToken = default);
}
