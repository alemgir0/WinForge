using System.IO;
using System.Windows;
using WinForge.App.ViewModels;
using WinForge.Core.Logs;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;
using WinForge.Modules.Logs;
using WinForge.Platform.Windows.Logs;
using WinForge.Modules.Network;
using WinForge.Platform.Windows.Network;
using WinForge.Modules.Printers;
using WinForge.Platform.Windows.Printing;
using WinForge.Modules.SystemHealth;
using WinForge.Platform.Windows.SystemHealth;
using WinForge.Modules.Windows;
using WinForge.Platform.Windows.WindowsConfig;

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

        var trustedSignerPolicyProvider = new WindowsTrustedSignerPolicyProvider();
        var offlinePackageVerificationService = new OfflinePackageVerificationService(
            trustedSignerPolicyProvider,
            new WindowsPackageSigner(),
            new WindowsAuthenticodeInspector(),
            verifiedFileSystem: new WindowsVerifiedPackageFileSystem());
        var offlineDeploymentPlanningService = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(offlinePackageVerificationService, trustedSignerPolicyProvider),
            new ApprovedInstallerRecipeRegistry());

        var operationAuditLog = new InMemoryOperationAuditLog();
        operationAuditLog.Record(LogSeverity.Information, "Lifecycle", "WinForge.App", "WinForge v2 application session started.");

        var installedAppService = new InstalledApplicationInventoryService(new WindowsInstalledApplicationInventoryProvider());
        var networkInventoryService = new NetworkInventoryService(new WindowsNetworkInventoryProvider());
        var systemInventoryService = new SystemInventoryService(new WindowsSystemInventoryProvider());
        var windowsTweakService = new WindowsTweakService(new WindowsTweakProvider());
        var logsQueryService = CreateLogsQueryService(operationAuditLog, AppContext.BaseDirectory);
        var logsExportService = new LogsExportService(new WindowsLogsExportWriter(), operationAuditLog);

        var printersVm = new PrintersViewModel(inventoryService, defaultPrinterService, removalService, creationService, portCreationService, networkCreationService, portRemovalService);
        var appsVm = new AppsViewModel(
            installedAppService,
            new PackageCatalogService(new WindowsWinGetCatalogProvider()),
            new OfflineInventoryService(new WindowsOfflineInventoryStore()),
            offlinePackageBuilderService: new OfflinePackageBuilderService(
                new WindowsWinGetPackageCatalogResolver(),
                new WindowsWinGetPackageDownloadClient(),
                new WindowsOfflinePackageFileSystem()),
            offlinePackageVerificationService: offlinePackageVerificationService,
            offlineDeploymentPlanningService: offlineDeploymentPlanningService);
        var networkVm = new NetworkViewModel(
            networkInventoryService,
            new NetworkDiagnosticsService(new WindowsNetworkDiagnosticsProvider()),
            new NetworkDnsRemediationService(new WindowsNetworkDnsRemediationProvider()));
        var systemVm = new SystemViewModel(
            systemInventoryService,
            new SystemMaintenanceService(new WindowsSystemMaintenanceProvider()));
        var windowsVm = new WindowsViewModel(windowsTweakService);
        var logsVm = new LogsViewModel(logsQueryService, logsExportService);
        var dashboardVm = new DashboardViewModel(
            inventoryService,
            installedAppService,
            networkInventoryService,
            systemInventoryService,
            windowsTweakService,
            logsQueryService);

        var mainVm = new MainWindowViewModel(
            printersVm,
            detailsService,
            diagnosticPrintService,
            jobInspectorService,
            a4RemediationService,
            appsVm,
            networkVm,
            systemVm,
            windowsVm,
            dashboardVm,
            logsVm);

        var mainWindow = new MainWindow
        {
            DataContext = mainVm
        };

        mainWindow.Show();
    }

    internal static LogsQueryService CreateLogsQueryService(IOperationAuditLog auditLog, string appBaseDirectory)
    {
        var baseDirectory = new DirectoryInfo(appBaseDirectory);
        string legacyRoot = baseDirectory.FullName;

        // Checkout builds live below src/WinForge.App/bin, including RID-specific output.
        // A portable installation uses the logs directory next to the application.
        if (!File.Exists(Path.Combine(legacyRoot, "WinForge.ps1")))
        {
            for (DirectoryInfo? candidate = baseDirectory; candidate is not null; candidate = candidate.Parent)
            {
                if (candidate.Name.Equals("publish", StringComparison.OrdinalIgnoreCase))
                    break;

                if (candidate.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                    candidate.Parent is { } project && project.Name.Equals("WinForge.App", StringComparison.OrdinalIgnoreCase) &&
                    project.Parent is { } source && source.Name.Equals("src", StringComparison.OrdinalIgnoreCase) &&
                    source.Parent is { } checkout &&
                    File.Exists(Path.Combine(checkout.FullName, "WinForge.slnx")) &&
                    File.Exists(Path.Combine(checkout.FullName, "WinForge.ps1")))
                {
                    legacyRoot = checkout.FullName;
                    break;
                }
            }
        }

        return new LogsQueryService(new WindowsLogsProvider(auditLog, Path.Combine(legacyRoot, "logs")));
    }
}
