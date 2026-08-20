using WinForge.Core.Printing;

namespace WinForge.Modules.Printers.Tests.Fakes;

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
            CanApply = true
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
            PortName = plan.PortName
        });
    }
}
