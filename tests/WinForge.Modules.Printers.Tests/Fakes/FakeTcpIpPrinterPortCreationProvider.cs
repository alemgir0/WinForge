using WinForge.Core.Printing;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Printers.Tests.Fakes;

public sealed class FakeTcpIpPrinterPortCreationProvider : ITcpIpPrinterPortCreationProvider
{
    public int MonitorCalls { get; private set; }
    public int PlanCalls { get; private set; }
    public int ApplyCalls { get; private set; }

    public bool IsMonitorAvailableToReturn { get; set; } = true;
    public List<string> ExistingPortsToReturn { get; set; } = ["PORTPROMPT:", "COM1:", "FILE:"];

    public Func<TcpIpPrinterPortCreationRequest, TcpIpPrinterPortCreationPlan>? PlanFunc { get; set; }
    public Func<TcpIpPrinterPortCreationPlan, TcpIpPrinterPortCreationApplyResult>? ApplyFunc { get; set; }

    public Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default)
    {
        MonitorCalls++;
        return Task.FromResult(IsMonitorAvailableToReturn);
    }

    public Task<TcpIpPrinterPortCreationPlan> PlanTcpIpPrinterPortCreationAsync(
        TcpIpPrinterPortCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        PlanCalls++;

        if (PlanFunc != null)
        {
            return Task.FromResult(PlanFunc(request));
        }

        bool portExists = ExistingPortsToReturn.Any(p => string.Equals(p, request.PortName, StringComparison.OrdinalIgnoreCase));
        bool canApply = !portExists && IsMonitorAvailableToReturn && !string.IsNullOrWhiteSpace(request.PortName);

        var planItem = new RemediationPlanItem
        {
            Layer = "Windows Standard TCP/IP Port Monitor",
            SettingName = "Printer Port",
            CurrentValue = portExists ? "Present" : "Absent",
            TargetValue = "Present",
            Action = portExists ? RemediationAction.Preserve : RemediationAction.Update,
            Notes = $"Create Standard TCP/IP port '{request.PortName}'."
        };

        return Task.FromResult(new TcpIpPrinterPortCreationPlan
        {
            PortName = request.PortName,
            IPv4Address = request.IPv4Address,
            TcpPort = request.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PortAlreadyExists = portExists,
            StandardTcpIpMonitorAvailable = IsMonitorAvailableToReturn,
            CanApply = canApply,
            PlannedChanges = [planItem],
            Assessment = canApply ? $"Ready to create port '{request.PortName}'." : "Cannot create port.",
            Warnings = ["Only a printer port will be created."]
        });
    }

    public Task<TcpIpPrinterPortCreationApplyResult> ApplyTcpIpPrinterPortCreationAsync(
        TcpIpPrinterPortCreationPlan plan,
        CancellationToken cancellationToken = default)
    {
        ApplyCalls++;

        if (ApplyFunc != null)
        {
            return Task.FromResult(ApplyFunc(plan));
        }

        var receipt = new TcpIpPrinterPortCreationReceipt
        {
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            Protocol = plan.Protocol,
            SnmpEnabled = plan.SnmpEnabled,
            Timestamp = DateTimeOffset.UtcNow
        };

        var verifiedItem = new RemediationPlanItem
        {
            Layer = "Windows Standard TCP/IP Port Monitor",
            SettingName = "Printer Port",
            CurrentValue = "Present",
            TargetValue = "Present",
            Action = RemediationAction.Preserve,
            Notes = $"Verified Standard TCP/IP port '{plan.PortName}'."
        };

        return Task.FromResult(new TcpIpPrinterPortCreationApplyResult
        {
            Success = true,
            PortName = plan.PortName,
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [verifiedItem],
            Message = $"Successfully created port '{plan.PortName}'."
        });
    }
}
