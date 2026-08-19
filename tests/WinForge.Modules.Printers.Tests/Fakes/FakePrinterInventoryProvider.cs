using WinForge.Core.Printing;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakePrinterInventoryProvider : IPrinterInventoryProvider
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<PrinterQueueInfo>>> _handler;

    public FakePrinterInventoryProvider(IEnumerable<PrinterQueueInfo> printers)
    {
        var list = printers.ToList();
        _handler = _ => Task.FromResult<IReadOnlyList<PrinterQueueInfo>>(list);
    }

    public FakePrinterInventoryProvider(Func<CancellationToken, Task<IReadOnlyList<PrinterQueueInfo>>> handler)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public Task<IReadOnlyList<PrinterQueueInfo>> GetPrintersAsync(CancellationToken cancellationToken = default)
    {
        return _handler(cancellationToken);
    }
}
