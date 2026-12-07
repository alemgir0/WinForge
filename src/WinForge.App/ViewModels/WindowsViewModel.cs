using WinForge.App.Presentation;
using WinForge.Core.Remediation;
using WinForge.Core.WindowsConfig;
using WinForge.Modules.Windows;

namespace WinForge.App.ViewModels;

public sealed record RiskFilterOption(string Label, TweakRiskLevel? RiskLevel);

public sealed class SelectableTweakItem : ObservableObject
{
    private readonly Action _onSelectionChanged;
    private bool _isSelected;

    public SelectableTweakItem(TweakDetectionState state, Action onSelectionChanged)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        _onSelectionChanged = onSelectionChanged ?? throw new ArgumentNullException(nameof(onSelectionChanged));
        _isSelected = state.Definition.EnabledByDefault && state.IsApplicable;
    }

    public TweakDetectionState State { get; private set; }
    public WindowsTweakDefinition Definition => State.Definition;
    public string Id => Definition.Id;
    public string Name => Definition.Name;
    public string Description => Definition.Description;
    public string Category => Definition.Category;
    public TweakRiskLevel RiskLevel => Definition.RiskLevel;
    public TweakScope Scope => Definition.Scope;
    public TweakComplianceStatus ComplianceStatus => State.ComplianceStatus;
    public bool IsApplicable => State.IsApplicable;
    public string InapplicableReason => State.InapplicableReason ?? "";
    public bool RequiresAdmin => Definition.RequiresAdmin;
    public string RestartNote => Definition.RequiresReboot ? "Reboot" : Definition.RequiresExplorerRestart ? "Explorer" : "None";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetField(ref _isSelected, value))
                _onSelectionChanged();
        }
    }

    internal void SetSelectedSilently(bool selected)
    {
        SetField(ref _isSelected, selected, nameof(IsSelected));
    }

    internal void UpdateState(TweakDetectionState nextState)
    {
        State = nextState;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(ComplianceStatus));
        OnPropertyChanged(nameof(IsApplicable));
        OnPropertyChanged(nameof(InapplicableReason));
    }
}

public sealed class WindowsViewModel : ObservableObject
{
    private readonly WindowsTweakService _service;

    private CancellationTokenSource? _detectCancellation;
    private CancellationTokenSource? _applyCancellation;

    private WindowsTweakDetectionResult? _detection;
    private IReadOnlyList<SelectableTweakItem> _allItems = [];
    private IReadOnlyList<SelectableTweakItem> _filteredItems = [];
    private string _searchText = "";
    private string _selectedCategory = "All";
    private RiskFilterOption _selectedRiskFilter;
    private bool _isLoading;
    private bool _isApplying;
    private string? _errorMessage;
    private string _statusMessage = "Refresh to detect current Windows configuration state across 14 reversible tweaks.";
    private WindowsTweakPlan? _currentPlan;
    private WindowsTweakApplyResult? _lastApplyResult;
    private WindowsTweakRollbackResult? _lastRollbackResult;
    private IReadOnlyList<WindowsTweakBackup> _lastBackups = [];
    private string _workflowStatusMessage = "Select tweaks or choose a preset, then click Plan Changes before applying.";

    public WindowsViewModel(WindowsTweakService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _selectedRiskFilter = RiskFilterOptions[0];

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsLoading && !IsApplying);
        CancelRefreshCommand = new RelayCommand(_ => CancelRefresh(), _ => IsLoading);
        SelectPresetCommand = new RelayCommand(p => ApplyPreset(p as string), _ => !IsLoading && !IsApplying && _allItems.Count > 0);
        PlanCommand = new AsyncRelayCommand(() => PlanSelectedAsync(), () => CanPlan);
        ApplyCommand = new AsyncRelayCommand(() => ApplyPlannedAsync(), () => CanApply);
        RollbackCommand = new AsyncRelayCommand(() => RollbackLastAsync(), () => CanRollback);
    }

    public IReadOnlyList<string> CategoryOptions { get; } = ["All", "Privacy", "UI", "Performance"];
    public IReadOnlyList<RiskFilterOption> RiskFilterOptions { get; } =
    [
        new("All risk levels", null),
        new("Safe only", TweakRiskLevel.Safe),
        new("Advanced only", TweakRiskLevel.Advanced)
    ];

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand CancelRefreshCommand { get; }
    public RelayCommand SelectPresetCommand { get; }
    public AsyncRelayCommand PlanCommand { get; }
    public AsyncRelayCommand ApplyCommand { get; }
    public AsyncRelayCommand RollbackCommand { get; }

    public IReadOnlyList<SelectableTweakItem> FilteredTweaks
    {
        get => _filteredItems;
        private set => SetField(ref _filteredItems, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
                ApplyFilter();
        }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && SetField(ref _selectedCategory, value))
                ApplyFilter();
        }
    }

    public RiskFilterOption SelectedRiskFilter
    {
        get => _selectedRiskFilter;
        set
        {
            if (value is not null && SetField(ref _selectedRiskFilter, value))
                ApplyFilter();
        }
    }

    public bool IsLoading { get => _isLoading; private set => SetField(ref _isLoading, value); }
    public bool IsApplying { get => _isApplying; private set => SetField(ref _isApplying, value); }
    public bool HasCollected => _detection is not null;
    public int TotalCount => _allItems.Count;
    public int AppliedCount => _allItems.Count(t => t.ComplianceStatus == TweakComplianceStatus.Applied);
    public int SelectedCount => _allItems.Count(t => t.IsSelected);
    public bool HasError => !IsLoading && !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasWarning => !IsLoading && _detection?.IsPartial == true;
    public bool IsEmpty => !IsLoading && HasCollected && TotalCount == 0 && !HasError;
    public bool HasNoSearchResults => !IsLoading && TotalCount > 0 && FilteredTweaks.Count == 0;
    public string? ErrorMessage { get => _errorMessage; private set => SetField(ref _errorMessage, value); }
    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string WarningMessage => $"Partial detection: {_detection?.Diagnostics.Count ?? 0} diagnostic warning(s).";

    public string EnvironmentSummaryText => _detection is null
        ? "Not inspected yet (Windows Defender & insecure legacy tweaks are permanently excluded)."
        : $"Windows Build {_detection.Environment.OsBuild} ({_detection.Environment.OsEdition}) | Admin: {(_detection.Environment.IsAdministrator ? "Yes" : "No")} | Defender/Hibernation/Search exclusions active";

    public WindowsTweakPlan? CurrentPlan { get => _currentPlan; private set => SetField(ref _currentPlan, value); }
    public IReadOnlyList<RemediationPlanItem> PlanItems => CurrentPlan?.PlanItems ?? [];
    public bool HasPlan => CurrentPlan is not null;
    public WindowsTweakApplyResult? LastApplyResult { get => _lastApplyResult; private set => SetField(ref _lastApplyResult, value); }
    public WindowsTweakRollbackResult? LastRollbackResult { get => _lastRollbackResult; private set => SetField(ref _lastRollbackResult, value); }
    public IReadOnlyList<WindowsTweakBackup> LastBackups { get => _lastBackups; private set => SetField(ref _lastBackups, value); }
    public string WorkflowStatusMessage { get => _workflowStatusMessage; private set => SetField(ref _workflowStatusMessage, value); }

    public bool CanPlan => !IsLoading && !IsApplying && SelectedCount > 0;
    public bool CanApply => !IsLoading && !IsApplying && CurrentPlan is { CanApply: true };
    public bool CanRollback => !IsLoading && !IsApplying && LastBackups.Count > 0;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
            return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _detectCancellation = cts;
        IsLoading = true;
        ErrorMessage = null;
        InvalidatePlan();
        StatusMessage = "Detecting current Windows tweak compliance state…";
        NotifyState();

        try
        {
            WindowsTweakDetectionResult result = await _service.DetectAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            _detection = result;
            var previousSelected = _allItems.Where(i => i.IsSelected).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            _allItems = result.Tweaks
                .Select(state =>
                {
                    var item = new SelectableTweakItem(state, OnItemSelectionChanged);
                    if (previousSelected.Count > 0)
                        item.SetSelectedSilently(previousSelected.Contains(state.Definition.Id));
                    return item;
                })
                .ToArray();

            ApplyFilter();

            if (result.IsPartial && result.Tweaks.Count == 0 && result.Diagnostics.Count > 0)
            {
                ErrorMessage = result.Diagnostics[0].Message;
                StatusMessage = "Windows tweak detection failed.";
            }
            else
            {
                StatusMessage = $"Inspected {result.Tweaks.Count} reversible tweaks ({AppliedCount} already applied).";
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Windows tweak detection canceled (prior snapshot retained).";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Windows tweak detection failed: {ex.Message}";
            StatusMessage = "Windows tweak detection failed.";
        }
        finally
        {
            _detectCancellation = null;
            IsLoading = false;
            NotifyState();
        }
    }

    public void CancelRefresh() => _detectCancellation?.Cancel();

    public void ApplyPreset(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId) || _allItems.Count == 0)
            return;

        WindowsTweakPreset? preset = WindowsTweakCatalog.Presets.FirstOrDefault(p =>
            string.Equals(p.Id, presetId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (preset is null)
            return;

        var idSet = new HashSet<string>(preset.TweakIds, StringComparer.OrdinalIgnoreCase);
        foreach (SelectableTweakItem item in _allItems)
        {
            item.SetSelectedSilently(idSet.Contains(item.Id));
        }

        InvalidatePlan();
        WorkflowStatusMessage = $"Selected preset '{preset.DisplayName}' ({SelectedCount} tweak(s)). Click Plan Changes to inspect diff.";
        NotifyState();
    }

    public async Task<WindowsTweakPlan?> PlanSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (!CanPlan)
            return null;

        string[] selectedIds = _allItems.Where(i => i.IsSelected).Select(i => i.Id).ToArray();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _applyCancellation = cts;
        IsApplying = true;
        InvalidatePlan();
        WorkflowStatusMessage = $"Planning {selectedIds.Length} selected tweak(s)…";
        NotifyState();

        try
        {
            WindowsTweakPlan plan = await _service.PlanAsync(selectedIds, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            CurrentPlan = plan;
            WorkflowStatusMessage = plan.Summary;
            return plan;
        }
        catch (OperationCanceledException)
        {
            WorkflowStatusMessage = "Windows tweak planning canceled.";
            return null;
        }
        catch (Exception ex)
        {
            WorkflowStatusMessage = $"Windows tweak planning failed: {ex.Message}";
            return null;
        }
        finally
        {
            _applyCancellation = null;
            IsApplying = false;
            NotifyState();
        }
    }

    public async Task<WindowsTweakApplyResult?> ApplyPlannedAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApply || CurrentPlan is null)
            return null;

        WindowsTweakPlan planToApply = CurrentPlan;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _applyCancellation = cts;
        IsApplying = true;
        WorkflowStatusMessage = $"Backing up and applying {planToApply.RequestedTweakIds.Count} tweak(s)…";
        NotifyState();

        try
        {
            WindowsTweakApplyResult result = await _service.ApplyAsync(planToApply, cts.Token);

            LastApplyResult = result;
            if (result.Backups.Count > 0)
                LastBackups = result.Backups;
            UpdateObservedStates(result.PostApplyStates);
            InvalidatePlan();
            WorkflowStatusMessage = result.Summary;
            return result;
        }
        catch (OperationCanceledException)
        {
            InvalidatePlan();
            WorkflowStatusMessage = "Windows tweak apply canceled.";
            return null;
        }
        catch (Exception ex)
        {
            InvalidatePlan();
            WorkflowStatusMessage = $"Windows tweak apply failed: {ex.Message}";
            return null;
        }
        finally
        {
            _applyCancellation = null;
            IsApplying = false;
            NotifyState();
        }
    }

    public async Task<WindowsTweakRollbackResult?> RollbackLastAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRollback)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _applyCancellation = cts;
        IsApplying = true;
        WorkflowStatusMessage = $"Rolling back {LastBackups.Count} backed-up tweak(s)…";
        NotifyState();

        try
        {
            WindowsTweakRollbackResult result = await _service.RollbackAsync(LastBackups, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            LastRollbackResult = result;
            if (result.RollbackStatus == RemediationRollbackStatus.Succeeded)
                LastBackups = [];
            UpdateObservedStates(result.PostRollbackStates);
            InvalidatePlan();
            WorkflowStatusMessage = result.Summary;
            return result;
        }
        catch (OperationCanceledException)
        {
            InvalidatePlan();
            WorkflowStatusMessage = "Windows tweak rollback canceled.";
            return null;
        }
        catch (Exception ex)
        {
            InvalidatePlan();
            WorkflowStatusMessage = $"Windows tweak rollback failed: {ex.Message}";
            return null;
        }
        finally
        {
            _applyCancellation = null;
            IsApplying = false;
            NotifyState();
        }
    }

    public void CancelReadOnlyOperations() => _detectCancellation?.Cancel();

    public void CancelAll()
    {
        CancelReadOnlyOperations();
        _applyCancellation?.Cancel();
    }

    private void OnItemSelectionChanged()
    {
        InvalidatePlan();
        NotifyState();
    }

    private void UpdateObservedStates(IReadOnlyList<TweakDetectionState> postStates)
    {
        foreach (TweakDetectionState updated in postStates)
        {
            SelectableTweakItem? match = _allItems.FirstOrDefault(i =>
                string.Equals(i.Id, updated.Definition.Id, StringComparison.OrdinalIgnoreCase));
            match?.UpdateState(updated);
        }
    }

    private void ApplyFilter()
    {
        IReadOnlyList<TweakDetectionState> filteredStates = _service.QueryTweaks(
            _allItems.Select(i => i.State).ToArray(),
            SearchText,
            SelectedCategory,
            SelectedRiskFilter.RiskLevel);

        var ids = new HashSet<string>(filteredStates.Select(s => s.Definition.Id), StringComparer.OrdinalIgnoreCase);
        FilteredTweaks = _allItems.Where(i => ids.Contains(i.Id)).ToArray();
        NotifyState();
    }

    private void InvalidatePlan()
    {
        if (CurrentPlan is not null)
            CurrentPlan = null;
    }

    private void NotifyState()
    {
        foreach (string prop in new[]
        {
            nameof(HasCollected), nameof(TotalCount), nameof(AppliedCount), nameof(SelectedCount),
            nameof(HasError), nameof(HasWarning), nameof(IsEmpty), nameof(HasNoSearchResults),
            nameof(WarningMessage), nameof(EnvironmentSummaryText), nameof(HasPlan), nameof(PlanItems),
            nameof(CanPlan), nameof(CanApply), nameof(CanRollback)
        })
        {
            OnPropertyChanged(prop);
        }

        RefreshCommand.RaiseCanExecuteChanged();
        CancelRefreshCommand.RaiseCanExecuteChanged();
        SelectPresetCommand.RaiseCanExecuteChanged();
        PlanCommand.RaiseCanExecuteChanged();
        ApplyCommand.RaiseCanExecuteChanged();
        RollbackCommand.RaiseCanExecuteChanged();
    }
}
