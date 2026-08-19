namespace WinForge.Core.Printing;

/// <summary>
/// Contract for validating and submitting diagnostic print probes to a Windows print queue.
/// Validation and printing are strictly separated so validation never submits a print job.
/// </summary>
public interface IPrinterDiagnosticPrintProvider
{
    /// <summary>
    /// Validates an A4 diagnostic print request against the target print queue without submitting a print job.
    /// </summary>
    Task<DiagnosticPrintValidationResult> ValidateAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Submits a single A4 diagnostic test page to the target print queue using the validated job-scope PrintTicket.
    /// </summary>
    Task<DiagnosticPrintResult> PrintAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default);
}
