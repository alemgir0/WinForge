using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakePrinterA4RemediationProvider : IPrinterA4RemediationProvider
{
    public Func<string, A4RemediationPlan>? PlanFunc { get; set; }
    public Func<A4RemediationPlan, A4RemediationApplyResult>? ApplyFunc { get; set; }
    public Func<A4RemediationBackup, A4RemediationRollbackResult>? RollbackFunc { get; set; }

    public int PlanCalls { get; private set; }
    public int ApplyCalls { get; private set; }
    public int RollbackCalls { get; private set; }

    public Task<A4RemediationPlan> PlanA4RemediationAsync(string printerName, CancellationToken cancellationToken = default)
    {
        PlanCalls++;
        if (PlanFunc != null)
        {
            return Task.FromResult(PlanFunc(printerName));
        }

        return Task.FromResult(new A4RemediationPlan
        {
            PrinterName = printerName,
            IsA4Supported = true,
            IsAlreadyA4 = false,
            CanApply = true,
            DetectedPaperSize = "Letter (8.5 × 11 in)",
            DetectedPaperCode = 1,
            DetectedInputSource = "Automatically Select",
            DetectedInputSourceCode = 15,
            DetectedMediaType = "Auto (Driver ID 257)",
            DetectedMediaTypeCode = 257,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new()
                {
                    Layer = "User Printing Preferences (DEVMODE)",
                    SettingName = "Paper Size",
                    CurrentValue = "Letter (8.5 × 11 in)",
                    TargetValue = "A4 (210 × 297 mm)",
                    Action = RemediationAction.Update
                },
                new()
                {
                    Layer = "DEVMODE Input Source / Tray",
                    SettingName = "DefaultSource",
                    CurrentValue = "Automatically Select",
                    TargetValue = "Automatically Select (Preserved)",
                    Action = RemediationAction.Preserve
                },
                new()
                {
                    Layer = "DEVMODE Media Type",
                    SettingName = "MediaType",
                    CurrentValue = "Auto (Driver ID 257)",
                    TargetValue = "Auto (Driver ID 257) (Preserved)",
                    Action = RemediationAction.Preserve
                },
                new()
                {
                    Layer = "DEVMODE Duplex",
                    SettingName = "Duplex",
                    CurrentValue = "Two-sided (Vertical)",
                    TargetValue = "Two-sided (Vertical) (Preserved)",
                    Action = RemediationAction.Preserve
                }
            },
            Summary = "Will update Paper Size to A4."
        });
    }

    public Task<A4RemediationApplyResult> ApplyA4RemediationAsync(A4RemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ApplyCalls++;
        if (ApplyFunc != null)
        {
            return Task.FromResult(ApplyFunc(plan));
        }

        return Task.FromResult(new A4RemediationApplyResult
        {
            Success = true,
            PrinterName = plan.PrinterName,
            AppliedLayers = new[] { "User Printing Preferences (DEVMODE)", "User PrintTicket" },
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            IsVerified = true,
            Backup = new A4RemediationBackup
            {
                PrinterName = plan.PrinterName,
                PreviousPaperSummary = plan.DetectedPaperSize,
                PreviousDevModeBytes = new byte[] { 1, 2, 3 }
            },
            Message = "A4 defaults applied successfully."
        });
    }

    public Task<A4RemediationRollbackResult> RollbackA4RemediationAsync(A4RemediationBackup backup, CancellationToken cancellationToken = default)
    {
        RollbackCalls++;
        if (RollbackFunc != null)
        {
            return Task.FromResult(RollbackFunc(backup));
        }

        return Task.FromResult(new A4RemediationRollbackResult
        {
            Success = true,
            PrinterName = backup.PrinterName,
            RestoredLayers = new[] { "User Printing Preferences (DEVMODE)", "User PrintTicket" },
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            RollbackStatus = RemediationRollbackStatus.Succeeded,
            IsVerified = true,
            Message = "Previous settings restored."
        });
    }
}
