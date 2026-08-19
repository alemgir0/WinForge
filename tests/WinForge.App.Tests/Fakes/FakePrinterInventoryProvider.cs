using WinForge.Core.Printing;

namespace WinForge.App.Tests.Fakes;

public sealed class FakePrinterInventoryProvider : IPrinterInventoryProvider
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<PrinterQueueInfo>>> _handler;

    public FakePrinterInventoryProvider(IReadOnlyList<PrinterQueueInfo> printers)
    {
        _handler = _ => Task.FromResult(printers);
    }

    public FakePrinterInventoryProvider(Func<CancellationToken, Task<IReadOnlyList<PrinterQueueInfo>>> handler)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public FakePrinterInventoryProvider(Exception exceptionToThrow)
    {
        ArgumentNullException.ThrowIfNull(exceptionToThrow);
        _handler = _ => Task.FromException<IReadOnlyList<PrinterQueueInfo>>(exceptionToThrow);
    }

    public Task<IReadOnlyList<PrinterQueueInfo>> GetPrintersAsync(CancellationToken cancellationToken = default)
    {
        return _handler(cancellationToken);
    }
}
