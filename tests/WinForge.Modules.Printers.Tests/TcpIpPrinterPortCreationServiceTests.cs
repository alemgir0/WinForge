using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers.Tests.Fakes;
using Xunit;

namespace WinForge.Modules.Printers.Tests;

public sealed class TcpIpPrinterPortCreationServiceTests
{
    private readonly FakeTcpIpPrinterPortCreationProvider _fakeProvider;
    private readonly TcpIpPrinterPortCreationService _service;

    public TcpIpPrinterPortCreationServiceTests()
    {
        _fakeProvider = new FakeTcpIpPrinterPortCreationProvider();
        _service = new TcpIpPrinterPortCreationService(_fakeProvider);
    }

    [Fact]
    public void Constructor_WhenProviderIsNull_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>("provider", () => new TcpIpPrinterPortCreationService(null!));
    }

    [Fact]
    public async Task IsStandardTcpIpMonitorAvailableAsync_DelegatesToProvider()
    {
        _fakeProvider.IsMonitorAvailableToReturn = true;
        bool available = await _service.IsStandardTcpIpMonitorAvailableAsync();
        Assert.True(available);
        Assert.Equal(1, _fakeProvider.MonitorCalls);
    }

    [Fact]
    public async Task Analyze_WhenValidIPv4AndPortNameAnd9100_ReturnsApplicablePlan()
    {
        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.True(plan.CanApply);
        Assert.Equal("IP_192.168.1.50", plan.PortName);
        Assert.Equal("192.168.1.50", plan.IPv4Address);
        Assert.Equal(9100, plan.TcpPort);
        Assert.Equal("RAW", plan.Protocol);
        Assert.False(plan.SnmpEnabled);
        Assert.False(plan.PortAlreadyExists);
        Assert.True(plan.StandardTcpIpMonitorAvailable);
        Assert.Contains(plan.PlannedChanges, c => c.Action == RemediationAction.Update);
    }

    [Fact]
    public async Task Analyze_WhenCustomValidTcpPort_ReturnsApplicablePlan()
    {
        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50_9101",
            IPv4Address = "192.168.1.50",
            TcpPort = 9101
        };

        var plan = await _service.AnalyzeTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.True(plan.CanApply);
        Assert.Equal(9101, plan.TcpPort);
    }

    [Fact]
    public async Task Analyze_WhenDuplicatePortName_ReturnsNonApplicablePlan()
    {
        _fakeProvider.ExistingPortsToReturn = ["IP_192.168.1.50", "PORTPROMPT:"];

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.True(plan.PortAlreadyExists);
    }

    [Fact]
    public async Task Analyze_WhenMonitorUnavailable_ReturnsNonApplicablePlan()
    {
        _fakeProvider.IsMonitorAvailableToReturn = false;

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.False(plan.StandardTcpIpMonitorAvailable);
    }

    [Fact]
    public async Task Apply_WhenSuccessful_ReturnsSuccessAndReceipt()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100,
            Protocol = "RAW",
            SnmpEnabled = false,
            PortAlreadyExists = false,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ],
            Assessment = "Ready to create port."
        };

        var result = await _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.50", plan);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.False(result.CanRollback);
        Assert.NotNull(result.Receipt);
        Assert.Equal("IP_192.168.1.50", result.Receipt.PortName);
        Assert.Equal("192.168.1.50", result.Receipt.IPv4Address);
        Assert.Equal(9100, result.Receipt.TcpPort);
    }

    [Fact]
    public async Task Apply_WhenPortNameMismatch_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100,
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.99", plan));
    }

    [Fact]
    public async Task Apply_WhenCanApplyIsFalse_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100,
            CanApply = false,
            Assessment = "Duplicate port."
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.50", plan));
    }

    [Fact]
    public async Task Apply_WhenPortAlreadyExistsInPlan_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100,
            CanApply = true,
            PortAlreadyExists = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.50", plan));
    }

    [Fact]
    public async Task Apply_WhenMonitorUnavailableInPlan_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100,
            CanApply = true,
            StandardTcpIpMonitorAvailable = false,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.50", plan));
    }

    [Fact]
    public async Task Apply_WhenTcpPortOutOfRange_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 70000,
            CanApply = true,
            StandardTcpIpMonitorAvailable = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.50", plan));
    }

    [Fact]
    public async Task Apply_WhenNoUpdatePlannedChange_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortCreationPlan
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 9100,
            CanApply = true,
            StandardTcpIpMonitorAvailable = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Present",
                    TargetValue = "Present",
                    Action = RemediationAction.Preserve
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ApplyTcpIpPrinterPortCreationAsync("IP_192.168.1.50", plan));
    }
}
