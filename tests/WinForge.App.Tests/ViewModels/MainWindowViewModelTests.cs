using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Modules.Printers;

namespace WinForge.App.Tests.ViewModels;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public void InitialState_SelectsPrintersByDefault()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var printersVm = new PrintersViewModel(service);
        var mainVm = new MainWindowViewModel(printersVm);

        Assert.NotNull(mainVm.SelectedNavigationItem);
        Assert.Equal("Printers", mainVm.SelectedNavigationItem.Title);
        Assert.True(mainVm.SelectedNavigationItem.IsSelected);
        Assert.Same(printersVm, mainVm.CurrentViewModel);
        Assert.Equal("v2.0.0-dev", mainVm.AppVersion);
    }

    [Fact]
    public void TopNavigationItems_ContainsExpectedModules()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var printersVm = new PrintersViewModel(service);
        var mainVm = new MainWindowViewModel(printersVm);

        var titles = mainVm.TopNavigationItems.Select(x => x.Title).ToList();
        Assert.Equal(["Dashboard", "Apps", "Windows", "Printers", "Network", "System"], titles);
    }

    [Fact]
    public void BottomNavigationItems_ContainsLogs()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var printersVm = new PrintersViewModel(service);
        var mainVm = new MainWindowViewModel(printersVm);

        var titles = mainVm.BottomNavigationItems.Select(x => x.Title).ToList();
        Assert.Equal(["Logs"], titles);
    }

    [Fact]
    public void SelectNavigationItem_SwitchesCurrentViewModel_AndUpdatesIsSelected()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var printersVm = new PrintersViewModel(service);
        var mainVm = new MainWindowViewModel(printersVm);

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
        Assert.Same(printersVm, mainVm.CurrentViewModel);
    }
}
