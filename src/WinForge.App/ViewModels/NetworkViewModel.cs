using System.Globalization;
using WinForge.App.Presentation;
using WinForge.Core.Network;
using WinForge.Core.Remediation;
using WinForge.Modules.Network;

namespace WinForge.App.ViewModels;

public sealed record NetworkStatusFilterOption(string Label, NetworkAdapterFilterStatus Status);

public sealed class NetworkViewModel : ObservableObject
{
    private readonly NetworkInventoryService _inventoryService;
    private readonly NetworkDiagnosticsService _diagnosticsService;
    private readonly NetworkDnsRemediationService _dnsRemediationService;

    private CancellationTokenSource? _inventoryCancellation;
    private CancellationTokenSource? _diagnosticsCancellation;
    private CancellationTokenSource? _dnsCancellation;

    private NetworkInventoryResult? _inventory;
    private IReadOnlyList<NetworkAdapterInfo> _adapters = [];
    private NetworkAdapterInfo? _selectedAdapter;
    private string _searchText = "";
    private NetworkStatusFilterOption _selectedStatusFilter;
    private bool _isLoading;
    private bool _isRunningDiagnostics;
    private bool _isApplyingDns;
    private string? _errorMessage;
    private string _statusMessage = "Refresh to inspect local network adapters.";

    private string _diagnosticHost = "learn.microsoft.com";
    private string _diagnosticPortText = "443";
    private bool _includeTcpProbe = true;
    private bool _includePingProbe = true;
    private NetworkDiagnosticReport? _diagnosticReport;
    private string _diagnosticStatusMessage = "Enter a target host and run DNS/TCP/ICMP diagnostics (read-only).";
    private string? _diagnosticErrorMessage;

    private DnsChangeMode _targetDnsMode = DnsChangeMode.StaticServers;
    private string _targetDnsServersText = "1.1.1.1, 9.9.9.9";
    private DnsRemediationPlan? _currentDnsPlan;
    private DnsRemediationApplyResult? _lastApplyResult;
    private DnsRemediationRollbackResult? _lastRollbackResult;
    private DnsConfigurationBackup? _lastBackup;
    private string _dnsWorkflowStatusMessage = "Select an adapter and run Plan DNS Change to inspect a pre-change diff.";

    public NetworkViewModel(
        NetworkInventoryService inventoryService,
        NetworkDiagnosticsService diagnosticsService,
        NetworkDnsRemediationService dnsRemediationService)
    {
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        _diagnosticsService = diagnosticsService ?? throw new ArgumentNullException(nameof(diagnosticsService));
        _dnsRemediationService = dnsRemediationService ?? throw new ArgumentNullException(nameof(dnsRemediationService));

        _selectedStatusFilter = StatusFilterOptions[0];

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsLoading && !IsApplyingDns);
        CancelRefreshCommand = new RelayCommand(_ => CancelRefresh(), _ => IsLoading);
        RunDiagnosticsCommand = new AsyncRelayCommand(() => RunDiagnosticsAsync(), () => CanRunDiagnostics);
        CancelDiagnosticsCommand = new RelayCommand(_ => CancelDiagnostics(), _ => IsRunningDiagnostics);
        PlanDnsChangeCommand = new AsyncRelayCommand(() => PlanDnsChangeAsync(), () => CanPlanDnsChange);
        ApplyDnsChangeCommand = new AsyncRelayCommand(() => ApplyDnsChangeAsync(), () => CanApplyDnsChange);
        RollbackDnsChangeCommand = new AsyncRelayCommand(() => RollbackDnsChangeAsync(), () => CanRollbackDnsChange);
    }

    public IReadOnlyList<NetworkStatusFilterOption> StatusFilterOptions { get; } =
    [
        new("All adapters", NetworkAdapterFilterStatus.All),
        new("Up only", NetworkAdapterFilterStatus.Up),
        new("Down only", NetworkAdapterFilterStatus.Down)
    ];

    public IReadOnlyList<DnsChangeMode> DnsModeOptions { get; } = Enum.GetValues<DnsChangeMode>();

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand CancelRefreshCommand { get; }
    public AsyncRelayCommand RunDiagnosticsCommand { get; }
    public RelayCommand CancelDiagnosticsCommand { get; }
    public AsyncRelayCommand PlanDnsChangeCommand { get; }
    public AsyncRelayCommand ApplyDnsChangeCommand { get; }
    public AsyncRelayCommand RollbackDnsChangeCommand { get; }

    public IReadOnlyList<NetworkAdapterInfo> Adapters { get => _adapters; private set => SetField(ref _adapters, value); }

    public NetworkAdapterInfo? SelectedAdapter
    {
        get => _selectedAdapter;
        set
        {
            if (SetField(ref _selectedAdapter, value))
            {
                InvalidateDnsPlan();
                NotifyState();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
                ApplyAdapterQuery();
        }
    }

    public NetworkStatusFilterOption SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            if (value is not null && SetField(ref _selectedStatusFilter, value))
                ApplyAdapterQuery();
        }
    }

    public bool IsLoading { get => _isLoading; private set => SetField(ref _isLoading, value); }
    public bool IsRunningDiagnostics { get => _isRunningDiagnostics; private set => SetField(ref _isRunningDiagnostics, value); }
    public bool IsApplyingDns { get => _isApplyingDns; private set => SetField(ref _isApplyingDns, value); }
    public bool HasCollected => _inventory is not null;
    public int TotalCount => _inventory?.Adapters.Count ?? 0;
    public int UpCount => _inventory?.Adapters.Count(a => a.IsUp) ?? 0;
    public bool HasError => !IsLoading && !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasWarning => !IsLoading && TotalCount > 0 && _inventory?.IsPartial == true;
    public bool IsEmpty => !IsLoading && HasCollected && TotalCount == 0 && !HasError;
    public bool HasNoSearchResults => !IsLoading && TotalCount > 0 && Adapters.Count == 0;
    public string? ErrorMessage { get => _errorMessage; private set => SetField(ref _errorMessage, value); }
    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string WarningMessage => $"Partial adapter inventory: {_inventory?.Diagnostics.Count ?? 0} warning(s) occurred.";

    public string DiagnosticHost
    {
        get => _diagnosticHost;
        set
        {
            if (SetField(ref _diagnosticHost, value))
                NotifyState();
        }
    }

    public string DiagnosticPortText
    {
        get => _diagnosticPortText;
        set
        {
            if (SetField(ref _diagnosticPortText, value))
                NotifyState();
        }
    }

    public bool IncludeTcpProbe
    {
        get => _includeTcpProbe;
        set => SetField(ref _includeTcpProbe, value);
    }

    public bool IncludePingProbe
    {
        get => _includePingProbe;
        set => SetField(ref _includePingProbe, value);
    }

    public NetworkDiagnosticReport? DiagnosticReport { get => _diagnosticReport; private set => SetField(ref _diagnosticReport, value); }
    public string DiagnosticStatusMessage { get => _diagnosticStatusMessage; private set => SetField(ref _diagnosticStatusMessage, value); }
    public string? DiagnosticErrorMessage { get => _diagnosticErrorMessage; private set => SetField(ref _diagnosticErrorMessage, value); }
    public bool HasDiagnosticError => !string.IsNullOrWhiteSpace(DiagnosticErrorMessage);
    public bool CanRunDiagnostics => !IsRunningDiagnostics && !string.IsNullOrWhiteSpace(DiagnosticHost);

    public string DiagnosticSummaryText
    {
        get
        {
            if (DiagnosticReport is null)
                return "No diagnostic run yet.";

            string dns = DiagnosticReport.DnsProbe.Succeeded
                ? $"DNS OK ({string.Join(", ", DiagnosticReport.DnsProbe.ResolvedAddresses)}) in {DiagnosticReport.DnsProbe.ElapsedMilliseconds} ms"
                : $"DNS FAILED ({DiagnosticReport.DnsProbe.ErrorMessage})";
            string tcp = DiagnosticReport.TcpProbe is null
                ? "TCP skipped"
                : DiagnosticReport.TcpProbe.Succeeded
                    ? $"TCP:{DiagnosticReport.TcpProbe.Port} OK ({DiagnosticReport.TcpProbe.ElapsedMilliseconds} ms)"
                    : $"TCP:{DiagnosticReport.TcpProbe.Port} FAILED ({DiagnosticReport.TcpProbe.ErrorMessage})";
            string ping = DiagnosticReport.PingProbe is null
                ? "Ping skipped"
                : DiagnosticReport.PingProbe.Succeeded
                    ? $"Ping OK ({DiagnosticReport.PingProbe.RoundtripMilliseconds} ms)"
                    : $"Ping FAILED ({DiagnosticReport.PingProbe.ErrorMessage})";

            return $"{dns} | {tcp} | {ping}";
        }
    }

    public DnsChangeMode TargetDnsMode
    {
        get => _targetDnsMode;
        set
        {
            if (SetField(ref _targetDnsMode, value))
            {
                InvalidateDnsPlan();
                NotifyState();
            }
        }
    }

    public string TargetDnsServersText
    {
        get => _targetDnsServersText;
        set
        {
            if (SetField(ref _targetDnsServersText, value))
            {
                InvalidateDnsPlan();
                NotifyState();
            }
        }
    }

    public DnsRemediationPlan? CurrentDnsPlan { get => _currentDnsPlan; private set => SetField(ref _currentDnsPlan, value); }
    public IReadOnlyList<RemediationPlanItem> DnsPlanItems => CurrentDnsPlan?.PlanItems ?? [];
    public DnsRemediationApplyResult? LastApplyResult { get => _lastApplyResult; private set => SetField(ref _lastApplyResult, value); }
    public DnsRemediationRollbackResult? LastRollbackResult { get => _lastRollbackResult; private set => SetField(ref _lastRollbackResult, value); }
    public DnsConfigurationBackup? LastBackup { get => _lastBackup; private set => SetField(ref _lastBackup, value); }
    public string DnsWorkflowStatusMessage { get => _dnsWorkflowStatusMessage; private set => SetField(ref _dnsWorkflowStatusMessage, value); }
    public bool CanPlanDnsChange => !IsLoading && !IsApplyingDns && SelectedAdapter is not null;
    public bool CanApplyDnsChange => !IsLoading && !IsApplyingDns && CurrentDnsPlan is { CanApply: true };
    public bool CanRollbackDnsChange => !IsLoading && !IsApplyingDns && LastBackup is not null;
    public bool HasDnsPlan => CurrentDnsPlan is not null;
    public bool HasSelectedAdapter => SelectedAdapter is not null;

    public string SelectedAdapterHeaderText => SelectedAdapter is null
        ? "No adapter selected"
        : $"{SelectedAdapter.Name} ({SelectedAdapter.InterfaceType}, {SelectedAdapter.OperationalStatus})";

    public string SelectedAdapterIpDetailsText
    {
        get
        {
            if (SelectedAdapter is null)
                return "Select an adapter row to view IPv4/IPv6, Gateway, DNS servers, and DHCP DNS status.";

            string ipv4 = SelectedAdapter.IPv4Addresses.Count > 0 ? string.Join(", ", SelectedAdapter.IPv4Addresses) : "(none)";
            string gateways = SelectedAdapter.GatewayAddresses.Count > 0 ? string.Join(", ", SelectedAdapter.GatewayAddresses) : "(none)";
            string dns = SelectedAdapter.DnsServerAddresses.Count > 0 ? string.Join(", ", SelectedAdapter.DnsServerAddresses) : "(none)";
            string dhcp = SelectedAdapter.IsDhcpDnsEnabled switch
            {
                true => "Automatic (DHCP)",
                false => "Static",
                null => "Unknown"
            };
            return $"IPv4: {ipv4} | Gateway: {gateways} | DNS ({dhcp}): {dns}";
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
            return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _inventoryCancellation = cts;
        IsLoading = true;
        ErrorMessage = null;
        StatusMessage = "Collecting network adapter inventory…";
        InvalidateDnsPlan();
        NotifyState();

        try
        {
            NetworkInventoryResult result = await _inventoryService.CollectAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            _inventory = result;
            if (result.IsPartial && result.Adapters.Count == 0 && result.Diagnostics.Count > 0)
            {
                ErrorMessage = result.Diagnostics[0].Message;
                StatusMessage = "Network adapter inventory failed.";
            }
            else
            {
                StatusMessage = $"Collected {result.Adapters.Count} adapter(s) ({result.Adapters.Count(a => a.IsUp)} up).";
            }

            ApplyAdapterQuery();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Network inventory refresh canceled (prior snapshot retained).";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Network adapter inventory failed: {ex.Message}";
            StatusMessage = "Network adapter inventory failed.";
        }
        finally
        {
            _inventoryCancellation = null;
            IsLoading = false;
            NotifyState();
        }
    }

    public void CancelRefresh() => _inventoryCancellation?.Cancel();

    public async Task<NetworkDiagnosticReport?> RunDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunningDiagnostics || string.IsNullOrWhiteSpace(DiagnosticHost))
            return null;

        if (!int.TryParse(DiagnosticPortText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
        {
            DiagnosticErrorMessage = "Port must be a valid integer between 1 and 65535.";
            DiagnosticStatusMessage = "Invalid diagnostic parameters.";
            NotifyState();
            return null;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _diagnosticsCancellation = cts;
        IsRunningDiagnostics = true;
        DiagnosticErrorMessage = null;
        DiagnosticStatusMessage = $"Running diagnostics for '{DiagnosticHost.Trim()}'…";
        NotifyState();

        try
        {
            var request = new NetworkDiagnosticRequest(
                HostName: DiagnosticHost.Trim(),
                Port: port,
                IncludeTcpProbe: IncludeTcpProbe,
                IncludePingProbe: IncludePingProbe);

            NetworkDiagnosticReport report = await _diagnosticsService.RunAsync(request, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            DiagnosticReport = report;
            DiagnosticStatusMessage = DiagnosticSummaryText;
            if (report.Diagnostics.Count > 0)
            {
                DiagnosticErrorMessage = string.Join(" | ", report.Diagnostics.Select(d => $"[{d.Code}] {d.Message}"));
            }

            return report;
        }
        catch (OperationCanceledException)
        {
            DiagnosticStatusMessage = "Network diagnostics canceled.";
            return null;
        }
        catch (Exception ex)
        {
            DiagnosticErrorMessage = ex.Message;
            DiagnosticStatusMessage = "Network diagnostics failed.";
            return null;
        }
        finally
        {
            _diagnosticsCancellation = null;
            IsRunningDiagnostics = false;
            NotifyState();
        }
    }

    public void CancelDiagnostics() => _diagnosticsCancellation?.Cancel();

    public async Task<DnsRemediationPlan?> PlanDnsChangeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanPlanDnsChange || SelectedAdapter is null)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _dnsCancellation = cts;
        IsApplyingDns = true;
        InvalidateDnsPlan();
        DnsWorkflowStatusMessage = $"Planning DNS update for '{SelectedAdapter.Name}'…";
        NotifyState();

        try
        {
            string[] servers = TargetDnsMode == DnsChangeMode.AutomaticDhcp
                ? []
                : TargetDnsServersText.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var request = new DnsRemediationRequest(
                SelectedAdapter.Id,
                SelectedAdapter.Name,
                TargetDnsMode,
                servers);

            DnsRemediationPlan plan = await _dnsRemediationService.PlanAsync(request, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            CurrentDnsPlan = plan;
            DnsWorkflowStatusMessage = plan.Summary;
            return plan;
        }
        catch (OperationCanceledException)
        {
            DnsWorkflowStatusMessage = "DNS planning canceled.";
            return null;
        }
        catch (Exception ex)
        {
            DnsWorkflowStatusMessage = $"DNS planning failed: {ex.Message}";
            return null;
        }
        finally
        {
            _dnsCancellation = null;
            IsApplyingDns = false;
            NotifyState();
        }
    }

    public async Task<DnsRemediationApplyResult?> ApplyDnsChangeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyDnsChange || CurrentDnsPlan is null)
            return null;

        DnsRemediationPlan planToApply = CurrentDnsPlan;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _dnsCancellation = cts;
        IsApplyingDns = true;
        DnsWorkflowStatusMessage = $"Applying DNS change to '{planToApply.AdapterName}'…";
        NotifyState();

        try
        {
            DnsRemediationApplyResult result = await _dnsRemediationService.ApplyAsync(planToApply, cts.Token);

            LastApplyResult = result;
            if (result.Backup is not null)
                LastBackup = result.Backup;
            InvalidateDnsPlan();
            if (!cts.IsCancellationRequested)
                await TryRefreshInventorySilentlyAsync(cts.Token);
            DnsWorkflowStatusMessage = result.Summary;
            return result;
        }
        catch (OperationCanceledException)
        {
            InvalidateDnsPlan();
            DnsWorkflowStatusMessage = "DNS apply canceled.";
            return null;
        }
        catch (Exception ex)
        {
            InvalidateDnsPlan();
            DnsWorkflowStatusMessage = $"DNS apply failed: {ex.Message}";
            return null;
        }
        finally
        {
            _dnsCancellation = null;
            IsApplyingDns = false;
            NotifyState();
        }
    }

    public async Task<DnsRemediationRollbackResult?> RollbackDnsChangeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRollbackDnsChange || LastBackup is null)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _dnsCancellation = cts;
        IsApplyingDns = true;
        DnsWorkflowStatusMessage = $"Rolling back DNS configuration on '{LastBackup.AdapterName}'…";
        NotifyState();

        try
        {
            DnsRemediationRollbackResult result = await _dnsRemediationService.RollbackAsync(LastBackup, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            LastRollbackResult = result;
            if (result.RollbackStatus == RemediationRollbackStatus.Succeeded)
                LastBackup = null;
            InvalidateDnsPlan();
            await TryRefreshInventorySilentlyAsync(cts.Token);
            DnsWorkflowStatusMessage = result.Summary;
            return result;
        }
        catch (OperationCanceledException)
        {
            InvalidateDnsPlan();
            DnsWorkflowStatusMessage = "DNS rollback canceled.";
            return null;
        }
        catch (Exception ex)
        {
            InvalidateDnsPlan();
            DnsWorkflowStatusMessage = $"DNS rollback failed: {ex.Message}";
            return null;
        }
        finally
        {
            _dnsCancellation = null;
            IsApplyingDns = false;
            NotifyState();
        }
    }

    public void CancelReadOnlyOperations()
    {
        _inventoryCancellation?.Cancel();
        _diagnosticsCancellation?.Cancel();
    }

    public void CancelAll()
    {
        CancelReadOnlyOperations();
        _dnsCancellation?.Cancel();
    }

    private async Task TryRefreshInventorySilentlyAsync(CancellationToken cancellationToken)
    {
        try
        {
            NetworkInventoryResult refreshed = await _inventoryService.CollectAsync(cancellationToken);
            _inventory = refreshed;
            ApplyAdapterQuery();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Best-effort post-mutation inventory refresh; preserve primary apply/rollback result.
        }
    }

    private void ApplyAdapterQuery()
    {
        IReadOnlyList<NetworkAdapterInfo> source = _inventory?.Adapters ?? [];
        string? previousSelectedId = _selectedAdapter?.Id;

        Adapters = _inventoryService.Query(source, SearchText, SelectedStatusFilter.Status);

        if (previousSelectedId is not null)
        {
            _selectedAdapter = Adapters.FirstOrDefault(a => string.Equals(a.Id, previousSelectedId, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(SelectedAdapter));
        }

        if (_selectedAdapter is null && Adapters.Count > 0)
        {
            _selectedAdapter = Adapters[0];
            OnPropertyChanged(nameof(SelectedAdapter));
        }

        if (!string.Equals(previousSelectedId, _selectedAdapter?.Id, StringComparison.OrdinalIgnoreCase))
            InvalidateDnsPlan();

        NotifyState();
    }

    private void InvalidateDnsPlan()
    {
        if (CurrentDnsPlan is not null)
            CurrentDnsPlan = null;
    }

    private void NotifyState()
    {
        foreach (string prop in new[]
        {
            nameof(HasCollected), nameof(TotalCount), nameof(UpCount), nameof(HasError),
            nameof(HasWarning), nameof(IsEmpty), nameof(HasNoSearchResults), nameof(WarningMessage),
            nameof(CanRunDiagnostics), nameof(HasDiagnosticError), nameof(DiagnosticSummaryText),
            nameof(CanPlanDnsChange), nameof(CanApplyDnsChange), nameof(CanRollbackDnsChange),
            nameof(HasDnsPlan), nameof(DnsPlanItems), nameof(HasSelectedAdapter),
            nameof(SelectedAdapterHeaderText), nameof(SelectedAdapterIpDetailsText)
        })
        {
            OnPropertyChanged(prop);
        }

        RefreshCommand.RaiseCanExecuteChanged();
        CancelRefreshCommand.RaiseCanExecuteChanged();
        RunDiagnosticsCommand.RaiseCanExecuteChanged();
        CancelDiagnosticsCommand.RaiseCanExecuteChanged();
        PlanDnsChangeCommand.RaiseCanExecuteChanged();
        ApplyDnsChangeCommand.RaiseCanExecuteChanged();
        RollbackDnsChangeCommand.RaiseCanExecuteChanged();
    }
}
