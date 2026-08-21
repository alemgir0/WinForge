using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers.Tests.Fakes;
using Xunit;

namespace WinForge.Modules.Printers.Tests;

public sealed class TcpIpPrinterPortRemovalServiceTests
{
    private readonly FakeTcpIpPrinterPortRemovalProvider _fakeProvider;
    private readonly TcpIpPrinterPortRemovalService _service;

    public TcpIpPrinterPortRemovalServiceTests()
    {
        _fakeProvider = new FakeTcpIpPrinterPortRemovalProvider();
        _service = new TcpIpPrinterPortRemovalService(_fakeProvider);
    }

    [Fact]
    public void Constructor_WhenProviderNull_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new TcpIpPrinterPortRemovalService(null!));
    }

    [Fact]
    public async Task GetStandardTcpIpPortsAsync_DelegatesToProvider()
    {
        _fakeProvider.StandardTcpIpPorts =
        [
            new ExistingPortInfo { Name = "IP_192.168.1.10", MonitorName = "Standard TCP/IP Port" },
            new ExistingPortInfo { Name = "IP_192.168.1.20", MonitorName = "Standard TCP/IP Port" }
        ];

        var ports = await _service.GetStandardTcpIpPortsAsync();

        Assert.Equal(2, ports.Count);
        Assert.Contains(ports, p => p.Name == "IP_192.168.1.10");
        Assert.Contains(ports, p => p.Name == "IP_192.168.1.20");
    }

    [Fact]
    public async Task AnalyzeTcpIpPrinterPortRemovalAsync_WhenRequestNull_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.AnalyzeTcpIpPrinterPortRemovalAsync(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AnalyzeTcpIpPrinterPortRemovalAsync_WhenPortNameEmpty_ReturnsNonApplicablePlanWithoutProvider(string? portName)
    {
        bool providerCalled = false;
        _fakeProvider.PlanHandler = (req, ct) =>
        {
            providerCalled = true;
            return Task.FromResult(new TcpIpPrinterPortRemovalPlan());
        };

        var request = new TcpIpPrinterPortRemovalRequest { PortName = portName! };
        var plan = await _service.AnalyzeTcpIpPrinterPortRemovalAsync(request);

        Assert.False(providerCalled);
        Assert.False(plan.CanApply);
        Assert.Contains("Port name is required.", plan.Warnings);
    }

    [Fact]
    public async Task AnalyzeTcpIpPrinterPortRemovalAsync_WhenValidRequest_SanitizesAndDelegatesToProvider()
    {
        TcpIpPrinterPortRemovalRequest? capturedRequest = null;
        _fakeProvider.PlanHandler = (req, ct) =>
        {
            capturedRequest = req;
            return Task.FromResult(new TcpIpPrinterPortRemovalPlan
            {
                PortName = req.PortName,
                PortExists = true,
                IsStandardTcpIpPort = true,
                CanApply = true
            });
        };

        var request = new TcpIpPrinterPortRemovalRequest { PortName = "  IP_192.168.1.100  " };
        var plan = await _service.AnalyzeTcpIpPrinterPortRemovalAsync(request);

        Assert.NotNull(capturedRequest);
        Assert.Equal("IP_192.168.1.100", capturedRequest.PortName);
        Assert.True(plan.CanApply);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenPortNameEmpty_ThrowsArgumentException(string? portName)
    {
        var plan = CreateValidPlan("IP_192.168.1.100");

        await Assert.ThrowsAnyAsync<ArgumentException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync(portName!, plan));
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenPlanNull_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", null!));
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenPortNameMismatch_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan("IP_192.168.1.100");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.200", plan));
        Assert.Contains("does not match plan port name", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenCanApplyFalse_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "IP_192.168.1.100",
            PortExists = true,
            IsStandardTcpIpPort = true,
            CanApply = false,
            Assessment = "Plan cannot be applied."
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan));
        Assert.Contains("is not applicable", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenPortExistsFalse_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "IP_192.168.1.100",
            PortExists = false,
            IsStandardTcpIpPort = true,
            CanApply = true
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan));
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenNotStandardTcpIpPort_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "USB001",
            PortExists = true,
            IsStandardTcpIpPort = false,
            MonitorName = "USB Monitor",
            CanApply = true
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("USB001", plan));
        Assert.Contains("not managed by the Windows Standard TCP/IP Port Monitor", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenIsInUse_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "IP_192.168.1.100",
            PortExists = true,
            IsStandardTcpIpPort = true,
            IsInUse = true,
            UsingQueues = ["Office Printer"],
            CanApply = true
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan));
        Assert.Contains("currently referenced by 1 printer queue(s)", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenUsingQueuesNotEmpty_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "IP_192.168.1.100",
            PortExists = true,
            IsStandardTcpIpPort = true,
            IsInUse = false,
            UsingQueues = ["Finance Queue"],
            CanApply = true
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan));
        Assert.Contains("currently referenced by 1 printer queue(s)", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenMissingUpdateAction_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "IP_192.168.1.100",
            PortExists = true,
            IsStandardTcpIpPort = true,
            IsInUse = false,
            UsingQueues = [],
            CanApply = true,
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

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan));
        Assert.Contains("must contain exactly one Update action", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenMultipleUpdateActions_ThrowsInvalidOperationException()
    {
        var plan = new TcpIpPrinterPortRemovalPlan
        {
            PortName = "IP_192.168.1.100",
            PortExists = true,
            IsStandardTcpIpPort = true,
            IsInUse = false,
            UsingQueues = [],
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Present",
                    TargetValue = "Absent",
                    Action = RemediationAction.Update
                },
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Second Item",
                    CurrentValue = "Present",
                    TargetValue = "Absent",
                    Action = RemediationAction.Update
                }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan));
        Assert.Contains("must contain exactly one Update action", ex.Message);
    }

    [Fact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenValidPlan_DelegatesToProvider()
    {
        var plan = CreateValidPlan("IP_192.168.1.100");
        TcpIpPrinterPortRemovalPlan? appliedPlan = null;

        _fakeProvider.ApplyHandler = (p, ct) =>
        {
            appliedPlan = p;
            return Task.FromResult(new TcpIpPrinterPortRemovalApplyResult
            {
                Success = true,
                PortName = p.PortName,
                DeleteReportedSuccess = true,
                DeleteVerified = true,
                VerificationStatus = RemediationVerificationStatus.Succeeded
            });
        };

        var result = await _service.ApplyTcpIpPrinterPortRemovalAsync("IP_192.168.1.100", plan);

        Assert.NotNull(appliedPlan);
        Assert.Equal("IP_192.168.1.100", appliedPlan.PortName);
        Assert.True(result.Success);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
    }

    private static TcpIpPrinterPortRemovalPlan CreateValidPlan(string portName)
    {
        return new TcpIpPrinterPortRemovalPlan
        {
            PortName = portName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = false,
            UsingQueues = [],
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "Printer Port",
                    CurrentValue = "Present",
                    TargetValue = "Absent",
                    Action = RemediationAction.Update,
                    Notes = $"Delete Standard TCP/IP printer port '{portName}' from Windows Print Spooler."
                }
            ]
        };
    }
}
