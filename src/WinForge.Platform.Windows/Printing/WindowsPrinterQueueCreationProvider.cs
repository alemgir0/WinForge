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

        var (resolvedProcessor, resolvedDataType, dataTypeResolution, processorResolved, resolutionNotes) = ResolvePrintProcessorAndDataType(driverName);

        var plannedChanges = new List<RemediationPlanItem>();
        var warnings = new List<string>();

        string planNotes = dataTypeResolution == PrinterQueueDataTypeResolution.WindowsDefault
            ? $"Create printer queue '{queueName}' using driver '{driverName}', port '{portName}', print processor '{resolvedProcessor}', with data type resolved by Windows Print Spooler defaults."
            : $"Create printer queue '{queueName}' using driver '{driverName}', port '{portName}', print processor '{resolvedProcessor}', data type '{resolvedDataType}'.";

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
                Notes = planNotes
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
            DataTypeResolution = dataTypeResolution,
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

        var (revalProcessor, revalDataType, revalResolution, revalResolved, revalNotes) = ResolvePrintProcessorAndDataType(plan.DriverName);
        if (!revalResolved ||
            !string.Equals(revalProcessor, plan.PrintProcessor, StringComparison.OrdinalIgnoreCase) ||
            revalResolution != plan.DataTypeResolution ||
            (plan.DataTypeResolution == PrinterQueueDataTypeResolution.Explicit && !string.Equals(revalDataType, plan.DataType, StringComparison.OrdinalIgnoreCase)))
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer queue '{plan.QueueName}': Driver configuration template changed or became invalid ({revalNotes})."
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

        if (plan.DataTypeResolution == PrinterQueueDataTypeResolution.Explicit)
        {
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
        }

        // Perform AddPrinterW native call
        var (addPrinterSuccess, win32Error) = AddPrinterCore(
            plan.QueueName,
            plan.DriverName,
            plan.PortName,
            plan.PrintProcessor,
            plan.DataType,
            plan.DataTypeResolution);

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
        var verifyResult = await VerifyPrinterQueueCoreAsync(
            plan.QueueName,
            plan.DriverName,
            plan.PortName,
            plan.PrintProcessor,
            cancellationToken).ConfigureAwait(false);

        if (!verifyResult.IsVerified)
        {
            return new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = verifyResult.FailureReason ?? $"Printer queue '{plan.QueueName}' was created by Windows but could not be verified in the Print Spooler within the verification window."
            };
        }

        var receipt = new PrinterQueueCreationReceipt
        {
            QueueName = plan.QueueName,
            DriverName = verifyResult.DriverName ?? plan.DriverName,
            PortName = verifyResult.PortName ?? plan.PortName,
            PrintProcessor = verifyResult.PrintProcessor!,
            DataType = verifyResult.DataType!,
            Timestamp = DateTimeOffset.UtcNow
        };

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Installed Queue",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified printer queue '{plan.QueueName}' created with driver '{verifyResult.DriverName}' on port '{verifyResult.PortName}' (print processor: '{verifyResult.PrintProcessor}', data type: '{verifyResult.DataType}')."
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
        string dataType,
        PrinterQueueDataTypeResolution dataTypeResolution)
    {
        int win32Error = 0;
        bool addPrinterSuccess = false;

        IntPtr pPrintProcessor = Marshal.StringToHGlobalUni(printProcessor);
        IntPtr pDatatype = dataTypeResolution == PrinterQueueDataTypeResolution.WindowsDefault
            ? IntPtr.Zero
            : Marshal.StringToHGlobalUni(dataType);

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
            pPrintProcessor = pPrintProcessor,
            pDatatype = pDatatype,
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
            Marshal.FreeHGlobal(pPrinterInfo2);
            if (printerInfo.pPrinterName != IntPtr.Zero) Marshal.FreeHGlobal(printerInfo.pPrinterName);
            if (printerInfo.pPortName != IntPtr.Zero) Marshal.FreeHGlobal(printerInfo.pPortName);
            if (printerInfo.pDriverName != IntPtr.Zero) Marshal.FreeHGlobal(printerInfo.pDriverName);
            if (pPrintProcessor != IntPtr.Zero) Marshal.FreeHGlobal(pPrintProcessor);
            if (pDatatype != IntPtr.Zero) Marshal.FreeHGlobal(pDatatype);
        }

        return (addPrinterSuccess, win32Error);
    }

    internal sealed record VerifiedPrinterQueueResult
    {
        public bool IsVerified { get; init; }
        public string? QueueName { get; init; }
        public string? DriverName { get; init; }
        public string? PortName { get; init; }
        public string? PrintProcessor { get; init; }
        public string? DataType { get; init; }
        public string? FailureReason { get; init; }
    }

    internal static async Task<VerifiedPrinterQueueResult> VerifyPrinterQueueCoreAsync(
        string queueName,
        string expectedDriver,
        string expectedPort,
        string expectedProcessor,
        CancellationToken cancellationToken = default)
    {
        string? verifiedName = null;
        string? verifiedDriver = null;
        string? verifiedPort = null;
        string? verifiedProcessor = null;
        string? verifiedDataType = null;
        string? failureReason = null;
        bool foundQueue = false;

        for (int attempt = 1; attempt <= MaxVerificationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 1)
            {
                await Task.Delay(VerificationDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }

            if (TryGetPrinterInfo2(queueName, out verifiedName, out verifiedDriver, out verifiedPort, out verifiedProcessor, out verifiedDataType, out _))
            {
                foundQueue = true;

                var (isVerified, propFailure) = VerifyPrinterQueuePropertiesCore(
                    queueName,
                    expectedDriver,
                    expectedPort,
                    expectedProcessor,
                    verifiedName,
                    verifiedDriver,
                    verifiedPort,
                    verifiedProcessor,
                    verifiedDataType,
                    EnumeratePrintProcessorsCore,
                    EnumeratePrintProcessorDatatypesCore);

                if (!isVerified)
                {
                    failureReason = propFailure;
                    continue;
                }

                // Complete verified success
                return new VerifiedPrinterQueueResult
                {
                    IsVerified = true,
                    QueueName = verifiedName,
                    DriverName = verifiedDriver,
                    PortName = verifiedPort,
                    PrintProcessor = verifiedProcessor,
                    DataType = verifiedDataType
                };
            }
        }

        return new VerifiedPrinterQueueResult
        {
            IsVerified = false,
            FailureReason = failureReason ?? (foundQueue
                ? $"Printer queue '{queueName}' was detected, but properties could not be fully verified."
                : $"Printer queue '{queueName}' was not found in the Print Spooler within the verification window.")
        };
    }

    internal static (bool IsVerified, string? FailureReason) VerifyPrinterQueuePropertiesCore(
        string expectedQueueName,
        string expectedDriver,
        string expectedPort,
        string expectedProcessor,
        string? actualQueueName,
        string? actualDriver,
        string? actualPort,
        string? actualProcessor,
        string? actualDataType,
        Func<IReadOnlyList<string>> getInstalledProcessors,
        Func<string, IReadOnlyList<string>> getSupportedDataTypes)
    {
        if (!string.Equals(actualQueueName, expectedQueueName, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"Printer queue identity mismatch: Expected queue name '{expectedQueueName}', but Windows reported '{actualQueueName}'.");
        }

        if (!string.Equals(actualDriver, expectedDriver, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"Printer driver mismatch on created queue '{expectedQueueName}': Expected '{expectedDriver}', but Windows reported '{actualDriver}'.");
        }

        if (!string.Equals(actualPort, expectedPort, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"Printer port mismatch on created queue '{expectedQueueName}': Expected '{expectedPort}', but Windows reported '{actualPort}'.");
        }

        if (string.IsNullOrWhiteSpace(actualProcessor))
        {
            return (false, $"Printer queue '{expectedQueueName}' was created by Windows, but no print processor was assigned.");
        }

        if (!string.Equals(actualProcessor, expectedProcessor, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"Printer print processor mismatch on created queue '{expectedQueueName}': Expected '{expectedProcessor}', but Windows reported '{actualProcessor}'.");
        }

        if (string.IsNullOrWhiteSpace(actualDataType))
        {
            return (false, $"Printer queue '{expectedQueueName}' was created by Windows, but no data type was assigned.");
        }

        var installedProcessors = getInstalledProcessors();
        if (!installedProcessors.Any(p => string.Equals(p, actualProcessor, StringComparison.OrdinalIgnoreCase)))
        {
            return (false, $"Printer queue '{expectedQueueName}' was created by Windows, but assigned print processor '{actualProcessor}' is not installed locally.");
        }

        var supportedDataTypes = getSupportedDataTypes(actualProcessor);
        if (!supportedDataTypes.Any(dt => string.Equals(dt, actualDataType, StringComparison.OrdinalIgnoreCase)))
        {
            return (false, $"Printer queue '{expectedQueueName}' was created by Windows, but assigned data type '{actualDataType}' is not supported by print processor '{actualProcessor}'.");
        }

        return (true, null);
    }

    internal sealed record DriverMetadataInfo8(
        string DriverName,
        string PrintProcessor,
        string DefaultDataType,
        string Environment);

    internal static DriverMetadataInfo8? GetDriverInfo8Core(string driverName)
    {
        if (string.IsNullOrWhiteSpace(driverName))
        {
            return null;
        }

        WinSpoolNative.EnumPrinterDrivers(null, null, 8, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return null;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumPrinterDrivers(null, null, 8, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<DRIVER_INFO_8>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<DRIVER_INFO_8>(pCurrent);

                    string? name = Marshal.PtrToStringUni(info.pName);
                    if (!string.IsNullOrWhiteSpace(name) && string.Equals(name, driverName, StringComparison.OrdinalIgnoreCase))
                    {
                        string? printProcessor = Marshal.PtrToStringUni(info.pszPrintProcessor);
                        string? defaultDataType = Marshal.PtrToStringUni(info.pDefaultDataType);
                        string? env = Marshal.PtrToStringUni(info.pEnvironment);

                        return new DriverMetadataInfo8(
                            name,
                            printProcessor?.Trim() ?? string.Empty,
                            defaultDataType?.Trim() ?? string.Empty,
                            env ?? string.Empty);
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }

        return null;
    }

    internal static (string PrintProcessor, string DataType, PrinterQueueDataTypeResolution DataTypeResolution, bool Resolved, string Notes) ResolvePrintProcessorAndDataType(string driverName)
    {
        return ResolvePrintProcessorAndDataTypeInternal(
            driverName,
            EnumerateInstalledDriversCore,
            EnumerateExistingQueuesCore,
            GetDriverInfo8Core,
            EnumeratePrintProcessorsCore,
            EnumeratePrintProcessorDatatypesCore);
    }

    internal static (string PrintProcessor, string DataType, PrinterQueueDataTypeResolution DataTypeResolution, bool Resolved, string Notes) ResolvePrintProcessorAndDataTypeInternal(
        string driverName,
        Func<IReadOnlyList<InstalledDriverInfo>> getInstalledDrivers,
        Func<IReadOnlyList<ExistingQueueInfo>> getExistingQueues,
        Func<string, DriverMetadataInfo8?> getDriverInfo8,
        Func<IReadOnlyList<string>> getInstalledProcessors,
        Func<string, IReadOnlyList<string>> getSupportedDataTypes)
    {
        if (string.IsNullOrWhiteSpace(driverName))
        {
            return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false, "Driver name cannot be empty.");
        }

        var installedDrivers = getInstalledDrivers();
        if (!installedDrivers.Any(d => string.Equals(d.Name, driverName, StringComparison.OrdinalIgnoreCase)))
        {
            return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false, $"The specified driver '{driverName}' is not installed locally.");
        }

        var installedProcessors = getInstalledProcessors();

        // 1. Inspect existing queues using the selected driver
        var existingQueues = getExistingQueues();
        var matchingQueues = existingQueues
            .Where(q => string.Equals(q.DriverName, driverName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingQueues.Count == 0)
        {
            // CASE B: No existing queues -> resolve from DRIVER_INFO_8 metadata
            var metadata = getDriverInfo8(driverName);
            if (metadata == null)
            {
                return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                    $"DRIVER_INFO_8 metadata is unavailable for driver '{driverName}'. WinForge cannot safely determine print processor without an existing template queue.");
            }

            if (string.IsNullOrWhiteSpace(metadata.PrintProcessor))
            {
                return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                    $"DRIVER_INFO_8 metadata for driver '{driverName}' does not specify a print processor.");
            }

            if (!installedProcessors.Any(p => string.Equals(p, metadata.PrintProcessor, StringComparison.OrdinalIgnoreCase)))
            {
                return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                    $"Print processor '{metadata.PrintProcessor}' specified by driver '{driverName}' metadata is not installed locally.");
            }

            if (!string.IsNullOrWhiteSpace(metadata.DefaultDataType))
            {
                var supportedDataTypesForDriver = getSupportedDataTypes(metadata.PrintProcessor);
                if (!supportedDataTypesForDriver.Any(dt => string.Equals(dt, metadata.DefaultDataType, StringComparison.OrdinalIgnoreCase)))
                {
                    return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                        $"Default data type '{metadata.DefaultDataType}' is not supported by print processor '{metadata.PrintProcessor}' for driver '{driverName}'.");
                }

                return (metadata.PrintProcessor, metadata.DefaultDataType, PrinterQueueDataTypeResolution.Explicit, true,
                    $"Print processor '{metadata.PrintProcessor}' and default data type '{metadata.DefaultDataType}' safely resolved from installed driver metadata (DRIVER_INFO_8).");
            }

            // pDefaultDataType is NULL/empty: use Windows-default resolution
            return (metadata.PrintProcessor, "Windows default (resolved during creation)", PrinterQueueDataTypeResolution.WindowsDefault, true,
                $"Print processor '{metadata.PrintProcessor}' resolved from driver metadata (DRIVER_INFO_8); data type will be resolved by Windows Print Spooler defaults during queue creation.");
        }

        // CASE A: One or more existing queues use this driver
        // 2. Reject if any existing queue using this driver has an incomplete configuration
        bool hasIncomplete = matchingQueues.Any(q =>
            string.IsNullOrWhiteSpace(q.PrintProcessor) ||
            string.IsNullOrWhiteSpace(q.DataType));

        if (hasIncomplete)
        {
            return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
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
            return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                $"The installed driver '{driverName}' has ambiguous queue configurations across existing queues ({conflictList}). WinForge cannot safely select a template automatically.");
        }

        var proven = distinctConfigurations[0];

        // 4. Validate proven PrintProcessor exists locally
        if (!installedProcessors.Any(p => string.Equals(p, proven.Processor, StringComparison.OrdinalIgnoreCase)))
        {
            return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                $"Proven print processor '{proven.Processor}' for driver '{driverName}' is not installed locally.");
        }

        // 5. Validate proven DataType is supported by that PrintProcessor
        var supportedDataTypes = getSupportedDataTypes(proven.Processor);
        if (!supportedDataTypes.Any(dt => string.Equals(dt, proven.DataType, StringComparison.OrdinalIgnoreCase)))
        {
            return (string.Empty, string.Empty, PrinterQueueDataTypeResolution.Explicit, false,
                $"Proven data type '{proven.DataType}' is not supported by print processor '{proven.Processor}'.");
        }

        return (proven.Processor, proven.DataType, PrinterQueueDataTypeResolution.Explicit, true,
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

    internal sealed record ExistingQueueInfo(string PrinterName, string DriverName, string PrintProcessor, string DataType);

    internal static IReadOnlyList<ExistingQueueInfo> EnumerateExistingQueuesCore()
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
        out string? printProcessor,
        out string? dataType,
        out uint jobCount)
    {
        name = null;
        driverName = null;
        portName = null;
        printProcessor = null;
        dataType = null;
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
                    printProcessor = Marshal.PtrToStringUni(info.pPrintProcessor);
                    dataType = Marshal.PtrToStringUni(info.pDatatype);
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

    internal static bool TryGetPrinterInfo2(
        string printerName,
        out string? name,
        out string? driverName,
        out string? portName,
        out uint jobCount)
    {
        return TryGetPrinterInfo2(printerName, out name, out driverName, out portName, out _, out _, out jobCount);
    }
}
