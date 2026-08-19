using WinForge.Core.Printing;

namespace WinForge.Modules.Printers.Tests.Fakes;

internal sealed class FakePrinterConfigurationProvider : IPrinterConfigurationProvider
{
    public PrinterConfigurationSnapshot? ConfigSnapshot { get; set; }
    public PrinterCapabilitiesSnapshot? CapsSnapshot { get; set; }
    public PrintTicketDiagnosticsSnapshot? PrintTicketSnapshot { get; set; }
    public Exception? ConfigException { get; set; }
    public Exception? CapsException { get; set; }
    public Exception? TicketException { get; set; }

    public Task<PrinterConfigurationSnapshot> GetConfigurationAsync(string printerName, CancellationToken cancellationToken = default)
    {
        if (ConfigException != null)
        {
            return Task.FromException<PrinterConfigurationSnapshot>(ConfigException);
        }

        return Task.FromResult(ConfigSnapshot ?? new PrinterConfigurationSnapshot
        {
            PrinterName = printerName,
            HasDevMode = true,
            Orientation = PrinterOrientation.Portrait,
            Paper = new PrinterPaperSize { RawKind = 9, Name = "A4", IsStandard = true },
            InputSource = new PrinterInputSource { RawId = 15, StandardName = "Form Source", IsStandard = true },
            MediaType = new PrinterMediaType { RawId = 1, StandardName = "Standard / Plain Paper", IsStandard = true },
            Duplex = PrinterDuplex.Vertical,
            Color = PrinterColorMode.Color,
            Copies = 1
        });
    }

    public Task<PrinterCapabilitiesSnapshot> GetCapabilitiesAsync(string printerName, string? portName, CancellationToken cancellationToken = default)
    {
        if (CapsException != null)
        {
            return Task.FromException<PrinterCapabilitiesSnapshot>(CapsException);
        }

        return Task.FromResult(CapsSnapshot ?? new PrinterCapabilitiesSnapshot
        {
            PrinterName = printerName,
            SupportsDuplex = true,
            SupportsColor = true,
            MaxCopies = 999,
            ReadyMediaForms = ["A4"],
            SupportedInputSources =
            [
                new() { RawId = 15, StandardName = "Form Source", DriverName = "Automatically Select", IsStandard = true }
            ],
            SupportedMediaTypes =
            [
                new() { RawId = 1, StandardName = "Standard / Plain Paper", DriverName = "Plain Paper", IsStandard = true }
            ]
        });
    }

    public Task<PrintTicketDiagnosticsSnapshot> GetPrintTicketDiagnosticsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        if (TicketException != null)
        {
            return Task.FromException<PrintTicketDiagnosticsSnapshot>(TicketException);
        }

        return Task.FromResult(PrintTicketSnapshot ?? new PrintTicketDiagnosticsSnapshot
        {
            DefaultPrintTicket = new PrintTicketSnapshot
            {
                PageMediaSize = "ISOA4",
                PageMediaType = "Plain",
                InputBin = "AutoSelect",
                Duplexing = "TwoSidedLongEdge",
                OutputColor = "Color",
                IsAvailable = true
            },
            UserPrintTicket = new PrintTicketSnapshot
            {
                PageMediaSize = "ISOA4",
                PageMediaType = "Plain",
                InputBin = "AutoSelect",
                Duplexing = "TwoSidedLongEdge",
                OutputColor = "Color",
                IsAvailable = true
            }
        });
    }
}
