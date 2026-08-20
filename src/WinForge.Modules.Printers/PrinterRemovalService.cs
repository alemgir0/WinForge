using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service orchestrating the safe, preflight-verified removal of a Windows printer queue.
/// Enforces service-boundary safety invariants independently of UI state.
/// </summary>
public sealed class PrinterRemovalService
{
    private readonly IPrinterRemovalProvider _removalProvider;

    public PrinterRemovalService(IPrinterRemovalProvider removalProvider)
    {
        _removalProvider = removalProvider ?? throw new ArgumentNullException(nameof(removalProvider));
    }

    /// <summary>
    /// Performs non-intrusive discovery and builds a read-only plan outlining the queue removal and verifying safety conditions.
    /// </summary>
    public Task<PrinterRemovalPlan> AnalyzePrinterRemovalAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return _removalProvider.PlanPrinterRemovalAsync(printerName, cancellationToken);
    }

    /// <summary>
    /// Executes the removal of the printer queue according to the approved plan.
    /// </summary>
    public Task<PrinterRemovalApplyResult> ApplyPrinterRemovalAsync(PrinterRemovalPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.PrinterName);

        return ApplyPrinterRemovalAsync(plan.PrinterName, plan, cancellationToken);
    }

    /// <summary>
    /// Executes the removal of the specified printer queue according to the approved plan,
    /// verifying that the plan belongs to the target queue, is applicable, has 0 jobs, and is not the default printer.
    /// </summary>
    public Task<PrinterRemovalApplyResult> ApplyPrinterRemovalAsync(string printerName, PrinterRemovalPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(plan);

        if (!string.Equals(printerName, plan.PrinterName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot apply removal plan created for printer '{plan.PrinterName}' to target printer '{printerName}'.");
        }

        if (!plan.CanApply)
        {
            throw new InvalidOperationException($"Cannot apply removal plan for printer '{printerName}': plan is not applicable (CanApply is false).");
        }

        if (!plan.PlannedChanges.Any(p => p.Action == RemediationAction.Update))
        {
            throw new InvalidOperationException($"Cannot apply removal plan for printer '{printerName}': plan contains no required remediation updates.");
        }

        if (plan.IsDefault)
        {
            throw new InvalidOperationException($"Cannot apply removal plan for printer '{printerName}': target printer is marked as the default printer.");
        }

        if (plan.ActiveJobCount > 0)
        {
            throw new InvalidOperationException($"Cannot apply removal plan for printer '{printerName}': target printer has {plan.ActiveJobCount} active print job(s).");
        }

        return _removalProvider.ApplyPrinterRemovalAsync(plan, cancellationToken);
    }
}
