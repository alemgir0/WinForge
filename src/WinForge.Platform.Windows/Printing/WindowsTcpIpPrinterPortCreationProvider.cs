using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation for discovering Standard TCP/IP Port Monitor, planning, and creating TCP/IP printer ports.
/// Uses the documented TCPMON Xcv interface (OpenPrinterW with ",XcvMonitor Standard TCP/IP Port" and XcvData with AddPort / GetConfigInfo).
/// Automatic rollback is unavailable to guarantee safety against port replacement race conditions.
/// </summary>
public sealed class WindowsTcpIpPrinterPortCreationProvider : ITcpIpPrinterPortCreationProvider
{
    private const string StandardTcpIpMonitorName = "Standard TCP/IP Port";
    private const string XcvMonitorEndpoint = ",XcvMonitor Standard TCP/IP Port";
    private const string XcvPortEndpointPrefix = ",XcvPort ";
    private const int MaxVerificationAttempts = 6;
    private const int VerificationDelayMilliseconds = 100;

    public Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(CheckStandardTcpIpMonitorExists());
    }

    public Task<TcpIpPrinterPortCreationPlan> PlanTcpIpPrinterPortCreationAsync(TcpIpPrinterPortCreationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string portName = (request.PortName ?? string.Empty).Trim();
        string ipAddress = (request.IPv4Address ?? string.Empty).Trim();
        int tcpPort = request.TcpPort;

        var warnings = new List<string>();
        var plannedChanges = new List<RemediationPlanItem>();

        // Validate IPv4 Address literal
        bool isValidIpv4 = ValidateIPv4Address(ipAddress, out string canonicalIp, out string? ipError);
        if (!isValidIpv4 && ipError != null)
        {
            warnings.Add(ipError);
        }

        // Validate TCP destination port
        bool isValidTcpPort = tcpPort >= 1 && tcpPort <= 65535;
        if (!isValidTcpPort)
        {
            warnings.Add($"TCP destination port {tcpPort} is invalid. Port number must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(portName))
        {
            warnings.Add("Port name is required and cannot be empty.");
        }

        bool monitorAvailable = CheckStandardTcpIpMonitorExists();
        if (!monitorAvailable)
        {
            warnings.Add($"The Windows Standard TCP/IP Port Monitor ('{StandardTcpIpMonitorName}') is not available on this system.");
        }

        var existingPorts = EnumerateExistingPortsCore();
        bool portAlreadyExists = !string.IsNullOrWhiteSpace(portName) &&
            existingPorts.Any(p => string.Equals(p.Name, portName, StringComparison.OrdinalIgnoreCase));

        if (portAlreadyExists)
        {
            plannedChanges.Add(new RemediationPlanItem
            {
                Layer = "Windows Standard TCP/IP Port Monitor",
                SettingName = "Printer Port",
                CurrentValue = "Present",
                TargetValue = "Present",
                Action = RemediationAction.Preserve,
                Notes = $"A printer port named '{portName}' already exists."
            });
            warnings.Add($"Cannot create port '{portName}' because a printer port with this name already exists.");
        }
        else
        {
            string targetIp = isValidIpv4 ? canonicalIp : ipAddress;
            plannedChanges.Add(new RemediationPlanItem
            {
                Layer = "Windows Standard TCP/IP Port Monitor",
                SettingName = "Printer Port",
                CurrentValue = "Absent",
                TargetValue = "Present",
                Action = RemediationAction.Update,
                Notes = $"Create Standard TCP/IP printer port '{portName}' (IPv4: {targetIp}, TCP Port: {tcpPort}, Protocol: RAW, SNMP: Disabled)."
            });
        }

        warnings.Add("This creates only a Standard TCP/IP printer port. No printer queue or driver will be created.");
        warnings.Add("Automatic rollback is unavailable for printer port creation. The port may be removed explicitly if needed.");
        warnings.Add("Administrative permissions may be required to create a Standard TCP/IP printer port.");

        bool canApply = !string.IsNullOrWhiteSpace(portName) &&
                        isValidIpv4 &&
                        isValidTcpPort &&
                        !portAlreadyExists &&
                        monitorAvailable;

        string assessment = canApply
            ? $"Ready to create Standard TCP/IP printer port '{portName}' targeting {canonicalIp}:{tcpPort} (RAW)."
            : $"Cannot create Standard TCP/IP printer port '{portName}'. {string.Join(" ", warnings)}";

        return Task.FromResult(new TcpIpPrinterPortCreationPlan
        {
            PortName = portName,
            IPv4Address = isValidIpv4 ? canonicalIp : ipAddress,
            TcpPort = tcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PortAlreadyExists = portAlreadyExists,
            StandardTcpIpMonitorAvailable = monitorAvailable,
            CanApply = canApply,
            PlannedChanges = plannedChanges,
            Assessment = assessment,
            Warnings = warnings
        });
    }

    public async Task<TcpIpPrinterPortCreationApplyResult> ApplyTcpIpPrinterPortCreationAsync(TcpIpPrinterPortCreationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (!plan.CanApply)
        {
            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Port creation plan for '{plan.PortName}' cannot be applied: {plan.Assessment}"
            };
        }

        // Stale state preflight revalidation immediately before mutation
        if (!ValidateIPv4Address(plan.IPv4Address, out string canonicalIp, out string? ipError))
        {
            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer port '{plan.PortName}': Invalid IPv4 address ({ipError})."
            };
        }

        if (plan.TcpPort < 1 || plan.TcpPort > 65535)
        {
            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer port '{plan.PortName}': Invalid TCP port {plan.TcpPort}."
            };
        }

        if (CheckPortExists(plan.PortName))
        {
            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer port '{plan.PortName}': A port with this name already exists."
            };
        }

        if (!CheckStandardTcpIpMonitorExists())
        {
            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot create printer port '{plan.PortName}': Windows Standard TCP/IP Port Monitor is not available."
            };
        }

        // Perform Standard TCP/IP port creation
        var (createSuccess, createErrorMsg, _, _) = CreatePortCore(plan.PortName, canonicalIp, plan.TcpPort);
        if (!createSuccess)
        {
            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = createErrorMsg ?? $"Failed to create Standard TCP/IP printer port '{plan.PortName}'."
            };
        }

        // Bounded asynchronous verification of effective configuration
        var (isVerified, verifiedConfig) = await VerifyPortConfigAsyncCore(plan.PortName, canonicalIp, plan.TcpPort, cancellationToken).ConfigureAwait(false);

        if (!isVerified)
        {
            string mismatchDetails = verifiedConfig != null
                ? $"Detected config: Name='{verifiedConfig.PortName}', Protocol={verifiedConfig.Protocol}, Port={verifiedConfig.PortNumber}, Host='{verifiedConfig.HostAddress}', SNMP={verifiedConfig.SNMPEnabled}."
                : "Port could not be inspected via TCPMON Xcv.";

            return new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Standard TCP/IP printer port '{plan.PortName}' was reported created by Windows, but its configuration could not be verified within the verification window. {mismatchDetails}"
            };
        }

        var receipt = new TcpIpPrinterPortCreationReceipt
        {
            PortName = plan.PortName,
            IPv4Address = canonicalIp,
            TcpPort = plan.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            Timestamp = DateTimeOffset.UtcNow
        };

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Standard TCP/IP Port Monitor",
            SettingName = "Printer Port",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified Standard TCP/IP port '{plan.PortName}' targeting {canonicalIp}:{plan.TcpPort} (Protocol: RAW, SNMP: Disabled)."
        };

        return new TcpIpPrinterPortCreationApplyResult
        {
            Success = true,
            PortName = plan.PortName,
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [verifiedItem],
            Message = $"Successfully created and verified Standard TCP/IP printer port '{plan.PortName}'."
        };
    }

    internal static (bool Success, string? ErrorMessage, int Win32Error, uint PdwStatus) CreatePortCore(
        string portName,
        string canonicalIp,
        int tcpPort)
    {
        var defaults = new PRINTER_DEFAULTS
        {
            pDataType = IntPtr.Zero,
            pDevMode = IntPtr.Zero,
            DesiredAccess = WinSpoolNative.SERVER_ACCESS_ADMINISTER
        };

        if (!WinSpoolNative.OpenPrinter(XcvMonitorEndpoint, out SafePrinterHandle hMonitor, in defaults) || hMonitor.IsInvalid)
        {
            int openError = Marshal.GetLastPInvokeError();
            string openMsg = openError == 5
                ? "Access is denied (Win32 error 5). Administrative permissions are required to manage Standard TCP/IP printer ports."
                : new Win32Exception(openError).Message;

            return (false, $"Failed to open Standard TCP/IP Port Monitor: {openMsg} (Win32 error {openError}).", openError, 0);
        }

        using (hMonitor)
        {
            var portData = new PORT_DATA_1
            {
                sztPortName = portName,
                dwVersion = 1,
                dwProtocol = WinSpoolNative.PROTOCOL_RAWTCP_TYPE,
                cbSize = (uint)Marshal.SizeOf<PORT_DATA_1>(),
                dwReserved = 0,
                sztHostAddress = canonicalIp,
                sztSNMPCommunity = string.Empty,
                dwDoubleSpool = 0,
                sztQueue = string.Empty,
                sztIPAddress = canonicalIp,
                Reserved = new byte[540],
                dwPortNumber = (uint)tcpPort,
                dwSNMPEnabled = 0,
                dwSNMPDevIndex = 1
            };

            IntPtr pPortData = Marshal.AllocHGlobal(Marshal.SizeOf<PORT_DATA_1>());
            try
            {
                Marshal.StructureToPtr(portData, pPortData, false);

                bool xcvSuccess = WinSpoolNative.XcvData(
                    hMonitor,
                    "AddPort",
                    pPortData,
                    (uint)Marshal.SizeOf<PORT_DATA_1>(),
                    IntPtr.Zero,
                    0,
                    out _,
                    out uint pdwStatus);

                if (!xcvSuccess)
                {
                    int xcvError = Marshal.GetLastPInvokeError();
                    return (false, $"Communication with Standard TCP/IP Port Monitor failed: {new Win32Exception(xcvError).Message} (Win32 error {xcvError}).", xcvError, 0);
                }

                if (pdwStatus != WinSpoolNative.ERROR_SUCCESS)
                {
                    string statusMsg = pdwStatus == 5
                        ? "Access is denied (Win32 error 5). Administrative permissions are required to create a Standard TCP/IP printer port."
                        : new Win32Exception((int)pdwStatus).Message;

                    return (false, $"Standard TCP/IP Port Monitor rejected port creation: {statusMsg} (Error code {pdwStatus}).", 0, pdwStatus);
                }

                return (true, null, 0, WinSpoolNative.ERROR_SUCCESS);
            }
            finally
            {
                Marshal.FreeHGlobal(pPortData);
            }
        }
    }

    internal static async Task<(bool Verified, PortConfigSnapshot? Snapshot)> VerifyPortConfigAsyncCore(
        string portName,
        string canonicalIp,
        int tcpPort,
        CancellationToken cancellationToken = default)
    {
        bool isVerified = false;
        PortConfigSnapshot? verifiedConfig = null;

        for (int attempt = 1; attempt <= MaxVerificationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 1)
            {
                await Task.Delay(VerificationDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }

            if (TryGetPortConfigInfo(portName, out verifiedConfig) && verifiedConfig != null)
            {
                bool nameMatch = string.Equals(verifiedConfig.PortName, portName, StringComparison.OrdinalIgnoreCase);
                bool protoMatch = verifiedConfig.Protocol == WinSpoolNative.PROTOCOL_RAWTCP_TYPE;
                bool portMatch = verifiedConfig.PortNumber == tcpPort;
                bool ipMatch = IsTargetAddressVerified(verifiedConfig.HostAddress, verifiedConfig.IPAddress, canonicalIp);
                bool snmpDisabled = verifiedConfig.SNMPEnabled == 0;

                if (nameMatch && protoMatch && portMatch && ipMatch && snmpDisabled)
                {
                    isVerified = true;
                    break;
                }
            }
        }

        return (isVerified, verifiedConfig);
    }

    internal static (bool Success, string? ErrorMessage, int Win32Error, uint PdwStatus) DeletePortCore(string portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return (false, "Port name cannot be empty.", 0, 0);
        }

        var defaults = new PRINTER_DEFAULTS
        {
            pDataType = IntPtr.Zero,
            pDevMode = IntPtr.Zero,
            DesiredAccess = WinSpoolNative.SERVER_ACCESS_ADMINISTER
        };

        if (!WinSpoolNative.OpenPrinter(XcvMonitorEndpoint, out SafePrinterHandle hMonitor, in defaults) || hMonitor.IsInvalid)
        {
            int openError = Marshal.GetLastPInvokeError();
            string openMsg = openError == 5
                ? "Access is denied (Win32 error 5). Administrative permissions are required to manage Standard TCP/IP printer ports."
                : new Win32Exception(openError).Message;

            return (false, $"Failed to open Standard TCP/IP Port Monitor for deletion: {openMsg} (Win32 error {openError}).", openError, 0);
        }

        using (hMonitor)
        {
            var deleteData = new DELETE_PORT_DATA_1
            {
                sztPortName = portName,
                Reserved = new byte[98],
                dwVersion = 1,
                dwReserved = 0
            };

            IntPtr pDeleteData = Marshal.AllocHGlobal(Marshal.SizeOf<DELETE_PORT_DATA_1>());
            try
            {
                Marshal.StructureToPtr(deleteData, pDeleteData, false);

                bool xcvSuccess = WinSpoolNative.XcvData(
                    hMonitor,
                    "DeletePort",
                    pDeleteData,
                    (uint)Marshal.SizeOf<DELETE_PORT_DATA_1>(),
                    IntPtr.Zero,
                    0,
                    out _,
                    out uint pdwStatus);

                if (!xcvSuccess)
                {
                    int xcvError = Marshal.GetLastPInvokeError();
                    return (false, $"Communication with Standard TCP/IP Port Monitor failed: {new Win32Exception(xcvError).Message} (Win32 error {xcvError}).", xcvError, 0);
                }

                if (pdwStatus != WinSpoolNative.ERROR_SUCCESS)
                {
                    string statusMsg = pdwStatus == 5
                        ? "Access is denied (Win32 error 5). Administrative permissions are required to remove a Standard TCP/IP printer port."
                        : new Win32Exception((int)pdwStatus).Message;

                    return (false, $"Standard TCP/IP Port Monitor rejected port deletion: {statusMsg} (Error code {pdwStatus}).", 0, pdwStatus);
                }

                return (true, null, 0, WinSpoolNative.ERROR_SUCCESS);
            }
            finally
            {
                Marshal.FreeHGlobal(pDeleteData);
            }
        }
    }

    /// <summary>
    /// Internal helper used exclusively for controlled integration-test cleanup.
    /// Not exposed to general user-facing workflows or automatic rollback.
    /// </summary>
    internal static bool DeletePortInternal(string portName, out string? errorMessage)
    {
        var (success, msg, _, _) = DeletePortCore(portName);
        errorMessage = msg;
        return success;
    }

    /// <summary>
    /// Validates that the effective configuration returned by TCPMON Xcv GetConfigInfo represents the requested IPv4 literal.
    /// Invariant: At least one of sztHostAddress / sztIPAddress must be non-empty, and EVERY non-empty field must match canonicalRequestedIp.
    /// </summary>
    internal static bool IsTargetAddressVerified(string? hostAddress, string? ipAddress, string canonicalRequestedIp)
    {
        if (string.IsNullOrWhiteSpace(canonicalRequestedIp))
        {
            return false;
        }

        string trimmedHost = (hostAddress ?? string.Empty).Trim();
        string trimmedIp = (ipAddress ?? string.Empty).Trim();

        bool hasHost = !string.IsNullOrEmpty(trimmedHost);
        bool hasIp = !string.IsNullOrEmpty(trimmedIp);

        // Invariant 1: At least one field must be non-empty
        if (!hasHost && !hasIp)
        {
            return false;
        }

        // Invariant 2: Every non-empty returned target field must represent the requested canonical IPv4 address
        if (hasHost)
        {
            if (!ValidateIPv4Address(trimmedHost, out string canonicalHost, out _) ||
                !string.Equals(canonicalHost, canonicalRequestedIp, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (hasIp)
        {
            if (!ValidateIPv4Address(trimmedIp, out string canonicalIp, out _) ||
                !string.Equals(canonicalIp, canonicalRequestedIp, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool ValidateIPv4Address(string input, out string canonicalIp, out string? error)
    {
        canonicalIp = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "IPv4 address is required.";
            return false;
        }

        string trimmed = input.Trim();

        // Must parse as valid IPAddress
        if (!IPAddress.TryParse(trimmed, out var ipAddress))
        {
            error = $"'{trimmed}' is not a valid IPv4 address literal (hostnames and domain names are not supported).";
            return false;
        }

        // Must be IPv4 specifically (reject IPv6)
        if (ipAddress.AddressFamily != AddressFamily.InterNetwork)
        {
            error = $"'{trimmed}' is an IPv6 address. Only IPv4 addresses are supported in this milestone.";
            return false;
        }

        // Ensure string representation matches IPv4 dotted-quad structure (no octal/hex or trailing garbage)
        string[] parts = trimmed.Split('.');
        if (parts.Length != 4)
        {
            error = $"'{trimmed}' is not a valid dotted-decimal IPv4 address.";
            return false;
        }

        foreach (var part in parts)
        {
            if (!byte.TryParse(part, out _) || (part.Length > 1 && part.StartsWith('0')))
            {
                error = $"'{trimmed}' contains invalid IPv4 octet formatting.";
                return false;
            }
        }

        canonicalIp = ipAddress.ToString();
        return true;
    }

    internal static bool CheckStandardTcpIpMonitorExists()
    {
        var monitors = EnumerateMonitorsCore();
        return monitors.Any(m => string.Equals(m, StandardTcpIpMonitorName, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool CheckPortExists(string portName)
    {
        if (string.IsNullOrWhiteSpace(portName)) return false;
        var ports = EnumerateExistingPortsCore();
        return ports.Any(p => string.Equals(p.Name, portName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> EnumerateMonitorsCore()
    {
        var results = new List<string>();
        uint level = 1;

        WinSpoolNative.EnumMonitors(null, level, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return results;
        }

        IntPtr pBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumMonitors(null, level, pBuffer, bytesNeeded, out _, out uint countReturned))
            {
                int structSize = Marshal.SizeOf<MONITOR_INFO_1>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<MONITOR_INFO_1>(pCurrent);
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

    internal sealed record PortConfigSnapshot(
        string PortName,
        uint Protocol,
        uint PortNumber,
        string HostAddress,
        string IPAddress,
        uint SNMPEnabled);

    internal static bool TryGetPortConfigInfo(string portName, out PortConfigSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(portName)) return false;

        string portEndpoint = XcvPortEndpointPrefix + portName.Trim();
        var defaults = new PRINTER_DEFAULTS
        {
            pDataType = IntPtr.Zero,
            pDevMode = IntPtr.Zero,
            DesiredAccess = WinSpoolNative.SERVER_ACCESS_ADMINISTER
        };

        if (!WinSpoolNative.OpenPrinter(portEndpoint, out SafePrinterHandle hPort, in defaults) || hPort.IsInvalid)
        {
            return false;
        }

        using (hPort)
        {
            var configInfo = new CONFIG_INFO_DATA_1
            {
                Reserved = new byte[128],
                dwVersion = 1
            };

            int configInfoSize = Marshal.SizeOf<CONFIG_INFO_DATA_1>();
            int portDataSize = Marshal.SizeOf<PORT_DATA_1>();

            IntPtr pInput = Marshal.AllocHGlobal(configInfoSize);
            IntPtr pOutput = Marshal.AllocHGlobal(portDataSize);
            try
            {
                Marshal.StructureToPtr(configInfo, pInput, false);

                bool xcvSuccess = WinSpoolNative.XcvData(
                    hPort,
                    "GetConfigInfo",
                    pInput,
                    (uint)configInfoSize,
                    pOutput,
                    (uint)portDataSize,
                    out _,
                    out uint pdwStatus);

                if (xcvSuccess && pdwStatus == WinSpoolNative.ERROR_SUCCESS)
                {
                    var portData = Marshal.PtrToStructure<PORT_DATA_1>(pOutput);
                    snapshot = new PortConfigSnapshot(
                        portData.sztPortName ?? string.Empty,
                        portData.dwProtocol,
                        portData.dwPortNumber,
                        portData.sztHostAddress ?? string.Empty,
                        portData.sztIPAddress ?? string.Empty,
                        portData.dwSNMPEnabled);
                    return true;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pInput);
                Marshal.FreeHGlobal(pOutput);
            }
        }

        return false;
    }
}
