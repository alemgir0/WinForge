namespace WinForge.Core.Printing;

/// <summary>
/// Defines an asynchronous, read-only contract for monitoring and capturing new print jobs sent to a print queue.
/// </summary>
public interface IPrinterJobMonitor
{
    /// <summary>
    /// Waits for the next new print job submitted to the specified printer queue and returns its snapshot.
    /// Existing jobs present at monitor startup are ignored.
    /// </summary>
    Task<PrinterJobSnapshot?> WaitForNextJobAsync(string printerName, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the current active Job IDs for the specified printer queue.
    /// </summary>
    Task<IReadOnlyList<uint>> GetCurrentJobIdsAsync(string printerName, CancellationToken cancellationToken = default);
}
