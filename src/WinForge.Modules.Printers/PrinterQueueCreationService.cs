using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers;

/// <summary>
/// Domain service coordinating safe Windows printer queue creation using an existing driver and port.
/// Enforces business logic and invariants independently of presentation state.
/// </summary>
public sealed class PrinterQueueCreationService
{
    private readonly IPrinterQueueCreationProvider _provider;

    public PrinterQueueCreationService(IPrinterQueueCreationProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default)
    {
        return _provider.GetInstalledDriversAsync(cancellationToken);
    }

    public Task<IReadOnlyList<ExistingPortInfo>> GetExistingPortsAsync(CancellationToken cancellationToken = default)
    {
        return _provider.GetExistingPortsAsync(cancellationToken);
    }

    public Task<PrinterQueueCreationPlan> AnalyzePrinterQueueCreationAsync(PrinterQueueCreationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string queueName = (request.QueueName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(queueName))
        {
            return Task.FromResult(new PrinterQueueCreationPlan
            {
                QueueName = string.Empty,
                DriverName = request.DriverName ?? string.Empty,
                PortName = request.PortName ?? string.Empty,
                DriverExists = false,
                PortExists = false,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = false,
                CanApply = false,
                Assessment = "Printer queue name cannot be empty.",
                Warnings = ["Queue name is required."]
            });
        }

        var sanitizedRequest = new PrinterQueueCreationRequest
        {
            QueueName = queueName,
            DriverName = (request.DriverName ?? string.Empty).Trim(),
            PortName = (request.PortName ?? string.Empty).Trim()
        };

        return _provider.PlanPrinterQueueCreationAsync(sanitizedRequest, cancellationToken);
    }

    public Task<PrinterQueueCreationApplyResult> ApplyPrinterQueueCreationAsync(string queueName, PrinterQueueCreationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(plan);

        if (!string.Equals(queueName.Trim(), plan.QueueName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Target queue name '{queueName}' does not match plan queue name '{plan.QueueName}'.");
        }

        if (!plan.CanApply)
        {
            throw new InvalidOperationException($"Creation plan for printer queue '{plan.QueueName}' is not applicable: {plan.Assessment}");
        }

        if (!plan.PrintConfigurationResolved || string.IsNullOrWhiteSpace(plan.PrintProcessor) || string.IsNullOrWhiteSpace(plan.DataType))
        {
            throw new InvalidOperationException($"Cannot create printer queue '{plan.QueueName}': print processor and data type configuration could not be safely resolved from existing queues.");
        }

        if (plan.QueueAlreadyExists)
        {
            throw new InvalidOperationException($"Cannot create printer queue '{plan.QueueName}': target queue already exists.");
        }

        if (!plan.DriverExists)
        {
            throw new InvalidOperationException($"Cannot create printer queue '{plan.QueueName}': driver '{plan.DriverName}' is not installed.");
        }

        if (!plan.PortExists)
        {
            throw new InvalidOperationException($"Cannot create printer queue '{plan.QueueName}': port '{plan.PortName}' does not exist.");
        }

        bool hasUpdate = plan.PlannedChanges.Any(c => c.Action == RemediationAction.Update);
        if (!hasUpdate)
        {
            throw new InvalidOperationException($"Creation plan for '{plan.QueueName}' contains no required remediation updates.");
        }

        return _provider.ApplyPrinterQueueCreationAsync(plan, cancellationToken);
    }
}
