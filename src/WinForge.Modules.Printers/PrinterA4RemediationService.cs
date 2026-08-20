using WinForge.Core.Printing;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service orchestrating the non-intrusive detection, planning, backup, application,
/// verification, and rollback of A4 default settings for a printer queue.
/// </summary>
public sealed class PrinterA4RemediationService
{
    private readonly IPrinterA4RemediationProvider _remediationProvider;

    public PrinterA4RemediationService(IPrinterA4RemediationProvider remediationProvider)
    {
        _remediationProvider = remediationProvider ?? throw new ArgumentNullException(nameof(remediationProvider));
    }

    /// <summary>
    /// Performs non-intrusive discovery and builds a read-only remediation plan showing what will change before mutation.
    /// </summary>
    public Task<A4RemediationPlan> AnalyzeA4DefaultsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return _remediationProvider.PlanA4RemediationAsync(printerName, cancellationToken);
    }

    /// <summary>
    /// Applies the A4 default settings per the approved plan, capturing in-memory backup and verifying results.
    /// </summary>
    public Task<A4RemediationApplyResult> ApplyA4DefaultsFixAsync(A4RemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return _remediationProvider.ApplyA4RemediationAsync(plan, cancellationToken);
    }

    /// <summary>
    /// Restores the pre-change printing preferences from backup and verifies restored state.
    /// </summary>
    public Task<A4RemediationRollbackResult> RollbackA4DefaultsFixAsync(A4RemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);

        return _remediationProvider.RollbackA4RemediationAsync(backup, cancellationToken);
    }
}
