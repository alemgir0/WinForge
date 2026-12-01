using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Modules.Printers;
using WinForge.Modules.Apps;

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
        var appsVm = new AppsViewModel(new InstalledApplicationInventoryService(new FakeInstalledApplicationInventoryProvider()));
        return new MainWindowViewModel(printersVm, detailsService, diagnosticPrintService, jobInspectorService, a4Service, appsVm);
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
        Assert.IsType<ComingSoonViewModel>(mainVm.CurrentViewModel);
        Assert.Equal("Dashboard", ((ComingSoonViewModel)mainVm.CurrentViewModel).ModuleName);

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
}
