using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service orchestrating the safe, non-intrusive detection, planning, backup, application,
/// verification, and rollback of default printer queue configuration.
/// </summary>
public sealed class DefaultPrinterRemediationService
{
    private readonly IDefaultPrinterRemediationProvider _remediationProvider;

    public DefaultPrinterRemediationService(IDefaultPrinterRemediationProvider remediationProvider)
    {
        _remediationProvider = remediationProvider ?? throw new ArgumentNullException(nameof(remediationProvider));
    }

    /// <summary>
    /// Performs non-intrusive discovery and builds a read-only remediation plan showing what will change before mutation.
    /// </summary>
    public Task<DefaultPrinterRemediationPlan> AnalyzeSetDefaultAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return _remediationProvider.PlanSetDefaultAsync(printerName, cancellationToken);
    }

    /// <summary>
    /// Applies the default printer change per the approved plan, capturing backup and verifying results.
    /// </summary>
    public Task<DefaultPrinterApplyResult> ApplySetDefaultFixAsync(DefaultPrinterRemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.TargetPrinterName);

        return ApplySetDefaultFixAsync(plan.TargetPrinterName, plan, cancellationToken);
    }

    /// <summary>
    /// Applies the default printer change per the approved plan for the specified target printer queue,
    /// verifying that the plan belongs to the target queue, is applicable, and requires updates.
    /// </summary>
    public Task<DefaultPrinterApplyResult> ApplySetDefaultFixAsync(string printerName, DefaultPrinterRemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(plan);

        if (!string.Equals(printerName, plan.TargetPrinterName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot apply remediation plan created for printer '{plan.TargetPrinterName}' to target printer '{printerName}'.");
        }

        if (!plan.CanApply)
        {
            throw new InvalidOperationException($"Cannot apply remediation plan for printer '{printerName}': plan is not applicable (CanApply is false).");
        }

        if (!plan.PlannedChanges.Any(p => p.Action == RemediationAction.Update))
        {
            throw new InvalidOperationException($"Cannot apply remediation plan for printer '{printerName}': plan contains no required remediation updates.");
        }

        return _remediationProvider.ApplySetDefaultAsync(plan, cancellationToken);
    }

    /// <summary>
    /// Restores the previous default printer from backup and verifies restored state.
    /// </summary>
    public Task<DefaultPrinterRollbackResult> RollbackSetDefaultFixAsync(DefaultPrinterRemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentException.ThrowIfNullOrWhiteSpace(backup.TargetPrinterName);

        return RollbackSetDefaultFixAsync(backup.TargetPrinterName, backup, cancellationToken);
    }

    /// <summary>
    /// Restores the previous default printer from backup for the specified target printer queue,
    /// verifying that the backup belongs to the target queue and contains a restorable previous default.
    /// </summary>
    public Task<DefaultPrinterRollbackResult> RollbackSetDefaultFixAsync(string printerName, DefaultPrinterRemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(backup);

        if (!string.Equals(printerName, backup.TargetPrinterName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot rollback default printer using backup created for printer '{backup.TargetPrinterName}' on target printer '{printerName}'.");
        }

        if (string.IsNullOrWhiteSpace(backup.PreviousDefaultPrinterName))
        {
            throw new InvalidOperationException($"Cannot rollback default printer for printer '{printerName}': no previous default printer exists in backup.");
        }

        return _remediationProvider.RollbackSetDefaultAsync(backup, cancellationToken);
    }
}
