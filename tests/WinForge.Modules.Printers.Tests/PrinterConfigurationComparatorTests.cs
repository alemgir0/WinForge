using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterConfigurationComparatorTests
{
    [Fact]
    public void CompareLayers_WhenAllLayersMatch_ReturnsConsistent()
    {
        var config = new PrinterConfigurationSnapshot
        {
            PrinterName = "TestPrinter",
            Paper = new PrinterPaperSize { RawKind = 9, Name = "A4 (210 × 297 mm)", IsStandard = true },
            InputSource = new PrinterInputSource { RawId = 15, StandardName = "Form Source", DriverName = "Automatically Select", IsStandard = true },
            MediaType = new PrinterMediaType { RawId = 1, StandardName = "Standard / Plain Paper", DriverName = "Plain", IsStandard = true },
            Duplex = PrinterDuplex.Vertical,
            Color = PrinterColorMode.Color
        };

        var ticketDiag = new PrintTicketDiagnosticsSnapshot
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
        };

        var caps = new PrinterCapabilitiesSnapshot
        {
            PrinterName = "TestPrinter",
            ReadyMediaForms = ["A4", "Letter"]
        };

        var comparisons = PrinterConfigurationComparator.CompareLayers(config, ticketDiag, caps);

        Assert.Equal(5, comparisons.Count);
        Assert.All(comparisons, c => Assert.Equal(ComparisonStatus.Consistent, c.Status));
    }

    [Fact]
    public void CompareLayers_WhenDevModeAndUserTicketDiffer_ReturnsDifferent()
    {
        var config = new PrinterConfigurationSnapshot
        {
            PrinterName = "TestPrinter",
            Paper = new PrinterPaperSize { RawKind = 9, Name = "A4 (210 × 297 mm)", IsStandard = true },
            InputSource = new PrinterInputSource { RawId = 15, StandardName = "Form Source", IsStandard = true },
            Duplex = PrinterDuplex.Simplex
        };

        var ticketDiag = new PrintTicketDiagnosticsSnapshot
        {
            DefaultPrintTicket = new PrintTicketSnapshot
            {
                PageMediaSize = "ISOA4",
                Duplexing = "OneSided",
                IsAvailable = true
            },
            UserPrintTicket = new PrintTicketSnapshot
            {
                PageMediaSize = "NorthAmericaLetter", // User has Letter while DEVMODE and Default have A4
                Duplexing = "TwoSidedLongEdge",
                IsAvailable = true
            }
        };

        var caps = new PrinterCapabilitiesSnapshot
        {
            PrinterName = "TestPrinter"
        };

        var comparisons = PrinterConfigurationComparator.CompareLayers(config, ticketDiag, caps);

        var paperComp = comparisons.First(c => c.FeatureName == "Paper Format");
        Assert.Equal(ComparisonStatus.Different, paperComp.Status);

        var duplexComp = comparisons.First(c => c.FeatureName == "Duplex Mode");
        Assert.Equal(ComparisonStatus.Different, duplexComp.Status);
    }

    [Fact]
    public void CompareLayers_WhenPrintTicketUnavailable_ReturnsUnavailable()
    {
        var config = new PrinterConfigurationSnapshot
        {
            PrinterName = "TestPrinter",
            Paper = new PrinterPaperSize { RawKind = 9, Name = "A4", IsStandard = true }
        };

        var caps = new PrinterCapabilitiesSnapshot { PrinterName = "TestPrinter" };

        var comparisons = PrinterConfigurationComparator.CompareLayers(config, null, caps);

        var paperComp = comparisons.First(c => c.FeatureName == "Paper Format");
        Assert.Equal(ComparisonStatus.Unavailable, paperComp.Status);
    }
}
