using System.Globalization;
using WinForge.App.Presentation;
using WinForge.Core.SystemHealth;
using WinForge.Modules.SystemHealth;

namespace WinForge.App.ViewModels;

public sealed record CleanupScopeOption(string Label, TempCleanupScope Scope);

public sealed class SystemViewModel : ObservableObject
{
    private readonly SystemInventoryService _inventoryService;
    private readonly SystemMaintenanceService _maintenanceService;

    private CancellationTokenSource? _inventoryCancellation;
    private CancellationTokenSource? _cleanupCancellation;
    private CancellationTokenSource? _integrityCancellation;

    private SystemInventorySnapshot? _snapshot;
    private IReadOnlyList<DiskVolumeInfo> _volumes = [];
    private IReadOnlyList<WindowsServiceHealthInfo> _services = [];
    private string _searchText = "";
    private bool _unhealthyOnly;
    private bool _isLoading;
    private bool _isRunningMaintenance;
    private string? _errorMessage;
    private string _statusMessage = "Refresh to inspect OS, CPU, memory, volumes, and key Windows services.";

    private CleanupScopeOption _selectedScopeOption;
    private string _minimumAgeDaysText = "7";
    private TempCleanupPlan? _currentCleanupPlan;
    private TempCleanupResult? _lastCleanupResult;
    private string _cleanupStatusMessage = "Select a temporary file scope and run Plan Temp Cleanup to preview eligible files.";
    private SystemIntegrityCheckResult? _lastIntegrityResult;
    private string _integrityStatusMessage = "Run read-only SFC (/verifyonly) or DISM (/CheckHealth) diagnostics (Administrator required, no automatic elevation).";

    public SystemViewModel(
        SystemInventoryService inventoryService,
        SystemMaintenanceService maintenanceService)
    {
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        _maintenanceService = maintenanceService ?? throw new ArgumentNullException(nameof(maintenanceService));

        _selectedScopeOption = ScopeOptions[0];

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsLoading);
        CancelRefreshCommand = new RelayCommand(_ => CancelRefresh(), _ => IsLoading);
        PlanCleanupCommand = new AsyncRelayCommand(() => PlanCleanupAsync(), () => !IsRunningMaintenance);
        ExecuteCleanupCommand = new AsyncRelayCommand(() => ExecuteCleanupAsync(), () => CanExecuteCleanup);
        RunSfcVerifyCommand = new AsyncRelayCommand(() => RunIntegrityCheckAsync(SystemIntegrityCheckKind.SfcVerifyOnly), () => !IsRunningMaintenance);
        RunDismCheckCommand = new AsyncRelayCommand(() => RunIntegrityCheckAsync(SystemIntegrityCheckKind.DismCheckHealth), () => !IsRunningMaintenance);
    }

    public IReadOnlyList<CleanupScopeOption> ScopeOptions { get; } =
    [
        new("User Temp (%TEMP%)", TempCleanupScope.UserTemp),
        new("System Temp (%SystemRoot%\\Temp)", TempCleanupScope.SystemTemp),
        new("Both Temp Directories", TempCleanupScope.Both)
    ];

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand CancelRefreshCommand { get; }
    public AsyncRelayCommand PlanCleanupCommand { get; }
    public AsyncRelayCommand ExecuteCleanupCommand { get; }
    public AsyncRelayCommand RunSfcVerifyCommand { get; }
    public AsyncRelayCommand RunDismCheckCommand { get; }

    public IReadOnlyList<DiskVolumeInfo> Volumes { get => _volumes; private set => SetField(ref _volumes, value); }
    public IReadOnlyList<WindowsServiceHealthInfo> Services { get => _services; private set => SetField(ref _services, value); }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
                ApplyServiceQuery();
        }
    }

    public bool UnhealthyOnly
    {
        get => _unhealthyOnly;
        set
        {
            if (SetField(ref _unhealthyOnly, value))
                ApplyServiceQuery();
        }
    }

    public CleanupScopeOption SelectedScopeOption
    {
        get => _selectedScopeOption;
        set
        {
            if (value is not null && SetField(ref _selectedScopeOption, value))
            {
                InvalidateCleanupPlan();
                NotifyState();
            }
        }
    }

    public string MinimumAgeDaysText
    {
        get => _minimumAgeDaysText;
        set
        {
            if (SetField(ref _minimumAgeDaysText, value))
            {
                InvalidateCleanupPlan();
                NotifyState();
            }
        }
    }

    public bool IsLoading { get => _isLoading; private set => SetField(ref _isLoading, value); }
    public bool IsRunningMaintenance { get => _isRunningMaintenance; private set => SetField(ref _isRunningMaintenance, value); }
    public bool HasCollected => _snapshot is not null;
    public int TotalServiceCount => _snapshot?.KeyServices.Count ?? 0;
    public int UnhealthyServiceCount => _snapshot?.KeyServices.Count(s => !s.IsHealthy) ?? 0;
    public bool HasError => !IsLoading && !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasWarning => !IsLoading && _snapshot?.IsPartial == true;
    public bool IsEmpty => !IsLoading && HasCollected && Volumes.Count == 0 && TotalServiceCount == 0 && !HasError;
    public bool HasNoSearchResults => !IsLoading && TotalServiceCount > 0 && Services.Count == 0;
    public string? ErrorMessage { get => _errorMessage; private set => SetField(ref _errorMessage, value); }
    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string WarningMessage => $"Partial system inspection: {_snapshot?.Diagnostics.Count ?? 0} diagnostic warning(s).";

    public string OsSummaryText => _snapshot is null
        ? "Not collected yet."
        : $"{_snapshot.MachineName} | {_snapshot.OsDescription} (Build {_snapshot.OsBuildNumber}, {_snapshot.OsEdition}) | Admin: {(_snapshot.IsAdministrator ? "Yes" : "No")}";

    public string HardwareSummaryText
    {
        get
        {
            if (_snapshot is null)
                return "";

            double totalGb = _snapshot.TotalMemoryBytes / (1024d * 1024d * 1024d);
            double availGb = _snapshot.AvailableMemoryBytes / (1024d * 1024d * 1024d);
            return string.Create(CultureInfo.InvariantCulture,
                $"CPU: {_snapshot.ProcessorName} ({_snapshot.LogicalProcessorCount} logical) | RAM: {availGb:F1} GB free / {totalGb:F1} GB total | Uptime: {(int)_snapshot.Uptime.TotalHours}h {_snapshot.Uptime.Minutes}m");
        }
    }

    public TempCleanupPlan? CurrentCleanupPlan { get => _currentCleanupPlan; private set => SetField(ref _currentCleanupPlan, value); }
    public IReadOnlyList<TempCleanupTargetPreview> CleanupPlanTargets => CurrentCleanupPlan?.Targets ?? [];
    public bool HasCleanupPlan => CurrentCleanupPlan is not null;
    public bool CanExecuteCleanup => !IsRunningMaintenance && CurrentCleanupPlan is { CanApply: true };
    public TempCleanupResult? LastCleanupResult { get => _lastCleanupResult; private set => SetField(ref _lastCleanupResult, value); }
    public string CleanupStatusMessage { get => _cleanupStatusMessage; private set => SetField(ref _cleanupStatusMessage, value); }
    public SystemIntegrityCheckResult? LastIntegrityResult { get => _lastIntegrityResult; private set => SetField(ref _lastIntegrityResult, value); }
    public string IntegrityStatusMessage { get => _integrityStatusMessage; private set => SetField(ref _integrityStatusMessage, value); }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
            return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _inventoryCancellation = cts;
        IsLoading = true;
        ErrorMessage = null;
        StatusMessage = "Collecting system inventory and key service health…";
        NotifyState();

        try
        {
            SystemInventorySnapshot result = await _inventoryService.CollectAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            _snapshot = result;
            Volumes = result.Volumes;
            ApplyServiceQuery();

            if (result.IsPartial && result.Volumes.Count == 0 && result.KeyServices.Count == 0 && result.Diagnostics.Count > 0)
            {
                ErrorMessage = result.Diagnostics[0].Message;
                StatusMessage = "System inventory collection failed.";
            }
            else
            {
                StatusMessage = $"Collected {result.Volumes.Count} volume(s) and {result.KeyServices.Count} key service(s).";
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "System inventory refresh canceled (prior snapshot retained).";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"System inventory collection failed: {ex.Message}";
            StatusMessage = "System inventory collection failed.";
        }
        finally
        {
            _inventoryCancellation = null;
            IsLoading = false;
            NotifyState();
        }
    }

    public void CancelRefresh() => _inventoryCancellation?.Cancel();

    public async Task<TempCleanupPlan?> PlanCleanupAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunningMaintenance)
            return null;

        if (!int.TryParse(MinimumAgeDaysText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minAge))
        {
            InvalidateCleanupPlan();
            CleanupStatusMessage = "Minimum age (days) must be a valid integer.";
            NotifyState();
            return null;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cleanupCancellation = cts;
        IsRunningMaintenance = true;
        InvalidateCleanupPlan();
        CleanupStatusMessage = "Scanning temporary directories (read-only plan)…";
        NotifyState();

        try
        {
            TempCleanupPlan plan = await _maintenanceService.PlanTempCleanupAsync(
                new TempCleanupPlanRequest(SelectedScopeOption.Scope, minAge),
                cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            CurrentCleanupPlan = plan;
            CleanupStatusMessage = plan.Summary;
            return plan;
        }
        catch (OperationCanceledException)
        {
            CleanupStatusMessage = "Temp cleanup planning canceled.";
            return null;
        }
        catch (Exception ex)
        {
            CleanupStatusMessage = $"Temp cleanup planning failed: {ex.Message}";
            return null;
        }
        finally
        {
            _cleanupCancellation = null;
            IsRunningMaintenance = false;
            NotifyState();
        }
    }

    public async Task<TempCleanupResult?> ExecuteCleanupAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExecuteCleanup || CurrentCleanupPlan is null)
            return null;

        TempCleanupPlan planToRun = CurrentCleanupPlan;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cleanupCancellation = cts;
        IsRunningMaintenance = true;
        CleanupStatusMessage = "Cleaning planned temporary files…";
        NotifyState();

        try
        {
            TempCleanupResult result = await _maintenanceService.ExecuteTempCleanupAsync(planToRun, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            LastCleanupResult = result;
            InvalidateCleanupPlan();
            CleanupStatusMessage = result.Summary;
            return result;
        }
        catch (OperationCanceledException)
        {
            InvalidateCleanupPlan();
            CleanupStatusMessage = "Temp cleanup canceled.";
            return null;
        }
        catch (Exception ex)
        {
            InvalidateCleanupPlan();
            CleanupStatusMessage = $"Temp cleanup failed: {ex.Message}";
            return null;
        }
        finally
        {
            _cleanupCancellation = null;
            IsRunningMaintenance = false;
            NotifyState();
        }
    }

    public async Task<SystemIntegrityCheckResult?> RunIntegrityCheckAsync(
        SystemIntegrityCheckKind kind,
        CancellationToken cancellationToken = default)
    {
        if (IsRunningMaintenance)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _integrityCancellation = cts;
        IsRunningMaintenance = true;
        IntegrityStatusMessage = $"Running read-only {kind}…";
        NotifyState();

        try
        {
            SystemIntegrityCheckResult result = await _maintenanceService.RunReadOnlyIntegrityCheckAsync(kind, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            LastIntegrityResult = result;
            IntegrityStatusMessage = string.IsNullOrWhiteSpace(result.OutputExcerpt)
                ? result.Summary
                : $"{result.Summary} | {result.OutputExcerpt}";
            return result;
        }
        catch (OperationCanceledException)
        {
            IntegrityStatusMessage = $"{kind} canceled.";
            return null;
        }
        catch (Exception ex)
        {
            IntegrityStatusMessage = $"{kind} failed: {ex.Message}";
            return null;
        }
        finally
        {
            _integrityCancellation = null;
            IsRunningMaintenance = false;
            NotifyState();
        }
    }

    public void CancelReadOnlyOperations()
    {
        _inventoryCancellation?.Cancel();
        _integrityCancellation?.Cancel();
    }

    public void CancelAll()
    {
        CancelReadOnlyOperations();
        _cleanupCancellation?.Cancel();
    }

    private void ApplyServiceQuery()
    {
        IReadOnlyList<WindowsServiceHealthInfo> source = _snapshot?.KeyServices ?? [];
        Services = _inventoryService.QueryServices(source, SearchText, UnhealthyOnly);
        NotifyState();
    }

    private void InvalidateCleanupPlan()
    {
        if (CurrentCleanupPlan is not null)
            CurrentCleanupPlan = null;
    }

    private void NotifyState()
    {
        foreach (string prop in new[]
        {
            nameof(HasCollected), nameof(TotalServiceCount), nameof(UnhealthyServiceCount),
            nameof(HasError), nameof(HasWarning), nameof(IsEmpty), nameof(HasNoSearchResults),
            nameof(WarningMessage), nameof(OsSummaryText), nameof(HardwareSummaryText),
            nameof(HasCleanupPlan), nameof(CleanupPlanTargets), nameof(CanExecuteCleanup)
        })
        {
            OnPropertyChanged(prop);
        }

        RefreshCommand.RaiseCanExecuteChanged();
        CancelRefreshCommand.RaiseCanExecuteChanged();
        PlanCleanupCommand.RaiseCanExecuteChanged();
        ExecuteCleanupCommand.RaiseCanExecuteChanged();
        RunSfcVerifyCommand.RaiseCanExecuteChanged();
        RunDismCheckCommand.RaiseCanExecuteChanged();
    }
}
