using System.ComponentModel;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation for composite network printer creation (Standard TCP/IP port + printer queue).
/// Coordinates pre-flight analysis, pre-mutation revalidation, port creation/verification, between-step validation,
/// and queue creation/verification without pretending to be an atomic transaction.
/// Automatic rollback is unavailable by design.
/// </summary>
public sealed class WindowsNetworkPrinterCreationProvider : INetworkPrinterCreationProvider
{
    public Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(WindowsPrinterQueueCreationProvider.EnumerateInstalledDriversCore());
    }

    public Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(WindowsTcpIpPrinterPortCreationProvider.CheckStandardTcpIpMonitorExists());
    }

    public Task<NetworkPrinterCreationPlan> PlanNetworkPrinterCreationAsync(
        NetworkPrinterCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string queueName = (request.QueueName ?? string.Empty).Trim();
        string driverName = (request.DriverName ?? string.Empty).Trim();
        string portName = (request.PortName ?? string.Empty).Trim();
        string ipAddress = (request.IPv4Address ?? string.Empty).Trim();
        int tcpPort = request.TcpPort;

        var warnings = new List<string>();
        var plannedChanges = new List<NetworkPrinterCreationPlanItem>();

        // 1. Port prerequisites
        bool isValidIpv4 = WindowsTcpIpPrinterPortCreationProvider.ValidateIPv4Address(ipAddress, out string canonicalIp, out string? ipError);
        if (!isValidIpv4 && ipError != null)
        {
            warnings.Add(ipError);
        }

        bool isValidTcpPort = tcpPort >= 1 && tcpPort <= 65535;
        if (!isValidTcpPort)
        {
            warnings.Add($"TCP destination port {tcpPort} is invalid. Port number must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(portName))
        {
            warnings.Add("Port name is required and cannot be empty.");
        }

        bool monitorAvailable = WindowsTcpIpPrinterPortCreationProvider.CheckStandardTcpIpMonitorExists();
        if (!monitorAvailable)
        {
            warnings.Add("The Windows Standard TCP/IP Port Monitor ('Standard TCP/IP Port') is not available on this system.");
        }

        bool portAlreadyExists = !string.IsNullOrWhiteSpace(portName) &&
            WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(portName);

        if (portAlreadyExists)
        {
            plannedChanges.Add(new NetworkPrinterCreationPlanItem
            {
                StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                Layer = "Windows Standard TCP/IP Port Monitor",
                SettingName = "TCP/IP Printer Port",
                CurrentValue = "Present",
                TargetValue = "Present",
                Action = RemediationAction.Preserve,
                Notes = $"A printer port named '{portName}' already exists. Composite creation requires a new port."
            });
            warnings.Add($"Cannot create port '{portName}' because a printer port with this name already exists.");
        }
        else
        {
            string targetIp = isValidIpv4 ? canonicalIp : ipAddress;
            plannedChanges.Add(new NetworkPrinterCreationPlanItem
            {
                StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                Layer = "Windows Standard TCP/IP Port Monitor",
                SettingName = "TCP/IP Printer Port",
                CurrentValue = "Absent",
                TargetValue = $"{portName} -> {targetIp}:{tcpPort}, RAW, SNMP Disabled",
                Action = RemediationAction.Update,
                Notes = $"Create Standard TCP/IP printer port '{portName}' (IPv4: {targetIp}, TCP Port: {tcpPort}, Protocol: RAW, SNMP: Disabled)."
            });
        }

        // 2. Queue prerequisites
        if (string.IsNullOrWhiteSpace(queueName))
        {
            warnings.Add("Queue name is required and cannot be empty.");
        }

        bool queueAlreadyExists = !string.IsNullOrWhiteSpace(queueName) &&
            WindowsPrinterQueueCreationProvider.CheckPrinterExists(queueName);

        var installedDrivers = WindowsPrinterQueueCreationProvider.EnumerateInstalledDriversCore();
        bool driverExists = !string.IsNullOrWhiteSpace(driverName) &&
            installedDrivers.Any(d => string.Equals(d.Name, driverName, StringComparison.OrdinalIgnoreCase));

        var (resolvedProcessor, resolvedDataType, dataTypeResolution, processorResolved, resolutionNotes) =
            WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataType(driverName);

        string queuePlanNotes = dataTypeResolution == PrinterQueueDataTypeResolution.WindowsDefault
            ? $"Create printer queue '{queueName}' using driver '{driverName}', port '{portName}', print processor '{resolvedProcessor}', with data type resolved by Windows Print Spooler defaults."
            : $"Create printer queue '{queueName}' using driver '{driverName}', port '{portName}', print processor '{resolvedProcessor}', data type '{resolvedDataType}'.";

        if (queueAlreadyExists)
        {
            plannedChanges.Add(new NetworkPrinterCreationPlanItem
            {
                StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                Layer = "Windows Printer Queue",
                SettingName = "Printer Queue",
                CurrentValue = "Present",
                TargetValue = "Present",
                Action = RemediationAction.Preserve,
                Notes = $"A printer queue named '{queueName}' already exists."
            });
            warnings.Add($"Cannot create queue '{queueName}' because a printer queue with this name already exists.");
        }
        else
        {
            plannedChanges.Add(new NetworkPrinterCreationPlanItem
            {
                StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                Layer = "Windows Printer Queue",
                SettingName = "Printer Queue",
                CurrentValue = "Absent",
                TargetValue = $"{queueName} using {driverName} on {portName}",
                Action = RemediationAction.Update,
                Notes = queuePlanNotes
            });
        }

        if (!driverExists)
        {
            warnings.Add($"The specified driver '{driverName}' is not installed locally. Driver installation is out of scope.");
        }

        if (portAlreadyExists)
        {
            warnings.Add($"The port '{portName}' already exists. It will be reused rather than created.");
        }

        if (!monitorAvailable)
        {
            warnings.Add("The Windows Standard TCP/IP Port Monitor is not available on this machine.");
        }

        if (!processorResolved)
        {
            warnings.Add(resolutionNotes);
        }

        warnings.Add("Only the TCP/IP port and printer queue will be created. No driver will be installed or modified.");
        warnings.Add("Automatic composite rollback is unavailable. The queue and port may be removed explicitly using WinForge Printer Management if needed.");

        bool canApply = !string.IsNullOrWhiteSpace(queueName) &&
                        !string.IsNullOrWhiteSpace(portName) &&
                        isValidIpv4 &&
                        isValidTcpPort &&
                        monitorAvailable &&
                        !portAlreadyExists &&
                        !queueAlreadyExists &&
                        driverExists &&
                        processorResolved;

        string assessment = canApply
            ? $"Ready to create network printer '{queueName}' (driver: '{driverName}') on new Standard TCP/IP port '{portName}' ({canonicalIp}:{tcpPort}, RAW)."
            : $"Cannot create network printer '{queueName}'. {string.Join(" ", warnings)}";

        return Task.FromResult(new NetworkPrinterCreationPlan
        {
            QueueName = queueName,
            DriverName = driverName,
            PortName = portName,
            IPv4Address = isValidIpv4 ? canonicalIp : ipAddress,
            TcpPort = tcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = resolvedProcessor,
            DataType = resolvedDataType,
            DataTypeResolution = dataTypeResolution,
            DriverExists = driverExists,
            PrintConfigurationResolved = processorResolved,
            QueueAlreadyExists = queueAlreadyExists,
            PortAlreadyExists = portAlreadyExists,
            StandardTcpIpMonitorAvailable = monitorAvailable,
            CanApply = canApply,
            PlannedChanges = plannedChanges,
            Assessment = assessment,
            Warnings = warnings
        });
    }

    public async Task<NetworkPrinterCreationApplyResult> ApplyNetworkPrinterCreationAsync(
        NetworkPrinterCreationPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (!plan.CanApply)
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Network printer creation plan for '{plan.QueueName}' cannot be applied: {plan.Assessment}"
            };
        }

        // =========================================================================
        // PRE-MUTATION REVALIDATION (Section 10)
        // Cheaply revalidate all prerequisites immediately before the first mutation.
        // If anything fails, perform ZERO mutations.
        // =========================================================================

        if (!WindowsTcpIpPrinterPortCreationProvider.ValidateIPv4Address(plan.IPv4Address, out string canonicalIp, out string? ipError))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Invalid IPv4 address ({ipError}). No changes were made."
            };
        }

        if (plan.TcpPort < 1 || plan.TcpPort > 65535)
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Invalid TCP destination port {plan.TcpPort}. No changes were made."
            };
        }

        if (WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(plan.PortName))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: A port named '{plan.PortName}' already exists. No changes were made."
            };
        }

        if (WindowsPrinterQueueCreationProvider.CheckPrinterExists(plan.QueueName))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: A printer queue named '{plan.QueueName}' already exists. No changes were made."
            };
        }

        if (!WindowsTcpIpPrinterPortCreationProvider.CheckStandardTcpIpMonitorExists())
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = "Pre-mutation check failed: Windows Standard TCP/IP Port Monitor is not available. No changes were made."
            };
        }

        var currentDrivers = WindowsPrinterQueueCreationProvider.EnumerateInstalledDriversCore();
        if (!currentDrivers.Any(d => string.Equals(d.Name, plan.DriverName, StringComparison.OrdinalIgnoreCase)))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Driver '{plan.DriverName}' is no longer installed. No changes were made."
            };
        }

        var (revalProcessor, revalDataType, revalResolution, revalResolved, revalNotes) =
            WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataType(plan.DriverName);

        if (!revalResolved ||
            !string.Equals(revalProcessor, plan.PrintProcessor, StringComparison.OrdinalIgnoreCase) ||
            revalResolution != plan.DataTypeResolution ||
            (plan.DataTypeResolution == PrinterQueueDataTypeResolution.Explicit && !string.Equals(revalDataType, plan.DataType, StringComparison.OrdinalIgnoreCase)))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Driver configuration template changed or became invalid ({revalNotes}). No changes were made."
            };
        }

        var currentProcessors = WindowsPrinterQueueCreationProvider.EnumeratePrintProcessorsCore();
        if (!currentProcessors.Any(p => string.Equals(p, plan.PrintProcessor, StringComparison.OrdinalIgnoreCase)))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Print processor '{plan.PrintProcessor}' is not installed. No changes were made."
            };
        }

        if (plan.DataTypeResolution == PrinterQueueDataTypeResolution.Explicit)
        {
            var currentDatatypes = WindowsPrinterQueueCreationProvider.EnumeratePrintProcessorDatatypesCore(plan.PrintProcessor);
            if (!currentDatatypes.Any(dt => string.Equals(dt, plan.DataType, StringComparison.OrdinalIgnoreCase)))
            {
                return new NetworkPrinterCreationApplyResult
                {
                    Success = false,
                    QueueName = plan.QueueName,
                    PortName = plan.PortName,
                    VerificationStatus = RemediationVerificationStatus.Failed,
                    Message = $"Pre-mutation check failed: Data type '{plan.DataType}' is not supported by processor '{plan.PrintProcessor}'. No changes were made."
                };
            }
        }

        // =========================================================================
        // STEP A: CREATE TCP/IP PORT (Section 11)
        // =========================================================================

        var (portCreated, portErrorMsg, _, _) =
            WindowsTcpIpPrinterPortCreationProvider.CreatePortCore(plan.PortName, canonicalIp, plan.TcpPort);

        if (!portCreated)
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = false,
                    PortVerified = false,
                    QueueCreated = false,
                    QueueVerified = false,
                    Timestamp = DateTimeOffset.UtcNow
                },
                Message = portErrorMsg ?? $"Failed to create Standard TCP/IP printer port '{plan.PortName}'. No printer queue was created. No changes were confirmed."
            };
        }

        var (portVerified, verifiedPortConfig) =
            await WindowsTcpIpPrinterPortCreationProvider.VerifyPortConfigAsyncCore(plan.PortName, canonicalIp, plan.TcpPort, cancellationToken).ConfigureAwait(false);

        if (!portVerified)
        {
            var unverifiedPortStepResult = new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Receipt = new TcpIpPrinterPortCreationReceipt
                {
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    Timestamp = DateTimeOffset.UtcNow
                }
            };

            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = unverifiedPortStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = true,
                    PortVerified = false,
                    QueueCreated = false,
                    QueueVerified = false,
                    Timestamp = DateTimeOffset.UtcNow
                },
                Message = $"Windows reported that TCP/IP port '{plan.PortName}' was created, but WinForge could not verify its effective configuration within the verification window. Printer queue creation was not attempted. The port may remain installed."
            };
        }

        var portStepResult = new TcpIpPrinterPortCreationApplyResult
        {
            Success = true,
            PortName = plan.PortName,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            Receipt = new TcpIpPrinterPortCreationReceipt
            {
                PortName = plan.PortName,
                IPv4Address = canonicalIp,
                TcpPort = plan.TcpPort,
                Protocol = "RAW",
                SnmpEnabled = false,
                Timestamp = DateTimeOffset.UtcNow
            }
        };

        // =========================================================================
        // BETWEEN-STEP REVALIDATION (Section 12)
        // Handled after verified port creation but immediately before AddPrinterW.
        // If anything fails here, do NOT create queue. Result = Partial.
        // =========================================================================

        bool betweenPortStillValid = WindowsTcpIpPrinterPortCreationProvider.TryGetPortConfigInfo(plan.PortName, out var betweenConfig) &&
            betweenConfig != null &&
            string.Equals(betweenConfig.PortName, plan.PortName, StringComparison.OrdinalIgnoreCase) &&
            betweenConfig.Protocol == WinSpoolNative.PROTOCOL_RAWTCP_TYPE &&
            betweenConfig.PortNumber == plan.TcpPort &&
            WindowsTcpIpPrinterPortCreationProvider.IsTargetAddressVerified(betweenConfig.HostAddress, betweenConfig.IPAddress, canonicalIp) &&
            betweenConfig.SNMPEnabled == 0;

        if (!betweenPortStillValid)
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = portStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = false,
                    QueueVerified = false
                },
                Message = $"Standard TCP/IP port '{plan.PortName}' was created and verified, but its configuration became invalid before queue creation. Printer queue creation was aborted. The TCP/IP port remains installed."
            };
        }

        if (WindowsPrinterQueueCreationProvider.CheckPrinterExists(plan.QueueName))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = portStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = false,
                    QueueVerified = false
                },
                Message = $"Standard TCP/IP port '{plan.PortName}' was created and verified, but a printer queue named '{plan.QueueName}' appeared externally before queue creation. Printer queue creation was aborted. The TCP/IP port remains installed."
            };
        }

        var betweenDrivers = WindowsPrinterQueueCreationProvider.EnumerateInstalledDriversCore();
        if (!betweenDrivers.Any(d => string.Equals(d.Name, plan.DriverName, StringComparison.OrdinalIgnoreCase)))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = portStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = false,
                    QueueVerified = false
                },
                Message = $"Standard TCP/IP port '{plan.PortName}' was created and verified, but driver '{plan.DriverName}' was removed before queue creation. Printer queue creation was aborted. The TCP/IP port remains installed."
            };
        }

        var (betweenProcessor, betweenDataType, betweenResolution, betweenResolved, betweenNotes) =
            WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataType(plan.DriverName);

        if (!betweenResolved ||
            !string.Equals(betweenProcessor, plan.PrintProcessor, StringComparison.OrdinalIgnoreCase) ||
            betweenResolution != plan.DataTypeResolution ||
            (plan.DataTypeResolution == PrinterQueueDataTypeResolution.Explicit && !string.Equals(betweenDataType, plan.DataType, StringComparison.OrdinalIgnoreCase)))
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = portStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = false,
                    QueueVerified = false
                },
                Message = $"Standard TCP/IP port '{plan.PortName}' was created and verified, but driver configuration template became ambiguous or invalid ({betweenNotes}). Printer queue creation was aborted. The TCP/IP port remains installed."
            };
        }

        // =========================================================================
        // STEP B: CREATE PRINTER QUEUE (Section 13)
        // =========================================================================

        var (queueCreated, queueWin32Error) = WindowsPrinterQueueCreationProvider.AddPrinterCore(
            plan.QueueName,
            plan.DriverName,
            plan.PortName,
            plan.PrintProcessor,
            plan.DataType,
            plan.DataTypeResolution);

        if (!queueCreated)
        {
            string queueWin32Msg = queueWin32Error == 5
                ? "Access is denied (Win32 error 5). Administrative permissions are required to create a new printer queue."
                : new Win32Exception(queueWin32Error).Message;

            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = portStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = plan.PrintProcessor,
                    DataType = plan.DataType,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = false,
                    QueueVerified = false
                },
                Message = $"TCP/IP port was created successfully, but printer queue creation failed: {queueWin32Msg} (Win32 error {queueWin32Error}). The TCP/IP port remains installed."
            };
        }

        var queueVerifyResult = await WindowsPrinterQueueCreationProvider.VerifyPrinterQueueCoreAsync(
            plan.QueueName,
            plan.DriverName,
            plan.PortName,
            plan.PrintProcessor,
            cancellationToken).ConfigureAwait(false);

        if (!queueVerifyResult.IsVerified)
        {
            return new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                PortStepResult = portStepResult,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IPv4Address = canonicalIp,
                    TcpPort = plan.TcpPort,
                    Protocol = "RAW",
                    SnmpEnabled = false,
                    PrintProcessor = queueVerifyResult.PrintProcessor ?? plan.PrintProcessor,
                    DataType = queueVerifyResult.DataType ?? plan.DataType,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = true,
                    QueueVerified = false,
                    Timestamp = DateTimeOffset.UtcNow
                },
                Message = queueVerifyResult.FailureReason ?? $"Standard TCP/IP port was created and verified, and printer queue '{plan.QueueName}' was reported created by Windows, but queue verification timed out in the Print Spooler. The TCP/IP port remains installed, and the queue may also exist and should be inspected/refreshed in Windows."
            };
        }

        // =========================================================================
        // COMPLETE SUCCESS (Section 13, 17)
        // =========================================================================

        var queueStepResult = new PrinterQueueCreationApplyResult
        {
            Success = true,
            QueueName = plan.QueueName,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            Receipt = new PrinterQueueCreationReceipt
            {
                QueueName = plan.QueueName,
                DriverName = queueVerifyResult.DriverName ?? plan.DriverName,
                PortName = queueVerifyResult.PortName ?? plan.PortName,
                PrintProcessor = queueVerifyResult.PrintProcessor!,
                DataType = queueVerifyResult.DataType!,
                Timestamp = DateTimeOffset.UtcNow
            }
        };

        var receipt = new NetworkPrinterCreationReceipt
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = canonicalIp,
            TcpPort = plan.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = queueVerifyResult.PrintProcessor!,
            DataType = queueVerifyResult.DataType!,
            PortCreated = true,
            PortVerified = true,
            QueueCreated = true,
            QueueVerified = true,
            Timestamp = DateTimeOffset.UtcNow
        };

        var portVerifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Standard TCP/IP Port Monitor",
            SettingName = "TCP/IP Printer Port",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified Standard TCP/IP port '{plan.PortName}' targeting {canonicalIp}:{plan.TcpPort} (RAW, SNMP Disabled)."
        };

        var queueVerifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Printer Queue",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified printer queue '{plan.QueueName}' created with driver '{queueVerifyResult.DriverName}' on port '{queueVerifyResult.PortName}' (print processor: '{queueVerifyResult.PrintProcessor}', data type: '{queueVerifyResult.DataType}')."
        };

        return new NetworkPrinterCreationApplyResult
        {
            Success = true,
            QueueName = plan.QueueName,
            PortName = plan.PortName,
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            PortStepResult = portStepResult,
            QueueStepResult = queueStepResult,
            VerificationDetails = [portVerifiedItem, queueVerifiedItem],
            Message = $"Successfully created and verified network printer '{plan.QueueName}' on port '{plan.PortName}'."
        };
    }
}
