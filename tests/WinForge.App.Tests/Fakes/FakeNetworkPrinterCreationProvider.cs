using WinForge.Core.Printing;

namespace WinForge.App.Tests.Fakes;

public sealed class FakeNetworkPrinterCreationProvider : INetworkPrinterCreationProvider
{
    public List<InstalledDriverInfo> InstalledDrivers { get; set; } = [];
    public bool IsMonitorAvailable { get; set; } = true;

    public Func<NetworkPrinterCreationRequest, CancellationToken, Task<NetworkPrinterCreationPlan>>? PlanHandler { get; set; }
    public Func<NetworkPrinterCreationPlan, CancellationToken, Task<NetworkPrinterCreationApplyResult>>? ApplyHandler { get; set; }

    public Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<InstalledDriverInfo>>(InstalledDrivers);
    }

    public Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(IsMonitorAvailable);
    }

    public Task<NetworkPrinterCreationPlan> PlanNetworkPrinterCreationAsync(
        NetworkPrinterCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (PlanHandler != null)
        {
            return PlanHandler(request, cancellationToken);
        }

        return Task.FromResult(new NetworkPrinterCreationPlan
        {
            QueueName = request.QueueName,
            DriverName = request.DriverName,
            PortName = request.PortName,
            IPv4Address = request.IPv4Address,
            TcpPort = request.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = $"{request.PortName} -> {request.IPv4Address}:{request.TcpPort}",
                    Action = WinForge.Core.Remediation.RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = $"{request.QueueName} using {request.DriverName}",
                    Action = WinForge.Core.Remediation.RemediationAction.Update
                }
            ],
            Assessment = "Ready to create"
        });
    }

    public Task<NetworkPrinterCreationApplyResult> ApplyNetworkPrinterCreationAsync(
        NetworkPrinterCreationPlan plan,
        CancellationToken cancellationToken = default)
    {
        if (ApplyHandler != null)
        {
            return ApplyHandler(plan, cancellationToken);
        }

        return Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = true,
            QueueName = plan.QueueName,
            PortName = plan.PortName,
            VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Succeeded,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = plan.QueueName,
                DriverName = plan.DriverName,
                PortName = plan.PortName,
                IPv4Address = plan.IPv4Address,
                TcpPort = plan.TcpPort,
                Protocol = "RAW",
                SnmpEnabled = false,
                PrintProcessor = plan.PrintProcessor,
                DataType = plan.DataType,
                PortCreated = true,
                PortVerified = true,
                QueueCreated = true,
                QueueVerified = true
            }
        });
    }
}
