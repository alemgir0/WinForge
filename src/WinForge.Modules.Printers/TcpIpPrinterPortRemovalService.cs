using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service coordinating the safe, preflight-verified removal of a Windows Standard TCP/IP printer port.
/// Enforces service-boundary safety invariants independently of presentation state.
/// </summary>
public sealed class TcpIpPrinterPortRemovalService
{
    private readonly ITcpIpPrinterPortRemovalProvider _provider;

    public TcpIpPrinterPortRemovalService(ITcpIpPrinterPortRemovalProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public Task<IReadOnlyList<ExistingPortInfo>> GetStandardTcpIpPortsAsync(CancellationToken cancellationToken = default)
    {
        return _provider.GetStandardTcpIpPortsAsync(cancellationToken);
    }

    public Task<TcpIpPrinterPortRemovalPlan> AnalyzeTcpIpPrinterPortRemovalAsync(
        TcpIpPrinterPortRemovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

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
                Assessment = "TCP/IP port name cannot be empty.",
                Warnings = ["Port name is required."]
            });
        }

        var sanitizedRequest = new TcpIpPrinterPortRemovalRequest
        {
            PortName = portName
        };

        return _provider.PlanTcpIpPrinterPortRemovalAsync(sanitizedRequest, cancellationToken);
    }

    public Task<TcpIpPrinterPortRemovalApplyResult> ApplyTcpIpPrinterPortRemovalAsync(
        string portName,
        TcpIpPrinterPortRemovalPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        ArgumentNullException.ThrowIfNull(plan);

        if (!string.Equals(portName.Trim(), plan.PortName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Target port name '{portName}' does not match plan port name '{plan.PortName}'.");
        }

        if (!plan.CanApply)
        {
            throw new InvalidOperationException($"Removal plan for port '{plan.PortName}' is not applicable: {plan.Assessment}");
        }

        if (!plan.PortExists)
        {
            throw new InvalidOperationException($"Cannot remove port '{plan.PortName}': target port does not exist.");
        }

        if (!plan.IsStandardTcpIpPort)
        {
            throw new InvalidOperationException($"Cannot remove port '{plan.PortName}': target port is not managed by the Windows Standard TCP/IP Port Monitor.");
        }

        if (plan.IsInUse || plan.UsingQueues.Count > 0)
        {
            throw new InvalidOperationException($"Cannot remove port '{plan.PortName}': port is currently referenced by {plan.UsingQueues.Count} printer queue(s).");
        }

        var updateActions = plan.PlannedChanges.Where(c => c.Action == RemediationAction.Update).ToList();
        if (updateActions.Count != 1)
        {
            throw new InvalidOperationException($"Removal plan for port '{plan.PortName}' must contain exactly one Update action (found {updateActions.Count}).");
        }

        return _provider.ApplyTcpIpPrinterPortRemovalAsync(plan, cancellationToken);
    }
}
