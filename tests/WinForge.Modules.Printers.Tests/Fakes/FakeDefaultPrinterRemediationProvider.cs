using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakeDefaultPrinterRemediationProvider : IDefaultPrinterRemediationProvider
{
    public Func<string, DefaultPrinterRemediationPlan>? PlanFunc { get; set; }
    public Func<DefaultPrinterRemediationPlan, DefaultPrinterApplyResult>? ApplyFunc { get; set; }
    public Func<DefaultPrinterRemediationBackup, DefaultPrinterRollbackResult>? RollbackFunc { get; set; }

    public int PlanCalls { get; private set; }
    public int ApplyCalls { get; private set; }
    public int RollbackCalls { get; private set; }

    public Task<DefaultPrinterRemediationPlan> PlanSetDefaultAsync(string printerName, CancellationToken cancellationToken = default)
    {
        PlanCalls++;
        if (PlanFunc != null)
        {
            return Task.FromResult(PlanFunc(printerName));
        }

        return Task.FromResult(new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = printerName,
            CurrentDefaultPrinterName = "Old Printer",
            IsAlreadyDefault = false,
            CanApply = true,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new()
                {
                    Layer = "Windows Spooler",
                    SettingName = "Default Printer",
                    CurrentValue = "Old Printer",
                    TargetValue = printerName,
                    Action = RemediationAction.Update,
                    Notes = $"Change default printer from 'Old Printer' to '{printerName}'."
                }
            },
            Assessment = $"Set '{printerName}' as the Windows default printer (current: 'Old Printer')."
        });
    }

    public Task<DefaultPrinterApplyResult> ApplySetDefaultAsync(DefaultPrinterRemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ApplyCalls++;
        if (ApplyFunc != null)
        {
            return Task.FromResult(ApplyFunc(plan));
        }

        var backup = new DefaultPrinterRemediationBackup
        {
            TargetPrinterName = plan.TargetPrinterName,
            PreviousDefaultPrinterName = plan.CurrentDefaultPrinterName
        };

        return Task.FromResult(new DefaultPrinterApplyResult
        {
            Success = true,
            TargetPrinterName = plan.TargetPrinterName,
            PreviousDefaultPrinterName = plan.CurrentDefaultPrinterName,
            ActiveDefaultPrinterName = plan.TargetPrinterName,
            Backup = backup,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            RollbackStatus = !string.IsNullOrWhiteSpace(backup.PreviousDefaultPrinterName)
                ? RemediationRollbackStatus.Available
                : RemediationRollbackStatus.Unavailable,
            VerificationDetails = new List<RemediationPlanItem>
            {
                new()
                {
                    Layer = "Windows Spooler",
                    SettingName = "Default Printer",
                    CurrentValue = plan.TargetPrinterName,
                    TargetValue = plan.TargetPrinterName,
                    Action = RemediationAction.Preserve,
                    Notes = "Verified active default printer."
                }
            },
            Message = $"Successfully set and verified '{plan.TargetPrinterName}' as default printer."
        });
    }

    public Task<DefaultPrinterRollbackResult> RollbackSetDefaultAsync(DefaultPrinterRemediationBackup backup, CancellationToken cancellationToken = default)
    {
        RollbackCalls++;
        if (RollbackFunc != null)
        {
            return Task.FromResult(RollbackFunc(backup));
        }

        if (string.IsNullOrWhiteSpace(backup.PreviousDefaultPrinterName))
        {
            return Task.FromResult(new DefaultPrinterRollbackResult
            {
                Success = false,
                TargetPrinterName = backup.TargetPrinterName,
                RollbackStatus = RemediationRollbackStatus.Unavailable,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = "Cannot rollback: no previous default printer existed."
            });
        }

        return Task.FromResult(new DefaultPrinterRollbackResult
        {
            Success = true,
            TargetPrinterName = backup.TargetPrinterName,
            RestoredPrinterName = backup.PreviousDefaultPrinterName,
            ActiveDefaultPrinterName = backup.PreviousDefaultPrinterName,
            RollbackStatus = RemediationRollbackStatus.Succeeded,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = new List<RemediationPlanItem>
            {
                new()
                {
                    Layer = "Windows Spooler",
                    SettingName = "Default Printer",
                    CurrentValue = backup.PreviousDefaultPrinterName,
                    TargetValue = backup.PreviousDefaultPrinterName,
                    Action = RemediationAction.Preserve,
                    Notes = "Verified restored default printer."
                }
            },
            Message = $"Successfully restored and verified '{backup.PreviousDefaultPrinterName}' as default printer."
        });
    }
}
