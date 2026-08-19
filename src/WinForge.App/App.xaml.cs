using System.Windows;
using WinForge.App.ViewModels;
using WinForge.Modules.Printers;
using WinForge.Platform.Windows.Printing;

namespace WinForge.App;

/// <summary>
/// Application composition root and entry point.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var configurationProvider = new WindowsPrinterConfigurationProvider();

        var inventoryService = new PrinterInventoryService(inventoryProvider);
        var detailsService = new PrinterDetailsService(inventoryProvider, configurationProvider);

        var printersVm = new PrintersViewModel(inventoryService);
        var mainVm = new MainWindowViewModel(printersVm, detailsService);

        var mainWindow = new MainWindow
        {
            DataContext = mainVm
        };

        mainWindow.Show();
    }
}
