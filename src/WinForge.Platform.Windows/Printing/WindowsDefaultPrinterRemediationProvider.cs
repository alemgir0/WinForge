using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation of <see cref="IDefaultPrinterRemediationProvider"/> using Win32 Spooler
/// GetDefaultPrinterW / SetDefaultPrinterW APIs.
/// Follows the strict lifecycle: Detect -> Plan -> Backup -> Apply -> Verify -> Rollback.
/// </summary>
public sealed class WindowsDefaultPrinterRemediationProvider : IDefaultPrinterRemediationProvider
{
    public Task<DefaultPrinterRemediationPlan> PlanSetDefaultAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => PlanSetDefaultCore(printerName, cancellationToken), cancellationToken);
    }

    public Task<DefaultPrinterApplyResult> ApplySetDefaultAsync(DefaultPrinterRemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.TargetPrinterName);

        return Task.Run(() => ApplySetDefaultCore(plan, cancellationToken), cancellationToken);
    }

    public Task<DefaultPrinterRollbackResult> RollbackSetDefaultAsync(DefaultPrinterRemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentException.ThrowIfNullOrWhiteSpace(backup.TargetPrinterName);

        return Task.Run(() => RollbackSetDefaultCore(backup, cancellationToken), cancellationToken);
    }

    private static DefaultPrinterRemediationPlan PlanSetDefaultCore(string printerName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? currentDefault = GetDefaultPrinterName();
        var warnings = new List<string>();

        if (string.Equals(currentDefault, printerName, StringComparison.OrdinalIgnoreCase))
        {
            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = printerName,
                TargetValue = printerName,
                Action = RemediationAction.Preserve,
                Notes = "Selected printer is already the Windows default printer."
            };

            return new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = printerName,
                CurrentDefaultPrinterName = currentDefault,
                IsAlreadyDefault = true,
                CanApply = false,
                PlannedChanges = [planItem],
                Assessment = $"'{printerName}' is already the default printer. No changes required.",
                Warnings = warnings
            };
        }

        if (!string.IsNullOrWhiteSpace(currentDefault))
        {
            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = currentDefault,
                TargetValue = printerName,
                Action = RemediationAction.Update,
                Notes = $"Change default printer from '{currentDefault}' to '{printerName}'."
            };

            return new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = printerName,
                CurrentDefaultPrinterName = currentDefault,
                IsAlreadyDefault = false,
                CanApply = true,
                PlannedChanges = [planItem],
                Assessment = $"Set '{printerName}' as the Windows default printer (current: '{currentDefault}').",
                Warnings = warnings
            };
        }
        else
        {
            warnings.Add("No previous default printer exists; rollback will not be available.");

            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = "(None)",
                TargetValue = printerName,
                Action = RemediationAction.Update,
                Notes = "No default printer is currently configured. Setting selected printer as default."
            };

            return new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = printerName,
                CurrentDefaultPrinterName = null,
                IsAlreadyDefault = false,
                CanApply = true,
                PlannedChanges = [planItem],
                Assessment = $"Set '{printerName}' as the Windows default printer (no default currently configured).",
                Warnings = warnings
            };
        }
    }

    private static DefaultPrinterApplyResult ApplySetDefaultCore(DefaultPrinterRemediationPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? previousDefault = GetDefaultPrinterName();
        var backup = new DefaultPrinterRemediationBackup
        {
            TargetPrinterName = plan.TargetPrinterName,
            PreviousDefaultPrinterName = previousDefault
        };

        if (!WinSpoolNative.SetDefaultPrinter(plan.TargetPrinterName))
        {
            int err = Marshal.GetLastPInvokeError();
            return new DefaultPrinterApplyResult
            {
                Success = false,
                TargetPrinterName = plan.TargetPrinterName,
                PreviousDefaultPrinterName = previousDefault,
                Backup = null,
                VerificationStatus = RemediationVerificationStatus.Failed,
                RollbackStatus = RemediationRollbackStatus.Unavailable,
                Message = $"Failed to set default printer to '{plan.TargetPrinterName}': Win32 error {err}."
            };
        }

        // Post-mutation verification
        string? activeDefault = GetDefaultPrinterName();
        bool verified = string.Equals(activeDefault, plan.TargetPrinterName, StringComparison.OrdinalIgnoreCase);

        if (verified)
        {
            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = activeDefault!,
                TargetValue = plan.TargetPrinterName,
                Action = RemediationAction.Preserve,
                Notes = "Verified active default printer."
            };

            return new DefaultPrinterApplyResult
            {
                Success = true,
                TargetPrinterName = plan.TargetPrinterName,
                PreviousDefaultPrinterName = previousDefault,
                ActiveDefaultPrinterName = activeDefault,
                Backup = backup,
                VerificationStatus = RemediationVerificationStatus.Succeeded,
                RollbackStatus = !string.IsNullOrWhiteSpace(previousDefault)
                    ? RemediationRollbackStatus.Available
                    : RemediationRollbackStatus.Unavailable,
                VerificationDetails = [planItem],
                Message = $"Successfully set and verified '{plan.TargetPrinterName}' as the default printer."
            };
        }
        else
        {
            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = activeDefault ?? "(None)",
                TargetValue = plan.TargetPrinterName,
                Action = RemediationAction.Update,
                Notes = "Verification mismatch: active default does not match target."
            };

            return new DefaultPrinterApplyResult
            {
                Success = false,
                TargetPrinterName = plan.TargetPrinterName,
                PreviousDefaultPrinterName = previousDefault,
                ActiveDefaultPrinterName = activeDefault,
                Backup = null,
                VerificationStatus = RemediationVerificationStatus.Failed,
                RollbackStatus = RemediationRollbackStatus.Unavailable,
                VerificationDetails = [planItem],
                Message = $"Verification failed: active default is '{activeDefault ?? "(None)"}', expected '{plan.TargetPrinterName}'."
            };
        }
    }

    private static DefaultPrinterRollbackResult RollbackSetDefaultCore(DefaultPrinterRemediationBackup backup, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(backup.PreviousDefaultPrinterName))
        {
            return new DefaultPrinterRollbackResult
            {
                Success = false,
                TargetPrinterName = backup.TargetPrinterName,
                RestoredPrinterName = null,
                ActiveDefaultPrinterName = GetDefaultPrinterName(),
                RollbackStatus = RemediationRollbackStatus.Unavailable,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = "Cannot rollback: no previous default printer existed."
            };
        }

        if (!WinSpoolNative.SetDefaultPrinter(backup.PreviousDefaultPrinterName))
        {
            int err = Marshal.GetLastPInvokeError();
            return new DefaultPrinterRollbackResult
            {
                Success = false,
                TargetPrinterName = backup.TargetPrinterName,
                RestoredPrinterName = backup.PreviousDefaultPrinterName,
                ActiveDefaultPrinterName = GetDefaultPrinterName(),
                RollbackStatus = RemediationRollbackStatus.Failed,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Failed to restore default printer '{backup.PreviousDefaultPrinterName}': Win32 error {err}."
            };
        }

        // Post-rollback verification
        string? activeDefault = GetDefaultPrinterName();
        bool verified = string.Equals(activeDefault, backup.PreviousDefaultPrinterName, StringComparison.OrdinalIgnoreCase);

        if (verified)
        {
            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = activeDefault!,
                TargetValue = backup.PreviousDefaultPrinterName,
                Action = RemediationAction.Preserve,
                Notes = "Verified restored default printer."
            };

            return new DefaultPrinterRollbackResult
            {
                Success = true,
                TargetPrinterName = backup.TargetPrinterName,
                RestoredPrinterName = backup.PreviousDefaultPrinterName,
                ActiveDefaultPrinterName = activeDefault,
                RollbackStatus = RemediationRollbackStatus.Succeeded,
                VerificationStatus = RemediationVerificationStatus.Succeeded,
                VerificationDetails = [planItem],
                Message = $"Successfully restored and verified '{backup.PreviousDefaultPrinterName}' as default printer."
            };
        }
        else
        {
            var planItem = new RemediationPlanItem
            {
                Layer = "Windows Spooler",
                SettingName = "Default Printer",
                CurrentValue = activeDefault ?? "(None)",
                TargetValue = backup.PreviousDefaultPrinterName,
                Action = RemediationAction.Update,
                Notes = "Rollback verification mismatch: active default does not match restored target."
            };

            return new DefaultPrinterRollbackResult
            {
                Success = false,
                TargetPrinterName = backup.TargetPrinterName,
                RestoredPrinterName = backup.PreviousDefaultPrinterName,
                ActiveDefaultPrinterName = activeDefault,
                RollbackStatus = RemediationRollbackStatus.Failed,
                VerificationStatus = RemediationVerificationStatus.Failed,
                VerificationDetails = [planItem],
                Message = $"Rollback verification failed: active default is '{activeDefault ?? "(None)"}', expected '{backup.PreviousDefaultPrinterName}'."
            };
        }
    }

    internal static string? GetDefaultPrinterInternal() => GetDefaultPrinterName();

    private static string? GetDefaultPrinterName()
    {
        uint cchNeeded = 0;
        WinSpoolNative.GetDefaultPrinter(IntPtr.Zero, ref cchNeeded);
        int lastError = Marshal.GetLastPInvokeError();

        if (cchNeeded == 0 || lastError == WinSpoolNative.ERROR_FILE_NOT_FOUND)
        {
            return null;
        }

        nint bufferSize = checked((nint)cchNeeded * sizeof(char));
        IntPtr pBuffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            if (WinSpoolNative.GetDefaultPrinter(pBuffer, ref cchNeeded))
            {
                return Marshal.PtrToStringUni(pBuffer);
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }
    }
}
