using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers.Tests.Fakes;
using Xunit;

namespace WinForge.Modules.Printers.Tests;

public sealed class NetworkPrinterCreationServiceTests
{
    private readonly FakeNetworkPrinterCreationProvider _fakeProvider;
    private readonly NetworkPrinterCreationService _service;

    public NetworkPrinterCreationServiceTests()
    {
        _fakeProvider = new FakeNetworkPrinterCreationProvider();
        _service = new NetworkPrinterCreationService(_fakeProvider);
    }

    [Fact]
    public void Constructor_WhenProviderNull_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new NetworkPrinterCreationService(null!));
    }

    [Fact]
    public async Task GetInstalledDriversAsync_DelegatesToProvider()
    {
        _fakeProvider.InstalledDrivers =
        [
            new InstalledDriverInfo { Name = "Driver A" },
            new InstalledDriverInfo { Name = "Driver B" }
        ];

        var result = await _service.GetInstalledDriversAsync();

        Assert.Equal(2, result.Count);
        Assert.Contains(result, d => d.Name == "Driver A");
        Assert.Contains(result, d => d.Name == "Driver B");
    }

    [Fact]
    public async Task IsStandardTcpIpMonitorAvailableAsync_DelegatesToProvider()
    {
        _fakeProvider.IsMonitorAvailable = true;
        Assert.True(await _service.IsStandardTcpIpMonitorAvailableAsync());

        _fakeProvider.IsMonitorAvailable = false;
        Assert.False(await _service.IsStandardTcpIpMonitorAvailableAsync());
    }

    [Fact]
    public async Task AnalyzeNetworkPrinterCreationAsync_WhenRequestNull_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.AnalyzeNetworkPrinterCreationAsync(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AnalyzeNetworkPrinterCreationAsync_WhenQueueNameEmpty_ReturnsNonApplicablePlanWithoutProvider(string? queueName)
    {
        bool providerCalled = false;
        _fakeProvider.PlanHandler = (req, ct) =>
        {
            providerCalled = true;
            return Task.FromResult(new NetworkPrinterCreationPlan());
        };

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = queueName!,
            DriverName = "Driver A",
            PortName = "IP_192.168.1.100",
            IPv4Address = "192.168.1.100",
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeNetworkPrinterCreationAsync(request);

        Assert.False(providerCalled);
        Assert.False(plan.CanApply);
        Assert.Contains("Queue name is required.", plan.Warnings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AnalyzeNetworkPrinterCreationAsync_WhenPortNameEmpty_ReturnsNonApplicablePlanWithoutProvider(string? portName)
    {
        bool providerCalled = false;
        _fakeProvider.PlanHandler = (req, ct) =>
        {
            providerCalled = true;
            return Task.FromResult(new NetworkPrinterCreationPlan());
        };

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "MyPrinter",
            DriverName = "Driver A",
            PortName = portName!,
            IPv4Address = "192.168.1.100",
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeNetworkPrinterCreationAsync(request);

        Assert.False(providerCalled);
        Assert.False(plan.CanApply);
        Assert.Contains("Port name is required.", plan.Warnings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AnalyzeNetworkPrinterCreationAsync_WhenIPv4AddressEmpty_ReturnsNonApplicablePlanWithoutProvider(string? ipAddress)
    {
        bool providerCalled = false;
        _fakeProvider.PlanHandler = (req, ct) =>
        {
            providerCalled = true;
            return Task.FromResult(new NetworkPrinterCreationPlan());
        };

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "MyPrinter",
            DriverName = "Driver A",
            PortName = "IP_192.168.1.100",
            IPv4Address = ipAddress!,
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeNetworkPrinterCreationAsync(request);

        Assert.False(providerCalled);
        Assert.False(plan.CanApply);
        Assert.Contains("IPv4 address is required.", plan.Warnings);
    }

    [Fact]
    public async Task AnalyzeNetworkPrinterCreationAsync_WhenRequestValid_SanitizesAndDelegatesToProvider()
    {
        NetworkPrinterCreationRequest? capturedRequest = null;
        _fakeProvider.PlanHandler = (req, ct) =>
        {
            capturedRequest = req;
            return Task.FromResult(new NetworkPrinterCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                IPv4Address = req.IPv4Address,
                TcpPort = req.TcpPort,
                CanApply = true
            });
        };

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "  MyPrinter  ",
            DriverName = "  Driver A  ",
            PortName = "  IP_192.168.1.100  ",
            IPv4Address = "  192.168.1.100  ",
            TcpPort = 9100
        };

        var plan = await _service.AnalyzeNetworkPrinterCreationAsync(request);

        Assert.NotNull(capturedRequest);
        Assert.Equal("MyPrinter", capturedRequest.QueueName);
        Assert.Equal("Driver A", capturedRequest.DriverName);
        Assert.Equal("IP_192.168.1.100", capturedRequest.PortName);
        Assert.Equal("192.168.1.100", capturedRequest.IPv4Address);
        Assert.Equal(9100, capturedRequest.TcpPort);
        Assert.True(plan.CanApply);
    }

    private static NetworkPrinterCreationPlan CreateValidPlan(string queueName = "MyPrinter", string portName = "IP_192.168.1.100")
    {
        return new NetworkPrinterCreationPlan
        {
            QueueName = queueName,
            DriverName = "HP Universal Printing PCL 6",
            PortName = portName,
            IPv4Address = "192.168.1.100",
            TcpPort = 9100,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = true,
            PrintConfigurationResolved = true,
            QueueAlreadyExists = false,
            PortAlreadyExists = false,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = $"{portName} -> 192.168.1.100:9100",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = $"{queueName} using HP Universal Printing PCL 6",
                    Action = RemediationAction.Update
                }
            ],
            Assessment = "Ready to create",
            Warnings = []
        };
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task ApplyNetworkPrinterCreationAsync_WhenQueueNameNullOrEmpty_ThrowsArgumentException(string? queueName)
    {
        var plan = CreateValidPlan();
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _service.ApplyNetworkPrinterCreationAsync(queueName!, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPlanNull_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.ApplyNetworkPrinterCreationAsync("MyPrinter", null!));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenTargetQueueMismatch_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan("MyPrinter");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync("DifferentQueue", plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPlanQueueNameEmpty_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = "   ",
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync("MyPrinter", plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPlanPortNameEmpty_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = "   ",
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPlanDriverNameEmpty_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = "   ",
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPlanIPv4Empty_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = "   ",
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    [InlineData(100000)]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPlanTcpPortInvalid_ThrowsInvalidOperationException(int port)
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = port,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenCanApplyFalse_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = false,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenQueueAlreadyExists_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            QueueAlreadyExists = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPortAlreadyExists_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            PortAlreadyExists = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenDriverDoesNotExist_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = false,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPrintConfigurationNotResolved_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = false,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPrintProcessorEmpty_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = "  ",
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenDataTypeEmpty_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = "  ",
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenStandardTcpIpMonitorUnavailable_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = false,
            CanApply = true,
            PlannedChanges = plan.PlannedChanges
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenMissingPortUpdateAction_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = "MyPrinter",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenMissingQueueUpdateAction_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "IP_192.168.1.100",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenValidPlan_DelegatesToProviderAndReturnsCompleteSuccess()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) =>
        {
            return Task.FromResult(new NetworkPrinterCreationApplyResult
            {
                Success = true,
                QueueName = p.QueueName,
                PortName = p.PortName,
                VerificationStatus = RemediationVerificationStatus.Succeeded,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = p.QueueName,
                    DriverName = p.DriverName,
                    PortName = p.PortName,
                    IPv4Address = p.IPv4Address,
                    TcpPort = p.TcpPort,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = true,
                    QueueVerified = true
                },
                Message = "Success"
            });
        };

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.True(result.Success);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortVerified);
        Assert.True(result.Receipt.QueueVerified);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPartialFailure_ReturnsPartialStatus()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) =>
        {
            return Task.FromResult(new NetworkPrinterCreationApplyResult
            {
                Success = false,
                QueueName = p.QueueName,
                PortName = p.PortName,
                VerificationStatus = RemediationVerificationStatus.Partial,
                Receipt = new NetworkPrinterCreationReceipt
                {
                    QueueName = p.QueueName,
                    DriverName = p.DriverName,
                    PortName = p.PortName,
                    IPv4Address = p.IPv4Address,
                    TcpPort = p.TcpPort,
                    PortCreated = true,
                    PortVerified = true,
                    QueueCreated = false,
                    QueueVerified = false
                },
                Message = "Port created and verified, but queue creation failed. The TCP/IP port remains installed."
            });
        };

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Partial, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortCreated);
        Assert.False(result.Receipt.QueueCreated);
        Assert.Contains("The TCP/IP port remains installed", result.Message);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenDuplicateTwoPortUpdateActions_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "IP_192.168.1.100",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "IP_192.168.1.100",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenDuplicateTwoQueueUpdateActions_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = "MyPrinter",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = "MyPrinter",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenSingleForgedItemContainsBothLayerStrings_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Printer Queue Monitor",
                    SettingName = "Composite",
                    CurrentValue = "Absent",
                    TargetValue = "MyPrinter on IP_192.168.1.100",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenOnePortOneQueueAndThirdExtraneousUpdate_ThrowsInvalidOperationException()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = "IP_192.168.1.100",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = "MyPrinter",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.None,
                    Layer = "Extraneous Layer",
                    SettingName = "Extraneous Setting",
                    CurrentValue = "Old",
                    TargetValue = "New",
                    Action = RemediationAction.Update
                }
            ]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan));
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenDisplayLayerTextRenamed_StillAcceptsTypedPortAndQueueUpdates()
    {
        var plan = CreateValidPlan();
        plan = new NetworkPrinterCreationPlan
        {
            QueueName = plan.QueueName,
            DriverName = plan.DriverName,
            PortName = plan.PortName,
            IPv4Address = plan.IPv4Address,
            TcpPort = plan.TcpPort,
            PrintProcessor = plan.PrintProcessor,
            DataType = plan.DataType,
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Custom Human Layer Text A",
                    SettingName = "Port",
                    CurrentValue = "Absent",
                    TargetValue = "IP_192.168.1.100",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Custom Human Layer Text B",
                    SettingName = "Queue",
                    CurrentValue = "Absent",
                    TargetValue = "MyPrinter",
                    Action = RemediationAction.Update
                }
            ]
        };

        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = true,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = true,
                PortVerified = true,
                QueueCreated = true,
                QueueVerified = true
            },
            Message = "Success"
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);
        Assert.True(result.Success);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenAddPortApiFails_ReturnsFailedStatusWithPortCreatedFalse()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Failed,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = false,
                PortVerified = false,
                QueueCreated = false,
                QueueVerified = false
            },
            Message = "Failed to create Standard TCP/IP printer port 'IP_192.168.1.100'. No printer queue was created. No changes were confirmed."
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Failed, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.False(result.Receipt.PortCreated);
        Assert.False(result.Receipt.PortVerified);
        Assert.False(result.Receipt.QueueCreated);
        Assert.False(result.Receipt.QueueVerified);
        Assert.Contains("No changes were confirmed", result.Message);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenAddPortSucceedsAndPortVerifyFails_ReturnsPartialWithPortCreatedTruePortVerifiedFalse()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Partial,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = true,
                PortVerified = false,
                QueueCreated = false,
                QueueVerified = false
            },
            Message = "Windows reported that TCP/IP port 'IP_192.168.1.100' was created, but WinForge could not verify its effective configuration within the verification window. Printer queue creation was not attempted. The port may remain installed."
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Partial, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortCreated);
        Assert.False(result.Receipt.PortVerified);
        Assert.False(result.Receipt.QueueCreated);
        Assert.False(result.Receipt.QueueVerified);
        Assert.Contains("The port may remain installed", result.Message);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPortVerifiedAndAddPrinterFails_ReturnsPartialWithQueueCreatedFalse()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Partial,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = true,
                PortVerified = true,
                QueueCreated = false,
                QueueVerified = false
            },
            Message = "Standard TCP/IP port was created and verified, but printer queue creation failed: Access is denied (Win32 error 5). The TCP/IP port remains installed."
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Partial, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortCreated);
        Assert.True(result.Receipt.PortVerified);
        Assert.False(result.Receipt.QueueCreated);
        Assert.False(result.Receipt.QueueVerified);
        Assert.Contains("The TCP/IP port remains installed", result.Message);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenAddPrinterSucceedsAndQueueVerifyFails_ReturnsPartialWithQueueCreatedTrueQueueVerifiedFalse()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Partial,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = true,
                PortVerified = true,
                QueueCreated = true,
                QueueVerified = false
            },
            Message = "Standard TCP/IP port was created and verified, and printer queue 'MyPrinter' was reported created by Windows, but queue verification timed out in the Print Spooler. The TCP/IP port remains installed, and the queue may also exist and should be inspected/refreshed in Windows."
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Partial, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortCreated);
        Assert.True(result.Receipt.PortVerified);
        Assert.True(result.Receipt.QueueCreated);
        Assert.False(result.Receipt.QueueVerified);
        Assert.Contains("queue may also exist", result.Message);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenPortConfigChangesBetweenSteps_ReturnsPartial()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Partial,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = true,
                PortVerified = true,
                QueueCreated = false,
                QueueVerified = false
            },
            Message = "Standard TCP/IP port 'IP_192.168.1.100' was created and verified, but its configuration became invalid before queue creation. Printer queue creation was aborted. The TCP/IP port remains installed."
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Partial, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortCreated);
        Assert.True(result.Receipt.PortVerified);
        Assert.False(result.Receipt.QueueCreated);
        Assert.False(result.Receipt.QueueVerified);
        Assert.Contains("The TCP/IP port remains installed", result.Message);
    }

    [Fact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenConfirmedTemplateChangedBetweenSteps_ReturnsPartial()
    {
        var plan = CreateValidPlan();
        _fakeProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Partial,
            Receipt = new NetworkPrinterCreationReceipt
            {
                QueueName = p.QueueName,
                DriverName = p.DriverName,
                PortName = p.PortName,
                IPv4Address = p.IPv4Address,
                TcpPort = p.TcpPort,
                PortCreated = true,
                PortVerified = true,
                QueueCreated = false,
                QueueVerified = false
            },
            Message = "Standard TCP/IP port 'IP_192.168.1.100' was created and verified, but driver configuration template became ambiguous or invalid. Printer queue creation was aborted. The TCP/IP port remains installed."
        });

        var result = await _service.ApplyNetworkPrinterCreationAsync(plan.QueueName, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Partial, result.VerificationStatus);
        Assert.NotNull(result.Receipt);
        Assert.True(result.Receipt.PortCreated);
        Assert.True(result.Receipt.PortVerified);
        Assert.False(result.Receipt.QueueCreated);
        Assert.False(result.Receipt.QueueVerified);
    }
}
