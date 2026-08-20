using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakePrinterRemovalProvider : IPrinterRemovalProvider
{
    public int PlanCalls { get; private set; }
    public int ApplyCalls { get; private set; }

    public Func<string, PrinterRemovalPlan>? PlanFunc { get; set; }
    public Func<PrinterRemovalPlan, PrinterRemovalApplyResult>? ApplyFunc { get; set; }

    public Task<PrinterRemovalPlan> PlanPrinterRemovalAsync(string printerName, CancellationToken cancellationToken = default)
    {
        PlanCalls++;

        if (PlanFunc != null)
        {
            return Task.FromResult(PlanFunc(printerName));
        }

        var planItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Installed Queue",
            CurrentValue = "Present",
            TargetValue = "Removed",
            Action = RemediationAction.Update,
            Notes = "Delete printer queue from Windows Print Spooler."
        };

        return Task.FromResult(new PrinterRemovalPlan
        {
            PrinterName = printerName,
            DriverName = "Canon Generic Driver",
            PortName = "WSD-1234",
            PrintProcessor = "winprint",
            DataType = "RAW",
            IsDefault = false,
            ActiveJobCount = 0,
            CanApply = true,
            PlannedChanges = [planItem],
            Assessment = $"Ready to remove printer queue '{printerName}'. Driver and port will remain intact.",
            Warnings = ["Only the Windows printer queue will be removed. The driver and port will be preserved."]
        });
    }

    public Task<PrinterRemovalApplyResult> ApplyPrinterRemovalAsync(PrinterRemovalPlan plan, CancellationToken cancellationToken = default)
    {
        ApplyCalls++;

        if (ApplyFunc != null)
        {
            return Task.FromResult(ApplyFunc(plan));
        }

        var backup = new PrinterRemovalBackup
        {
            PrinterName = plan.PrinterName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            Timestamp = DateTimeOffset.UtcNow,
            ConfigurationSummary = $"Driver: {plan.DriverName}, Port: {plan.PortName}"
        };

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Installed Queue",
            CurrentValue = "Removed",
            TargetValue = "Removed",
            Action = RemediationAction.Preserve,
            Notes = "Verified printer queue deletion."
        };

        return Task.FromResult(new PrinterRemovalApplyResult
        {
            Success = true,
            PrinterName = plan.PrinterName,
            Backup = backup,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [verifiedItem],
            Message = $"Successfully removed printer queue '{plan.PrinterName}'."
        });
    }
}
