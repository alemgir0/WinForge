using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers;
using Xunit;

namespace WinForge.App.Tests.ViewModels;

public sealed class PrintersViewModelConsolidationTests
{
    [Fact]
    public async Task PendingPortRemovalQueueUsageDisplay_FormatsHumanReadableStateAndNeverProducesVisibilityStrings()
    {
        var (vm, _, _, _, _, _, portRemovalFake) = CreateViewModel();

        // 1. Initially when no plan is analyzed
        Assert.Equal("None", vm.PendingPortRemovalQueueUsageDisplay);
        Assert.NotEqual("Collapsed", vm.PendingPortRemovalQueueUsageDisplay);
        Assert.NotEqual("Visible", vm.PendingPortRemovalQueueUsageDisplay);

        // 2. Analyzed plan with IsInUse = false
        portRemovalFake.PlanHandler = (req, _) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = false,
            UsingQueues = [],
            CanApply = true,
            Assessment = "Ready to remove port."
        });

        await vm.OpenRemovePortAsync();
        vm.SelectedRemovePort = new ExistingPortInfo { Name = "IP_192.168.1.50", MonitorName = "Standard TCP/IP Port" };
        await vm.AnalyzeRemovePortAsync();

        Assert.Equal("None", vm.PendingPortRemovalQueueUsageDisplay);
        Assert.NotEqual("Collapsed", vm.PendingPortRemovalQueueUsageDisplay);

        // 3. Analyzed plan with IsInUse = true (1 queue)
        portRemovalFake.PlanHandler = (req, _) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = true,
            UsingQueues = ["HP LaserJet Pro"],
            CanApply = false,
            Assessment = "Port in use by 1 queue."
        });

        await vm.AnalyzeRemovePortAsync();

        Assert.Equal("Yes (1 queue: HP LaserJet Pro)", vm.PendingPortRemovalQueueUsageDisplay);
        Assert.NotEqual("Visible", vm.PendingPortRemovalQueueUsageDisplay);

        // 4. Analyzed plan with IsInUse = true (2 queues)
        portRemovalFake.PlanHandler = (req, _) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = true,
            UsingQueues = ["HP LaserJet Pro", "Canon LBP"],
            CanApply = false,
            Assessment = "Port in use by 2 queues."
        });

        await vm.AnalyzeRemovePortAsync();

        Assert.Equal("Yes (2 queues: HP LaserJet Pro, Canon LBP)", vm.PendingPortRemovalQueueUsageDisplay);
        Assert.NotEqual("Visible", vm.PendingPortRemovalQueueUsageDisplay);
    }

    [Fact]
    public async Task BackToInputs_InvalidatesPendingPlanAcrossAllWorkflows()
    {
        var (vm, _, removalFake, creationFake, portCreationFake, networkCreationFake, portRemovalFake) = CreateViewModel();

        // 1. Add Printer
        creationFake.PlanFunc = req => new PrinterQueueCreationPlan
        {
            QueueName = req.QueueName,
            DriverName = req.DriverName,
            PortName = req.PortName,
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = true,
            PortExists = true,
            PrintConfigurationResolved = true,
            CanApply = true,
            Assessment = "Ready"
        };

        await vm.OpenAddPrinterAsync();
        vm.AddPrinterQueueName = "TestPrinter";
        vm.SelectedDriver = new InstalledDriverInfo { Name = "TestDriver", Environment = "Windows x64" };
        vm.SelectedPort = new ExistingPortInfo { Name = "TestPort", MonitorName = "Local Port" };
        await vm.AnalyzeAddPrinterAsync();

        Assert.NotNull(vm.PendingCreationPlan);
        Assert.True(vm.IsAddPrinterConfirming);

        vm.BackToAddPrinterInputs();

        Assert.Null(vm.PendingCreationPlan);
        Assert.False(vm.IsAddPrinterConfirming);

        // 2. Add Port
        portCreationFake.PlanFunc = req => new TcpIpPrinterPortCreationPlan
        {
            PortName = req.PortName,
            IPv4Address = req.IPv4Address,
            TcpPort = req.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            Assessment = "Ready"
        };

        await vm.OpenAddPortAsync();
        vm.AddPortIPv4Address = "192.168.1.100";
        await vm.AnalyzeAddPortAsync();

        Assert.NotNull(vm.PendingPortCreationPlan);
        Assert.True(vm.IsAddPortConfirming);

        vm.BackToAddPortInputs();

        Assert.Null(vm.PendingPortCreationPlan);
        Assert.False(vm.IsAddPortConfirming);

        // 3. Add Network Printer
        networkCreationFake.PlanHandler = (req, _) => Task.FromResult(new NetworkPrinterCreationPlan
        {
            QueueName = req.QueueName,
            DriverName = req.DriverName,
            PortName = req.PortName,
            IPv4Address = req.IPv4Address,
            TcpPort = req.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = true,
            PrintConfigurationResolved = true,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            Assessment = "Ready",
            PlannedChanges =
            [
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
                    Layer = "Windows Standard TCP/IP Port Monitor",
                    SettingName = "TCP/IP Printer Port",
                    CurrentValue = "Absent",
                    TargetValue = $"{req.PortName}",
                    Action = RemediationAction.Update
                },
                new NetworkPrinterCreationPlanItem
                {
                    StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
                    Layer = "Windows Printer Queue",
                    SettingName = "Printer Queue",
                    CurrentValue = "Absent",
                    TargetValue = $"{req.QueueName}",
                    Action = RemediationAction.Update
                }
            ]
        });

        await vm.OpenAddNetworkPrinterAsync();
        vm.AddNetworkPrinterQueueName = "NetQueue";
        vm.AddNetworkPrinterIPv4Address = "192.168.1.101";
        vm.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "NetDriver", Environment = "Windows x64" };
        await vm.AnalyzeAddNetworkPrinterAsync();

        Assert.NotNull(vm.PendingNetworkPrinterCreationPlan);
        Assert.True(vm.IsAddNetworkPrinterConfirming);

        vm.BackToAddNetworkPrinterInputs();

        Assert.Null(vm.PendingNetworkPrinterCreationPlan);
        Assert.False(vm.IsAddNetworkPrinterConfirming);

        // 4. Remove Port
        portRemovalFake.PlanHandler = (req, _) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = false,
            UsingQueues = [],
            CanApply = true,
            Assessment = "Ready"
        });

        await vm.OpenRemovePortAsync();
        vm.SelectedRemovePort = new ExistingPortInfo { Name = "IP_192.168.1.50", MonitorName = "Standard TCP/IP Port" };
        await vm.AnalyzeRemovePortAsync();

        Assert.NotNull(vm.PendingPortRemovalPlan);
        Assert.True(vm.IsRemovePortConfirming);

        vm.BackToRemovePortInputs();

        Assert.Null(vm.PendingPortRemovalPlan);
        Assert.False(vm.IsRemovePortConfirming);
    }

    [Fact]
    public async Task ConfirmHandlers_NoOpWhenCanApplyIsFalse()
    {
        var (vm, _, removalFake, creationFake, portCreationFake, networkCreationFake, portRemovalFake) = CreateViewModel();

        bool removalApplyCalled = false;
        removalFake.ApplyFunc = plan =>
        {
            removalApplyCalled = true;
            return new PrinterRemovalApplyResult { Success = true, PrinterName = "Test" };
        };

        bool creationApplyCalled = false;
        creationFake.ApplyFunc = plan =>
        {
            creationApplyCalled = true;
            return new PrinterQueueCreationApplyResult { Success = true, QueueName = "Test" };
        };

        bool portCreationApplyCalled = false;
        portCreationFake.ApplyFunc = plan =>
        {
            portCreationApplyCalled = true;
            return new TcpIpPrinterPortCreationApplyResult { Success = true, PortName = "Test" };
        };

        bool networkCreationApplyCalled = false;
        networkCreationFake.ApplyHandler = (plan, _) =>
        {
            networkCreationApplyCalled = true;
            return Task.FromResult(new NetworkPrinterCreationApplyResult { Success = true, QueueName = "Test", PortName = "Test" });
        };

        bool portRemovalApplyCalled = false;
        portRemovalFake.ApplyHandler = (plan, _) =>
        {
            portRemovalApplyCalled = true;
            return Task.FromResult(new TcpIpPrinterPortRemovalApplyResult { Success = true, PortName = "Test" });
        };

        // 1. Remove Printer with CanApply = false
        removalFake.PlanFunc = name => new PrinterRemovalPlan
        {
            PrinterName = name,
            DriverName = "Driver",
            PortName = "Port",
            PrintProcessor = "winprint",
            DataType = "RAW",
            IsDefault = true,
            CanApply = false,
            Assessment = "Cannot remove default printer"
        };

        await vm.RequestRemovePrinterAsync(new PrinterItemViewModel(new PrinterQueueInfo
        {
            Name = "DefaultPrinter",
            DriverName = "Driver",
            PortName = "Port",
            IsDefault = true,
            Status = PrinterQueueStatus.None
        }));
        await vm.ConfirmRemovePrinterAsync();
        Assert.False(removalApplyCalled);

        // 2. Add Printer with CanApply = false
        creationFake.PlanFunc = req => new PrinterQueueCreationPlan
        {
            QueueName = req.QueueName,
            DriverName = req.DriverName,
            PortName = req.PortName,
            PrintProcessor = "winprint",
            DataType = "RAW",
            CanApply = false,
            Assessment = "Queue already exists"
        };

        await vm.OpenAddPrinterAsync();
        vm.AddPrinterQueueName = "ExistingPrinter";
        vm.SelectedDriver = new InstalledDriverInfo { Name = "TestDriver", Environment = "Windows x64" };
        vm.SelectedPort = new ExistingPortInfo { Name = "TestPort", MonitorName = "Local Port" };
        await vm.AnalyzeAddPrinterAsync();
        await vm.ConfirmCreatePrinterAsync();
        Assert.False(creationApplyCalled);

        // 3. Add Port with CanApply = false
        portCreationFake.PlanFunc = req => new TcpIpPrinterPortCreationPlan
        {
            PortName = req.PortName,
            IPv4Address = req.IPv4Address,
            TcpPort = req.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            CanApply = false,
            Assessment = "Port already exists"
        };

        await vm.OpenAddPortAsync();
        vm.AddPortIPv4Address = "192.168.1.100";
        await vm.AnalyzeAddPortAsync();
        await vm.ConfirmCreatePortAsync();
        Assert.False(portCreationApplyCalled);

        // 4. Add Network Printer with CanApply = false
        networkCreationFake.PlanHandler = (req, _) => Task.FromResult(new NetworkPrinterCreationPlan
        {
            QueueName = req.QueueName,
            DriverName = req.DriverName,
            PortName = req.PortName,
            IPv4Address = req.IPv4Address,
            TcpPort = req.TcpPort,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = "winprint",
            DataType = "RAW",
            CanApply = false,
            Assessment = "Queue already exists"
        });

        await vm.OpenAddNetworkPrinterAsync();
        vm.AddNetworkPrinterQueueName = "ExistingNetQueue";
        vm.AddNetworkPrinterIPv4Address = "192.168.1.101";
        vm.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "NetDriver", Environment = "Windows x64" };
        await vm.AnalyzeAddNetworkPrinterAsync();
        await vm.ConfirmCreateNetworkPrinterAsync();
        Assert.False(networkCreationApplyCalled);

        // 5. Remove Port with CanApply = false
        portRemovalFake.PlanHandler = (req, _) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = true,
            UsingQueues = ["InUseQueue"],
            CanApply = false,
            Assessment = "Port is in use"
        });

        await vm.OpenRemovePortAsync();
        vm.SelectedRemovePort = new ExistingPortInfo { Name = "IP_192.168.1.50", MonitorName = "Standard TCP/IP Port" };
        await vm.AnalyzeRemovePortAsync();
        await vm.ConfirmRemovePortAsync();
        Assert.False(portRemovalApplyCalled);
    }

    [Fact]
    public async Task HasNoStandardTcpIpPorts_ReflectsEmptyStateWhenNotLoading()
    {
        var (vm, _, _, _, _, _, portRemovalFake) = CreateViewModel();

        // 1. With ports available
        portRemovalFake.StandardTcpIpPorts =
        [
            new ExistingPortInfo { Name = "IP_192.168.1.50", MonitorName = "Standard TCP/IP Port" }
        ];

        await vm.OpenRemovePortAsync();
        Assert.False(vm.HasNoStandardTcpIpPorts);

        // 2. With no ports available
        portRemovalFake.StandardTcpIpPorts = [];
        await vm.RefreshRemovePortSourcesAsync();

        Assert.True(vm.HasNoStandardTcpIpPorts);
    }

    private static (
        PrintersViewModel ViewModel,
        FakeDefaultPrinterRemediationProvider DefaultFake,
        FakePrinterRemovalProvider RemovalFake,
        FakePrinterQueueCreationProvider CreationFake,
        FakeTcpIpPrinterPortCreationProvider PortCreationFake,
        FakeNetworkPrinterCreationProvider NetworkCreationFake,
        FakeTcpIpPrinterPortRemovalProvider PortRemovalFake)
        CreateViewModel()
    {
        var inventoryFake = new FakePrinterInventoryProvider(new List<PrinterQueueInfo>());
        var defaultFake = new FakeDefaultPrinterRemediationProvider();
        var removalFake = new FakePrinterRemovalProvider();
        var creationFake = new FakePrinterQueueCreationProvider();
        var portCreationFake = new FakeTcpIpPrinterPortCreationProvider();
        var networkCreationFake = new FakeNetworkPrinterCreationProvider();
        var portRemovalFake = new FakeTcpIpPrinterPortRemovalProvider();

        var inventoryService = new PrinterInventoryService(inventoryFake);
        var defaultService = new DefaultPrinterRemediationService(defaultFake);
        var removalService = new PrinterRemovalService(removalFake);
        var creationService = new PrinterQueueCreationService(creationFake);
        var portCreationService = new TcpIpPrinterPortCreationService(portCreationFake);
        var networkCreationService = new NetworkPrinterCreationService(networkCreationFake);
        var portRemovalService = new TcpIpPrinterPortRemovalService(portRemovalFake);

        var vm = new PrintersViewModel(
            inventoryService,
            defaultService,
            removalService,
            creationService,
            portCreationService,
            networkCreationService,
            portRemovalService);

        return (vm, defaultFake, removalFake, creationFake, portCreationFake, networkCreationFake, portRemovalFake);
    }
}
