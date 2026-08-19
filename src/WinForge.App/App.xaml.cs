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

        var provider = new WindowsPrinterInventoryProvider();
        var inventoryService = new PrinterInventoryService(provider);
        var printersVm = new PrintersViewModel(inventoryService);
        var mainVm = new MainWindowViewModel(printersVm);

        var mainWindow = new MainWindow
        {
            DataContext = mainVm
        };

        mainWindow.Show();
    }
}
