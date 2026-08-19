using WinForge.Core.Printing;

namespace WinForge.Modules.Printers.Tests.Fakes;

internal sealed class FakePrinterJobMonitor : IPrinterJobMonitor
{
    public PrinterJobSnapshot? JobToReturn { get; set; }
    public Exception? ExceptionToThrow { get; set; }
    public int WaitForNextJobCallCount { get; private set; }
    public int GetCurrentJobIdsCallCount { get; private set; }
    public IReadOnlyList<uint> InitialJobIds { get; set; } = Array.Empty<uint>();

    public Task<IReadOnlyList<uint>> GetCurrentJobIdsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        GetCurrentJobIdsCallCount++;
        return Task.FromResult(InitialJobIds);
    }

    public Task<PrinterJobSnapshot?> WaitForNextJobAsync(string printerName, CancellationToken cancellationToken)
    {
        WaitForNextJobCallCount++;

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<PrinterJobSnapshot?>(cancellationToken);
        }

        if (ExceptionToThrow != null)
        {
            return Task.FromException<PrinterJobSnapshot?>(ExceptionToThrow);
        }

        return Task.FromResult(JobToReturn);
    }
}
