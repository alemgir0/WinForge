using WinForge.Core.Printing;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakeTcpIpPrinterPortRemovalProvider : ITcpIpPrinterPortRemovalProvider
{
    public IReadOnlyList<ExistingPortInfo> StandardTcpIpPorts { get; set; } = Array.Empty<ExistingPortInfo>();

    public Func<TcpIpPrinterPortRemovalRequest, CancellationToken, Task<TcpIpPrinterPortRemovalPlan>>? PlanHandler { get; set; }

    public Func<TcpIpPrinterPortRemovalPlan, CancellationToken, Task<TcpIpPrinterPortRemovalApplyResult>>? ApplyHandler { get; set; }

    public Task<IReadOnlyList<ExistingPortInfo>> GetStandardTcpIpPortsAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(StandardTcpIpPorts);
    }

    public Task<TcpIpPrinterPortRemovalPlan> PlanTcpIpPrinterPortRemovalAsync(
        TcpIpPrinterPortRemovalRequest request,
        CancellationToken cancellationToken = default)
    {
        if (PlanHandler != null)
        {
            return PlanHandler(request, cancellationToken);
        }

        return Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = request.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = false,
            UsingQueues = [],
            CanApply = true,
            PlannedChanges =
            [
                new WinForge.Core.Remediation.RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Present",
                    TargetValue = "Absent",
                    Action = WinForge.Core.Remediation.RemediationAction.Update,
                    Notes = $"Delete Standard TCP/IP printer port '{request.PortName}'."
                }
            ]
        });
    }

    public Task<TcpIpPrinterPortRemovalApplyResult> ApplyTcpIpPrinterPortRemovalAsync(
        TcpIpPrinterPortRemovalPlan plan,
        CancellationToken cancellationToken = default)
    {
        if (ApplyHandler != null)
        {
            return ApplyHandler(plan, cancellationToken);
        }

        return Task.FromResult(new TcpIpPrinterPortRemovalApplyResult
        {
            Success = true,
            PortName = plan.PortName,
            DeleteReportedSuccess = true,
            DeleteVerified = true
        });
    }
}
