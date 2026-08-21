using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers;
using Xunit;

namespace WinForge.App.Tests.ViewModels;

public sealed class TcpIpPrinterPortRemovalViewModelTests
{
    private readonly FakePrinterInventoryProvider _fakeInventoryProvider;
    private readonly FakeTcpIpPrinterPortRemovalProvider _fakeRemovalProvider;
    private readonly PrinterInventoryService _inventoryService;
    private readonly TcpIpPrinterPortRemovalService _removalService;
    private readonly PrintersViewModel _viewModel;

    public TcpIpPrinterPortRemovalViewModelTests()
    {
        _fakeInventoryProvider = new FakePrinterInventoryProvider(Array.Empty<PrinterQueueInfo>());
        _fakeRemovalProvider = new FakeTcpIpPrinterPortRemovalProvider();
        _inventoryService = new PrinterInventoryService(_fakeInventoryProvider);
        _removalService = new TcpIpPrinterPortRemovalService(_fakeRemovalProvider);

        _viewModel = new PrintersViewModel(
            _inventoryService,
            portRemovalService: _removalService);
    }

    [Fact]
    public async Task OpenRemovePortCommand_OpensModalAndLoadsStandardPorts()
    {
        _viewModel.OpenRemovePortCommand.Execute(null);

        // Wait a tick for async execution
        await Task.Delay(50);

        Assert.True(_viewModel.IsRemovePortModalVisible);
        Assert.False(_viewModel.IsRemovePortConfirming);
        Assert.Null(_viewModel.PendingPortRemovalPlan);
        Assert.Null(_viewModel.RemovePortErrorMessage);
        Assert.Equal(2, _viewModel.AvailableStandardTcpIpPorts.Count);
        Assert.NotNull(_viewModel.SelectedRemovePort);
        Assert.Equal("IP_192.168.1.50", _viewModel.SelectedRemovePort.Name);
    }

    [Fact]
    public async Task AnalyzeRemovePortCommand_WhenValid_TransitionsToConfirmation()
    {
        await _viewModel.OpenRemovePortAsync();

        Assert.True(_viewModel.CanAnalyzeRemovePort);

        await _viewModel.AnalyzeRemovePortAsync();

        Assert.True(_viewModel.IsRemovePortConfirming);
        Assert.NotNull(_viewModel.PendingPortRemovalPlan);
        Assert.Equal("IP_192.168.1.50", _viewModel.PendingPortRemovalPlan.PortName);
        Assert.True(_viewModel.PendingPortRemovalPlan.CanApply);
    }

    [Fact]
    public async Task AnalyzeRemovePortCommand_WhenPortInUse_TransitionsToConfirmationWithBlockedPlan()
    {
        _fakeRemovalProvider.PlanHandler = (req, ct) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            MonitorName = "Standard TCP/IP Port",
            IsInUse = true,
            UsingQueues = ["Accounting Printer"],
            CanApply = false,
            Assessment = "Cannot remove port because it is in use by 1 queue."
        });

        await _viewModel.OpenRemovePortAsync();
        await _viewModel.AnalyzeRemovePortAsync();

        Assert.True(_viewModel.IsRemovePortConfirming);
        Assert.NotNull(_viewModel.PendingPortRemovalPlan);
        Assert.False(_viewModel.PendingPortRemovalPlan.CanApply);
        Assert.True(_viewModel.PendingPortRemovalPlan.IsInUse);
        Assert.Contains("Accounting Printer", _viewModel.PendingPortRemovalPlan.UsingQueues);
    }

    [Fact]
    public async Task BackToRemovePortInputsCommand_ReturnsToPortSelection()
    {
        await _viewModel.OpenRemovePortAsync();
        await _viewModel.AnalyzeRemovePortAsync();

        Assert.True(_viewModel.IsRemovePortConfirming);

        _viewModel.BackToRemovePortInputsCommand.Execute(null);

        Assert.False(_viewModel.IsRemovePortConfirming);
        Assert.Null(_viewModel.RemovePortErrorMessage);
    }

    [Fact]
    public async Task ConfirmRemovePortCommand_WhenSuccessful_ClosesModalAndShowsNotification()
    {
        await _viewModel.OpenRemovePortAsync();
        await _viewModel.AnalyzeRemovePortAsync();

        _fakeRemovalProvider.ApplyHandler = (p, ct) => Task.FromResult(new TcpIpPrinterPortRemovalApplyResult
        {
            Success = true,
            PortName = p.PortName,
            DeleteReportedSuccess = true,
            DeleteVerified = true,
            VerificationStatus = RemediationVerificationStatus.Succeeded
        });

        await _viewModel.ConfirmRemovePortAsync();

        Assert.False(_viewModel.IsRemovePortModalVisible);
        Assert.False(_viewModel.IsRemovePortConfirming);
        Assert.Null(_viewModel.PendingPortRemovalPlan);
        Assert.Contains("successfully removed", _viewModel.NotificationMessage);
    }

    [Fact]
    public async Task ConfirmRemovePortCommand_WhenFailed_DisplaysErrorAndKeepsModalOpen()
    {
        await _viewModel.OpenRemovePortAsync();
        await _viewModel.AnalyzeRemovePortAsync();

        _fakeRemovalProvider.ApplyHandler = (p, ct) => Task.FromResult(new TcpIpPrinterPortRemovalApplyResult
        {
            Success = false,
            PortName = p.PortName,
            DeleteReportedSuccess = false,
            DeleteVerified = false,
            VerificationStatus = RemediationVerificationStatus.Failed,
            Message = "Access is denied (Win32 error 5)."
        });

        await _viewModel.ConfirmRemovePortAsync();

        Assert.True(_viewModel.IsRemovePortModalVisible);
        Assert.True(_viewModel.IsRemovePortConfirming);
        Assert.Equal("Access is denied (Win32 error 5).", _viewModel.RemovePortErrorMessage);
        Assert.True(_viewModel.HasRemovePortError);
    }

    [Fact]
    public async Task ConfirmRemovePortCommand_WhenBlockedPlan_DoesNotInvokeApply()
    {
        bool applyCalled = false;
        _fakeRemovalProvider.PlanHandler = (req, ct) => Task.FromResult(new TcpIpPrinterPortRemovalPlan
        {
            PortName = req.PortName,
            PortExists = true,
            IsStandardTcpIpPort = true,
            IsInUse = true,
            UsingQueues = ["Office Printer"],
            CanApply = false
        });

        _fakeRemovalProvider.ApplyHandler = (p, ct) =>
        {
            applyCalled = true;
            return Task.FromResult(new TcpIpPrinterPortRemovalApplyResult
            {
                Success = true,
                PortName = p.PortName
            });
        };

        await _viewModel.OpenRemovePortAsync();
        await _viewModel.AnalyzeRemovePortAsync();
        await _viewModel.ConfirmRemovePortAsync();

        Assert.False(applyCalled);
    }

    [Fact]
    public async Task CancelRemovePortCommand_ResetsAllModalState()
    {
        await _viewModel.OpenRemovePortAsync();
        await _viewModel.AnalyzeRemovePortAsync();

        _viewModel.CancelRemovePortCommand.Execute(null);

        Assert.False(_viewModel.IsRemovePortModalVisible);
        Assert.False(_viewModel.IsRemovePortConfirming);
        Assert.Null(_viewModel.PendingPortRemovalPlan);
        Assert.Null(_viewModel.RemovePortErrorMessage);
        Assert.Null(_viewModel.SelectedRemovePort);
    }
}
