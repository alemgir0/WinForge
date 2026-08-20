using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service coordinating safe creation of network printers (Standard TCP/IP port + printer queue).
/// Enforces business logic and invariants independently of presentation state.
/// </summary>
public sealed class NetworkPrinterCreationService
{
    private readonly INetworkPrinterCreationProvider _provider;

    public NetworkPrinterCreationService(INetworkPrinterCreationProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default)
    {
        return _provider.GetInstalledDriversAsync(cancellationToken);
    }

    public Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default)
    {
        return _provider.IsStandardTcpIpMonitorAvailableAsync(cancellationToken);
    }

    public Task<NetworkPrinterCreationPlan> AnalyzeNetworkPrinterCreationAsync(
        NetworkPrinterCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string queueName = (request.QueueName ?? string.Empty).Trim();
        string portName = (request.PortName ?? string.Empty).Trim();
        string ipAddress = (request.IPv4Address ?? string.Empty).Trim();
        string driverName = (request.DriverName ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(queueName))
        {
            return Task.FromResult(new NetworkPrinterCreationPlan
            {
                QueueName = string.Empty,
                DriverName = driverName,
                PortName = portName,
                IPv4Address = ipAddress,
                TcpPort = request.TcpPort,
                DriverExists = false,
                PrintConfigurationResolved = false,
                QueueAlreadyExists = false,
                PortAlreadyExists = false,
                StandardTcpIpMonitorAvailable = false,
                CanApply = false,
                Assessment = "Printer queue name cannot be empty.",
                Warnings = ["Queue name is required."]
            });
        }

        if (string.IsNullOrWhiteSpace(portName))
        {
            return Task.FromResult(new NetworkPrinterCreationPlan
            {
                QueueName = queueName,
                DriverName = driverName,
                PortName = string.Empty,
                IPv4Address = ipAddress,
                TcpPort = request.TcpPort,
                DriverExists = false,
                PrintConfigurationResolved = false,
                QueueAlreadyExists = false,
                PortAlreadyExists = false,
                StandardTcpIpMonitorAvailable = false,
                CanApply = false,
                Assessment = "TCP/IP port name cannot be empty.",
                Warnings = ["Port name is required."]
            });
        }

        if (string.IsNullOrWhiteSpace(ipAddress))
        {
            return Task.FromResult(new NetworkPrinterCreationPlan
            {
                QueueName = queueName,
                DriverName = driverName,
                PortName = portName,
                IPv4Address = string.Empty,
                TcpPort = request.TcpPort,
                DriverExists = false,
                PrintConfigurationResolved = false,
                QueueAlreadyExists = false,
                PortAlreadyExists = false,
                StandardTcpIpMonitorAvailable = false,
                CanApply = false,
                Assessment = "IPv4 address cannot be empty.",
                Warnings = ["IPv4 address is required."]
            });
        }

        var sanitizedRequest = new NetworkPrinterCreationRequest
        {
            QueueName = queueName,
            DriverName = driverName,
            PortName = portName,
            IPv4Address = ipAddress,
            TcpPort = request.TcpPort
        };

        return _provider.PlanNetworkPrinterCreationAsync(sanitizedRequest, cancellationToken);
    }

    public Task<NetworkPrinterCreationApplyResult> ApplyNetworkPrinterCreationAsync(
        string queueName,
        NetworkPrinterCreationPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(plan);

        if (!string.Equals(queueName.Trim(), plan.QueueName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Target queue name '{queueName}' does not match plan queue name '{plan.QueueName}'.");
        }

        if (string.IsNullOrWhiteSpace(plan.QueueName))
        {
            throw new InvalidOperationException("Cannot create network printer: Queue name is empty.");
        }

        if (string.IsNullOrWhiteSpace(plan.PortName))
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': Port name is empty.");
        }

        if (string.IsNullOrWhiteSpace(plan.DriverName))
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': Driver name is empty.");
        }

        if (string.IsNullOrWhiteSpace(plan.IPv4Address))
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': IPv4 address is empty.");
        }

        if (plan.TcpPort < 1 || plan.TcpPort > 65535)
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': invalid TCP port {plan.TcpPort}.");
        }

        if (!plan.CanApply)
        {
            throw new InvalidOperationException($"Creation plan for network printer '{plan.QueueName}' is not applicable: {plan.Assessment}");
        }

        if (plan.QueueAlreadyExists)
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': target queue already exists.");
        }

        if (plan.PortAlreadyExists)
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': target port '{plan.PortName}' already exists.");
        }

        if (!plan.DriverExists)
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': driver '{plan.DriverName}' is not installed.");
        }

        if (!plan.PrintConfigurationResolved || string.IsNullOrWhiteSpace(plan.PrintProcessor) || string.IsNullOrWhiteSpace(plan.DataType))
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': print processor and data type configuration could not be safely resolved from existing queues.");
        }

        if (!plan.StandardTcpIpMonitorAvailable)
        {
            throw new InvalidOperationException($"Cannot create network printer '{plan.QueueName}': Windows Standard TCP/IP Port Monitor is not available.");
        }

        var totalUpdateCount = plan.PlannedChanges.Count(c => c.Action == RemediationAction.Update);
        var portUpdateChanges = plan.PlannedChanges.Where(c =>
            c.Action == RemediationAction.Update &&
            c.StepKind == NetworkPrinterCreationStepKind.CreateTcpIpPort).ToList();

        var queueUpdateChanges = plan.PlannedChanges.Where(c =>
            c.Action == RemediationAction.Update &&
            c.StepKind == NetworkPrinterCreationStepKind.CreatePrinterQueue).ToList();

        if (totalUpdateCount != 2 || portUpdateChanges.Count != 1 || queueUpdateChanges.Count != 1)
        {
            throw new InvalidOperationException($"Creation plan for network printer '{plan.QueueName}' must establish exactly one typed Port Update action and exactly one typed Queue Update action, with no extraneous Update actions.");
        }

        return _provider.ApplyNetworkPrinterCreationAsync(plan, cancellationToken);
    }
}
