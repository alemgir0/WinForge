using WinForge.App.Presentation;
using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.Tests.ViewModels;

public sealed class PrinterDetailsViewModelTests
{
    [Fact]
    public async Task LoadDetailsAsync_SuccessfullyPopulatesPropertiesAndComparisons()
    {
        var printerName = "Canon MF750C II Series";
        var queue = new PrinterQueueInfo
        {
            Name = printerName,
            DriverName = "Canon Generic Plus PCL6",
            PortName = "WSD-ee88a81b-a496-4eb9-bf2f-8700938b81ee",
            Status = PrinterQueueStatus.None,
            JobCount = 2,
            IsDefault = true,
            Location = "Office 2B",
            PrintProcessor = "winprint",
            DataType = "RAW"
        };

        var config = new PrinterConfigurationSnapshot
        {
            PrinterName = printerName,
            Orientation = PrinterOrientation.Portrait,
            Paper = new PrinterPaperSize
            {
                RawKind = 9,
                Name = "A4 (210 × 297 mm)",
                WidthTenthsOfMm = 2100,
                LengthTenthsOfMm = 2970,
                IsStandard = true
            },
            FormName = "A4",
            InputSource = new PrinterInputSource
            {
                RawId = 15,
                StandardName = "Form Source",
                DriverName = null, // Will be enriched from driver capabilities
                IsStandard = true
            },
            MediaType = new PrinterMediaType
            {
                RawId = 1,
                StandardName = "Standard / Plain Paper",
                DriverName = null,
                IsStandard = true
            },
            Duplex = PrinterDuplex.Vertical,
            Color = PrinterColorMode.Color,
            Copies = 1,
            Scale = 100,
            PrintQuality = "600 DPI",
            Fields = DevModeFields.Orientation | DevModeFields.PaperSize | DevModeFields.FormName | DevModeFields.DefaultSource | DevModeFields.MediaType | DevModeFields.Duplex | DevModeFields.Color | DevModeFields.Copies,
            PublicDevModeSize = 220,
            DriverPrivateDataSize = 4096,
            HasDevMode = true
        };

        var caps = new PrinterCapabilitiesSnapshot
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
                new() { RawId = 257, StandardName = "Custom / Driver defined (ID 257)", DriverName = "Tray 1", IsStandard = false }
            ],
            SupportedMediaTypes =
            [
                new() { RawId = 1, StandardName = "Standard / Plain Paper", DriverName = "Plain Paper 1", IsStandard = true }
            ]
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

        var inventory = new FakePrinterInventoryProvider([queue]);
        var configProvider = new FakePrinterConfigurationProvider
        {
            ConfigSnapshot = config,
            CapsSnapshot = caps,
            PrintTicketSnapshot = ticketDiag
        };

        var detailsService = new PrinterDetailsService(inventory, configProvider);

        bool backInvoked = false;
        var vm = new PrinterDetailsViewModel(detailsService, printerName, onBack: () => backInvoked = true);

        Assert.Equal(printerName, vm.PrinterName);
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);

        await vm.LoadDetailsAsync();

        Assert.NotNull(vm.Snapshot);
        Assert.True(vm.IsDefault);
        Assert.Equal("Ready", vm.StatusText);
        Assert.Equal(PrinterStatusSeverity.Normal, vm.StatusSeverity);
        Assert.Equal("Canon Generic Plus PCL6", vm.DriverName);
        Assert.Equal("WSD · ee88a81b…", vm.PortDisplayName);
        Assert.Equal("2 jobs", vm.JobCountText);
        Assert.Equal("Office 2B", vm.Location);
        Assert.Equal("winprint", vm.PrintProcessor);
        Assert.Equal("RAW", vm.DataType);

        // DEVMODE & Configuration
        Assert.True(vm.HasDevMode);
        Assert.Equal("Portrait", vm.OrientationDisplay);
        Assert.Contains("A4", vm.PaperDisplay);
        Assert.Equal("ID 9", vm.RawPaperCodeDisplay);
        Assert.Equal("A4", vm.FormNameDisplay);

        // Input Source: Driver display name preferred, standard semantics preserved
        Assert.Equal("Automatically Select", vm.InputSourceDisplay);
        Assert.Equal("Form Source", vm.StandardBinSemanticDisplay);
        Assert.Equal("Automatically Select", vm.DriverBinNameDisplay);
        Assert.Equal("ID 15", vm.RawBinCodeDisplay);

        // Media Type: Driver display name preferred, standard semantics preserved
        Assert.Equal("Plain Paper 1", vm.MediaTypeDisplay);
        Assert.Equal("Standard / Plain Paper", vm.StandardMediaSemanticDisplay);
        Assert.Equal("Plain Paper 1", vm.DriverMediaNameDisplay);
        Assert.Equal("ID 1", vm.RawMediaCodeDisplay);

        Assert.Equal("Double-sided (Long edge / Vertical)", vm.DuplexDisplay);
        Assert.Equal("Color", vm.ColorDisplay);
        Assert.Equal("1 copy", vm.CopiesDisplay);
        Assert.Equal("100%", vm.ScaleDisplay);
        Assert.Equal("600 DPI", vm.QualityDisplay);

        // Capabilities
        Assert.Equal(2, vm.SupportedPapers.Count);
        Assert.Equal(2, vm.SupportedTrays.Count);
        Assert.Single(vm.SupportedMediaTypes);
        Assert.Equal(2, vm.ReadyMediaForms.Count);
        Assert.Contains("A4", vm.ReadyMediaForms);
        Assert.Equal("Supported (Hardware Duplexer)", vm.DuplexCapabilityDisplay);
        Assert.Equal("Color capable", vm.ColorCapabilityDisplay);
        Assert.Equal("Supported", vm.CollateCapabilityDisplay);
        Assert.Equal("999 copies", vm.MaxCopiesDisplay);

        // Diagnostics
        Assert.Equal(220, vm.PublicDevModeSize);
        Assert.Equal(4096, vm.DriverPrivateDataSize);
        Assert.Contains("Orientation", vm.ActiveDevModeFields);
        Assert.Contains("PaperSize", vm.ActiveDevModeFields);
        Assert.Contains("Duplex", vm.ActiveDevModeFields);
        Assert.Contains("MediaType", vm.ActiveDevModeFields);
        Assert.Contains("FormName", vm.ActiveDevModeFields);
        Assert.False(vm.HasDiagnosticWarnings);

        // Comparisons
        Assert.True(vm.HasComparisonItems);
        var paperComp = vm.ComparisonItems.First(c => c.FeatureName == "Paper Format");
        Assert.Equal(ComparisonStatus.Consistent, paperComp.Status);
        Assert.Contains("Ready forms", paperComp.Notes);

        var binComp = vm.ComparisonItems.First(c => c.FeatureName == "Input Source");
        Assert.Equal(ComparisonStatus.Consistent, binComp.Status);

        // Back command
        vm.BackCommand.Execute(null);
        Assert.True(backInvoked);
    }

    [Fact]
    public async Task LoadDetailsAsync_HandlesDriverFailureGracefully()
    {
        var inventory = new FakePrinterInventoryProvider([
            new PrinterQueueInfo { Name = "BrokenPrinter", Status = PrinterQueueStatus.Error, JobCount = 0 }
        ]);

        var configProvider = new FakePrinterConfigurationProvider
        {
            ExceptionToThrow = new InvalidOperationException("Driver communication timeout")
        };

        var detailsService = new PrinterDetailsService(inventory, configProvider);

        var vm = new PrinterDetailsViewModel(detailsService, "BrokenPrinter", onBack: () => { });

        await vm.LoadDetailsAsync();

        Assert.NotNull(vm.Snapshot);
        Assert.False(vm.HasDevMode);
        Assert.True(vm.HasDiagnosticWarnings);
        Assert.Contains("Driver communication timeout", vm.DiagnosticWarnings[0]);
        Assert.Equal("Unknown / Default", vm.PaperDisplay);
        Assert.Equal("Unknown / Default", vm.InputSourceDisplay);
        Assert.Equal("Unknown / Unspecified", vm.DuplexDisplay);
        Assert.Equal("Unknown / Unspecified", vm.ColorDisplay);
        Assert.Equal("Unknown / Not reported by driver", vm.DuplexCapabilityDisplay);
    }
}
