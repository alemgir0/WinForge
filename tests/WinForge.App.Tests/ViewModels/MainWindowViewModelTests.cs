using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Logs;
using WinForge.Core.Network;
using WinForge.Core.Remediation;
using WinForge.Core.SystemHealth;
using WinForge.Core.WindowsConfig;
using WinForge.Modules.Apps;
using WinForge.Modules.Logs;
using WinForge.Modules.Network;
using WinForge.Modules.Printers;
using WinForge.Modules.SystemHealth;
using WinForge.Modules.Windows;

namespace WinForge.App.Tests.ViewModels;

public sealed class MainWindowViewModelTests
{
    private static MainWindowViewModel CreateViewModel()
    {
        var inventoryProvider = new FakePrinterInventoryProvider([]);
        var configProvider = new FakePrinterConfigurationProvider();
        var printProvider = new FakePrinterDiagnosticPrintProvider();
        var jobMonitor = new FakePrinterJobMonitor();
        var a4Provider = new FakePrinterA4RemediationProvider();

        var inventoryService = new PrinterInventoryService(inventoryProvider);
        var detailsService = new PrinterDetailsService(inventoryProvider, configProvider);
        var diagnosticPrintService = new DiagnosticPrintService(printProvider);
        var jobInspectorService = new PrinterJobInspectorService(jobMonitor);
        var a4Service = new PrinterA4RemediationService(a4Provider);
        var printersVm = new PrintersViewModel(inventoryService);
        var appInventoryService = new InstalledApplicationInventoryService(new FakeInstalledApplicationInventoryProvider());
        var networkInventoryService = new NetworkInventoryService(new FakeNetworkInventoryProvider());
        var systemInventoryService = new SystemInventoryService(new FakeSystemInventoryProvider());
        var windowsTweakService = new WindowsTweakService(new FakeWindowsTweakProvider());
        var logsQueryService = new LogsQueryService(new FakeLogsProvider());
        var logsExportService = new LogsExportService(new FakeLogsExportWriter());

        var appsVm = new AppsViewModel(appInventoryService);
        var networkVm = new NetworkViewModel(
            networkInventoryService,
            new NetworkDiagnosticsService(new FakeNetworkDiagnosticsProvider()),
            new NetworkDnsRemediationService(new FakeNetworkDnsProvider()));
        var systemVm = new SystemViewModel(
            systemInventoryService,
            new SystemMaintenanceService(new FakeSystemMaintenanceProvider()));
        var windowsVm = new WindowsViewModel(windowsTweakService);
        var logsVm = new LogsViewModel(logsQueryService, logsExportService);
        var dashboardVm = new DashboardViewModel(
            inventoryService,
            appInventoryService,
            networkInventoryService,
            systemInventoryService,
            windowsTweakService,
            logsQueryService);

        return new MainWindowViewModel(
            printersVm,
            detailsService,
            diagnosticPrintService,
            jobInspectorService,
            a4Service,
            appsVm,
            networkVm,
            systemVm,
            windowsVm,
            dashboardVm,
            logsVm);
    }

    [Fact]
    public void AppsNavigation_UsesInstalledInventoryViewModel()
    {
        var vm = CreateViewModel();
        vm.SelectNavigationItem(vm.TopNavigationItems.Single(item => item.Title == "Apps"));
        Assert.IsType<AppsViewModel>(vm.CurrentViewModel);
        Assert.True(vm.SelectedNavigationItem.IsSelected);
    }

    [Fact]
    public void NetworkSystemAndWindowsNavigation_UseRealViewModels()
    {
        var vm = CreateViewModel();

        var networkNav = vm.TopNavigationItems.Single(item => item.Title == "Network");
        vm.NavigateCommand.Execute(networkNav);
        Assert.IsType<NetworkViewModel>(vm.CurrentViewModel);
        Assert.Same(networkNav, vm.SelectedNavigationItem);
        Assert.Equal("Network", vm.SelectedNavigationItem.Title);
        Assert.True(networkNav.IsSelected);

        var systemNav = vm.TopNavigationItems.Single(item => item.Title == "System");
        vm.NavigateCommand.Execute(systemNav);
        Assert.IsType<SystemViewModel>(vm.CurrentViewModel);
        Assert.Same(systemNav, vm.SelectedNavigationItem);
        Assert.Equal("System", vm.SelectedNavigationItem.Title);
        Assert.True(systemNav.IsSelected);
        Assert.False(networkNav.IsSelected);

        var windowsNav = vm.TopNavigationItems.Single(item => item.Title == "Windows");
        vm.NavigateCommand.Execute(windowsNav);
        Assert.IsType<WindowsViewModel>(vm.CurrentViewModel);
        Assert.Same(windowsNav, vm.SelectedNavigationItem);
        Assert.Equal("Windows", vm.SelectedNavigationItem.Title);
        Assert.True(windowsNav.IsSelected);
        Assert.False(systemNav.IsSelected);
    }

    [Fact]
    public void InitialState_SelectsPrintersByDefault()
    {
        var mainVm = CreateViewModel();

        Assert.NotNull(mainVm.SelectedNavigationItem);
        Assert.Equal("Printers", mainVm.SelectedNavigationItem.Title);
        Assert.True(mainVm.SelectedNavigationItem.IsSelected);
        Assert.Same(mainVm.PrintersVm, mainVm.CurrentViewModel);
        Assert.Equal("v2.0.0-dev", mainVm.AppVersion);
    }

    [Fact]
    public void TopNavigationItems_ContainsExpectedModules()
    {
        var mainVm = CreateViewModel();

        var titles = mainVm.TopNavigationItems.Select(x => x.Title).ToList();
        Assert.Equal(["Dashboard", "Apps", "Windows", "Printers", "Network", "System"], titles);
    }

    [Fact]
    public void BottomNavigationItems_ContainsLogs()
    {
        var mainVm = CreateViewModel();

        var titles = mainVm.BottomNavigationItems.Select(x => x.Title).ToList();
        Assert.Equal(["Logs"], titles);
    }

    [Fact]
    public void SelectNavigationItem_SwitchesCurrentViewModel_AndUpdatesIsSelected()
    {
        var mainVm = CreateViewModel();

        var dashboardItem = mainVm.TopNavigationItems.First(x => x.Title == "Dashboard");
        var printersItem = mainVm.TopNavigationItems.First(x => x.Title == "Printers");

        mainVm.SelectNavigationItem(dashboardItem);

        Assert.Equal("Dashboard", mainVm.SelectedNavigationItem.Title);
        Assert.True(dashboardItem.IsSelected);
        Assert.False(printersItem.IsSelected);
        Assert.IsType<DashboardViewModel>(mainVm.CurrentViewModel);

        // Switch to Logs via NavigateToModule
        Assert.True(mainVm.NavigateToModule("Logs"));
        Assert.Equal("Logs", mainVm.SelectedNavigationItem.Title);
        Assert.IsType<LogsViewModel>(mainVm.CurrentViewModel);

        // Switch back to Printers
        mainVm.SelectNavigationItem(printersItem);
        Assert.Equal("Printers", mainVm.SelectedNavigationItem.Title);
        Assert.True(printersItem.IsSelected);
        Assert.False(dashboardItem.IsSelected);
        Assert.Same(mainVm.PrintersVm, mainVm.CurrentViewModel);
    }

    [Fact]
    public void OpenPrinterDetails_NavigatesToPrinterDetailsViewModel()
    {
        var mainVm = CreateViewModel();

        mainVm.OpenPrinterDetails("MF750C II Series");

        Assert.IsType<PrinterDetailsViewModel>(mainVm.CurrentViewModel);
        var detailsVm = (PrinterDetailsViewModel)mainVm.CurrentViewModel;
        Assert.Equal("MF750C II Series", detailsVm.PrinterName);

        // Verify back button switches back to PrintersViewModel
        detailsVm.BackCommand.Execute(null);
        Assert.Same(mainVm.PrintersVm, mainVm.CurrentViewModel);
    }

    [Fact]
    public void AllNavigationItems_ExposeUniqueStableNavAutomationIds()
    {
        var mainVm = CreateViewModel();
        var ids = mainVm.AllNavigationItems.Select(x => x.AutomationId).ToList();

        Assert.All(ids, id =>
        {
            Assert.False(string.IsNullOrWhiteSpace(id));
            Assert.StartsWith("Nav_", id);
        });
        Assert.Equal(mainVm.AllNavigationItems.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    private sealed class FakeNetworkInventoryProvider : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NetworkInventoryResult([], false, [], DateTimeOffset.UtcNow));
    }

    private sealed class FakeNetworkDiagnosticsProvider : INetworkDiagnosticsProvider
    {
        public Task<NetworkDiagnosticReport> RunDiagnosticsAsync(NetworkDiagnosticRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeNetworkDnsProvider : INetworkDnsRemediationProvider
    {
        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSystemInventoryProvider : ISystemInventoryProvider
    {
        public Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSystemMaintenanceProvider : ISystemMaintenanceProvider
    {
        public Task<TempCleanupPlan> PlanTempCleanupAsync(TempCleanupPlanRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<TempCleanupResult> ExecuteTempCleanupAsync(TempCleanupPlan plan, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind kind, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeWindowsTweakProvider : IWindowsTweakProvider
    {
        public Task<WindowsTweakDetectionResult> DetectAsync(IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeLogsProvider : ILogsProvider
    {
        public IReadOnlyList<LogSourceDescriptor> GetAvailableSources() => [];

        public Task<LogQueryResult> QueryAsync(LogQueryRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LogQueryResult([], [], false, 0, false, DateTimeOffset.UtcNow, []));
    }

    private sealed class FakeLogsExportWriter : ILogsExportWriter
    {
        public Task<LogExportResult> ExportAsync(LogExportRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
