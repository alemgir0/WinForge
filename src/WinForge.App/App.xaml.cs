using System.Windows;
using WinForge.App.ViewModels;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;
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
        var diagnosticPrintProvider = new WindowsPrinterDiagnosticPrintProvider();
        var jobMonitor = new WindowsPrinterJobMonitor();
        var a4RemediationProvider = new WindowsPrinterA4RemediationProvider();
        var defaultPrinterProvider = new WindowsDefaultPrinterRemediationProvider();
        var removalProvider = new WindowsPrinterRemovalProvider();
        var creationProvider = new WindowsPrinterQueueCreationProvider();
        var portCreationProvider = new WindowsTcpIpPrinterPortCreationProvider();
        var networkCreationProvider = new WindowsNetworkPrinterCreationProvider();
        var portRemovalProvider = new WindowsTcpIpPrinterPortRemovalProvider();

        var inventoryService = new PrinterInventoryService(inventoryProvider);
        var detailsService = new PrinterDetailsService(inventoryProvider, configurationProvider);
        var diagnosticPrintService = new DiagnosticPrintService(diagnosticPrintProvider);
        var jobInspectorService = new PrinterJobInspectorService(jobMonitor);
        var a4RemediationService = new PrinterA4RemediationService(a4RemediationProvider);
        var defaultPrinterService = new DefaultPrinterRemediationService(defaultPrinterProvider);
        var removalService = new PrinterRemovalService(removalProvider);
        var creationService = new PrinterQueueCreationService(creationProvider);
        var portCreationService = new TcpIpPrinterPortCreationService(portCreationProvider);
        var networkCreationService = new NetworkPrinterCreationService(networkCreationProvider);
        var portRemovalService = new TcpIpPrinterPortRemovalService(portRemovalProvider);

        var printersVm = new PrintersViewModel(inventoryService, defaultPrinterService, removalService, creationService, portCreationService, networkCreationService, portRemovalService);
        var appsVm = new AppsViewModel(
            new InstalledApplicationInventoryService(new WindowsInstalledApplicationInventoryProvider()),
            new PackageCatalogService(new WindowsWinGetCatalogProvider()),
            new OfflineInventoryService(new WindowsOfflineInventoryStore()),
            offlinePackageBuilderService: new OfflinePackageBuilderService(
                new WindowsWinGetPackageCatalogResolver(),
                new WindowsWinGetPackageDownloadClient(),
                new WindowsOfflinePackageFileSystem()),
            offlinePackageVerificationService: new OfflinePackageVerificationService(
                new WindowsTrustedSignerPolicyProvider(),
                new WindowsPackageSigner(),
                new WindowsAuthenticodeInspector()));
        var mainVm = new MainWindowViewModel(printersVm, detailsService, diagnosticPrintService, jobInspectorService, a4RemediationService, appsVm);

        var mainWindow = new MainWindow
        {
            DataContext = mainVm
        };

        mainWindow.Show();
    }
}
