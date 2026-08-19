using WinForge.Core.Printing;
using WinForge.Modules.Printers;
using WinForge.Modules.Printers.Tests.Fakes;

namespace WinForge.Modules.Printers.Tests;

public sealed class DiagnosticPrintServiceTests
{
    [Fact]
    public async Task ValidateA4Async_ConstructsStandardA4Request_AndNeverCallsPrint()
    {
        var fakeProvider = new FakePrinterDiagnosticPrintProvider();
        var service = new DiagnosticPrintService(fakeProvider);

        var result = await service.ValidateA4Async("MF750C II Series");

        Assert.NotNull(result);
        Assert.True(result.IsValid);
        Assert.Equal(1, fakeProvider.ValidateCallCount);
        Assert.Equal(0, fakeProvider.PrintCallCount); // Print was NEVER called

        var lastReq = fakeProvider.LastValidatedRequest;
        Assert.NotNull(lastReq);
        Assert.Equal("MF750C II Series", lastReq.PrinterName);
        Assert.Equal("ISOA4", lastReq.Paper);
        Assert.Equal(PrinterOrientation.Portrait, lastReq.Orientation);
        Assert.Equal(PrinterDuplex.Simplex, lastReq.Duplex);
        Assert.Equal("AutoSelect", lastReq.InputSource);
        Assert.Equal("AutoSelect", lastReq.MediaType);
        Assert.Equal(1, lastReq.Copies);
    }

    [Fact]
    public async Task ValidateA4Async_WhenDriverModifiesSetting_ReflectsInComparisons()
    {
        var fakeProvider = new FakePrinterDiagnosticPrintProvider
        {
            ValidationResult = new DiagnosticPrintValidationResult
            {
                PrinterName = "TestPrinter",
                IsValid = true,
                ConflictStatus = DiagnosticConflictStatus.ConflictResolved,
                Requested = DiagnosticPrintRequest.CreateStandardA4("TestPrinter"),
                Validated = new DiagnosticPrintRequest
                {
                    PrinterName = "TestPrinter",
                    Paper = "NorthAmericaLetter", // Driver substituted Letter
                    InputSource = "Tray1"
                },
                SettingComparisons =
                [
                    new()
                    {
                        SettingName = "Paper Size",
                        RequestedValue = "ISO A4",
                        ValidatedValue = "NorthAmericaLetter",
                        Status = DiagnosticSettingAcceptanceStatus.Modified,
                        Notes = "Driver substituted Letter"
                    },
                    new()
                    {
                        SettingName = "Input Source",
                        RequestedValue = "Auto Select",
                        ValidatedValue = "Tray1",
                        Status = DiagnosticSettingAcceptanceStatus.Modified
                    }
                ]
            }
        };

        var service = new DiagnosticPrintService(fakeProvider);
        var result = await service.ValidateA4Async("TestPrinter");

        Assert.NotNull(result);
        Assert.True(result.IsValid);
        Assert.True(result.HasModifiedOrUnsupportedSettings);
        Assert.Equal(DiagnosticConflictStatus.ConflictResolved, result.ConflictStatus);

        var paperComp = result.SettingComparisons.First(s => s.SettingName == "Paper Size");
        Assert.Equal(DiagnosticSettingAcceptanceStatus.Modified, paperComp.Status);
    }

    [Fact]
    public async Task PrintDiagnosticPageAsync_SubmitsJobSafely()
    {
        var fakeProvider = new FakePrinterDiagnosticPrintProvider();
        var service = new DiagnosticPrintService(fakeProvider);

        var request = DiagnosticPrintRequest.CreateStandardA4("MF750C II Series");
        var result = await service.PrintDiagnosticPageAsync(request);

        Assert.NotNull(result);
        Assert.True(result.IsSuccess);
        Assert.Equal(1, fakeProvider.PrintCallCount);
        Assert.Equal("MF750C II Series", fakeProvider.LastPrintedRequest?.PrinterName);
    }

    [Fact]
    public async Task PrintDiagnosticPageAsync_WhenConcurrentCallOccurs_RejectsDuplicate()
    {
        var tcs = new TaskCompletionSource<DiagnosticPrintResult>();
        var fakeProvider = new FakePrinterDiagnosticPrintProvider();

        // Create a custom fake that blocks until signaled
        var blockingProvider = new BlockingFakePrinterDiagnosticPrintProvider(tcs.Task);
        var service = new DiagnosticPrintService(blockingProvider);

        var req = DiagnosticPrintRequest.CreateStandardA4("TestPrinter");

        // Start first print job (will block on tcs)
        var firstTask = service.PrintDiagnosticPageAsync(req);

        // Immediately attempt second print job
        var secondResult = await service.PrintDiagnosticPageAsync(req);

        Assert.False(secondResult.IsSuccess);
        Assert.Contains("currently being processed", secondResult.ErrorMessage);

        // Complete the first job
        tcs.SetResult(new DiagnosticPrintResult
        {
            PrinterName = "TestPrinter",
            JobName = "Job 1",
            IsSuccess = true
        });

        var firstResult = await firstTask;
        Assert.True(firstResult.IsSuccess);
    }

    private sealed class BlockingFakePrinterDiagnosticPrintProvider : IPrinterDiagnosticPrintProvider
    {
        private readonly Task<DiagnosticPrintResult> _blockTask;

        public BlockingFakePrinterDiagnosticPrintProvider(Task<DiagnosticPrintResult> blockTask)
        {
            _blockTask = blockTask;
        }

        public Task<DiagnosticPrintValidationResult> ValidateAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new DiagnosticPrintValidationResult
            {
                PrinterName = request.PrinterName,
                IsValid = true,
                Requested = request
            });
        }

        public Task<DiagnosticPrintResult> PrintAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
        {
            return _blockTask;
        }
    }
}
