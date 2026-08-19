using WinForge.Core.Printing;

namespace WinForge.Modules.Printers;

/// <summary>
/// Service managing controlled A4 diagnostic print validation and single-job submission
/// with concurrency protection against concurrent print jobs.
/// </summary>
public sealed class DiagnosticPrintService
{
    private readonly IPrinterDiagnosticPrintProvider _printProvider;
    private readonly SemaphoreSlim _printLock = new(1, 1);

    public DiagnosticPrintService(IPrinterDiagnosticPrintProvider printProvider)
    {
        _printProvider = printProvider ?? throw new ArgumentNullException(nameof(printProvider));
    }

    /// <summary>
    /// Validates an A4 diagnostic print request against the print queue without submitting a job.
    /// </summary>
    public async Task<DiagnosticPrintValidationResult> ValidateA4Async(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        var request = DiagnosticPrintRequest.CreateStandardA4(printerName);
        return await _printProvider.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Submits a single A4 diagnostic print job with concurrency protection.
    /// </summary>
    public async Task<DiagnosticPrintResult> PrintDiagnosticPageAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PrinterName);

        if (!await _printLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new DiagnosticPrintResult
            {
                PrinterName = request.PrinterName,
                JobName = "WinForge Diagnostic Probe",
                IsSuccess = false,
                ErrorMessage = "Another diagnostic print job is currently being processed. Please wait."
            };
        }

        try
        {
            return await _printProvider.PrintAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _printLock.Release();
        }
    }
}
