using WinForge.App.Presentation;
using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.Tests.ViewModels;

public sealed class PrinterDetailsViewModelTests
{
    private static (PrinterDetailsViewModel ViewModel, FakePrinterDiagnosticPrintProvider PrintProvider, FakePrinterJobMonitor JobMonitor, FakePrinterA4RemediationProvider A4Provider) CreateViewModel(
        string printerName = "Canon MF750C II Series",
        PrinterQueueInfo? queue = null,
        PrinterConfigurationSnapshot? config = null,
        PrinterCapabilitiesSnapshot? caps = null,
        PrintTicketDiagnosticsSnapshot? ticketDiag = null)
    {
        queue ??= new PrinterQueueInfo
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

        config ??= new PrinterConfigurationSnapshot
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
                DriverName = null,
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

        caps ??= new PrinterCapabilitiesSnapshot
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

        ticketDiag ??= new PrintTicketDiagnosticsSnapshot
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
        var printProvider = new FakePrinterDiagnosticPrintProvider();
        var jobMonitor = new FakePrinterJobMonitor();
        var a4Provider = new FakePrinterA4RemediationProvider();

        var detailsService = new PrinterDetailsService(inventory, configProvider);
        var diagnosticPrintService = new DiagnosticPrintService(printProvider);
        var jobInspectorService = new PrinterJobInspectorService(jobMonitor);
        var a4Service = new PrinterA4RemediationService(a4Provider);

        var vm = new PrinterDetailsViewModel(detailsService, diagnosticPrintService, jobInspectorService, a4Service, printerName, onBack: () => { });
        return (vm, printProvider, jobMonitor, a4Provider);
    }

    [Fact]
    public async Task LoadDetailsAsync_SuccessfullyPopulatesPropertiesAndComparisons()
    {
        var (vm, _, _, _) = CreateViewModel();

        Assert.Equal("Canon MF750C II Series", vm.PrinterName);
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.False(vm.CanPrint); // Cannot print until validated
        Assert.True(vm.CanStartCapture);
        Assert.False(vm.CanStopCapture);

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
    }

    [Fact]
    public async Task ValidateA4JobAsync_PopulatesValidationResults_AndEnablesCanPrint()
    {
        var (vm, printProvider, _, _) = CreateViewModel();

        Assert.False(vm.HasValidated);
        Assert.False(vm.CanPrint);

        await vm.ValidateA4JobAsync();

        Assert.True(vm.HasValidated);
        Assert.True(vm.IsValidationValid);
        Assert.False(vm.HasValidationConflicts);
        Assert.Equal(6, vm.ValidationComparisons.Count);
        Assert.True(vm.CanPrint);
        Assert.Equal(1, printProvider.ValidateCallCount);
        Assert.Equal(0, printProvider.PrintCallCount); // No print job sent
    }

    [Fact]
    public async Task StartCaptureJobAsync_CapturesJobAndPopulatesComparisons()
    {
        var (vm, _, jobMonitor, _) = CreateViewModel();
        jobMonitor.JobToReturn = new PrinterJobSnapshot
        {
            JobId = 101,
            PrinterName = "Canon MF750C II Series",
            DocumentName = "TestDoc.pdf",
            UserName = "TestUser",
            DataType = "RAW",
            Configuration = new PrinterJobConfigurationSnapshot
            {
                Paper = "A4 (210 × 297 mm)",
                InputSource = "Auto Select",
                MediaType = "Auto Select / Plain Paper",
                Orientation = PrinterOrientation.Portrait,
                Duplex = PrinterDuplex.Simplex,
                Copies = 1,
                HasDevMode = true
            }
        };

        Assert.False(vm.HasCapturedJob);
        Assert.False(vm.IsCapturingJob);

        await vm.StartCaptureJobAsync();

        Assert.True(vm.HasCapturedJob);
        Assert.False(vm.IsCapturingJob);
        Assert.NotNull(vm.CapturedJob);
        Assert.Equal(101u, vm.CapturedJob.JobId);
        Assert.Equal("TestDoc.pdf", vm.CapturedJob.DocumentName);
        Assert.Equal(6, vm.JobComparisons.Count);
        Assert.All(vm.JobComparisons, c => Assert.Equal(JobComparisonStatus.Same, c.Status));
        Assert.Contains("Captured job #101", vm.JobCaptureStatusMessage);
    }

    [Fact]
    public async Task ValidateA4JobAsync_WhenValidationThrows_HandlesGracefully()
    {
        var (vm, printProvider, _, _) = CreateViewModel();
        printProvider.ValidationException = new InvalidOperationException("Print queue unreachable");

        await vm.ValidateA4JobAsync();

        Assert.True(vm.HasValidated);
        Assert.False(vm.IsValidationValid);
        Assert.False(vm.CanPrint);
        Assert.Single(vm.ValidationResult!.ValidationWarnings);
        Assert.Contains("Print queue unreachable", vm.ValidationResult.ValidationWarnings[0]);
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
        var printProvider = new FakePrinterDiagnosticPrintProvider();
        var jobMonitor = new FakePrinterJobMonitor();
        var a4Provider = new FakePrinterA4RemediationProvider();

        var detailsService = new PrinterDetailsService(inventory, configProvider);
        var diagnosticPrintService = new DiagnosticPrintService(printProvider);
        var jobInspectorService = new PrinterJobInspectorService(jobMonitor);
        var a4Service = new PrinterA4RemediationService(a4Provider);

        var vm = new PrinterDetailsViewModel(detailsService, diagnosticPrintService, jobInspectorService, a4Service, "BrokenPrinter", onBack: () => { });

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

    [Fact]
    public async Task AnalyzeA4DefaultsAsync_PopulatesPlanAndUpdatesCanApply()
    {
        var (vm, _, _, a4Provider) = CreateViewModel();

        Assert.False(vm.HasA4Plan);
        Assert.False(vm.CanApplyA4Fix);

        await vm.AnalyzeA4DefaultsAsync();

        Assert.True(vm.HasA4Plan);
        Assert.True(vm.CanApplyA4Fix);
        Assert.Equal("Letter (8.5 × 11 in)", vm.A4Plan!.DetectedPaperSize);
        Assert.Equal(1, a4Provider.PlanCalls);
    }

    [Fact]
    public async Task ApplyA4DefaultsFixAsync_WhenSuccessful_SetsApplyResultAndEnablesRollback()
    {
        var (vm, _, _, a4Provider) = CreateViewModel();

        await vm.AnalyzeA4DefaultsAsync();
        Assert.True(vm.CanApplyA4Fix);
        Assert.False(vm.CanRollbackA4Fix);

        await vm.ApplyA4DefaultsFixAsync();

        Assert.True(vm.HasA4ApplyResult);
        Assert.True(vm.A4ApplyResult!.Success);
        Assert.True(vm.A4ApplyResult.IsVerified);
        Assert.True(vm.CanRollbackA4Fix);
        Assert.Equal(1, a4Provider.ApplyCalls);
    }

    [Fact]
    public async Task RollbackA4DefaultsFixAsync_WhenSuccessful_RestoresPreviousState()
    {
        var (vm, _, _, a4Provider) = CreateViewModel();

        await vm.AnalyzeA4DefaultsAsync();
        await vm.ApplyA4DefaultsFixAsync();
        Assert.True(vm.CanRollbackA4Fix);

        await vm.RollbackA4DefaultsFixAsync();

        Assert.True(vm.HasA4RollbackResult);
        Assert.True(vm.A4RollbackResult!.Success);
        Assert.True(vm.A4RollbackResult.IsVerified);
        Assert.False(vm.CanRollbackA4Fix);
        Assert.Equal(1, a4Provider.RollbackCalls);
    }

    [Fact]
    public async Task ApplyA4DefaultsFixAsync_WhenPlanBelongsToDifferentPrinter_DoesNotExecute()
    {
        var (vm, _, _, a4Provider) = CreateViewModel("TargetPrinter");
        a4Provider.PlanFunc = _ => new A4RemediationPlan
        {
            PrinterName = "DifferentPrinter",
            IsA4Supported = true,
            CanApply = true,
            DetectedPaperSize = "Letter"
        };

        await vm.AnalyzeA4DefaultsAsync();
        Assert.False(vm.CanApplyA4Fix);

        await vm.ApplyA4DefaultsFixAsync();
        Assert.Equal(0, a4Provider.ApplyCalls);
    }

    [Fact]
    public async Task ApplyA4DefaultsFixAsync_WhenStartingNewApply_InvalidatesStaleBackup()
    {
        var (vm, _, _, a4Provider) = CreateViewModel();

        await vm.AnalyzeA4DefaultsAsync();
        await vm.ApplyA4DefaultsFixAsync();
        Assert.True(vm.CanRollbackA4Fix);

        // Make subsequent apply fail to verify previous backup is no longer retained
        a4Provider.ApplyFunc = plan => new A4RemediationApplyResult
        {
            Success = false,
            PrinterName = plan.PrinterName,
            Message = "Apply failed"
        };

        // Reset plan to applicable
        await vm.AnalyzeA4DefaultsAsync();
        await vm.ApplyA4DefaultsFixAsync();

        Assert.False(vm.CanRollbackA4Fix);
    }
}
