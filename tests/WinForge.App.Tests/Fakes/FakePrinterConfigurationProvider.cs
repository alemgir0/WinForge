using WinForge.Core.Printing;

namespace WinForge.App.Tests.Fakes;

public sealed class FakePrinterConfigurationProvider : IPrinterConfigurationProvider
{
    public PrinterConfigurationSnapshot? ConfigSnapshot { get; set; }
    public PrinterCapabilitiesSnapshot? CapsSnapshot { get; set; }
    public PrintTicketDiagnosticsSnapshot? PrintTicketSnapshot { get; set; }
    public Exception? ExceptionToThrow { get; set; }

    public Task<PrinterConfigurationSnapshot> GetConfigurationAsync(string printerName, CancellationToken cancellationToken = default)
    {
        if (ExceptionToThrow != null)
        {
            return Task.FromException<PrinterConfigurationSnapshot>(ExceptionToThrow);
        }

        return Task.FromResult(ConfigSnapshot ?? new PrinterConfigurationSnapshot
        {
            PrinterName = printerName,
            HasDevMode = true,
            Orientation = PrinterOrientation.Portrait,
            Paper = new PrinterPaperSize { RawKind = 9, Name = "A4", WidthTenthsOfMm = 2100, LengthTenthsOfMm = 2970, IsStandard = true },
            InputSource = new PrinterInputSource { RawId = 15, StandardName = "Form Source", DriverName = "Automatically Select", IsStandard = true },
            MediaType = new PrinterMediaType { RawId = 1, StandardName = "Standard / Plain Paper", DriverName = "Plain 1", IsStandard = true },
            Duplex = PrinterDuplex.Vertical,
            Color = PrinterColorMode.Color,
            Copies = 1,
            PublicDevModeSize = 220,
            DriverPrivateDataSize = 1024,
            Fields = DevModeFields.Orientation | DevModeFields.PaperSize | DevModeFields.DefaultSource | DevModeFields.MediaType | DevModeFields.Duplex | DevModeFields.Color
        });
    }

    public Task<PrinterCapabilitiesSnapshot> GetCapabilitiesAsync(string printerName, string? portName, CancellationToken cancellationToken = default)
    {
        if (ExceptionToThrow != null)
        {
            return Task.FromException<PrinterCapabilitiesSnapshot>(ExceptionToThrow);
        }

        return Task.FromResult(CapsSnapshot ?? new PrinterCapabilitiesSnapshot
        {
            PrinterName = printerName,
            SupportsDuplex = true,
            SupportsColor = true,
            SupportsCollate = true,
            MaxCopies = 999,
            ReadyMediaForms = ["A4", "Letter"],
            SupportedPaperSizes =
            [
                new() { RawKind = 9, Name = "A4", WidthTenthsOfMm = 2100, LengthTenthsOfMm = 2970, IsStandard = true },
                new() { RawKind = 1, Name = "Letter", WidthTenthsOfMm = 2159, LengthTenthsOfMm = 2794, IsStandard = true }
            ],
            SupportedInputSources =
            [
                new() { RawId = 15, StandardName = "Form Source", DriverName = "Automatically Select", IsStandard = true },
                new() { RawId = 1, StandardName = "Upper / Tray 1", DriverName = "Tray 1", IsStandard = true }
            ],
            SupportedMediaTypes =
            [
                new() { RawId = 1, StandardName = "Standard / Plain Paper", DriverName = "Plain 1", IsStandard = true }
            ]
        });
    }

    public Task<PrintTicketDiagnosticsSnapshot> GetPrintTicketDiagnosticsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        if (ExceptionToThrow != null)
        {
            return Task.FromException<PrintTicketDiagnosticsSnapshot>(ExceptionToThrow);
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
