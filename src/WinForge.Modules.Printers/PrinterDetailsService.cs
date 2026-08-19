using WinForge.Core.Printing;

namespace WinForge.Modules.Printers;

/// <summary>
/// Service providing comprehensive read-only printer details, PrintTicket diagnostics, and layer comparison snapshots.
/// </summary>
public sealed class PrinterDetailsService
{
    private readonly IPrinterInventoryProvider _inventoryProvider;
    private readonly IPrinterConfigurationProvider _configurationProvider;

    public PrinterDetailsService(
        IPrinterInventoryProvider inventoryProvider,
        IPrinterConfigurationProvider configurationProvider)
    {
        _inventoryProvider = inventoryProvider ?? throw new ArgumentNullException(nameof(inventoryProvider));
        _configurationProvider = configurationProvider ?? throw new ArgumentNullException(nameof(configurationProvider));
    }

    /// <summary>
    /// Asynchronously retrieves full queue details, active DEVMODE configuration, supported capabilities,
    /// and PrintTicket diagnostics.
    /// </summary>
    /// <param name="printerName">The name of the printer queue.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A composite <see cref="PrinterDetailsSnapshot"/>.</returns>
    public async Task<PrinterDetailsSnapshot> GetPrinterDetailsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        // 1. Get queue inventory info
        var allPrinters = await _inventoryProvider.GetPrintersAsync(cancellationToken).ConfigureAwait(false);
        var queueInfo = allPrinters.FirstOrDefault(p => string.Equals(p.Name, printerName, StringComparison.OrdinalIgnoreCase));

        queueInfo ??= new PrinterQueueInfo
        {
            Name = printerName,
            Status = PrinterQueueStatus.None,
            JobCount = 0
        };

        // 2. Query active DEVMODE configuration (isolated with error handling)
        PrinterConfigurationSnapshot configSnapshot;
        try
        {
            configSnapshot = await _configurationProvider.GetConfigurationAsync(printerName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            configSnapshot = new PrinterConfigurationSnapshot
            {
                PrinterName = printerName,
                HasDevMode = false,
                DiagnosticWarnings = [$"Configuration query failed: {ex.Message}"]
            };
        }

        // 3. Query driver device capabilities (isolated with error handling)
        PrinterCapabilitiesSnapshot capsSnapshot;
        try
        {
            capsSnapshot = await _configurationProvider.GetCapabilitiesAsync(printerName, queueInfo.PortName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            capsSnapshot = new PrinterCapabilitiesSnapshot
            {
                PrinterName = printerName,
                DiagnosticWarnings = [$"Capabilities query failed: {ex.Message}"]
            };
        }

        // 4. Query PrintTicket diagnostics (isolated with error handling)
        PrintTicketDiagnosticsSnapshot? ticketSnapshot = null;
        try
        {
            ticketSnapshot = await _configurationProvider.GetPrintTicketDiagnosticsAsync(printerName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ticketSnapshot = new PrintTicketDiagnosticsSnapshot
            {
                DiagnosticWarnings = [$"PrintTicket query failed: {ex.Message}"]
            };
        }

        // 5. Enhance DEVMODE input source and media type with driver-provided names if available
        if (configSnapshot.InputSource != null && capsSnapshot.SupportedInputSources.Count > 0)
        {
            var matchedBin = capsSnapshot.SupportedInputSources.FirstOrDefault(b => b.RawId == configSnapshot.InputSource.RawId);
            if (matchedBin != null && !string.IsNullOrWhiteSpace(matchedBin.DriverName))
            {
                configSnapshot = configSnapshot with
                {
                    InputSource = configSnapshot.InputSource with { DriverName = matchedBin.DriverName }
                };
            }
        }

        if (configSnapshot.MediaType != null && capsSnapshot.SupportedMediaTypes.Count > 0)
        {
            var matchedMedia = capsSnapshot.SupportedMediaTypes.FirstOrDefault(m => m.RawId == configSnapshot.MediaType.RawId);
            if (matchedMedia != null && !string.IsNullOrWhiteSpace(matchedMedia.DriverName))
            {
                configSnapshot = configSnapshot with
                {
                    MediaType = configSnapshot.MediaType with { DriverName = matchedMedia.DriverName }
                };
            }
        }

        // 6. Compute multi-layer configuration comparison
        var comparisonItems = PrinterConfigurationComparator.CompareLayers(configSnapshot, ticketSnapshot, capsSnapshot);

        return new PrinterDetailsSnapshot
        {
            QueueInfo = queueInfo,
            Configuration = configSnapshot,
            Capabilities = capsSnapshot,
            PrintTicketDiagnostics = ticketSnapshot,
            ComparisonItems = comparisonItems
        };
    }
}
