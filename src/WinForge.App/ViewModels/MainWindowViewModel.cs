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
        PrinterA4RemediationService a4RemediationService,
        AppsViewModel appsViewModel,
        NetworkViewModel networkViewModel,
        SystemViewModel systemViewModel,
        WindowsViewModel windowsViewModel,
        DashboardViewModel dashboardViewModel,
        LogsViewModel logsViewModel)
    {
        ArgumentNullException.ThrowIfNull(printersViewModel);
        ArgumentNullException.ThrowIfNull(printerDetailsService);
        ArgumentNullException.ThrowIfNull(diagnosticPrintService);
        ArgumentNullException.ThrowIfNull(jobInspectorService);
        ArgumentNullException.ThrowIfNull(a4RemediationService);
        ArgumentNullException.ThrowIfNull(appsViewModel);
        ArgumentNullException.ThrowIfNull(networkViewModel);
        ArgumentNullException.ThrowIfNull(systemViewModel);
        ArgumentNullException.ThrowIfNull(windowsViewModel);
        ArgumentNullException.ThrowIfNull(dashboardViewModel);
        ArgumentNullException.ThrowIfNull(logsViewModel);

        PrintersVm = printersViewModel;
        _printerDetailsService = printerDetailsService;
        _diagnosticPrintService = diagnosticPrintService;
        _jobInspectorService = jobInspectorService;
        _a4RemediationService = a4RemediationService;

        PrintersVm.RequestOpenDetails += OpenPrinterDetails;
        dashboardViewModel.SetNavigationHandler(title => NavigateToModule(title));

        var dashboardItem = new NavigationItemViewModel("Dashboard", dashboardViewModel);
        var appsItem = new NavigationItemViewModel("Apps", appsViewModel);
        var windowsItem = new NavigationItemViewModel("Windows", windowsViewModel);
        var printersItem = new NavigationItemViewModel("Printers", printersViewModel);
        var networkItem = new NavigationItemViewModel("Network", networkViewModel);
        var systemItem = new NavigationItemViewModel("System", systemViewModel);
        var logsItem = new NavigationItemViewModel("Logs", logsViewModel);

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

    public bool NavigateToModule(string moduleTitle)
    {
        if (string.IsNullOrWhiteSpace(moduleTitle))
            return false;

        NavigationItemViewModel? match = AllNavigationItems.FirstOrDefault(item =>
            string.Equals(item.Title, moduleTitle.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return false;

        SelectNavigationItem(match);
        return true;
    }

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
