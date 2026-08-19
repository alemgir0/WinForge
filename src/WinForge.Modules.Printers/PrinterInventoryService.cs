using WinForge.Core.Printing;

namespace WinForge.Modules.Printers;

/// <summary>
/// Service providing high-level printer inventory operations.
/// </summary>
public sealed class PrinterInventoryService
{
    private readonly IPrinterInventoryProvider _provider;

    public PrinterInventoryService(IPrinterInventoryProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>
    /// Asynchronously retrieves the list of printers, ordering default printers first
    /// followed by non-default printers sorted alphabetically by name (case-insensitive).
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A sorted read-only list of printer queues.</returns>
    public async Task<IReadOnlyList<PrinterQueueInfo>> GetPrintersAsync(CancellationToken cancellationToken = default)
    {
        var rawPrinters = await _provider.GetPrintersAsync(cancellationToken).ConfigureAwait(false);

        if (rawPrinters.Count == 0)
        {
            return Array.Empty<PrinterQueueInfo>();
        }

        var defaultPrinters = rawPrinters
            .Where(p => p.IsDefault)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var nonDefaultPrinters = rawPrinters
            .Where(p => !p.IsDefault)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);

        return defaultPrinters.Concat(nonDefaultPrinters).ToList();
    }
}
