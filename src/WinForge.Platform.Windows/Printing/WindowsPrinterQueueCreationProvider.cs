using System.ComponentModel;
using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation for discovering drivers and ports, planning, and creating printer queues.
/// Derives print processor and data type exclusively from proven existing queue templates.
/// Automatic rollback is unavailable to guarantee safety against queue replacement race conditions.
/// </summary>
public sealed class WindowsPrinterQueueCreationProvider : IPrinterQueueCreationProvider
{
    private const int MaxVerificationAttempts = 6;
    private const int VerificationDelayMilliseconds = 100;

    public Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EnumerateInstalledDriversCore());
    }

    public Task<IReadOnlyList<ExistingPortInfo>> GetExistingPortsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EnumerateExistingPortsCore());
    }

    public Task<PrinterQueueCreationPlan> PlanPrinterQueueCreationAsync(PrinterQueueCreationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string queueName = (request.QueueName ?? string.Empty).Trim();
        string driverName = (request.DriverName ?? string.Empty).Trim();
        string portName = (request.PortName ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(queueName))
        {
            return Task.FromResult(new PrinterQueueCreationPlan
            {
                QueueName = string.Empty,
                DriverName = driverName,
                PortName = portName,
                DriverExists = false,
                PortExists = false,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = false,
                CanApply = false,
                Assessment = "Printer queue name cannot be empty.",
                Warnings = ["Queue name is required."]
            });
        }

        var installedDrivers = EnumerateInstalledDriversCore();
        var existingPorts = EnumerateExistingPortsCore();
        bool queueAlreadyExists = CheckPrinterExists(queueName);
        bool driverExists = installedDrivers.Any(d => string.Equals(d.Name, driverName, StringComparison.OrdinalIgnoreCase));
        bool portExists = existingPorts.Any(p => string.Equals(p.Name, portName, StringComparison.OrdinalIgnoreCase));

        var (resolvedProcessor, resolvedDataType, processorResolved, resolutionNotes) = ResolvePrintProcessorAndDataType(driverName);

        var plannedChanges = new List<RemediationPlanItem>();
        var warnings = new List<string>();

        if (queueAlreadyExists)
        {
            plannedChanges.Add(new RemediationPlanItem
            {
                Layer = "Windows Printer Queue",
                SettingName = "Installed Queue",
                CurrentValue = "Present",
                TargetValue = "Present",
                Action = RemediationAction.Preserve,
                Notes = $"A printer queue named '{queueName}' already exists."
            });
            warnings.Add($"Cannot create queue '{queueName}' because a printer queue with this name already exists.");
        }
        else
        {
            plannedChanges.Add(new RemediationPlanItem
            {
                Layer = "Windows Printer Queue",
                SettingName = "Installed Queue",
                CurrentValue = "Absent",
                TargetValue = "Present",
                Action = RemediationAction.Update,
                Notes = $"Create printer queue '{queueName}' using driver '{driverName}', port '{portName}', print processor '{resolvedProcessor}', data type '{resolvedDataType}'."
            });
        }

        if (!driverExists)
        {
            warnings.Add($"The specified driver '{driverName}' is not installed locally. Driver installation is out of scope.");
        }

        if (!portExists)
        {
            warnings.Add($"The specified port '{portName}' does not exist locally. Port creation is out of scope.");
        }

        if (!processorResolved)
        {
            warnings.Add(resolutionNotes);
        }

        warnings.Add("Only a printer queue will be created. No driver or port will be installed or modified.");
        warnings.Add("Automatic rollback is unavailable for printer queue creation. The queue may be removed explicitly using Remove Printer Queue if needed.");

        bool canApply = !queueAlreadyExists && driverExists && portExists && processorResolved;
        string assessment = canApply
            ? $"Ready to create printer queue '{queueName}' using driver '{driverName}' and port '{portName}'."
            : $"Cannot create printer queue '{queueName}'. {string.Join(" ", warnings)}";

        return Task.FromResult(new PrinterQueueCreationPlan
        {
            QueueName = queueName,
            DriverName = driverName,
            PortName = portName,
            PrintProcessor = resolvedProcessor,
            DataType = resolvedDataType,
            DriverExists = driverExists,
            PortExists = portExists,
            QueueAlreadyExists = queueAlreadyExists,
            PrintConfigurationResolved = processorResolved,
            CanApply = canApply,
            PlannedChanges = plannedChanges,
            Assessment = assessment,
            Warnings = warnings
        });
    }

    public async Task<PrinterQueueCreationApplyResult> ApplyPrinterQueueCreationAsync(PrinterQueueCreationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (!plan.CanApply || !plan.PrintConfigurationResolved || string.IsNullOrWhiteSpace(plan.PrintProcessor) || string.IsNullOrWhiteSpace(plan.DataType))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Creation plan for '{plan.QueueName}' cannot be applied: {plan.Assessment}"
            };
        }

        // Stale state preflight revalidation
        if (CheckPrinterExists(plan.QueueName))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer queue '{plan.QueueName}': A queue with this name already exists."
            };
        }

        var currentDrivers = EnumerateInstalledDriversCore();
        if (!currentDrivers.Any(d => string.Equals(d.Name, plan.DriverName, StringComparison.OrdinalIgnoreCase)))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer queue '{plan.QueueName}': Driver '{plan.DriverName}' is no longer installed."
            };
        }

        var currentPorts = EnumerateExistingPortsCore();
        if (!currentPorts.Any(p => string.Equals(p.Name, plan.PortName, StringComparison.OrdinalIgnoreCase)))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer queue '{plan.QueueName}': Port '{plan.PortName}' no longer exists."
            };
        }

        var currentProcessors = EnumeratePrintProcessorsCore();
        if (!currentProcessors.Any(p => string.Equals(p, plan.PrintProcessor, StringComparison.OrdinalIgnoreCase)))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer queue '{plan.QueueName}': Print processor '{plan.PrintProcessor}' is not installed."
            };
        }

        var currentDatatypes = EnumeratePrintProcessorDatatypesCore(plan.PrintProcessor);
        if (!currentDatatypes.Any(dt => string.Equals(dt, plan.DataType, StringComparison.OrdinalIgnoreCase)))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer queue '{plan.QueueName}': Data type '{plan.DataType}' is not supported by print processor '{plan.PrintProcessor}'."
            };
        }

        // Perform AddPrinterW native call
        var (addPrinterSuccess, win32Error) = AddPrinterCore(plan.QueueName, plan.DriverName, plan.PortName, plan.PrintProcessor, plan.DataType);

        if (!addPrinterSuccess)
        {
            string win32ErrorMsg = win32Error == 5
                ? "Access is denied (Win32 error 5). Administrative permissions are required to create a new printer queue."
                : new Win32Exception(win32Error).Message;

            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Failed to create printer queue '{plan.QueueName}': {win32ErrorMsg} (Win32 error {win32Error})."
            };
        }

        // Bounded asynchronous verification
        var (isVerified, verifiedDriver, verifiedPort) = await VerifyPrinterQueueCoreAsync(plan.QueueName, plan.DriverName, plan.PortName, cancellationToken).ConfigureAwait(false);

        if (!isVerified)
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Printer queue '{plan.QueueName}' was created by Windows but could not be verified in the Print Spooler within the verification window."
            };
        }

        var receipt = new PrinterQueueCreationReceipt
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            Timestamp = DateTimeOffset.UtcNow
        };

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Installed Queue",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified printer queue '{plan.QueueName}' created with driver '{verifiedDriver}' on port '{verifiedPort}'."
        };

        return new PrinterQueueCreationApplyResult
        {
            Success = true,
            QueueName = plan.QueueName,
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [verifiedItem],
            Message = $"Successfully created and verified printer queue '{plan.QueueName}'."
        };
    }

    internal static (bool Success, int Win32Error) AddPrinterCore(
        string queueName,
        string driverName,
        string portName,
        string printProcessor,
        string dataType)
    {
        int win32Error = 0;
        bool addPrinterSuccess = false;

        var printerInfo = new PRINTER_INFO_2
        {
            pServerName = IntPtr.Zero,
            pPrinterName = Marshal.StringToHGlobalUni(queueName),
            pShareName = IntPtr.Zero,
            pPortName = Marshal.StringToHGlobalUni(portName),
            pDriverName = Marshal.StringToHGlobalUni(driverName),
            pComment = IntPtr.Zero,
            pLocation = IntPtr.Zero,
            pDevMode = IntPtr.Zero,
            pSepFile = IntPtr.Zero,
            pPrintProcessor = Marshal.StringToHGlobalUni(printProcessor),
            pDatatype = Marshal.StringToHGlobalUni(dataType),
            pParameters = IntPtr.Zero,
            pSecurityDescriptor = IntPtr.Zero,
            Attributes = (uint)PrinterAttributes.PRINTER_ATTRIBUTE_LOCAL,
            Priority = 0,
            DefaultPriority = 0,
            StartTime = 0,
            UntilTime = 0,
            Status = 0,
            cJobs = 0,
            AveragePPM = 0
        };

        IntPtr pPrinterInfo2 = Marshal.AllocHGlobal(Marshal.SizeOf<PRINTER_INFO_2>());
        try
        {
            Marshal.StructureToPtr(printerInfo, pPrinterInfo2, false);

            using (var handle = WinSpoolNative.AddPrinter(null, 2, pPrinterInfo2))
            {
                if (handle.IsInvalid)
                {
                    win32Error = Marshal.GetLastPInvokeError();
                    addPrinterSuccess = false;
                }
                else
                {
                    addPrinterSuccess = true;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(printerInfo.pPrinterName);
            Marshal.FreeHGlobal(printerInfo.pPortName);
            Marshal.FreeHGlobal(printerInfo.pDriverName);
            Marshal.FreeHGlobal(printerInfo.pPrintProcessor);
            Marshal.FreeHGlobal(printerInfo.pDatatype);
            Marshal.FreeHGlobal(pPrinterInfo2);
        }

        return (addPrinterSuccess, win32Error);
    }

    internal static async Task<(bool Verified, string? VerifiedDriver, string? VerifiedPort)> VerifyPrinterQueueCoreAsync(
        string queueName,
        string expectedDriver,
        string expectedPort,
        CancellationToken cancellationToken = default)
    {
        bool isVerified = false;
        string? verifiedDriver = null;
        string? verifiedPort = null;

        for (int attempt = 1; attempt <= MaxVerificationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 1)
            {
                await Task.Delay(VerificationDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }

            if (TryGetPrinterInfo2(queueName, out _, out verifiedDriver, out verifiedPort, out _))
            {
                if (string.Equals(verifiedDriver, expectedDriver, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(verifiedPort, expectedPort, StringComparison.OrdinalIgnoreCase))
                {
                    isVerified = true;
                    break;
                }
            }
        }

        return (isVerified, verifiedDriver, verifiedPort);
    }

    internal static (string PrintProcessor, string DataType, bool Resolved, string Notes) ResolvePrintProcessorAndDataType(string driverName)
    {
        var installedProcessors = EnumeratePrintProcessorsCore();

        // 1. Inspect existing queues using the selected driver
        var existingQueues = EnumerateExistingQueuesCore();
        var matchingQueues = existingQueues
            .Where(q => string.Equals(q.DriverName, driverName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingQueues.Count == 0)
        {
            return (string.Empty, string.Empty, false,
                $"Cannot safely determine print processor and data type for driver '{driverName}' because no existing printer queue uses this driver as a proven template.");
        }

        // 2. Reject if any existing queue using this driver has an incomplete configuration
        bool hasIncomplete = matchingQueues.Any(q =>
            string.IsNullOrWhiteSpace(q.PrintProcessor) ||
            string.IsNullOrWhiteSpace(q.DataType));

        if (hasIncomplete)
        {
            return (string.Empty, string.Empty, false,
                $"One or more existing printer queues using driver '{driverName}' have incomplete print processor or data type configurations. WinForge cannot safely derive a creation template.");
        }

        // 3. Group by case-insensitive normalized (Processor, DataType)
        var distinctConfigurations = matchingQueues
            .Select(q => (Processor: q.PrintProcessor.Trim(), DataType: q.DataType.Trim()))
            .GroupBy(p => (Processor: p.Processor.ToUpperInvariant(), DataType: p.DataType.ToUpperInvariant()))
            .Select(g => g.First())
            .ToList();

        if (distinctConfigurations.Count > 1)
        {
            var conflictList = string.Join(", ", distinctConfigurations.Select(p => $"'{p.Processor}/{p.DataType}'"));
            return (string.Empty, string.Empty, false,
                $"The installed driver '{driverName}' has ambiguous queue configurations across existing queues ({conflictList}). WinForge cannot safely select a template automatically.");
        }

        var proven = distinctConfigurations[0];

        // 4. Validate proven PrintProcessor exists locally
        if (!installedProcessors.Any(p => string.Equals(p, proven.Processor, StringComparison.OrdinalIgnoreCase)))
        {
            return (string.Empty, string.Empty, false,
                $"Proven print processor '{proven.Processor}' for driver '{driverName}' is not installed locally.");
        }

        // 5. Validate proven DataType is supported by that PrintProcessor
        var supportedDataTypes = EnumeratePrintProcessorDatatypesCore(proven.Processor);
        if (!supportedDataTypes.Any(dt => string.Equals(dt, proven.DataType, StringComparison.OrdinalIgnoreCase)))
        {
            return (string.Empty, string.Empty, false,
                $"Proven data type '{proven.DataType}' is not supported by print processor '{proven.Processor}'.");
        }

        return (proven.Processor, proven.DataType, true,
            $"Resolved from existing printer queue configuration using driver '{driverName}'.");
    }

    internal static IReadOnlyList<InstalledDriverInfo> EnumerateInstalledDriversCore()
    {
        var results = new List<InstalledDriverInfo>();
        uint level = 2;

        WinSpoolNative.EnumPrinterDrivers(null, null, level, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return results;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumPrinterDrivers(null, null, level, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<DRIVER_INFO_2>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<DRIVER_INFO_2>(pCurrent);

                    string? driverName = Marshal.PtrToStringUni(info.pName);
                    string? environment = Marshal.PtrToStringUni(info.pEnvironment);

                    if (!string.IsNullOrWhiteSpace(driverName))
                    {
                        results.Add(new InstalledDriverInfo
                        {
                            Name = driverName,
                            Environment = environment,
                            Version = info.cVersion
                        });
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }

        return results
            .GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static IReadOnlyList<ExistingPortInfo> EnumerateExistingPortsCore()
    {
        var results = new List<ExistingPortInfo>();
        uint level = 2;

        WinSpoolNative.EnumPorts(null, level, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return results;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumPorts(null, level, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<PORT_INFO_2>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<PORT_INFO_2>(pCurrent);

                    string? portName = Marshal.PtrToStringUni(info.pPortName);
                    string? monitorName = Marshal.PtrToStringUni(info.pMonitorName);
                    string? description = Marshal.PtrToStringUni(info.pDescription);

                    if (!string.IsNullOrWhiteSpace(portName))
                    {
                        results.Add(new ExistingPortInfo
                        {
                            Name = portName,
                            MonitorName = monitorName,
                            Description = description,
                            PortType = info.fPortType
                        });
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }

        return results
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static IReadOnlyList<string> EnumeratePrintProcessorsCore()
    {
        var results = new List<string>();
        uint level = 1;

        WinSpoolNative.EnumPrintProcessors(null, null, level, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return results;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumPrintProcessors(null, null, level, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<PRINTPROCESSOR_INFO_1>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<PRINTPROCESSOR_INFO_1>(pCurrent);

                    string? name = Marshal.PtrToStringUni(info.pName);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        results.Add(name);
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static IReadOnlyList<string> EnumeratePrintProcessorDatatypesCore(string printProcessorName)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(printProcessorName))
        {
            return results;
        }

        uint level = 1;
        WinSpoolNative.EnumPrintProcessorDatatypes(null, printProcessorName, level, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return results;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumPrintProcessorDatatypes(null, printProcessorName, level, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<DATATYPES_INFO_1>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<DATATYPES_INFO_1>(pCurrent);

                    string? name = Marshal.PtrToStringUni(info.pName);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        results.Add(name);
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private sealed record ExistingQueueInfo(string PrinterName, string DriverName, string PrintProcessor, string DataType);

    private static IReadOnlyList<ExistingQueueInfo> EnumerateExistingQueuesCore()
    {
        var results = new List<ExistingQueueInfo>();
        uint flags = WinSpoolNative.PRINTER_ENUM_LOCAL | WinSpoolNative.PRINTER_ENUM_CONNECTIONS;

        WinSpoolNative.EnumPrinters(flags, null, 2, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return results;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumPrinters(flags, null, 2, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<PRINTER_INFO_2>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<PRINTER_INFO_2>(pCurrent);

                    string? printerName = Marshal.PtrToStringUni(info.pPrinterName);
                    string? driverName = Marshal.PtrToStringUni(info.pDriverName);
                    string? printProcessor = Marshal.PtrToStringUni(info.pPrintProcessor);
                    string? datatype = Marshal.PtrToStringUni(info.pDatatype);

                    if (!string.IsNullOrWhiteSpace(printerName) && !string.IsNullOrWhiteSpace(driverName))
                    {
                        results.Add(new ExistingQueueInfo(printerName, driverName, printProcessor ?? string.Empty, datatype ?? string.Empty));
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }

        return results;
    }

    internal static bool CheckPrinterExists(string printerName)
    {
        if (WinSpoolNative.OpenPrinter(printerName, out var handle, IntPtr.Zero))
        {
            using (handle)
            {
                return !handle.IsInvalid;
            }
        }
        return false;
    }

    internal static bool TryGetPrinterInfo2(
        string printerName,
        out string? name,
        out string? driverName,
        out string? portName,
        out uint jobCount)
    {
        name = null;
        driverName = null;
        portName = null;
        jobCount = 0;

        if (!WinSpoolNative.OpenPrinter(printerName, out var handle, IntPtr.Zero) || handle.IsInvalid)
        {
            return false;
        }

        using (handle)
        {
            WinSpoolNative.GetPrinter(handle, 2, IntPtr.Zero, 0, out uint bytesNeeded);
            if (bytesNeeded == 0)
            {
                return false;
            }

            IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
            try
            {
                if (WinSpoolNative.GetPrinter(handle, 2, pBuffer, bytesNeeded, out _))
                {
                    var info = Marshal.PtrToStructure<PRINTER_INFO_2>(pBuffer);
                    name = Marshal.PtrToStringUni(info.pPrinterName);
                    driverName = Marshal.PtrToStringUni(info.pDriverName);
                    portName = Marshal.PtrToStringUni(info.pPortName);
                    jobCount = info.cJobs;
                    return true;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pBuffer);
            }
        }

        return false;
    }
}
