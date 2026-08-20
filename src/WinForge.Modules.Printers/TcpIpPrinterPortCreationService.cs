using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service coordinating safe creation of Windows Standard TCP/IP printer ports.
/// Enforces business logic and invariants independently of presentation state.
/// </summary>
public sealed class TcpIpPrinterPortCreationService
{
    private readonly ITcpIpPrinterPortCreationProvider _provider;

    public TcpIpPrinterPortCreationService(ITcpIpPrinterPortCreationProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default)
    {
        return _provider.IsStandardTcpIpMonitorAvailableAsync(cancellationToken);
    }

    public Task<TcpIpPrinterPortCreationPlan> AnalyzeTcpIpPrinterPortCreationAsync(
        TcpIpPrinterPortCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string portName = (request.PortName ?? string.Empty).Trim();
        string ipAddress = (request.IPv4Address ?? string.Empty).Trim();

        var sanitizedRequest = new TcpIpPrinterPortCreationRequest
        {
            PortName = portName,
            IPv4Address = ipAddress,
            TcpPort = request.TcpPort
        };

        return _provider.PlanTcpIpPrinterPortCreationAsync(sanitizedRequest, cancellationToken);
    }

    public Task<TcpIpPrinterPortCreationApplyResult> ApplyTcpIpPrinterPortCreationAsync(
        string portName,
        TcpIpPrinterPortCreationPlan plan,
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
            throw new InvalidOperationException($"Creation plan for port '{plan.PortName}' is not applicable: {plan.Assessment}");
        }

        if (plan.PortAlreadyExists)
        {
            throw new InvalidOperationException($"Cannot create printer port '{plan.PortName}': target port already exists.");
        }

        if (!plan.StandardTcpIpMonitorAvailable)
        {
            throw new InvalidOperationException($"Cannot create printer port '{plan.PortName}': Windows Standard TCP/IP Port Monitor is not available.");
        }

        if (plan.TcpPort < 1 || plan.TcpPort > 65535)
        {
            throw new InvalidOperationException($"Cannot create printer port '{plan.PortName}': invalid TCP port {plan.TcpPort}.");
        }

        bool hasUpdate = plan.PlannedChanges.Any(c => c.Action == RemediationAction.Update);
        if (!hasUpdate)
        {
            throw new InvalidOperationException($"Creation plan for '{plan.PortName}' contains no required remediation updates.");
        }

        return _provider.ApplyTcpIpPrinterPortCreationAsync(plan, cancellationToken);
    }
}
