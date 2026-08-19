using WinForge.Core.Printing;
using WinForge.Modules.Printers;
using WinForge.Modules.Printers.Tests.Fakes;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterDetailsServiceTests
{
    [Fact]
    public async Task GetPrinterDetailsAsync_SuccessfulRetrieval_CombinesQueueConfigCapabilitiesAndPrintTicket()
    {
        var queue = new PrinterQueueInfo
        {
            Name = "Canon MF750C",
            DriverName = "Canon Generic Plus",
            PortName = "WSD-1234",
            Status = PrinterQueueStatus.None,
            JobCount = 1
        };

        var config = new PrinterConfigurationSnapshot
        {
            PrinterName = "Canon MF750C",
            HasDevMode = true,
            Orientation = PrinterOrientation.Portrait,
            Paper = new PrinterPaperSize { RawKind = 9, Name = "A4", IsStandard = true },
            InputSource = new PrinterInputSource { RawId = 15, StandardName = "Form Source", IsStandard = true },
            MediaType = new PrinterMediaType { RawId = 1, StandardName = "Standard / Plain Paper", IsStandard = true },
            Duplex = PrinterDuplex.Vertical,
            Color = PrinterColorMode.Color,
            Copies = 1
        };

        var caps = new PrinterCapabilitiesSnapshot
        {
            PrinterName = "Canon MF750C",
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
                new() { RawId = 1, StandardName = "Standard / Plain Paper", DriverName = "Plain Paper 1", IsStandard = true }
            ]
        };

        var inventory = new FakePrinterInventoryProvider([queue]);
        var configProvider = new FakePrinterConfigurationProvider
        {
            ConfigSnapshot = config,
            CapsSnapshot = caps
        };

        var service = new PrinterDetailsService(inventory, configProvider);

        var details = await service.GetPrinterDetailsAsync("Canon MF750C");

        Assert.NotNull(details);
        Assert.Equal("Canon MF750C", details.QueueInfo.Name);
        Assert.Equal("Canon Generic Plus", details.QueueInfo.DriverName);
        Assert.Equal("WSD-1234", details.QueueInfo.PortName);
        Assert.True(details.Configuration.HasDevMode);
        Assert.Equal(PrinterOrientation.Portrait, details.Configuration.Orientation);
        Assert.Equal(PrinterDuplex.Vertical, details.Configuration.Duplex);
        Assert.True(details.Capabilities.SupportsDuplex);
        Assert.True(details.Capabilities.SupportsColor);

        // Driver name enrichment from capabilities
        Assert.Equal("Automatically Select", details.Configuration.InputSource?.DriverName);
        Assert.Equal("Plain Paper 1", details.Configuration.MediaType?.DriverName);

        // PrintTicket diagnostics and comparisons
        Assert.NotNull(details.PrintTicketDiagnostics);
        Assert.True(details.PrintTicketDiagnostics.IsAvailable);
        Assert.NotEmpty(details.ComparisonItems);
    }

    [Fact]
    public async Task GetPrinterDetailsAsync_WhenConfigurationThrows_IsolatesErrorInWarnings()
    {
        var queue = new PrinterQueueInfo
        {
            Name = "HP LaserJet",
            DriverName = "HP Universal Print Driver",
            PortName = "IP_10.0.0.5",
            Status = PrinterQueueStatus.None,
            JobCount = 0
        };

        var inventory = new FakePrinterInventoryProvider([queue]);
        var configProvider = new FakePrinterConfigurationProvider
        {
            ConfigException = new InvalidOperationException("Spooler RPC failed")
        };

        var service = new PrinterDetailsService(inventory, configProvider);

        var details = await service.GetPrinterDetailsAsync("HP LaserJet");

        Assert.NotNull(details);
        Assert.Equal("HP LaserJet", details.QueueInfo.Name);
        Assert.False(details.Configuration.HasDevMode);
        Assert.Single(details.Configuration.DiagnosticWarnings);
        Assert.Contains("Spooler RPC failed", details.Configuration.DiagnosticWarnings[0]);
        // Capabilities still succeeded
        Assert.True(details.Capabilities.SupportsDuplex);
    }

    [Fact]
    public async Task GetPrinterDetailsAsync_WhenCapabilitiesThrows_IsolatesErrorInWarnings()
    {
        var queue = new PrinterQueueInfo
        {
            Name = "HP LaserJet",
            DriverName = "HP Universal Print Driver",
            PortName = "IP_10.0.0.5",
            Status = PrinterQueueStatus.None,
            JobCount = 0
        };

        var inventory = new FakePrinterInventoryProvider([queue]);
        var configProvider = new FakePrinterConfigurationProvider
        {
            CapsException = new InvalidOperationException("Driver DeviceCapabilities returned error")
        };

        var service = new PrinterDetailsService(inventory, configProvider);

        var details = await service.GetPrinterDetailsAsync("HP LaserJet");

        Assert.NotNull(details);
        Assert.Equal("HP LaserJet", details.QueueInfo.Name);
        Assert.True(details.Configuration.HasDevMode);
        Assert.Single(details.Capabilities.DiagnosticWarnings);
        Assert.Contains("DeviceCapabilities returned error", details.Capabilities.DiagnosticWarnings[0]);
    }
}
