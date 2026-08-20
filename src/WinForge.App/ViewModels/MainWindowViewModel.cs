using System.Windows.Input;
using WinForge.App.Presentation;
using WinForge.Modules.Printers;

namespace WinForge.App.ViewModels;

/// <summary>
/// Root ViewModel for the WinForge application shell.
/// </summary>
public sealed class MainWindowViewModel : ObservableObject
{
    private readonly PrinterDetailsService _printerDetailsService;
    private readonly DiagnosticPrintService _diagnosticPrintService;
    private readonly PrinterJobInspectorService _jobInspectorService;
    private readonly PrinterA4RemediationService _a4RemediationService;
    private object _currentViewModel;
    private NavigationItemViewModel _selectedNavigationItem;

    public MainWindowViewModel(
        PrintersViewModel printersViewModel,
        PrinterDetailsService printerDetailsService,
        DiagnosticPrintService diagnosticPrintService,
        PrinterJobInspectorService jobInspectorService,
        PrinterA4RemediationService a4RemediationService)
    {
        ArgumentNullException.ThrowIfNull(printersViewModel);
        ArgumentNullException.ThrowIfNull(printerDetailsService);
        ArgumentNullException.ThrowIfNull(diagnosticPrintService);
        ArgumentNullException.ThrowIfNull(jobInspectorService);
        ArgumentNullException.ThrowIfNull(a4RemediationService);

        PrintersVm = printersViewModel;
        _printerDetailsService = printerDetailsService;
        _diagnosticPrintService = diagnosticPrintService;
        _jobInspectorService = jobInspectorService;
        _a4RemediationService = a4RemediationService;

        PrintersVm.RequestOpenDetails += OpenPrinterDetails;

        var dashboardItem = new NavigationItemViewModel("Dashboard", new ComingSoonViewModel("Dashboard", "System health overview, recent actions, and quick IT diagnostics."));
        var appsItem = new NavigationItemViewModel("Apps", new ComingSoonViewModel("Apps", "Installed software inventory, application management, and deployment tools."));
        var windowsItem = new NavigationItemViewModel("Windows", new ComingSoonViewModel("Windows", "Windows features, registry management, service controls, and system policies."));
        var printersItem = new NavigationItemViewModel("Printers", printersViewModel);
        var networkItem = new NavigationItemViewModel("Network", new ComingSoonViewModel("Network", "Network adapters, IP configuration, DNS diagnostics, and connectivity testing."));
        var systemItem = new NavigationItemViewModel("System", new ComingSoonViewModel("System", "Hardware inventory, OS telemetry, environment variables, and system maintenance."));
        var logsItem = new NavigationItemViewModel("Logs", new ComingSoonViewModel("Logs", "Operation audit logs, execution traces, and rollback history."));

        TopNavigationItems = [dashboardItem, appsItem, windowsItem, printersItem, networkItem, systemItem];
        BottomNavigationItems = [logsItem];

        AllNavigationItems = [.. TopNavigationItems, .. BottomNavigationItems];

        // Printers is selected initially
        _selectedNavigationItem = printersItem;
        _selectedNavigationItem.IsSelected = true;
        _currentViewModel = printersViewModel;

        NavigateCommand = new RelayCommand(item =>
        {
            if (item is NavigationItemViewModel navItem)
            {
                SelectNavigationItem(navItem);
            }
        });
    }

    public PrintersViewModel PrintersVm { get; }

    public IReadOnlyList<NavigationItemViewModel> TopNavigationItems { get; }
    public IReadOnlyList<NavigationItemViewModel> BottomNavigationItems { get; }
    public IReadOnlyList<NavigationItemViewModel> AllNavigationItems { get; }

    public NavigationItemViewModel SelectedNavigationItem
    {
        get => _selectedNavigationItem;
        set
        {
            if (value != null && _selectedNavigationItem != value)
            {
                SelectNavigationItem(value);
            }
        }
    }

    public object CurrentViewModel
    {
        get => _currentViewModel;
        private set => SetField(ref _currentViewModel, value);
    }

    public ICommand NavigateCommand { get; }

    public string AppVersion => "v2.0.0-dev";

    public void SelectNavigationItem(NavigationItemViewModel navItem)
    {
        ArgumentNullException.ThrowIfNull(navItem);

        foreach (var item in AllNavigationItems)
        {
            item.IsSelected = ReferenceEquals(item, navItem);
        }

        _selectedNavigationItem = navItem;
        OnPropertyChanged(nameof(SelectedNavigationItem));
        CurrentViewModel = navItem.TargetViewModel;
    }

    public void OpenPrinterDetails(string printerName)
    {
        var detailsVm = new PrinterDetailsViewModel(
            _printerDetailsService,
            _diagnosticPrintService,
            _jobInspectorService,
            _a4RemediationService,
            printerName,
            onBack: () => CurrentViewModel = PrintersVm);

        CurrentViewModel = detailsVm;
    }
}
