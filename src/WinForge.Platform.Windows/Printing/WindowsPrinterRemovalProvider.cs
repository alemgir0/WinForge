using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation of <see cref="IPrinterRemovalProvider"/> using Win32 Spooler
/// <c>DeletePrinter</c> and <c>OpenPrinterW</c> APIs with strict preflight verification.
/// </summary>
public sealed class WindowsPrinterRemovalProvider : IPrinterRemovalProvider
{
    private const int MaxVerificationAttempts = 6;
    private static readonly TimeSpan VerificationDelay = TimeSpan.FromMilliseconds(100);

    public Task<PrinterRemovalPlan> PlanPrinterRemovalAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => PlanPrinterRemovalCore(printerName, cancellationToken), cancellationToken);
    }

    public async Task<PrinterRemovalApplyResult> ApplyPrinterRemovalAsync(PrinterRemovalPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.PrinterName);

        return await Task.Run(async () => await ApplyPrinterRemovalCoreAsync(plan, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static PrinterRemovalPlan PlanPrinterRemovalCore(string printerName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? currentDefault = GetDefaultPrinterName();
        bool isDefault = !string.IsNullOrEmpty(currentDefault) &&
                         string.Equals(printerName, currentDefault, StringComparison.OrdinalIgnoreCase);

        if (!WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) || hPrinter.IsInvalid)
        {
            int err = Marshal.GetLastPInvokeError();
            return new PrinterRemovalPlan
            {
                PrinterName = printerName,
                IsDefault = isDefault,
                ActiveJobCount = 0,
                CanApply = false,
                Assessment = $"Printer '{printerName}' was not found in Windows Print Spooler (Win32 error {err}).",
                Warnings = ["Queue does not exist or cannot be accessed."]
            };
        }

        using (hPrinter)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (driverName, portName, printProcessor, dataType, jobCount) = ReadPrinterMetadata(hPrinter);

            if (isDefault)
            {
                return new PrinterRemovalPlan
                {
                    PrinterName = printerName,
                    DriverName = driverName,
                    PortName = portName,
                    PrintProcessor = printProcessor,
                    DataType = dataType,
                    IsDefault = true,
                    ActiveJobCount = jobCount,
                    CanApply = false,
                    Assessment = "This printer is currently the default printer. Set another printer as default before removing it.",
                    Warnings =
                    [
                        "Cannot remove the default printer.",
                        "Set another printer as default before removing this queue."
                    ]
                };
            }

            if (jobCount > 0)
            {
                return new PrinterRemovalPlan
                {
                    PrinterName = printerName,
                    DriverName = driverName,
                    PortName = portName,
                    PrintProcessor = printProcessor,
                    DataType = dataType,
                    IsDefault = false,
                    ActiveJobCount = jobCount,
                    CanApply = false,
                    Assessment = $"Queue has {jobCount} active or pending print job(s). All print jobs must be completed before removal.",
                    Warnings =
                    [
                        $"Cannot remove a queue with {jobCount} active or pending print jobs.",
                        "Wait for all print jobs to finish before attempting removal."
                    ]
                };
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

            return new PrinterRemovalPlan
            {
                PrinterName = printerName,
                DriverName = driverName,
                PortName = portName,
                PrintProcessor = printProcessor,
                DataType = dataType,
                IsDefault = false,
                ActiveJobCount = 0,
                CanApply = true,
                PlannedChanges = [planItem],
                Assessment = $"Ready to remove printer queue '{printerName}'. Driver and port will remain intact.",
                Warnings =
                [
                    "Only the Windows printer queue will be removed. The driver and port will be preserved.",
                    "This action cannot be undone. Automatic rollback is not available."
                ]
            };
        }
    }

    private static async Task<PrinterRemovalApplyResult> ApplyPrinterRemovalCoreAsync(PrinterRemovalPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // 1. Revalidate: Queue must not be the default printer
        string? activeDefault = GetDefaultPrinterName();
        if (!string.IsNullOrEmpty(activeDefault) && string.Equals(plan.PrinterName, activeDefault, StringComparison.OrdinalIgnoreCase))
        {
            return new PrinterRemovalApplyResult
            {
                Success = false,
                PrinterName = plan.PrinterName,
                Backup = null,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Precondition failed: '{plan.PrinterName}' is currently the default printer. Set another default printer before removal."
            };
        }

        // 2. Open printer with PRINTER_ALL_ACCESS (including DELETE and administrative rights)
        var defaults = new PRINTER_DEFAULTS
        {
            pDataType = IntPtr.Zero,
            pDevMode = IntPtr.Zero,
            DesiredAccess = WinSpoolNative.PRINTER_ALL_ACCESS
        };

        if (!WinSpoolNative.OpenPrinter(plan.PrinterName, out var hPrinter, defaults) || hPrinter.IsInvalid)
        {
            int openError = Marshal.GetLastPInvokeError();
            return new PrinterRemovalApplyResult
            {
                Success = false,
                PrinterName = plan.PrinterName,
                Backup = null,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = FormatOpenError(plan.PrinterName, openError)
            };
        }

        PrinterRemovalBackup backup;
        bool deleteSuccess;
        int deleteError = 0;

        using (hPrinter)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (driverName, portName, printProcessor, dataType, jobCount) = ReadPrinterMetadata(hPrinter);

            // 3. Revalidate: Must not have active jobs
            if (jobCount > 0)
            {
                return new PrinterRemovalApplyResult
                {
                    Success = false,
                    PrinterName = plan.PrinterName,
                    Backup = null,
                    VerificationStatus = RemediationVerificationStatus.Failed,
                    Message = $"Precondition failed: '{plan.PrinterName}' has {jobCount} active or pending print job(s). All jobs must finish before removal."
                };
            }

            // 4. Capture informational snapshot
            backup = new PrinterRemovalBackup
            {
                PrinterName = plan.PrinterName,
                DriverName = driverName ?? plan.DriverName,
                PortName = portName ?? plan.PortName,
                PrintProcessor = printProcessor ?? plan.PrintProcessor,
                DataType = dataType ?? plan.DataType,
                Timestamp = DateTimeOffset.UtcNow,
                ConfigurationSummary = $"Driver: {driverName ?? plan.DriverName ?? "Unknown"}, Port: {portName ?? plan.PortName ?? "Unknown"}"
            };

            // 5. Delete printer
            deleteSuccess = WinSpoolNative.DeletePrinter(hPrinter);
            if (!deleteSuccess)
            {
                deleteError = Marshal.GetLastPInvokeError();
            }
        } // hPrinter closed here via Dispose/ClosePrinter

        if (!deleteSuccess)
        {
            return new PrinterRemovalApplyResult
            {
                Success = false,
                PrinterName = plan.PrinterName,
                Backup = backup,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = FormatDeleteError(plan.PrinterName, deleteError)
            };
        }

        // 6. Bounded asynchronous verification for queue disappearance
        bool queueStillExists = true;
        for (int attempt = 1; attempt <= MaxVerificationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (attempt > 1)
            {
                await Task.Delay(VerificationDelay, cancellationToken).ConfigureAwait(false);
            }

            queueStillExists = CheckPrinterExists(plan.PrinterName);
            if (!queueStillExists)
            {
                break;
            }
        }

        if (!queueStillExists)
        {
            var verifiedPlanItem = new RemediationPlanItem
            {
                Layer = "Windows Printer Queue",
                SettingName = "Installed Queue",
                CurrentValue = "Removed",
                TargetValue = "Removed",
                Action = RemediationAction.Preserve,
                Notes = "Verified printer queue has been deleted from Windows Print Spooler."
            };

            return new PrinterRemovalApplyResult
            {
                Success = true,
                PrinterName = plan.PrinterName,
                Backup = backup,
                VerificationStatus = RemediationVerificationStatus.Succeeded,
                VerificationDetails = [verifiedPlanItem],
                Message = $"Successfully removed printer queue '{plan.PrinterName}'."
            };
        }
        else
        {
            var mismatchPlanItem = new RemediationPlanItem
            {
                Layer = "Windows Printer Queue",
                SettingName = "Installed Queue",
                CurrentValue = "Present",
                TargetValue = "Removed",
                Action = RemediationAction.Update,
                Notes = "Verification mismatch: printer queue remains present after deletion attempt."
            };

            return new PrinterRemovalApplyResult
            {
                Success = false,
                PrinterName = plan.PrinterName,
                Backup = backup,
                VerificationStatus = RemediationVerificationStatus.Failed,
                VerificationDetails = [mismatchPlanItem],
                Message = $"DeletePrinter succeeded but queue '{plan.PrinterName}' is still present in Windows Print Spooler."
            };
        }
    }

    private static (string? driverName, string? portName, string? printProcessor, string? dataType, int jobCount) ReadPrinterMetadata(SafePrinterHandle hPrinter)
    {
        WinSpoolNative.GetPrinter(hPrinter, 2, IntPtr.Zero, 0, out uint bytesNeeded);
        if (bytesNeeded == 0)
        {
            return (null, null, null, null, 0);
        }

        IntPtr pPrinterInfo = Marshal.AllocHGlobal((nint)bytesNeeded);
        try
        {
            if (!WinSpoolNative.GetPrinter(hPrinter, 2, pPrinterInfo, bytesNeeded, out _))
            {
                return (null, null, null, null, 0);
            }

            var info = Marshal.PtrToStructure<PRINTER_INFO_2>(pPrinterInfo);
            string? driverName = Marshal.PtrToStringUni(info.pDriverName);
            string? portName = Marshal.PtrToStringUni(info.pPortName);
            string? printProcessor = Marshal.PtrToStringUni(info.pPrintProcessor);
            string? dataType = Marshal.PtrToStringUni(info.pDatatype);
            int jobCount = (int)info.cJobs;

            return (driverName, portName, printProcessor, dataType, jobCount);
        }
        finally
        {
            Marshal.FreeHGlobal(pPrinterInfo);
        }
    }

    private static bool CheckPrinterExists(string printerName)
    {
        if (WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) && !hPrinter.IsInvalid)
        {
            hPrinter.Dispose();
            return true;
        }

        return false;
    }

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

    private static string FormatOpenError(string printerName, int errorCode)
    {
        return errorCode switch
        {
            5 => $"Failed to open printer '{printerName}' for deletion: Access is denied (Win32 error 5). Administrative permissions are required to remove this printer queue.",
            2 or 1801 => $"Printer '{printerName}' was not found in Windows Print Spooler (Win32 error {errorCode}).",
            _ => $"Failed to open printer '{printerName}' with administrative access: Win32 error {errorCode}."
        };
    }

    private static string FormatDeleteError(string printerName, int errorCode)
    {
        return errorCode switch
        {
            5 => $"Failed to delete printer queue '{printerName}': Access is denied (Win32 error 5). Administrative permissions are required.",
            _ => $"Failed to delete printer queue '{printerName}': Win32 error {errorCode}."
        };
    }
}
