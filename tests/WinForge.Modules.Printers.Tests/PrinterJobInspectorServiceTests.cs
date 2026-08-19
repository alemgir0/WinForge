using WinForge.Core.Printing;
using WinForge.Modules.Printers;
using WinForge.Modules.Printers.Tests.Fakes;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterJobInspectorServiceTests
{
    [Fact]
    public async Task CaptureNextJobAndCompareAsync_WhenA4JobCaptured_ReportsAllSame()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 42,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "Invoice_2026.pdf",
                UserName = "Admin",
                MachineName = "WORKSTATION-1",
                DataType = "RAW",
                TotalPages = 2,
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 15,
                    MediaType = "Auto Select / Plain Paper",
                    MediaTypeCode = 1,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Color = PrinterColorMode.Color,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        Assert.False(result.IsCancelled);
        Assert.NotNull(result.Job);
        Assert.Equal(42u, result.Job.JobId);
        Assert.Equal("Invoice_2026.pdf", result.Job.DocumentName);
        Assert.True(result.Job.HasJobDevMode);

        Assert.Equal(6, result.Comparisons.Count);
        Assert.All(result.Comparisons, c => Assert.Equal(JobComparisonStatus.Same, c.Status));
    }

    [Fact]
    public async Task CaptureNextJobAndCompareAsync_WhenLetterAndTray1Captured_DetectsDifferences()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 43,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "LetterReport.docx",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "Letter (8.5 × 11 in)",
                    PaperCode = 1,
                    InputSource = "Tray 1",
                    InputSourceCode = 257,
                    MediaType = "Cardstock / Heavy",
                    MediaTypeCode = 259,
                    Orientation = PrinterOrientation.Landscape,
                    Duplex = PrinterDuplex.Vertical,
                    Copies = 3,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        Assert.NotNull(result.Job);

        var paperComp = result.Comparisons.First(c => c.SettingName == "Paper Size");
        Assert.Equal(JobComparisonStatus.Different, paperComp.Status);
        Assert.Contains("Letter", paperComp.CapturedJobValue);
        Assert.Contains("Potential job-specific difference detected", paperComp.Notes);

        var sourceComp = result.Comparisons.First(c => c.SettingName == "Input Source");
        Assert.Equal(JobComparisonStatus.Different, sourceComp.Status);
        Assert.Contains("Tray 1", sourceComp.CapturedJobValue);
        Assert.Contains("Potential job-specific difference detected", sourceComp.Notes);

        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Different, mediaComp.Status);

        var orientComp = result.Comparisons.First(c => c.SettingName == "Orientation");
        Assert.Equal(JobComparisonStatus.Different, orientComp.Status);

        var duplexComp = result.Comparisons.First(c => c.SettingName == "Duplex Mode");
        Assert.Equal(JobComparisonStatus.Different, duplexComp.Status);

        var copiesComp = result.Comparisons.First(c => c.SettingName == "Copies");
        Assert.Equal(JobComparisonStatus.Different, copiesComp.Status);
        Assert.Equal("3 copies", copiesComp.CapturedJobValue);
    }

    [Fact]
    public async Task CaptureNextJobAndCompareAsync_WhenDevModeUnavailable_ReportsUnavailable()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 44,
                PrinterName = "TestPrinter",
                DocumentName = "DirectSpoolDoc",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    HasDevMode = false
                },
                CaptureWarning = "Job DEVMODE unavailable (driver or spool pipeline did not attach DEVMODE)."
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("TestPrinter", CancellationToken.None);

        Assert.True(result.IsCaptured);
        Assert.NotNull(result.Job);
        Assert.False(result.Job.HasJobDevMode);
        Assert.Equal("Job DEVMODE unavailable (driver or spool pipeline did not attach DEVMODE).", result.Job.CaptureWarning);

        Assert.All(result.Comparisons, c => Assert.Equal(JobComparisonStatus.Unavailable, c.Status));
    }

    [Fact]
    public async Task CaptureNextJobAndCompareAsync_WhenCancelled_ReturnsIsCancelled()
    {
        var fakeMonitor = new FakePrinterJobMonitor();
        var service = new PrinterJobInspectorService(fakeMonitor);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await service.CaptureNextJobAndCompareAsync("TestPrinter", cts.Token);

        Assert.False(result.IsCaptured);
        Assert.True(result.IsCancelled);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task CaptureNextJobAndCompareAsync_WhenExceptionOccurs_ReturnsErrorMessage()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            ExceptionToThrow = new InvalidOperationException("Spooler notification failed")
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("TestPrinter", CancellationToken.None);

        Assert.False(result.IsCaptured);
        Assert.False(result.IsCancelled);
        Assert.Contains("Spooler notification failed", result.ErrorMessage);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenDriverDefined261ResolvedAsAutoSelect_ReportsSame()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 101,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "Notepad - Test.txt",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 7,
                    MediaType = "Auto Select (Driver ID 261)",
                    MediaTypeCode = 261,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        Assert.NotNull(result.Job);
        Assert.Equal(261u, result.Job.Configuration!.MediaTypeCode);

        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Same, mediaComp.Status);
        Assert.Equal("Auto Select (Driver ID 261)", mediaComp.CapturedJobValue);
        Assert.Null(mediaComp.Notes);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenStandardPlainPaper_ReportsSame()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 102,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "Document.docx",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 7,
                    MediaType = "Plain Paper",
                    MediaTypeCode = 1,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Same, mediaComp.Status);
        Assert.Equal("Plain Paper", mediaComp.CapturedJobValue);
        Assert.Null(mediaComp.Notes);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenResolvedHeavyweight_ReportsDifferent()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 103,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "Card.pdf",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 7,
                    MediaType = "Paper (heavyweight) (Driver ID 260)",
                    MediaTypeCode = 260,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Different, mediaComp.Status);
        Assert.Equal("Paper (heavyweight) (Driver ID 260)", mediaComp.CapturedJobValue);
        Assert.Contains("specialty media forced", mediaComp.Notes);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenResolvedLabel_ReportsDifferent()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 104,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "ShippingLabels.pdf",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 7,
                    MediaType = "Label (Driver ID 258)",
                    MediaTypeCode = 258,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Different, mediaComp.Status);
        Assert.Equal("Label (Driver ID 258)", mediaComp.CapturedJobValue);
        Assert.Contains("specialty media forced", mediaComp.Notes);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenResolvedEnvelope_ReportsDifferent()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 105,
                PrinterName = "Canon MF750C II Series",
                DocumentName = "EnvelopePrint.docx",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "Envelope DL (110 × 220 mm)",
                    PaperCode = 27,
                    InputSource = "Envelope Feeder",
                    InputSourceCode = 5,
                    MediaType = "Envelope (Driver ID 257)",
                    MediaTypeCode = 257,
                    Orientation = PrinterOrientation.Landscape,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Canon MF750C II Series", CancellationToken.None);

        Assert.True(result.IsCaptured);
        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Different, mediaComp.Status);
        Assert.Equal("Envelope (Driver ID 257)", mediaComp.CapturedJobValue);
        Assert.Contains("specialty media forced", mediaComp.Notes);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenUnresolvedDriverDefinedId_ReportsUnknownNotDifferent()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 106,
                PrinterName = "Generic Printer",
                DocumentName = "Job.pdf",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 7,
                    MediaType = "Custom / Driver defined (ID 261)",
                    MediaTypeCode = 261,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Generic Printer", CancellationToken.None);

        Assert.True(result.IsCaptured);
        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Unknown, mediaComp.Status);
        Assert.Equal("Custom / Driver defined (ID 261)", mediaComp.CapturedJobValue);
        Assert.Equal("Driver-defined media ID could not be resolved from printer capabilities.", mediaComp.Notes);
    }

    [Fact]
    public async Task CompareCapturedJobWithBaseline_WhenUnresolvedDriverDefinedId300_ReportsUnknownNotDifferent()
    {
        var fakeMonitor = new FakePrinterJobMonitor
        {
            JobToReturn = new PrinterJobSnapshot
            {
                JobId = 107,
                PrinterName = "Generic Printer",
                DocumentName = "Job.pdf",
                Configuration = new PrinterJobConfigurationSnapshot
                {
                    Paper = "A4 (210 × 297 mm)",
                    PaperCode = 9,
                    InputSource = "Auto Select",
                    InputSourceCode = 7,
                    MediaType = "Driver-defined (ID 300)",
                    MediaTypeCode = 300,
                    Orientation = PrinterOrientation.Portrait,
                    Duplex = PrinterDuplex.Simplex,
                    Copies = 1,
                    HasDevMode = true
                }
            }
        };

        var service = new PrinterJobInspectorService(fakeMonitor);
        var result = await service.CaptureNextJobAndCompareAsync("Generic Printer", CancellationToken.None);

        Assert.True(result.IsCaptured);
        var mediaComp = result.Comparisons.First(c => c.SettingName == "Media Type");
        Assert.Equal(JobComparisonStatus.Unknown, mediaComp.Status);
        Assert.Equal("Driver-defined (ID 300)", mediaComp.CapturedJobValue);
        Assert.Equal("Driver-defined media ID could not be resolved from printer capabilities.", mediaComp.Notes);
    }

    [Fact]
    public void CompareCapturedJobWithBaseline_PreservesRawIdInJobConfiguration()
    {
        var job = new PrinterJobSnapshot
        {
            JobId = 108,
            PrinterName = "Canon MF750C II Series",
            DocumentName = "TestRawId.pdf",
            Configuration = new PrinterJobConfigurationSnapshot
            {
                Paper = "A4 (210 × 297 mm)",
                PaperCode = 9,
                InputSource = "Auto Select",
                InputSourceCode = 7,
                MediaType = "Auto Select (Driver ID 261)",
                MediaTypeCode = 261,
                Orientation = PrinterOrientation.Portrait,
                Duplex = PrinterDuplex.Simplex,
                Copies = 1,
                HasDevMode = true
            }
        };

        var comparisons = PrinterJobInspectorService.CompareCapturedJobWithBaseline(job);

        Assert.NotNull(job.Configuration);
        Assert.Equal(261u, job.Configuration.MediaTypeCode);
        Assert.Equal((short)9, job.Configuration.PaperCode);
        Assert.Equal((short)7, job.Configuration.InputSourceCode);
        Assert.Equal(6, comparisons.Count);
    }
}
