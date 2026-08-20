using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakePrinterQueueCreationProvider : IPrinterQueueCreationProvider
{
    public int DriversCalls { get; private set; }
    public int PortsCalls { get; private set; }
    public int PlanCalls { get; private set; }
    public int ApplyCalls { get; private set; }

    public IReadOnlyList<InstalledDriverInfo> DriversToReturn { get; set; } =
    [
        new InstalledDriverInfo { Name = "Microsoft Print To PDF", Environment = "Windows x64", Version = 3 },
        new InstalledDriverInfo { Name = "Canon MF750C Generic Plus PCL6", Environment = "Windows x64", Version = 4 }
    ];

    public IReadOnlyList<ExistingPortInfo> PortsToReturn { get; set; } =
    [
        new ExistingPortInfo { Name = "PORTPROMPT:", MonitorName = "Local Port", Description = "Local Port" },
        new ExistingPortInfo { Name = "WSD-12345", MonitorName = "WSD Port", Description = "WSD Port" }
    ];

    public Func<PrinterQueueCreationRequest, PrinterQueueCreationPlan>? PlanFunc { get; set; }
    public Func<PrinterQueueCreationPlan, PrinterQueueCreationApplyResult>? ApplyFunc { get; set; }

    public Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default)
    {
        DriversCalls++;
        return Task.FromResult(DriversToReturn);
    }

    public Task<IReadOnlyList<ExistingPortInfo>> GetExistingPortsAsync(CancellationToken cancellationToken = default)
    {
        PortsCalls++;
        return Task.FromResult(PortsToReturn);
    }

    public Task<PrinterQueueCreationPlan> PlanPrinterQueueCreationAsync(PrinterQueueCreationRequest request, CancellationToken cancellationToken = default)
    {
        PlanCalls++;

        if (PlanFunc != null)
        {
            return Task.FromResult(PlanFunc(request));
        }

        bool driverExists = DriversToReturn.Any(d => string.Equals(d.Name, request.DriverName, StringComparison.OrdinalIgnoreCase));
        bool portExists = PortsToReturn.Any(p => string.Equals(p.Name, request.PortName, StringComparison.OrdinalIgnoreCase));
        bool configResolved = driverExists;

        var planItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Installed Queue",
            CurrentValue = "Absent",
            TargetValue = "Present",
            Action = RemediationAction.Update,
            Notes = $"Create printer queue in Windows Print Spooler using driver '{request.DriverName}' and port '{request.PortName}'."
        };

        return Task.FromResult(new PrinterQueueCreationPlan
        {
            QueueName = request.QueueName,
            DriverName = request.DriverName,
            PortName = request.PortName,
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = driverExists,
            PortExists = portExists,
            QueueAlreadyExists = false,
            PrintConfigurationResolved = configResolved,
            CanApply = driverExists && portExists && configResolved,
            PlannedChanges = [planItem],
            Assessment = $"Ready to create printer queue '{request.QueueName}'.",
            Warnings = ["Only a printer queue will be created. No driver or port will be installed or modified."]
        });
    }

    public Task<PrinterQueueCreationApplyResult> ApplyPrinterQueueCreationAsync(PrinterQueueCreationPlan plan, CancellationToken cancellationToken = default)
    {
        ApplyCalls++;

        if (ApplyFunc != null)
        {
            return Task.FromResult(ApplyFunc(plan));
        }

        var receipt = new PrinterQueueCreationReceipt
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            Timestamp = DateTimeOffset.UtcNow
        };

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Printer Queue",
            SettingName = "Installed Queue",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified printer queue '{plan.QueueName}' created."
        };

        return Task.FromResult(new PrinterQueueCreationApplyResult
        {
            Success = true,
            QueueName = plan.QueueName,
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [verifiedItem],
            Message = $"Successfully created printer queue '{plan.QueueName}'."
        });
    }
}
