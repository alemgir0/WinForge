namespace WinForge.Core.Printing;

/// <summary>
/// Defines an asynchronous, read-only contract for querying printer queues.
/// </summary>
public interface IPrinterInventoryProvider
{
    /// <summary>
    /// Asynchronously retrieves the list of installed and connected printer queues.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A read-only list of discovered printer queues.</returns>
    Task<IReadOnlyList<PrinterQueueInfo>> GetPrintersAsync(CancellationToken cancellationToken = default);
}
