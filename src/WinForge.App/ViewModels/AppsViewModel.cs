using System.IO;
using Microsoft.Win32;
using WinForge.App.Presentation;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.App.ViewModels;

public sealed record ApplicationScopeOption(string Label, InstallationScope? Scope);

public sealed class AppsViewModel : ObservableObject
{
    private readonly InstalledApplicationInventoryService _service;
    private readonly OfflineInventoryService _offlineInventoryService;
    private readonly Func<string?> _selectExportPath;
    private readonly Func<string?> _selectImportPath;
    private ApplicationInventoryResult? _inventory;
    private CancellationTokenSource? _refreshCancellation;
    private CancellationTokenSource? _exportCancellation;
    private CancellationTokenSource? _importCancellation;
    private IReadOnlyList<InstalledApplication> _applications = [];
    private InstalledApplication? _selectedApplication;
    private bool _isLoading;
    private bool _isExporting;
    private bool _isImporting;
    private bool _isViewingImportedInventory;
    private bool _isViewingPackageBuilder;
    private string _searchText = "";
    private ApplicationScopeOption _selectedScope;
    private ApplicationSort _selectedSort;
    private bool _sortDescending;
    private string? _notificationMessage;
    private string? _exportStatusMessage;
    private string? _exportErrorMessage;
    private string? _importStatusMessage;
    private string? _importErrorMessage;
    private OfflineInventoryDocument? _importedDocument;
    private string? _importedSourcePath;
    private IReadOnlyList<OfflineInventoryApplication> _importedApplications = [];
    private OfflineInventoryApplication? _selectedImportedApplication;
    private string _importedSearchText = "";
    private ApplicationScopeOption _selectedImportedScope;
    private ApplicationSort _selectedImportedSort;
    private bool _importedSortDescending;

    public AppsViewModel(
        InstalledApplicationInventoryService service,
        PackageCatalogService? catalogService = null,
        OfflineInventoryService? offlineInventoryService = null,
        Func<string?>? selectExportPath = null,
        Func<string?>? selectImportPath = null,
        OfflinePackageBuilderService? offlinePackageBuilderService = null,
        Func<OfflinePackageOutputFormat, string?>? selectPackageDestinationPath = null,
        OfflinePackageVerificationService? offlinePackageVerificationService = null,
        Func<bool, string?>? selectVerificationPackagePath = null,
        OfflineDeploymentPlanningService? offlineDeploymentPlanningService = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _offlineInventoryService = offlineInventoryService ?? new OfflineInventoryService(new WindowsOfflineInventoryStore());
        _selectExportPath = selectExportPath ?? PromptExportFilePath;
        _selectImportPath = selectImportPath ?? PromptImportFilePath;
        _selectedScope = ScopeOptions[0];
        _selectedImportedScope = ScopeOptions[0];

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsLoading);
        CancelCommand = new RelayCommand(_ => CancelRefresh(), _ => IsLoading);
        ExportInventoryCommand = new AsyncRelayCommand(
            param => ExportInventoryCommandAsync(param as string),
            _ => CanExportInventory);
        CancelExportCommand = new RelayCommand(_ => CancelExport(), _ => IsExporting);
        ImportInventoryCommand = new AsyncRelayCommand(
            param => ImportInventoryCommandAsync(param as string),
            _ => !IsImporting && !IsExporting);
        CancelImportCommand = new RelayCommand(_ => CancelImport(), _ => IsImporting);
        ShowLocalInventoryCommand = new RelayCommand(
            _ =>
            {
                IsViewingPackageBuilder = false;
                IsViewingImportedInventory = false;
            },
            _ => IsViewingImportedInventory || IsViewingPackageBuilder);
        ShowImportedInventoryCommand = new RelayCommand(
            _ =>
            {
                if (HasImportedInventory)
                {
                    IsViewingPackageBuilder = false;
                    IsViewingImportedInventory = true;
                }
            },
            _ => HasImportedInventory && !IsViewingImportedInventory);
        CloseImportedInventoryCommand = new RelayCommand(
            _ => CloseImportedInventory(),
            _ => HasImportedInventory);
        Catalog = catalogService is null ? null : new WinGetCatalogViewModel(catalogService, () => IsLoading ? null : _inventory);
        var effectivePackageBuilderService = offlinePackageBuilderService ?? new OfflinePackageBuilderService(
            new WindowsWinGetPackageCatalogResolver(),
            new WindowsWinGetPackageDownloadClient(),
            new WindowsOfflinePackageFileSystem());
        PackageBuilder = new OfflinePackageBuilderViewModel(
            effectivePackageBuilderService,
            () => Catalog?.CurrentResult,
            selectPackageDestinationPath,
            offlinePackageVerificationService,
            selectVerificationPackagePath,
            offlineDeploymentPlanningService);

        ShowPackageBuilderCommand = new RelayCommand(
            _ =>
            {
                IsViewingImportedInventory = false;
                IsViewingPackageBuilder = true;
                PackageBuilder.SyncObservedCatalogCorrelation();
            },
            _ => !IsViewingPackageBuilder);
    }

    public IReadOnlyList<ApplicationScopeOption> ScopeOptions { get; } =
        [new("All scopes", null), new("Machine", InstallationScope.Machine), new("Current user", InstallationScope.CurrentUser)];
    public IReadOnlyList<ApplicationSort> SortOptions { get; } = Enum.GetValues<ApplicationSort>();
    public AsyncRelayCommand RefreshCommand { get; }
    public WinGetCatalogViewModel? Catalog { get; }
    public OfflinePackageBuilderViewModel PackageBuilder { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand ExportInventoryCommand { get; }
    public RelayCommand CancelExportCommand { get; }
    public AsyncRelayCommand ImportInventoryCommand { get; }
    public RelayCommand CancelImportCommand { get; }
    public RelayCommand ShowLocalInventoryCommand { get; }
    public RelayCommand ShowImportedInventoryCommand { get; }
    public RelayCommand CloseImportedInventoryCommand { get; }
    public RelayCommand ShowPackageBuilderCommand { get; }

    public IReadOnlyList<InstalledApplication> Applications { get => _applications; private set => SetField(ref _applications, value); }
    public InstalledApplication? SelectedApplication { get => _selectedApplication; set => SetField(ref _selectedApplication, value); }
    public bool IsLoading { get => _isLoading; private set => SetField(ref _isLoading, value); }
    public bool IsExporting { get => _isExporting; private set => SetField(ref _isExporting, value); }
    public bool IsImporting { get => _isImporting; private set => SetField(ref _isImporting, value); }
    public bool CanExportInventory => !IsLoading && !IsExporting && !IsImporting && HasCollected && !HasError;
    public bool HasCollected => _inventory is not null;
    public int TotalCount => _inventory?.Applications.Count ?? 0;
    public int MachineCount => _inventory?.Applications.Count(app => app.Scope == InstallationScope.Machine) ?? 0;
    public int CurrentUserCount => _inventory?.Applications.Count(app => app.Scope == InstallationScope.CurrentUser) ?? 0;
    public bool HasError => !IsLoading && TotalCount == 0 && _inventory?.IsPartial == true;
    public bool HasWarning => !IsLoading && TotalCount > 0 && _inventory?.IsPartial == true;
    public bool IsEmpty => !IsLoading && HasCollected && TotalCount == 0 && !HasError;
    public bool HasNoSearchResults => !IsLoading && TotalCount > 0 && Applications.Count == 0;
    public string ErrorMessage => "Installed application inventory could not be collected. Refresh to try again.";
    public string WarningMessage => $"Partial inventory: {_inventory?.Errors.Count ?? 0} registry read(s) failed. Counts include collected registrations only.";
    public string ErrorDetails => string.Join(Environment.NewLine, _inventory?.Errors.Select(error =>
        $"{error.Location}: {error.Message} ({error.ErrorCode?.ToString("X8") ?? "unavailable"})") ?? []);
    public string? NotificationMessage { get => _notificationMessage; private set => SetField(ref _notificationMessage, value); }
    public string CollectionSummary => _inventory is null ? "Inventory has not been collected." : $"Collected {_inventory.CollectedAt.ToLocalTime():g} · {Applications.Count} shown";

    public string ExportPrivacyNotice =>
        "Exports registration identity, display name, raw version, publisher, scope, registry view, and verified WinGet correlation (if already checked). " +
        "Excludes usernames, serial numbers, SIDs, MAC/IP addresses, profile paths, install directories, license keys, and uninstall commands. " +
        "Inventory files reveal installed software and versions.";

    public string? ExportStatusMessage { get => _exportStatusMessage; private set => SetField(ref _exportStatusMessage, value); }
    public string? ExportErrorMessage { get => _exportErrorMessage; private set => SetField(ref _exportErrorMessage, value); }
    public bool HasExportError => !string.IsNullOrWhiteSpace(ExportErrorMessage);
    public string? ImportStatusMessage { get => _importStatusMessage; private set => SetField(ref _importStatusMessage, value); }
    public string? ImportErrorMessage { get => _importErrorMessage; private set => SetField(ref _importErrorMessage, value); }
    public bool HasImportError => !string.IsNullOrWhiteSpace(ImportErrorMessage);

    public bool IsViewingImportedInventory
    {
        get => _isViewingImportedInventory;
        set
        {
            if (SetField(ref _isViewingImportedInventory, value))
            {
                if (value && _isViewingPackageBuilder)
                {
                    _isViewingPackageBuilder = false;
                    OnPropertyChanged(nameof(IsViewingPackageBuilder));
                }

                OnPropertyChanged(nameof(IsViewingLocalInventory));
                OnPropertyChanged(nameof(IsViewingInventory));
                OnPropertyChanged(nameof(CurrentInventoryModeTitle));
                OnPropertyChanged(nameof(ActiveModeSubtitle));
                ShowLocalInventoryCommand.RaiseCanExecuteChanged();
                ShowImportedInventoryCommand.RaiseCanExecuteChanged();
                ShowPackageBuilderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsViewingPackageBuilder
    {
        get => _isViewingPackageBuilder;
        set
        {
            if (SetField(ref _isViewingPackageBuilder, value))
            {
                if (value && _isViewingImportedInventory)
                {
                    _isViewingImportedInventory = false;
                    OnPropertyChanged(nameof(IsViewingImportedInventory));
                }

                OnPropertyChanged(nameof(IsViewingLocalInventory));
                OnPropertyChanged(nameof(IsViewingInventory));
                OnPropertyChanged(nameof(CurrentInventoryModeTitle));
                OnPropertyChanged(nameof(ActiveModeSubtitle));
                ShowLocalInventoryCommand.RaiseCanExecuteChanged();
                ShowImportedInventoryCommand.RaiseCanExecuteChanged();
                ShowPackageBuilderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsViewingLocalInventory => !IsViewingImportedInventory && !IsViewingPackageBuilder;
    public bool IsViewingInventory => !IsViewingPackageBuilder;
    public string CurrentInventoryModeTitle =>
        IsViewingPackageBuilder
            ? "OFFLINE PACKAGE BUILDER"
            : IsViewingImportedInventory
                ? "IMPORTED OFFLINE INVENTORY"
                : "LOCAL INVENTORY";

    public string ActiveModeSubtitle =>
        IsViewingPackageBuilder
            ? "Prepare verified offline installer packages, inspect detached signatures, and run non-executing dry-run preflight checks. Deployment execution remains disabled."
            : IsViewingImportedInventory
                ? "Isolated read-only view of an imported offline inventory JSON snapshot. Importing never mutates local software or queries online catalogs."
                : "Read-only uninstall registrations for this machine and the current user. This is not a complete WinGet, MSIX or UWP inventory.";

    public OfflineInventoryDocument? ImportedDocument { get => _importedDocument; private set => SetField(ref _importedDocument, value); }
    public bool HasImportedInventory => _importedDocument is not null;
    public string? ImportedSourcePath { get => _importedSourcePath; private set => SetField(ref _importedSourcePath, value); }
    public string ImportedSourceFileName => string.IsNullOrWhiteSpace(_importedSourcePath) ? "inventory.json" : Path.GetFileName(_importedSourcePath);
    public string ImportedExportedAtText => _importedDocument is null ? "" : $"{_importedDocument.ExportedAtUtc.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC";
    public string ImportedTargetText => _importedDocument is null ? "" : $"{_importedDocument.Target.OsFamily} {_importedDocument.Target.OsVersion} ({_importedDocument.Target.Architecture})";
    public int ImportedTotalCount => _importedDocument?.Applications.Count ?? 0;
    public int ImportedMachineCount => _importedDocument?.Applications.Count(app => app.Scope == InstallationScope.Machine) ?? 0;
    public int ImportedCurrentUserCount => _importedDocument?.Applications.Count(app => app.Scope == InstallationScope.CurrentUser) ?? 0;
    public int ImportedVerifiedCount => _importedDocument?.Applications.Count(app => app.IdentityStatus == PackageIdentityStatus.Verified) ?? 0;
    public IReadOnlyList<OfflineInventoryApplication> ImportedApplications { get => _importedApplications; private set => SetField(ref _importedApplications, value); }
    public OfflineInventoryApplication? SelectedImportedApplication { get => _selectedImportedApplication; set => SetField(ref _selectedImportedApplication, value); }
    public bool IsImportedEmpty => !IsImporting && HasImportedInventory && ImportedTotalCount == 0;
    public bool HasNoImportedSearchResults => !IsImporting && ImportedTotalCount > 0 && ImportedApplications.Count == 0;
    public string ImportedCollectionSummary => _importedDocument is null
        ? "No offline inventory imported."
        : $"Imported file: {ImportedSourceFileName} · Exported: {ImportedExportedAtText} · Target: {ImportedTargetText} · {ImportedApplications.Count} of {ImportedTotalCount} shown";

    public string SearchText
    {
        get => _searchText;
        set { if (SetField(ref _searchText, value)) ApplyQuery(); }
    }
    public ApplicationScopeOption SelectedScope
    {
        get => _selectedScope;
        set { if (value is not null && SetField(ref _selectedScope, value)) ApplyQuery(); }
    }
    public ApplicationSort SelectedSort
    {
        get => _selectedSort;
        set { if (SetField(ref _selectedSort, value)) ApplyQuery(); }
    }
    public bool SortDescending
    {
        get => _sortDescending;
        set { if (SetField(ref _sortDescending, value)) ApplyQuery(); }
    }

    public string ImportedSearchText
    {
        get => _importedSearchText;
        set { if (SetField(ref _importedSearchText, value)) ApplyImportedQuery(); }
    }
    public ApplicationScopeOption SelectedImportedScope
    {
        get => _selectedImportedScope;
        set { if (value is not null && SetField(ref _selectedImportedScope, value)) ApplyImportedQuery(); }
    }
    public ApplicationSort SelectedImportedSort
    {
        get => _selectedImportedSort;
        set { if (SetField(ref _selectedImportedSort, value)) ApplyImportedQuery(); }
    }
    public bool ImportedSortDescending
    {
        get => _importedSortDescending;
        set { if (SetField(ref _importedSortDescending, value)) ApplyImportedQuery(); }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCancellation = cancellation;
        IsLoading = true;
        Catalog?.Invalidate();
        NotificationMessage = null;
        NotifyState();
        try
        {
            var result = await _service.CollectAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _inventory = result;
            ApplyQuery();
        }
        catch (OperationCanceledException)
        {
            NotificationMessage = HasCollected ? "Refresh canceled. Previous inventory retained." : "Inventory collection canceled.";
        }
        finally
        {
            _refreshCancellation = null;
            IsLoading = false;
            NotifyState();
            Catalog?.NotifyCommands();
        }
    }

    public void CancelRefresh() => _refreshCancellation?.Cancel();

    public async Task<OfflineInventoryExportResult?> ExportInventoryAsync(
        string destinationPath,
        bool allowOverwrite = false,
        CancellationToken cancellationToken = default)
    {
        if (IsLoading || IsExporting || IsImporting || _inventory is null || HasError)
            return null;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _exportCancellation = cancellation;
        IsExporting = true;
        ExportErrorMessage = null;
        ExportStatusMessage = "Exporting offline inventory…";
        NotifyState();
        try
        {
            var result = await _offlineInventoryService.ExportAsync(
                _inventory,
                destinationPath,
                Catalog?.CurrentResult,
                allowOverwrite,
                cancellationToken: cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            if (result.IsSuccess && result.Document is not null)
            {
                string fileName = string.IsNullOrWhiteSpace(result.DestinationPath)
                    ? OfflineInventorySchema.DefaultFileName
                    : Path.GetFileName(result.DestinationPath);
                ExportStatusMessage = $"Exported {result.Document.Applications.Count} application(s) to '{fileName}' ({result.DestinationPath}).";
                ExportErrorMessage = null;
            }
            else
            {
                ExportStatusMessage = null;
                ExportErrorMessage = FormatDiagnostics("Inventory export failed", result.Diagnostics);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            ExportStatusMessage = "Inventory export canceled.";
            ExportErrorMessage = null;
            return null;
        }
        finally
        {
            _exportCancellation = null;
            IsExporting = false;
            NotifyState();
        }
    }

    public void CancelExport() => _exportCancellation?.Cancel();

    public async Task<OfflineInventoryImportResult?> ImportInventoryAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (IsImporting || IsExporting)
            return null;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _importCancellation = cancellation;
        IsImporting = true;
        ImportErrorMessage = null;
        ImportStatusMessage = "Importing and validating offline inventory…";
        NotifyState();
        try
        {
            var result = await _offlineInventoryService.ImportAsync(sourcePath, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            if (result.IsSuccess && result.Document is not null)
            {
                ImportedDocument = result.Document;
                ImportedSourcePath = result.SourcePath ?? sourcePath;
                ImportErrorMessage = null;
                ImportStatusMessage = $"Imported {result.Document.Applications.Count} application(s) from '{ImportedSourceFileName}' " +
                    $"(Target: {ImportedTargetText}, Exported: {ImportedExportedAtText}).";
                ApplyImportedQuery();
                IsViewingImportedInventory = true;
            }
            else
            {
                ImportStatusMessage = null;
                ImportErrorMessage = FormatDiagnostics("Offline inventory import rejected", result.Diagnostics);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            ImportStatusMessage = "Inventory import canceled.";
            ImportErrorMessage = null;
            return null;
        }
        finally
        {
            _importCancellation = null;
            IsImporting = false;
            NotifyState();
        }
    }

    public void CancelImport() => _importCancellation?.Cancel();

    public void CloseImportedInventory()
    {
        ImportedDocument = null;
        ImportedSourcePath = null;
        ImportedApplications = [];
        SelectedImportedApplication = null;
        ImportStatusMessage = null;
        ImportErrorMessage = null;
        IsViewingImportedInventory = false;
        NotifyState();
    }

    private async Task ExportInventoryCommandAsync(string? explicitPath)
    {
        string? path = !string.IsNullOrWhiteSpace(explicitPath) ? explicitPath : _selectExportPath();
        if (string.IsNullOrWhiteSpace(path))
            return;

        // When selected via SaveFileDialog (no explicit path passed), the user already confirmed any file overwrite.
        bool allowOverwrite = string.IsNullOrWhiteSpace(explicitPath);
        await ExportInventoryAsync(path, allowOverwrite);
    }

    private async Task ImportInventoryCommandAsync(string? explicitPath)
    {
        string? path = !string.IsNullOrWhiteSpace(explicitPath) ? explicitPath : _selectImportPath();
        if (string.IsNullOrWhiteSpace(path))
            return;

        await ImportInventoryAsync(path);
    }

    private void ApplyQuery()
    {
        var selectedIdentity = SelectedApplication?.Identity;
        Applications = InstalledApplicationInventoryService.Query(_inventory?.Applications ?? [], SearchText,
            SelectedScope.Scope, SelectedSort, SortDescending);
        SelectedApplication = Applications.FirstOrDefault(app => app.Identity == selectedIdentity);
        NotifyState();
    }

    private void ApplyImportedQuery()
    {
        var selectedIdentity = SelectedImportedApplication?.RegistrationIdentity;
        ImportedApplications = OfflineInventoryService.Query(
            _importedDocument?.Applications ?? [],
            ImportedSearchText,
            SelectedImportedScope.Scope,
            SelectedImportedSort,
            ImportedSortDescending);
        SelectedImportedApplication = ImportedApplications.FirstOrDefault(app => app.RegistrationIdentity == selectedIdentity);
        NotifyState();
    }

    private void NotifyState()
    {
        foreach (string property in new[]
        {
            nameof(HasCollected), nameof(TotalCount), nameof(MachineCount), nameof(CurrentUserCount),
            nameof(HasError), nameof(HasWarning), nameof(IsEmpty), nameof(HasNoSearchResults), nameof(WarningMessage),
            nameof(ErrorDetails), nameof(CollectionSummary), nameof(CanExportInventory),
            nameof(HasExportError), nameof(HasImportError), nameof(HasImportedInventory),
            nameof(ImportedSourceFileName), nameof(ImportedExportedAtText), nameof(ImportedTargetText),
            nameof(ImportedTotalCount), nameof(ImportedMachineCount), nameof(ImportedCurrentUserCount),
            nameof(ImportedVerifiedCount), nameof(IsImportedEmpty), nameof(HasNoImportedSearchResults),
            nameof(ImportedCollectionSummary)
        })
        {
            OnPropertyChanged(property);
        }

        RefreshCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        ExportInventoryCommand.RaiseCanExecuteChanged();
        CancelExportCommand.RaiseCanExecuteChanged();
        ImportInventoryCommand.RaiseCanExecuteChanged();
        CancelImportCommand.RaiseCanExecuteChanged();
        ShowLocalInventoryCommand.RaiseCanExecuteChanged();
        ShowImportedInventoryCommand.RaiseCanExecuteChanged();
        CloseImportedInventoryCommand.RaiseCanExecuteChanged();
        ShowPackageBuilderCommand.RaiseCanExecuteChanged();
    }

    private static string FormatDiagnostics(string prefix, IReadOnlyList<OfflineInventoryDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            return $"{prefix}.";

        return $"{prefix}: " + string.Join(" ", diagnostics.Select(d =>
            $"[{d.Code}] {d.Message}{(d.Field is not null ? $" (field: {d.Field})" : "")}"));
    }

    private static string? PromptExportFilePath()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Offline Application Inventory",
            FileName = OfflineInventorySchema.DefaultFileName,
            DefaultExt = ".json",
            Filter = "JSON Inventory (*.json)|*.json|All Files (*.*)|*.*",
            OverwritePrompt = true,
            AddExtension = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string? PromptImportFilePath()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Offline Application Inventory",
            FileName = OfflineInventorySchema.DefaultFileName,
            DefaultExt = ".json",
            Filter = "JSON Inventory (*.json)|*.json|All Files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
