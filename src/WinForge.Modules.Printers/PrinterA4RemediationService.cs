using WinForge.Core.Printing;
using WinForge.Core.Remediation;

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
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.PrinterName);

        return ApplyA4DefaultsFixAsync(plan.PrinterName, plan, cancellationToken);
    }

    /// <summary>
    /// Applies the A4 default settings per the approved plan for the specified target printer queue,
    /// verifying that the plan belongs to the target queue, is applicable, and requires per-user updates.
    /// </summary>
    public Task<A4RemediationApplyResult> ApplyA4DefaultsFixAsync(string printerName, A4RemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(plan);

        if (!string.Equals(printerName, plan.PrinterName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot apply remediation plan created for printer '{plan.PrinterName}' to target printer '{printerName}'.");
        }

        if (!plan.CanApply)
        {
            throw new InvalidOperationException($"Cannot apply remediation plan for printer '{printerName}': plan is not applicable (CanApply is false).");
        }

        if (!plan.PlannedChanges.Any(p => p.Action == RemediationAction.Update))
        {
            throw new InvalidOperationException($"Cannot apply remediation plan for printer '{printerName}': plan contains no required remediation updates.");
        }

        return _remediationProvider.ApplyA4RemediationAsync(plan, cancellationToken);
    }

    /// <summary>
    /// Restores the pre-change printing preferences from backup and verifies restored state.
    /// </summary>
    public Task<A4RemediationRollbackResult> RollbackA4DefaultsFixAsync(A4RemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentException.ThrowIfNullOrWhiteSpace(backup.PrinterName);

        return RollbackA4DefaultsFixAsync(backup.PrinterName, backup, cancellationToken);
    }

    /// <summary>
    /// Restores the pre-change printing preferences from backup for the specified target printer queue,
    /// verifying that the backup belongs to the target queue.
    /// </summary>
    public Task<A4RemediationRollbackResult> RollbackA4DefaultsFixAsync(string printerName, A4RemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(backup);

        if (!string.Equals(printerName, backup.PrinterName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot rollback configuration using backup created for printer '{backup.PrinterName}' on target printer '{printerName}'.");
        }

        return _remediationProvider.RollbackA4RemediationAsync(backup, cancellationToken);
    }
}
