using System.Security;
using WinForge.App.Presentation;
using WinForge.Core.Apps;
using WinForge.Core.Logs;
using WinForge.Core.Network;
using WinForge.Core.Printing;
using WinForge.Core.SystemHealth;
using WinForge.Core.WindowsConfig;
using WinForge.Modules.Apps;
using WinForge.Modules.Logs;
using WinForge.Modules.Network;
using WinForge.Modules.Printers;
using WinForge.Modules.SystemHealth;
using WinForge.Modules.Windows;

namespace WinForge.App.ViewModels;

public enum DashboardCardState
{
    Loading,
    Ready,
    Empty,
    Stale,
    AccessLimited,
    Error,
    Partial
}

public sealed class DashboardModuleCardViewModel : ObservableObject
{
    private readonly Action<string> _openAction;
    private DashboardCardState _state = DashboardCardState.Empty;
    private DashboardCardState _baseState = DashboardCardState.Empty;
    private string _headline = "Not loaded yet";
    private string _detail = "Click Refresh All to inspect current status.";
    private DateTimeOffset? _lastUpdatedUtc;
    private string? _errorMessage;
    private string _preLoadingHeadline = "Not loaded yet";
    private string _preLoadingDetail = "Click Refresh All to inspect current status.";
    private string? _preLoadingErrorMessage;

    public DashboardModuleCardViewModel(string moduleKey, string title, Action<string> openAction)
    {
        ModuleKey = moduleKey;
        Title = title;
        _openAction = openAction;
        OpenModuleCommand = new RelayCommand(_ => _openAction(ModuleKey));
    }

    public string ModuleKey { get; }
    public string Title { get; }
    public string OpenButtonAutomationId => $"Dashboard_Open_{ModuleKey}";
    public string StateAutomationId => $"Dashboard_CardState_{ModuleKey}";
    public RelayCommand OpenModuleCommand { get; }

    public DashboardCardState State
    {
        get => _state;
        private set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(StateLabel));
                OnPropertyChanged(nameof(IsStale));
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public string StateLabel => State switch
    {
        DashboardCardState.Loading => "Loading",
        DashboardCardState.Ready => "Ready",
        DashboardCardState.Empty => "Empty",
        DashboardCardState.Stale => "Stale",
        DashboardCardState.AccessLimited => "Access Limited",
        DashboardCardState.Error => "Error",
        DashboardCardState.Partial => "Partial",
        _ => State.ToString()
    };

    public string Headline
    {
        get => _headline;
        private set => SetField(ref _headline, value);
    }

    public string Detail
    {
        get => _detail;
        private set => SetField(ref _detail, value);
    }

    public DateTimeOffset? LastUpdatedUtc
    {
        get => _lastUpdatedUtc;
        private set
        {
            if (SetField(ref _lastUpdatedUtc, value))
                OnPropertyChanged(nameof(LastUpdatedDisplay));
        }
    }

    public string LastUpdatedDisplay => LastUpdatedUtc.HasValue
        ? $"Updated {LastUpdatedUtc.Value:HH:mm:ss} UTC"
        : "Not updated";

    public bool IsStale => State == DashboardCardState.Stale;
    public bool HasError => State == DashboardCardState.Error && !string.IsNullOrWhiteSpace(ErrorMessage);

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetField(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    internal DashboardCardState CaptureBaseState() => _baseState;

    internal void SetLoading()
    {
        _preLoadingHeadline = Headline;
        _preLoadingDetail = Detail;
        _preLoadingErrorMessage = ErrorMessage;
        ErrorMessage = null;
        State = DashboardCardState.Loading;
        Headline = "Inspecting module…";
        Detail = "Gathering read-only status snapshot.";
    }

    internal void SetSnapshot(DashboardCardState state, string headline, string detail, DateTimeOffset updatedAtUtc)
    {
        _baseState = state;
        ErrorMessage = null;
        Headline = headline;
        Detail = detail;
        LastUpdatedUtc = updatedAtUtc;
        State = state;
    }

    internal void SetError(string message, DateTimeOffset timestampUtc)
    {
        _baseState = DashboardCardState.Error;
        ErrorMessage = message;
        Headline = "Probe failed";
        Detail = message;
        LastUpdatedUtc = timestampUtc;
        State = DashboardCardState.Error;
    }

    internal void RestoreOrCancel(string detail)
    {
        if (LastUpdatedUtc.HasValue && _baseState != DashboardCardState.Loading)
        {
            State = _baseState;
            Headline = _preLoadingHeadline;
            Detail = _preLoadingDetail;
            ErrorMessage = _preLoadingErrorMessage;
        }
        else
        {
            _baseState = DashboardCardState.Empty;
            State = DashboardCardState.Empty;
            Headline = "Refresh cancelled";
            Detail = detail;
            ErrorMessage = null;
        }
    }

    internal bool EvaluateStaleness(DateTimeOffset nowUtc, TimeSpan threshold)
    {
        if (State == DashboardCardState.Loading ||
            State == DashboardCardState.Error ||
            !LastUpdatedUtc.HasValue)
        {
            return false;
        }

        if (nowUtc - LastUpdatedUtc.Value >= threshold)
        {
            State = DashboardCardState.Stale;
            return true;
        }

        if (State == DashboardCardState.Stale && _baseState is DashboardCardState.Ready or DashboardCardState.Empty or DashboardCardState.AccessLimited or DashboardCardState.Partial)
        {
            State = _baseState;
        }

        return false;
    }
}

public sealed class DashboardViewModel : ObservableObject
{
    public static readonly TimeSpan DefaultStaleThreshold = TimeSpan.FromMinutes(5);

    private readonly PrinterInventoryService _printerInventoryService;
    private readonly InstalledApplicationInventoryService _installedAppService;
    private readonly NetworkInventoryService _networkInventoryService;
    private readonly SystemInventoryService _systemInventoryService;
    private readonly WindowsTweakService _windowsTweakService;
    private readonly LogsQueryService _logsQueryService;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly TimeSpan _staleThreshold;

    private Action<string> _navigateToModule;
    private CancellationTokenSource? _refreshCts;
    private bool _isLoading;
    private bool _hasLoadedOnce;
    private DateTimeOffset? _lastRefreshedUtc;
    private string _overallStatusText = "Click Refresh All to load live module status across WinForge.";

    public DashboardViewModel(
        PrinterInventoryService printerInventoryService,
        InstalledApplicationInventoryService installedAppService,
        NetworkInventoryService networkInventoryService,
        SystemInventoryService systemInventoryService,
        WindowsTweakService windowsTweakService,
        LogsQueryService logsQueryService,
        Action<string>? navigateToModule = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        TimeSpan? staleThreshold = null)
    {
        _printerInventoryService = printerInventoryService ?? throw new ArgumentNullException(nameof(printerInventoryService));
        _installedAppService = installedAppService ?? throw new ArgumentNullException(nameof(installedAppService));
        _networkInventoryService = networkInventoryService ?? throw new ArgumentNullException(nameof(networkInventoryService));
        _systemInventoryService = systemInventoryService ?? throw new ArgumentNullException(nameof(systemInventoryService));
        _windowsTweakService = windowsTweakService ?? throw new ArgumentNullException(nameof(windowsTweakService));
        _logsQueryService = logsQueryService ?? throw new ArgumentNullException(nameof(logsQueryService));
        _navigateToModule = navigateToModule ?? (_ => { });
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _staleThreshold = staleThreshold.HasValue && staleThreshold.Value > TimeSpan.Zero
            ? staleThreshold.Value
            : DefaultStaleThreshold;

        PrintersCard = new("Printers", "Printers", module => _navigateToModule(module));
        AppsCard = new("Apps", "Apps & Packages", module => _navigateToModule(module));
        NetworkCard = new("Network", "Network", module => _navigateToModule(module));
        SystemCard = new("System", "System Health", module => _navigateToModule(module));
        WindowsCard = new("Windows", "Windows Config", module => _navigateToModule(module));
        LogsCard = new("Logs", "Logs & Audit", module => _navigateToModule(module));

        ModuleCards = [PrintersCard, AppsCard, NetworkCard, SystemCard, WindowsCard, LogsCard];

        RefreshAllCommand = new AsyncRelayCommand(() => RefreshAllAsync(), () => !IsLoading);
        CancelRefreshCommand = new RelayCommand(_ => CancelRefresh(), _ => IsLoading);
        CheckStalenessCommand = new RelayCommand(_ => EvaluateStaleness(), _ => !IsLoading);
    }

    public DashboardModuleCardViewModel PrintersCard { get; }
    public DashboardModuleCardViewModel AppsCard { get; }
    public DashboardModuleCardViewModel NetworkCard { get; }
    public DashboardModuleCardViewModel SystemCard { get; }
    public DashboardModuleCardViewModel WindowsCard { get; }
    public DashboardModuleCardViewModel LogsCard { get; }

    public IReadOnlyList<DashboardModuleCardViewModel> ModuleCards { get; }

    public AsyncRelayCommand RefreshAllCommand { get; }
    public RelayCommand CancelRefreshCommand { get; }
    public RelayCommand CheckStalenessCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetField(ref _isLoading, value);
    }

    public bool HasLoadedOnce => _hasLoadedOnce;

    public bool HasStaleCards => ModuleCards.Any(c => c.State == DashboardCardState.Stale);
    public bool HasErrorCards => ModuleCards.Any(c => c.State == DashboardCardState.Error);
    public bool HasAccessLimitedCards => ModuleCards.Any(c => c.State == DashboardCardState.AccessLimited);

    public string OverallStatusText
    {
        get => _overallStatusText;
        private set => SetField(ref _overallStatusText, value);
    }

    public string LastRefreshedText => _lastRefreshedUtc.HasValue
        ? $"Last full refresh: {_lastRefreshedUtc.Value:yyyy-MM-dd HH:mm:ss} UTC"
        : "No completed refresh yet";

    public string StaleBannerText =>
        "One or more dashboard snapshots are older than the freshness threshold. Refresh All to update live state.";

    internal void SetNavigationHandler(Action<string> handler)
    {
        _navigateToModule = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public async Task RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
            return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCts = cts;
        IsLoading = true;
        OverallStatusText = "Refreshing read-only status across all WinForge modules…";

        foreach (DashboardModuleCardViewModel card in ModuleCards)
            card.SetLoading();

        NotifyAggregateState();

        try
        {
            await Task.WhenAll(
                ProbeCardAsync(PrintersCard, ProbePrintersAsync, cts.Token),
                ProbeCardAsync(AppsCard, ProbeAppsAsync, cts.Token),
                ProbeCardAsync(NetworkCard, ProbeNetworkAsync, cts.Token),
                ProbeCardAsync(SystemCard, ProbeSystemAsync, cts.Token),
                ProbeCardAsync(WindowsCard, ProbeWindowsAsync, cts.Token),
                ProbeCardAsync(LogsCard, ProbeLogsAsync, cts.Token));

            if (cts.Token.IsCancellationRequested)
            {
                DateTimeOffset cancelledAtUtc = _utcNowProvider();
                foreach (DashboardModuleCardViewModel card in ModuleCards)
                    card.EvaluateStaleness(cancelledAtUtc, _staleThreshold);

                OverallStatusText = "Dashboard refresh cancelled.";
            }
            else
            {
                _hasLoadedOnce = true;
                _lastRefreshedUtc = _utcNowProvider();
                int readyCount = ModuleCards.Count(c => c.State == DashboardCardState.Ready);
                int errorCount = ModuleCards.Count(c => c.State == DashboardCardState.Error);
                int limitedCount = ModuleCards.Count(c => c.State == DashboardCardState.AccessLimited);
                int emptyCount = ModuleCards.Count(c => c.State == DashboardCardState.Empty);
                int partialCount = ModuleCards.Count(c => c.State == DashboardCardState.Partial);
                OverallStatusText = $"Status summary: {readyCount} ready, {partialCount} partial, {limitedCount} access-limited, {emptyCount} empty, {errorCount} error(s).";
            }
        }
        finally
        {
            _refreshCts = null;
            IsLoading = false;
            NotifyAggregateState();
        }
    }

    public bool EvaluateStaleness()
    {
        DateTimeOffset nowUtc = _utcNowProvider();
        bool anyStale = false;
        foreach (DashboardModuleCardViewModel card in ModuleCards)
        {
            if (card.EvaluateStaleness(nowUtc, _staleThreshold))
                anyStale = true;
        }

        if (anyStale)
            OverallStatusText = "One or more dashboard snapshots are stale. Click Refresh All for current state.";

        NotifyAggregateState();
        return anyStale;
    }

    public void CancelRefresh() => _refreshCts?.Cancel();

    public void CancelReadOnlyOperations() => _refreshCts?.Cancel();

    private async Task ProbeCardAsync(
        DashboardModuleCardViewModel card,
        Func<CancellationToken, Task<(DashboardCardState State, string Headline, string Detail)>> probe,
        CancellationToken cancellationToken)
    {
        try
        {
            (DashboardCardState state, string headline, string detail) = await probe(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (state == DashboardCardState.Error)
                card.SetError(detail, _utcNowProvider());
            else
                card.SetSnapshot(state, headline, detail, _utcNowProvider());
        }
        catch (OperationCanceledException)
        {
            card.RestoreOrCancel("Refresh cancelled before module snapshot completed.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            card.SetSnapshot(
                DashboardCardState.AccessLimited,
                "Access restricted",
                ex.Message,
                _utcNowProvider());
        }
        catch (Exception ex)
        {
            card.SetError(ex.Message, _utcNowProvider());
        }
    }

    private async Task<(DashboardCardState, string, string)> ProbePrintersAsync(CancellationToken ct)
    {
        IReadOnlyList<PrinterQueueInfo> printers = await _printerInventoryService.GetPrintersAsync(ct);
        if (printers.Count == 0)
            return (DashboardCardState.Empty, "No printers found", "No local or network printer queues were discovered.");

        PrinterQueueInfo? defaultPrinter = printers.FirstOrDefault(p => p.IsDefault);
        int attentionCount = printers.Count(p =>
            (p.Status & (PrinterQueueStatus.Error | PrinterQueueStatus.Offline | PrinterQueueStatus.PaperJam | PrinterQueueStatus.PaperOut)) != 0);

        string defaultName = defaultPrinter?.Name ?? "(none)";
        return (
            DashboardCardState.Ready,
            $"{printers.Count} printer queue(s)",
            $"Default: {defaultName} | Needs attention: {attentionCount}");
    }

    private async Task<(DashboardCardState, string, string)> ProbeAppsAsync(CancellationToken ct)
    {
        ApplicationInventoryResult apps = await _installedAppService.CollectAsync(ct);
        if (apps.Applications.Count == 0 && !apps.IsPartial)
            return (DashboardCardState.Empty, "No installed apps found", "Application inventory returned 0 detected entries.");

        if (apps.Applications.Count == 0 && apps.IsPartial)
        {
            string message = apps.Errors.FirstOrDefault()?.Message ?? "Application inventory failed with errors.";
            return (DashboardCardState.Error, "Apps probe failed", message);
        }

        if (apps.IsPartial)
        {
            return (
                DashboardCardState.AccessLimited,
                $"{apps.Applications.Count} app(s) (partial)",
                $"{apps.Errors.Count} inventory source warning(s); M040B execution disabled.");
        }

        return (
            DashboardCardState.Ready,
            $"{apps.Applications.Count} installed app(s)",
            "Inventory, offline verification & dry-run planner ready (execution disabled).");
    }

    private async Task<(DashboardCardState, string, string)> ProbeNetworkAsync(CancellationToken ct)
    {
        NetworkInventoryResult net = await _networkInventoryService.CollectAsync(ct);
        if (net.Adapters.Count == 0 && !net.IsPartial)
            return (DashboardCardState.Empty, "No network adapters", "No network adapters returned by Windows inventory.");

        if (net.Adapters.Count == 0 && net.IsPartial)
        {
            string message = net.Diagnostics.FirstOrDefault()?.Message ?? "Network inventory failed with diagnostics.";
            return (DashboardCardState.Error, "Network probe failed", message);
        }

        int upCount = net.Adapters.Count(a => a.IsUp);
        if (net.IsPartial)
        {
            return (
                DashboardCardState.AccessLimited,
                $"{net.Adapters.Count} adapter(s) ({upCount} up)",
                $"{net.Diagnostics.Count} inventory warning(s) reported.");
        }

        return (
            DashboardCardState.Ready,
            $"{net.Adapters.Count} adapter(s) ({upCount} up)",
            "DNS diagnostics & reversible DNS remediation ready.");
    }

    private async Task<(DashboardCardState, string, string)> ProbeSystemAsync(CancellationToken ct)
    {
        SystemInventorySnapshot sys = await _systemInventoryService.CollectAsync(ct);
        if (sys.Volumes.Count == 0 && sys.KeyServices.Count == 0 && sys.IsPartial)
        {
            string message = sys.Diagnostics.FirstOrDefault()?.Message ?? "System inventory failed.";
            return (DashboardCardState.Error, "System probe failed", message);
        }

        if (sys.Volumes.Count == 0 && sys.KeyServices.Count == 0 && !sys.IsPartial)
            return (DashboardCardState.Empty, "No system metrics", "No volumes or key services were returned.");

        int healthyServices = sys.KeyServices.Count(s => s.IsHealthy);
        if (sys.IsPartial || !sys.IsAdministrator)
        {
            string reason = !sys.IsAdministrator
                ? "Standard user (Admin required for System Temp & sfc/DISM)"
                : $"{sys.Diagnostics.Count} system diagnostic warning(s)";
            return (
                DashboardCardState.AccessLimited,
                $"Build {sys.OsBuildNumber} | {healthyServices}/{sys.KeyServices.Count} healthy",
                reason);
        }

        return (
            DashboardCardState.Ready,
            $"Build {sys.OsBuildNumber} ({sys.OsEdition})",
            $"{healthyServices}/{sys.KeyServices.Count} key services healthy | {sys.Volumes.Count} volume(s)");
    }

    private async Task<(DashboardCardState, string, string)> ProbeWindowsAsync(CancellationToken ct)
    {
        WindowsTweakDetectionResult win = await _windowsTweakService.DetectAsync(ct);
        if (win.Tweaks.Count == 0 && win.IsPartial)
        {
            string message = win.Diagnostics.FirstOrDefault()?.Message ?? "Windows tweak detection failed.";
            return (DashboardCardState.Error, "Windows config probe failed", message);
        }

        if (win.Tweaks.Count == 0)
            return (DashboardCardState.Empty, "No tweaks available", "Windows tweak catalog returned 0 entries.");

        int applied = win.Tweaks.Count(t => t.ComplianceStatus == TweakComplianceStatus.Applied);
        if (win.IsPartial || !win.Environment.IsAdministrator)
        {
            string reason = !win.Environment.IsAdministrator
                ? "Standard user (HKLM machine tweaks require Administrator privileges)"
                : $"{win.Diagnostics.Count} tweak detection warning(s)";
            return (
                DashboardCardState.AccessLimited,
                $"{applied}/{win.Tweaks.Count} tweaks applied",
                reason);
        }

        return (
            DashboardCardState.Ready,
            $"{applied}/{win.Tweaks.Count} tweaks applied",
            $"Build {win.Environment.OsBuild} ({win.Environment.OsEdition}) | Security exclusions active");
    }

    private async Task<(DashboardCardState, string, string)> ProbeLogsAsync(CancellationToken ct)
    {
        var req = new LogQueryRequest(
            Sources:
            [
                LogSourceKind.WinForgeAudit,
                LogSourceKind.WindowsEventSystem,
                LogSourceKind.WindowsEventApplication
            ],
            MinimumSeverity: LogSeverity.Warning,
            SinceUtc: _utcNowProvider().AddHours(-24),
            MaxEntries: 50,
            RedactSensitiveFields: true,
            RedactUserIdentifiers: false);

        LogQueryResult logs = await _logsQueryService.QueryAsync(req, ct);
        bool hasError = logs.SourceStatuses.Any(s => s.AccessStatus == LogSourceAccessStatus.Error);
        bool hasAccessLimited = logs.SourceStatuses.Any(s => s.AccessStatus == LogSourceAccessStatus.AccessLimited);

        bool hasUnavailable = logs.SourceStatuses.Any(s => s.AccessStatus == LogSourceAccessStatus.Unavailable);

        if (hasError && logs.Entries.Count == 0 && !hasAccessLimited)
        {
            string message = logs.SourceStatuses
                .First(s => s.AccessStatus == LogSourceAccessStatus.Error)
                .DiagnosticMessage ?? "Log source query failed.";
            return (DashboardCardState.Error, "Logs probe failed", message);
        }

        if (hasAccessLimited || hasError)
        {
            return (
                DashboardCardState.AccessLimited,
                $"{logs.Entries.Count} recent warning/error(s)",
                "One or more log channels reported limited access or source errors.");
        }

        if (logs.IsTruncated || hasUnavailable)
        {
            const string unavailableMessage = "One or more log channels were unavailable.";
            string headline = logs.Entries.Count == 0
                ? "Log scan incomplete"
                : $"{logs.Entries.Count} recent warning/error(s) found in partial scan";
            string detail = logs.IsTruncated
                ? $"Scanned {logs.TotalScanned} event(s) in the last 24 hours before reaching the query limit."
                : unavailableMessage;
            if (logs.IsTruncated && hasUnavailable)
                detail += " " + unavailableMessage;

            return (DashboardCardState.Partial, headline, detail);
        }

        if (logs.Entries.Count == 0)
            return (DashboardCardState.Empty, "0 recent warnings/errors", "No Warning/Error/Critical logs in the last 24 hours.");

        return (
            DashboardCardState.Ready,
            $"{logs.Entries.Count} recent warning/error(s)",
            $"Scanned {logs.TotalScanned} event(s) in last 24h.");
    }

    private void NotifyAggregateState()
    {
        OnPropertyChanged(nameof(HasLoadedOnce));
        OnPropertyChanged(nameof(HasStaleCards));
        OnPropertyChanged(nameof(HasErrorCards));
        OnPropertyChanged(nameof(HasAccessLimitedCards));
        OnPropertyChanged(nameof(LastRefreshedText));

        RefreshAllCommand.RaiseCanExecuteChanged();
        CancelRefreshCommand.RaiseCanExecuteChanged();
        CheckStalenessCommand.RaiseCanExecuteChanged();
    }
}
