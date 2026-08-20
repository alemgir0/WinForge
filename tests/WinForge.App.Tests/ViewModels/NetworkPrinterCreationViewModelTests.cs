using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers;
using Xunit;

namespace WinForge.App.Tests.ViewModels;

public sealed class NetworkPrinterCreationViewModelTests
{
    private readonly FakePrinterInventoryProvider _inventoryProvider;
    private readonly FakeNetworkPrinterCreationProvider _networkCreationProvider;
    private readonly NetworkPrinterCreationService _networkCreationService;
    private readonly PrintersViewModel _viewModel;

    public NetworkPrinterCreationViewModelTests()
    {
        _inventoryProvider = new FakePrinterInventoryProvider([]);
        _networkCreationProvider = new FakeNetworkPrinterCreationProvider();
        _networkCreationService = new NetworkPrinterCreationService(_networkCreationProvider);

        var inventoryService = new PrinterInventoryService(_inventoryProvider);
        _viewModel = new PrintersViewModel(
            inventoryService,
            networkPrinterCreationService: _networkCreationService);
    }

    [Fact]
    public async Task OpenAddNetworkPrinterAsync_InitializesCleanStateAndOpensModal()
    {
        _networkCreationProvider.InstalledDrivers =
        [
            new InstalledDriverInfo { Name = "HP Universal Printing PCL 6" },
            new InstalledDriverInfo { Name = "Microsoft Print to PDF" }
        ];

        await _viewModel.OpenAddNetworkPrinterAsync();

        Assert.True(_viewModel.IsAddNetworkPrinterModalVisible);
        Assert.False(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.Equal(string.Empty, _viewModel.AddNetworkPrinterQueueName);
        Assert.Equal(string.Empty, _viewModel.AddNetworkPrinterIPv4Address);
        Assert.Equal("9100", _viewModel.AddNetworkPrinterTcpPort);
        Assert.Equal(string.Empty, _viewModel.AddNetworkPrinterPortName);
        Assert.Null(_viewModel.SelectedNetworkPrinterDriver);
        Assert.Null(_viewModel.PendingNetworkPrinterCreationPlan);
        Assert.False(_viewModel.HasAddNetworkPrinterError);
        Assert.Equal(2, _viewModel.AvailableDrivers.Count);
    }

    [Fact]
    public void SuggestedPortName_UpdatesWithIPv4AndPort()
    {
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        Assert.Equal("IP_192.168.1.50", _viewModel.AddNetworkPrinterPortName);

        _viewModel.AddNetworkPrinterTcpPort = "9101";
        Assert.Equal("IP_192.168.1.50_9101", _viewModel.AddNetworkPrinterPortName);

        _viewModel.AddNetworkPrinterTcpPort = "9100";
        Assert.Equal("IP_192.168.1.50", _viewModel.AddNetworkPrinterPortName);
    }

    [Fact]
    public void ManualPortNameEditing_PreventsAutomaticOverwriting()
    {
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        Assert.Equal("IP_192.168.1.50", _viewModel.AddNetworkPrinterPortName);

        _viewModel.OnNetworkPrinterPortNameUserEdited("MyCustomPort");
        Assert.Equal("MyCustomPort", _viewModel.AddNetworkPrinterPortName);

        _viewModel.AddNetworkPrinterIPv4Address = "10.0.0.1";
        Assert.Equal("MyCustomPort", _viewModel.AddNetworkPrinterPortName);
    }

    [Fact]
    public void CanAnalyzeAddNetworkPrinter_ValidatesPrerequisites()
    {
        Assert.False(_viewModel.CanAnalyzeAddNetworkPrinter);

        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        Assert.False(_viewModel.CanAnalyzeAddNetworkPrinter);

        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        Assert.False(_viewModel.CanAnalyzeAddNetworkPrinter);

        _viewModel.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "HP Driver" };
        Assert.True(_viewModel.CanAnalyzeAddNetworkPrinter);

        _viewModel.AddNetworkPrinterTcpPort = "invalid";
        Assert.False(_viewModel.CanAnalyzeAddNetworkPrinter);

        _viewModel.AddNetworkPrinterTcpPort = "9100";
        Assert.True(_viewModel.CanAnalyzeAddNetworkPrinter);
    }

    [Fact]
    public async Task AnalyzeAddNetworkPrinterAsync_WhenPlanApplicable_TransitionsToConfirmation()
    {
        await _viewModel.OpenAddNetworkPrinterAsync();
        _networkCreationProvider.InstalledDrivers = [new InstalledDriverInfo { Name = "HP Driver" }];
        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        _viewModel.SelectedNetworkPrinterDriver = _networkCreationProvider.InstalledDrivers[0];

        await _viewModel.AnalyzeAddNetworkPrinterAsync();

        Assert.True(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.NotNull(_viewModel.PendingNetworkPrinterCreationPlan);
        Assert.True(_viewModel.HasPendingNetworkPrinterCreationPlan);
        Assert.False(_viewModel.HasAddNetworkPrinterError);
    }

    [Fact]
    public async Task AnalyzeAddNetworkPrinterAsync_WhenPlanNotApplicable_DisplaysErrorAndStaysInStep1()
    {
        await _viewModel.OpenAddNetworkPrinterAsync();
        _networkCreationProvider.PlanHandler = (req, ct) => Task.FromResult(new NetworkPrinterCreationPlan
        {
            QueueName = req.QueueName,
            CanApply = false,
            Assessment = "Cannot create network printer because driver is not installed."
        });

        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        _viewModel.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "Unknown Driver" };

        await _viewModel.AnalyzeAddNetworkPrinterAsync();

        Assert.False(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.Null(_viewModel.PendingNetworkPrinterCreationPlan);
        Assert.True(_viewModel.HasAddNetworkPrinterError);
        Assert.Contains("Cannot create network printer", _viewModel.AddNetworkPrinterErrorMessage);
    }

    [Fact]
    public async Task BackToAddNetworkPrinterInputs_ReturnsToStep1PreservingValues()
    {
        await _viewModel.OpenAddNetworkPrinterAsync();
        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        _viewModel.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "HP Driver" };

        await _viewModel.AnalyzeAddNetworkPrinterAsync();
        Assert.True(_viewModel.IsAddNetworkPrinterConfirming);

        _viewModel.BackToAddNetworkPrinterInputs();

        Assert.False(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.True(_viewModel.IsAddNetworkPrinterModalVisible);
        Assert.Equal("OfficePrinter", _viewModel.AddNetworkPrinterQueueName);
        Assert.Equal("192.168.1.50", _viewModel.AddNetworkPrinterIPv4Address);
    }

    [Fact]
    public void CancelAddNetworkPrinter_ClosesModalAndClearsState()
    {
        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        _viewModel.CancelAddNetworkPrinter();

        Assert.False(_viewModel.IsAddNetworkPrinterModalVisible);
        Assert.False(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.Equal(string.Empty, _viewModel.AddNetworkPrinterQueueName);
        Assert.Equal(string.Empty, _viewModel.AddNetworkPrinterIPv4Address);
        Assert.Null(_viewModel.PendingNetworkPrinterCreationPlan);
    }

    [Fact]
    public async Task ConfirmCreateNetworkPrinterAsync_WhenCompleteSuccess_ClosesModalAndSetsNotification()
    {
        await _viewModel.OpenAddNetworkPrinterAsync();
        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        _viewModel.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "HP Driver" };

        await _viewModel.AnalyzeAddNetworkPrinterAsync();
        await _viewModel.ConfirmCreateNetworkPrinterAsync();

        Assert.False(_viewModel.IsAddNetworkPrinterModalVisible);
        Assert.False(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.NotNull(_viewModel.NotificationMessage);
        Assert.Contains("successfully created", _viewModel.NotificationMessage);
    }

    [Fact]
    public async Task ConfirmCreateNetworkPrinterAsync_WhenPartialFailure_DisplaysErrorShowingPortRemains()
    {
        await _viewModel.OpenAddNetworkPrinterAsync();
        _networkCreationProvider.ApplyHandler = (p, ct) => Task.FromResult(new NetworkPrinterCreationApplyResult
        {
            Success = false,
            QueueName = p.QueueName,
            PortName = p.PortName,
            VerificationStatus = RemediationVerificationStatus.Partial,
            Message = "TCP/IP port was created successfully, but printer queue creation failed: Access is denied. The TCP/IP port remains installed."
        });

        _viewModel.AddNetworkPrinterQueueName = "OfficePrinter";
        _viewModel.AddNetworkPrinterIPv4Address = "192.168.1.50";
        _viewModel.SelectedNetworkPrinterDriver = new InstalledDriverInfo { Name = "HP Driver" };

        await _viewModel.AnalyzeAddNetworkPrinterAsync();
        await _viewModel.ConfirmCreateNetworkPrinterAsync();

        Assert.True(_viewModel.IsAddNetworkPrinterModalVisible);
        Assert.True(_viewModel.IsAddNetworkPrinterConfirming);
        Assert.True(_viewModel.HasAddNetworkPrinterError);
        Assert.Contains("The TCP/IP port remains installed", _viewModel.AddNetworkPrinterErrorMessage);
        Assert.Null(_viewModel.NotificationMessage);
    }
}
