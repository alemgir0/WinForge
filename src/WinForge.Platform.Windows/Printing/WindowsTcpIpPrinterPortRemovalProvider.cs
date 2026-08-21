using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation of <see cref="ITcpIpPrinterPortRemovalProvider"/> using the documented
/// TCPMON Xcv interface to safely inspect and remove Windows Standard TCP/IP printer ports.
/// Enforces authoritative monitor ownership (PORT_INFO_2.pMonitorName -> MONITOR_INFO_2.pDLLName == tcpmon.dll),
/// queue usage safety blockers (including multi-port printer pooling), and stale-state revalidation.
/// Automatic rollback is unavailable by design.
/// </summary>
public sealed class WindowsTcpIpPrinterPortRemovalProvider : ITcpIpPrinterPortRemovalProvider
{
    private const string TargetMonitorDllName = "tcpmon.dll";
    private const int MaxVerificationAttempts = 6;
    private const int VerificationDelayMilliseconds = 100;

    public Task<IReadOnlyList<ExistingPortInfo>> GetStandardTcpIpPortsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ports = WindowsTcpIpPrinterPortCreationProvider.EnumerateExistingPortsCore();
        var installedMonitors = EnumerateInstalledMonitorsCore();
        var standardTcpIpPorts = ports
            .Where(p => IsStandardTcpIpPort(p.MonitorName, installedMonitors))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult<IReadOnlyList<ExistingPortInfo>>(standardTcpIpPorts);
    }

    public Task<TcpIpPrinterPortRemovalPlan> PlanTcpIpPrinterPortRemovalAsync(
        TcpIpPrinterPortRemovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string portName = (request.PortName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(portName))
        {
            return Task.FromResult(new TcpIpPrinterPortRemovalPlan
            {
                PortName = string.Empty,
                PortExists = false,
                IsStandardTcpIpPort = false,
                MonitorName = string.Empty,
                IsInUse = false,
                CanApply = false,
                Assessment = "Port name cannot be empty.",
                Warnings = ["Port name is required."]
            });
        }

        var allPorts = WindowsTcpIpPrinterPortCreationProvider.EnumerateExistingPortsCore();
        var matchingPort = allPorts.FirstOrDefault(p => string.Equals(p.Name, portName, StringComparison.OrdinalIgnoreCase));

        if (matchingPort == null)
        {
            return Task.FromResult(new TcpIpPrinterPortRemovalPlan
            {
                PortName = portName,
                PortExists = false,
                IsStandardTcpIpPort = false,
                MonitorName = string.Empty,
                IsInUse = false,
                CanApply = false,
                Assessment = $"Printer port '{portName}' does not exist on this system.",
                Warnings = [$"Printer port '{portName}' was not found in Windows Print Spooler."]
            });
        }

        string monitorName = matchingPort.MonitorName ?? string.Empty;
        var installedMonitors = EnumerateInstalledMonitorsCore();
        bool isStandardTcpIp = IsStandardTcpIpPort(monitorName, installedMonitors);

        if (!isStandardTcpIp)
        {
            return Task.FromResult(new TcpIpPrinterPortRemovalPlan
            {
                PortName = portName,
                PortExists = true,
                IsStandardTcpIpPort = false,
                MonitorName = monitorName,
                IsInUse = false,
                CanApply = false,
                Assessment = $"Cannot remove port '{portName}' because it is managed by '{monitorName}' (module is not {TargetMonitorDllName}). Only Standard TCP/IP printer ports can be removed by WinForge.",
                Warnings =
                [
                    $"Port '{portName}' is managed by '{monitorName}'. WinForge will only remove ports owned by the Windows Standard TCP/IP Port Monitor ({TargetMonitorDllName}).",
                    "Local ports, FILE:, USB, WSD, and third-party monitor ports are preserved and cannot be deleted via this workflow."
                ]
            });
        }

        bool configRead = WindowsTcpIpPrinterPortCreationProvider.TryGetPortConfigInfo(portName, out var configSnapshot);

        var existingQueues = EnumerateExistingQueuesWithPortsCore();
        var usingQueues = existingQueues
            .Where(q => IsPortUsedByQueue(q.PortName, portName))
            .Select(q => q.PrinterName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool isInUse = usingQueues.Count > 0;
        var plannedChanges = new List<RemediationPlanItem>();
        var warnings = new List<string>();

        var snapshot = new TcpIpPrinterPortRemovalSnapshot
        {
            PortName = portName,
            MonitorName = monitorName,
            HostAddress = configSnapshot?.HostAddress ?? string.Empty,
            IPAddress = configSnapshot?.IPAddress ?? string.Empty,
            Protocol = configSnapshot?.Protocol ?? 0,
            PortNumber = configSnapshot?.PortNumber ?? 0,
            SNMPEnabled = configSnapshot?.SNMPEnabled ?? 0,
            ConfigReadSuccessfully = configRead,
            UsingQueuesAtAnalyze = usingQueues,
            Timestamp = DateTimeOffset.UtcNow
        };

        if (isInUse)
        {
            plannedChanges.Add(new RemediationPlanItem
            {
                Layer = "Windows Standard TCP/IP Port Monitor",
                SettingName = "Printer Port",
                CurrentValue = "Present",
                TargetValue = "Present",
                Action = RemediationAction.Preserve,
                Notes = $"Port '{portName}' is currently in use by: {string.Join(", ", usingQueues)}."
            });

            warnings.Add($"Cannot remove port '{portName}' because it is currently used by {usingQueues.Count} printer queue(s): {string.Join(", ", usingQueues)}.");
            warnings.Add("All referencing printer queues must be removed or reconfigured to use other ports before this port can be safely deleted.");
            warnings.Add("WinForge will not automatically delete or reconfigure printer queues.");
        }
        else
        {
            plannedChanges.Add(new RemediationPlanItem
            {
                Layer = "Windows Standard TCP/IP Port Monitor",
                SettingName = "Printer Port",
                CurrentValue = "Present",
                TargetValue = "Absent",
                Action = RemediationAction.Update,
                Notes = $"Delete Standard TCP/IP printer port '{portName}' from Windows Print Spooler."
            });
        }

        if (!configRead)
        {
            warnings.Add("Could not read detailed TCPMON configuration via Xcv GetConfigInfo. Port monitor identity was confirmed via EnumPorts and EnumMonitors.");
        }

        warnings.Add("This removes only the Windows Standard TCP/IP printer port. Printer drivers and printer queues will not be removed or modified.");
        warnings.Add("Automatic rollback is unavailable. This operation cannot be undone.");
        warnings.Add("Administrative permissions may be required to delete a Standard TCP/IP printer port.");

        bool canApply = !isInUse && isStandardTcpIp;
        string assessment = canApply
            ? $"Ready to remove Standard TCP/IP printer port '{portName}'. No printer queues currently reference this port."
            : $"Cannot remove port '{portName}'. {string.Join(" ", warnings.Take(2))}";

        return Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = portName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = monitorName,
            IsInUse = isInUse,
            UsingQueues = usingQueues,
            EffectiveConfiguration = snapshot,
            CanApply = canApply,
            PlannedChanges = plannedChanges,
            Assessment = assessment,
            Warnings = warnings
        });
    }

    public async Task<TcpIpPrinterPortRemovalApplyResult> ApplyTcpIpPrinterPortRemovalAsync(
        TcpIpPrinterPortRemovalPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (!plan.CanApply)
        {
            return new TcpIpPrinterPortRemovalApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                DeleteReportedSuccess = false,
                DeleteVerified = false,
                Snapshot = plan.EffectiveConfiguration,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Port removal plan for '{plan.PortName}' cannot be applied: {plan.Assessment}"
            };
        }

        // =========================================================================
        // PRE-MUTATION REVALIDATION
        // Cheaply revalidate all prerequisites immediately before native DeletePort.
        // =========================================================================

        if (!WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(plan.PortName))
        {
            return new TcpIpPrinterPortRemovalApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                DeleteReportedSuccess = false,
                DeleteVerified = false,
                Snapshot = plan.EffectiveConfiguration,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Port '{plan.PortName}' no longer exists in Windows Print Spooler."
            };
        }

        var currentPorts = WindowsTcpIpPrinterPortCreationProvider.EnumerateExistingPortsCore();
        var currentPort = currentPorts.FirstOrDefault(p => string.Equals(p.Name, plan.PortName, StringComparison.OrdinalIgnoreCase));
        var installedMonitors = EnumerateInstalledMonitorsCore();
        if (currentPort == null || !IsStandardTcpIpPort(currentPort.MonitorName, installedMonitors))
        {
            return new TcpIpPrinterPortRemovalApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                DeleteReportedSuccess = false,
                DeleteVerified = false,
                Snapshot = plan.EffectiveConfiguration,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Port '{plan.PortName}' is no longer managed by the Standard TCP/IP Port Monitor ({TargetMonitorDllName})."
            };
        }

        var currentQueues = EnumerateExistingQueuesWithPortsCore();
        var activeUsingQueues = currentQueues
            .Where(q => IsPortUsedByQueue(q.PortName, plan.PortName))
            .Select(q => q.PrinterName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (activeUsingQueues.Count > 0)
        {
            return new TcpIpPrinterPortRemovalApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                DeleteReportedSuccess = false,
                DeleteVerified = false,
                Snapshot = plan.EffectiveConfiguration,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Pre-mutation check failed: Port '{plan.PortName}' is currently in use by {activeUsingQueues.Count} printer queue(s): {string.Join(", ", activeUsingQueues)}. Deletion was aborted."
            };
        }

        // =========================================================================
        // NATIVE DELETION
        // =========================================================================

        var (deleteSuccess, deleteErrorMsg, win32Error, pdwStatus) =
            WindowsTcpIpPrinterPortCreationProvider.DeletePortCore(plan.PortName);

        if (!deleteSuccess)
        {
            return new TcpIpPrinterPortRemovalApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                DeleteReportedSuccess = false,
                DeleteVerified = false,
                Snapshot = plan.EffectiveConfiguration,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = deleteErrorMsg ?? $"Failed to delete Standard TCP/IP printer port '{plan.PortName}'."
            };
        }

        // =========================================================================
        // POST-DELETE BOUNDED VERIFICATION
        // =========================================================================

        bool portStillExists = true;
        for (int attempt = 1; attempt <= MaxVerificationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 1)
            {
                await Task.Delay(VerificationDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }

            portStillExists = WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(plan.PortName);
            if (!portStillExists)
            {
                break;
            }
        }

        if (portStillExists)
        {
            return new TcpIpPrinterPortRemovalApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                DeleteReportedSuccess = true,
                DeleteVerified = false,
                Snapshot = plan.EffectiveConfiguration,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Windows reported the TCP/IP port '{plan.PortName}' removed, but WinForge could not confirm that it disappeared from the Print Spooler within the verification window."
            };
        }

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Standard TCP/IP Port Monitor",
            SettingName = "Printer Port",
            CurrentValue = "Absent",
            TargetValue = "Absent",
            Action = RemediationAction.Preserve,
            Notes = $"Verified Standard TCP/IP port '{plan.PortName}' has been removed from Windows Print Spooler."
        };

        return new TcpIpPrinterPortRemovalApplyResult
        {
            Success = true,
            PortName = plan.PortName,
            DeleteReportedSuccess = true,
            DeleteVerified = true,
            Snapshot = plan.EffectiveConfiguration,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [verifiedItem],
            Message = $"Successfully removed Standard TCP/IP printer port '{plan.PortName}'."
        };
    }

    internal sealed record InstalledMonitorInfo(string Name, string? Environment, string? DLLName);

    /// <summary>
    /// Authoritatively classifies whether a port is owned by the Windows Standard TCP/IP Port Monitor.
    /// Invariant:
    /// 1. FIRST attempt exact case-insensitive match against MONITOR_INFO_2.pName.
    ///    If a pName match exists, classify using ONLY that matched record (returns true iff its DLL is "tcpmon.dll").
    ///    Does not fall through to DLL-based matching if a pName match exists.
    /// 2. If NO pName match exists:
    ///    Only permits the DLL-identity form when the input PORT_INFO_2.pMonitorName itself equals "tcpmon.dll" (case-insensitive)
    ///    and an installed MONITOR_INFO_2 record with pDLLName "tcpmon.dll" exists.
    ///    Fails closed (returns false) if DLL resolution is ambiguous across multiple distinct monitor names.
    /// </summary>
    internal static bool IsStandardTcpIpPort(string? portMonitorName, IReadOnlyList<InstalledMonitorInfo>? installedMonitors)
    {
        if (string.IsNullOrWhiteSpace(portMonitorName) || installedMonitors == null || installedMonitors.Count == 0)
        {
            return false;
        }

        string targetMonitorName = portMonitorName.Trim();

        // 1. FIRST attempt exact case-insensitive matching against MONITOR_INFO_2.pName.
        var nameMatchedMonitors = installedMonitors
            .Where(m => !string.IsNullOrWhiteSpace(m.Name) && string.Equals(m.Name.Trim(), targetMonitorName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (nameMatchedMonitors.Count > 0)
        {
            // Classify using ONLY the pName-matched record(s).
            // Return true only if all pName matches agree on tcpmon.dll.
            return nameMatchedMonitors.All(m => string.Equals((m.DLLName ?? string.Empty).Trim(), TargetMonitorDllName, StringComparison.OrdinalIgnoreCase));
        }

        // 2. If NO pName match exists:
        // Only permit the DLL-identity form when the trimmed PORT_INFO_2.pMonitorName itself equals "tcpmon.dll", case-insensitive.
        if (!string.Equals(targetMonitorName, TargetMonitorDllName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Require installed MONITOR_INFO_2 record whose trimmed pDLLName equals "tcpmon.dll".
        var tcpmonRecords = installedMonitors
            .Where(m => string.Equals((m.DLLName ?? string.Empty).Trim(), TargetMonitorDllName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (tcpmonRecords.Count == 0)
        {
            return false;
        }

        // Fail-closed if multiple distinct installed monitor records claim tcpmon.dll and ownership is ambiguous.
        int distinctMonitorNames = tcpmonRecords
            .Select(m => (m.Name ?? string.Empty).Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        return distinctMonitorNames == 1;
    }

    /// <summary>
    /// Evaluates whether a queue's configured port string includes the target port.
    /// Handles single ports as well as multi-port / printer pooling comma-separated lists (e.g. "IP_1.1, IP_1.2").
    /// Invariant: Exact, case-insensitive token comparison without partial substring false-positives.
    /// </summary>
    internal static bool IsPortUsedByQueue(string? queuePortNames, string targetPortName)
    {
        if (string.IsNullOrWhiteSpace(queuePortNames) || string.IsNullOrWhiteSpace(targetPortName))
        {
            return false;
        }

        string target = targetPortName.Trim();
        var ports = queuePortNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ports.Any(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<InstalledMonitorInfo> EnumerateInstalledMonitorsCore()
    {
        var results = new List<InstalledMonitorInfo>();
        uint level = 2;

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
                int structSize = Marshal.SizeOf<MONITOR_INFO_2>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr pCurrent = IntPtr.Add(pBuffer, i * structSize);
                    var info = Marshal.PtrToStructure<MONITOR_INFO_2>(pCurrent);
                    string? name = Marshal.PtrToStringUni(info.pName);
                    string? env = Marshal.PtrToStringUni(info.pEnvironment);
                    string? dll = Marshal.PtrToStringUni(info.pDLLName);

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        results.Add(new InstalledMonitorInfo(name, env, dll));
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

    private sealed record ExistingQueueWithPort(string PrinterName, string PortName);

    private static IReadOnlyList<ExistingQueueWithPort> EnumerateExistingQueuesWithPortsCore()
    {
        var results = new List<ExistingQueueWithPort>();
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
                    string? portName = Marshal.PtrToStringUni(info.pPortName);

                    if (!string.IsNullOrWhiteSpace(printerName) && !string.IsNullOrWhiteSpace(portName))
                    {
                        results.Add(new ExistingQueueWithPort(printerName, portName));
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
}
