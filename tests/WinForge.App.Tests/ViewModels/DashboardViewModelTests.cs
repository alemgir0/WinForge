using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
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

namespace WinForge.App.Tests.ViewModels;

public sealed class DashboardViewModelTests
{
    [Fact]
    public async Task RefreshAllAsync_CapturesLoadingReadyEmptyAccessLimitedErrorAndStaleStates()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var printerGate = new TaskCompletionSource<IReadOnlyList<PrinterQueueInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);

        string? navigatedModule = null;
        var vm = new DashboardViewModel(
            new PrinterInventoryService(new AsyncPrinterProvider(_ => printerGate.Task)),
            new InstalledApplicationInventoryService(new FakeAppProvider(new ApplicationInventoryResult([], [], now))), // Empty
            new NetworkInventoryService(new ThrowingNetworkProvider(new InvalidOperationException("Adapter enumeration failed"))), // Error
            new SystemInventoryService(new FakeSystemProvider(new SystemInventorySnapshot(
                "TESTPC", "Windows 11", 26100, "Pro", "X64", "CPU", 8, 16_000_000_000, 8_000_000_000,
                TimeSpan.FromHours(1),
                IsAdministrator: false,
                Volumes: [new DiskVolumeInfo("C:", @"C:\", "Fixed", "NTFS", "OS", true, 500_000_000_000, 200_000_000_000)],
                KeyServices: [],
                IsPartial: false,
                Diagnostics: [],
                CollectedAtUtc: now))), // AccessLimited (non-admin)
            new WindowsTweakService(new FakeTweakProvider(isAdmin: true)), // Ready
            new LogsQueryService(new FakeLogsProvider()), // Empty or Ready (1 warning -> Ready)
            navigateToModule: m => navigatedModule = m,
            utcNowProvider: () => now,
            staleThreshold: TimeSpan.FromMinutes(5));

        Task refreshTask = vm.RefreshAllAsync();
        Assert.True(vm.IsLoading);
        Assert.Equal(DashboardCardState.Loading, vm.PrintersCard.State);

        printerGate.SetResult([new PrinterQueueInfo { Name = "Canon MF750C", IsDefault = true }]);
        await refreshTask;

        Assert.False(vm.IsLoading);
        Assert.Equal(DashboardCardState.Ready, vm.PrintersCard.State);
        Assert.Equal(DashboardCardState.Empty, vm.AppsCard.State);
        Assert.Equal(DashboardCardState.Error, vm.NetworkCard.State);
        Assert.True(vm.NetworkCard.HasError);
        Assert.Equal(DashboardCardState.AccessLimited, vm.SystemCard.State);
        Assert.Equal(DashboardCardState.Ready, vm.WindowsCard.State);
        Assert.Equal(DashboardCardState.Ready, vm.LogsCard.State);

        // Card navigation command routes cleanly to expected module tab
        vm.LogsCard.OpenModuleCommand.Execute(null);
        Assert.Equal("Logs", navigatedModule);

        // Advance clock past 5-minute threshold -> Ready/Empty/AccessLimited become Stale; Error remains Error
        now = now.AddMinutes(6);
        bool anyStale = vm.EvaluateStaleness();
        Assert.True(anyStale);
        Assert.True(vm.HasStaleCards);
        Assert.Equal(DashboardCardState.Stale, vm.PrintersCard.State);
        Assert.Equal(DashboardCardState.Stale, vm.AppsCard.State);
        Assert.Equal(DashboardCardState.Error, vm.NetworkCard.State);
    }

    [Fact]
    public async Task RefreshAllAsync_CancelStopsInFlightRefreshCleanly()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new DashboardViewModel(
            new PrinterInventoryService(new AsyncPrinterProvider(async ct =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return [];
            })),
            new InstalledApplicationInventoryService(new FakeInstalledApplicationInventoryProvider()),
            new NetworkInventoryService(new StubNetworkProvider()),
            new SystemInventoryService(new FakeSystemProvider(new SystemInventorySnapshot(
                "PC", "Windows 11", 26100, "Pro", "X64", "CPU", 4, 8_000_000_000, 4_000_000_000,
                TimeSpan.FromMinutes(10), true, [], [], false, [], DateTimeOffset.UtcNow))),
            new WindowsTweakService(new FakeTweakProvider(isAdmin: true)),
            new LogsQueryService(new FakeLogsProvider()));

        Task refreshTask = vm.RefreshAllAsync();
        await started.Task;
        vm.CancelRefreshCommand.Execute(null);
        await refreshTask;

        Assert.False(vm.IsLoading);
        Assert.False(vm.HasLoadedOnce);
        Assert.Equal("Dashboard refresh cancelled.", vm.OverallStatusText);
        Assert.NotEqual(DashboardCardState.Error, vm.PrintersCard.State);
    }

    [Fact]
    public async Task RefreshAllAsync_SecondRefreshCancelRestoresPreviousCardHeadlineAndErrorState()
    {
        int printerCallCount = 0;
        var secondRefreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var vm = new DashboardViewModel(
            new PrinterInventoryService(new AsyncPrinterProvider(async ct =>
            {
                printerCallCount++;
                if (printerCallCount == 1)
                    return [new PrinterQueueInfo { Name = "Printer1", IsDefault = true }];

                secondRefreshStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return [];
            })),
            new InstalledApplicationInventoryService(new FakeInstalledApplicationInventoryProvider()),
            new NetworkInventoryService(new ThrowingNetworkProvider(new InvalidOperationException("Previous net fault"))),
            new SystemInventoryService(new FakeSystemProvider(new SystemInventorySnapshot(
                "PC", "Windows 11", 26100, "Pro", "X64", "CPU", 4, 8_000_000_000, 4_000_000_000,
                TimeSpan.FromMinutes(10), true, [new DiskVolumeInfo("C:", @"C:\", "Fixed", "NTFS", "OS", true, 100, 50)], [], false, [], DateTimeOffset.UtcNow))),
            new WindowsTweakService(new FakeTweakProvider(isAdmin: true)),
            new LogsQueryService(new FakeLogsProvider()));

        await vm.RefreshAllAsync();
        Assert.True(vm.HasLoadedOnce);
        string initialPrinterHeadline = vm.PrintersCard.Headline;
        Assert.Equal(DashboardCardState.Error, vm.NetworkCard.State);
        string? initialNetworkError = vm.NetworkCard.ErrorMessage;
        Assert.Contains("Previous net fault", initialNetworkError ?? "", StringComparison.Ordinal);

        Task secondTask = vm.RefreshAllAsync();
        await secondRefreshStarted.Task;
        vm.CancelRefreshCommand.Execute(null);
        await secondTask;

        Assert.Equal(DashboardCardState.Ready, vm.PrintersCard.State);
        Assert.Equal(initialPrinterHeadline, vm.PrintersCard.Headline);
        Assert.Equal(DashboardCardState.Error, vm.NetworkCard.State);
        Assert.Equal(initialNetworkError, vm.NetworkCard.ErrorMessage);
    }

    [Fact]
    public async Task RefreshAllAsync_CancelAfterStalePreservesStaleStateAndBanner()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        int printerCallCount = 0;
        var secondRefreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var vm = new DashboardViewModel(
            new PrinterInventoryService(new AsyncPrinterProvider(async ct =>
            {
                printerCallCount++;
                if (printerCallCount == 1)
                    return [new PrinterQueueInfo { Name = "Printer1", IsDefault = true }];

                secondRefreshStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return [];
            })),
            new InstalledApplicationInventoryService(new FakeInstalledApplicationInventoryProvider()),
            new NetworkInventoryService(new StubNetworkProvider()),
            new SystemInventoryService(new FakeSystemProvider(new SystemInventorySnapshot(
                "PC", "Windows 11", 26100, "Pro", "X64", "CPU", 4, 8_000_000_000, 4_000_000_000,
                TimeSpan.FromMinutes(10), true, [new DiskVolumeInfo("C:", @"C:\", "Fixed", "NTFS", "OS", true, 100, 50)], [], false, [], now))),
            new WindowsTweakService(new FakeTweakProvider(isAdmin: true)),
            new LogsQueryService(new FakeLogsProvider()),
            utcNowProvider: () => now,
            staleThreshold: TimeSpan.FromMinutes(5));

        await vm.RefreshAllAsync();
        now = now.AddMinutes(6);
        Assert.True(vm.EvaluateStaleness());
        Assert.Equal(DashboardCardState.Stale, vm.PrintersCard.State);
        Assert.True(vm.HasStaleCards);

        Task secondTask = vm.RefreshAllAsync();
        await secondRefreshStarted.Task;
        vm.CancelRefreshCommand.Execute(null);
        await secondTask;

        Assert.Equal(DashboardCardState.Stale, vm.PrintersCard.State);
        Assert.True(vm.HasStaleCards);
        Assert.Equal("Dashboard refresh cancelled.", vm.OverallStatusText);
    }

    [Fact]
    public async Task RefreshAllAsync_ClassifiesEmptyPartialSystemAndWindowsAsError()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var vm = new DashboardViewModel(
            new PrinterInventoryService(new AsyncPrinterProvider(_ => Task.FromResult<IReadOnlyList<PrinterQueueInfo>>([]))),
            new InstalledApplicationInventoryService(new FakeAppProvider(new ApplicationInventoryResult([], [], now))),
            new NetworkInventoryService(new StubNetworkProvider()),
            new SystemInventoryService(new FakeSystemProvider(new SystemInventorySnapshot(
                "PC", "Windows", 0, "Unknown", "X64", "Unknown", 0, 0, 0,
                TimeSpan.Zero, false, [], [], IsPartial: true,
                Diagnostics: [new SystemInventoryDiagnostic("SystemInventoryFailed", "WMI crashed")],
                CollectedAtUtc: now))),
            new WindowsTweakService(new EmptyPartialTweakProvider()),
            new LogsQueryService(new FakeLogsProvider()));

        await vm.RefreshAllAsync();

        Assert.Equal(DashboardCardState.Error, vm.SystemCard.State);
        Assert.Equal("WMI crashed", vm.SystemCard.ErrorMessage);
        Assert.Equal(DashboardCardState.Error, vm.WindowsCard.State);
        Assert.Equal("Registry hive inaccessible", vm.WindowsCard.ErrorMessage);
    }

    [Fact]
    public async Task RefreshAllAsync_TruncatedZeroLogsReportsIncompleteScan()
    {
        var now = new DateTimeOffset(2026, 12, 4, 16, 0, 0, TimeSpan.Zero);
        DashboardViewModel vm = CreateDashboardWithLogs(new FakeLogsProvider(returnsEntry: false, isTruncated: true), () => now);

        await vm.RefreshAllAsync();

        Assert.Equal("Partial", vm.LogsCard.StateLabel);
        Assert.Equal("Log scan incomplete", vm.LogsCard.Headline);
        Assert.Contains("200", vm.LogsCard.Detail, StringComparison.Ordinal);
        Assert.Contains("1 partial", vm.OverallStatusText, StringComparison.Ordinal);

        now += DashboardViewModel.DefaultStaleThreshold;
        Assert.True(vm.EvaluateStaleness());
        Assert.Equal(DashboardCardState.Stale, vm.LogsCard.State);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await vm.RefreshAllAsync(canceled.Token);
        Assert.Equal(DashboardCardState.Stale, vm.LogsCard.State);
        Assert.Equal("Log scan incomplete", vm.LogsCard.Headline);
        Assert.Equal("Dashboard refresh cancelled.", vm.OverallStatusText);

        now -= DashboardViewModel.DefaultStaleThreshold;
        Assert.False(vm.EvaluateStaleness());
        Assert.Equal(DashboardCardState.Partial, vm.LogsCard.State);
    }

    [Fact]
    public async Task RefreshAllAsync_CompletedZeroLogsReportsNoWarningsOrErrors()
    {
        DashboardViewModel vm = CreateDashboardWithLogs(new FakeLogsProvider(returnsEntry: false));

        await vm.RefreshAllAsync();

        Assert.Equal(DashboardCardState.Empty, vm.LogsCard.State);
        Assert.Equal("0 recent warnings/errors", vm.LogsCard.Headline);
        Assert.Equal("No Warning/Error/Critical logs in the last 24 hours.", vm.LogsCard.Detail);
    }

    [Theory]
    [InlineData(false, "Log scan incomplete")]
    [InlineData(true, "1 recent warning/error(s) found in partial scan")]
    public async Task RefreshAllAsync_UnavailableLogSourceRemainsPartial(bool returnsEntry, string headline)
    {
        DashboardViewModel vm = CreateDashboardWithLogs(new FakeLogsProvider(returnsEntry, hasUnavailableSource: true));

        await vm.RefreshAllAsync();

        Assert.Equal(DashboardCardState.Partial, vm.LogsCard.State);
        Assert.Equal(headline, vm.LogsCard.Headline);
        Assert.Contains("unavailable", vm.LogsCard.Detail, StringComparison.Ordinal);
        Assert.Contains("1 partial", vm.OverallStatusText, StringComparison.Ordinal);
    }

    private static DashboardViewModel CreateDashboardWithLogs(ILogsProvider logs, Func<DateTimeOffset>? utcNowProvider = null) =>
        new(
            new PrinterInventoryService(new AsyncPrinterProvider(_ => Task.FromResult<IReadOnlyList<PrinterQueueInfo>>([]))),
            new InstalledApplicationInventoryService(new FakeAppProvider(new ApplicationInventoryResult([], [], DateTimeOffset.UtcNow))),
            new NetworkInventoryService(new StubNetworkProvider()),
            new SystemInventoryService(new FakeSystemProvider(new SystemInventorySnapshot(
                "PC", "Windows", 0, "Unknown", "X64", "Unknown", 0, 0, 0,
                TimeSpan.Zero, false, [], [], false, [], DateTimeOffset.UtcNow))),
            new WindowsTweakService(new FakeTweakProvider(isAdmin: true)),
            new LogsQueryService(logs),
            utcNowProvider: utcNowProvider);

    private sealed class EmptyPartialTweakProvider : IWindowsTweakProvider
    {
        public Task<WindowsTweakDetectionResult> DetectAsync(
            IReadOnlyList<WindowsTweakDefinition> catalog,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new WindowsTweakDetectionResult(
                new WindowsEnvironmentContext(26100, "Pro", false),
                [],
                IsPartial: true,
                [new WindowsConfigDiagnostic("DetectFailed", "Registry hive inaccessible")],
                DateTimeOffset.UtcNow));
        }

        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class AsyncPrinterProvider(Func<CancellationToken, Task<IReadOnlyList<PrinterQueueInfo>>> handler) : IPrinterInventoryProvider
    {
        public Task<IReadOnlyList<PrinterQueueInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
            handler(cancellationToken);
    }

    private sealed class FakeAppProvider(ApplicationInventoryResult result) : IInstalledApplicationInventoryProvider
    {
        public Task<ApplicationInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class ThrowingNetworkProvider(Exception ex) : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<NetworkInventoryResult>(ex);
    }

    private sealed class StubNetworkProvider : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NetworkInventoryResult([], false, [], DateTimeOffset.UtcNow));
    }

    private sealed class FakeSystemProvider(SystemInventorySnapshot snapshot) : ISystemInventoryProvider
    {
        public Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);
    }

    private sealed class FakeTweakProvider(bool isAdmin) : IWindowsTweakProvider
    {
        public Task<WindowsTweakDetectionResult> DetectAsync(
            IReadOnlyList<WindowsTweakDefinition> catalog,
            CancellationToken cancellationToken = default)
        {
            var env = new WindowsEnvironmentContext(26100, "Pro", isAdmin);
            var states = catalog.Select(d => new TweakDetectionState(d, TweakComplianceStatus.NotApplied, true, null, [])).ToArray();
            return Task.FromResult(new WindowsTweakDetectionResult(env, states, false, [], DateTimeOffset.UtcNow));
        }

        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeLogsProvider(
        bool returnsEntry = true, bool isTruncated = false, bool hasUnavailableSource = false) : ILogsProvider
    {
        public IReadOnlyList<LogSourceDescriptor> GetAvailableSources() => [];

        public Task<LogQueryResult> QueryAsync(LogQueryRequest request, CancellationToken cancellationToken = default)
        {
            var statuses = new List<LogSourceStatus>
            {
                new(LogSourceKind.WinForgeAudit, "Audit", LogSourceAccessStatus.Available, returnsEntry ? 1 : 0, isTruncated)
            };
            if (hasUnavailableSource)
                statuses.Add(new(LogSourceKind.WindowsEventSystem, "System", LogSourceAccessStatus.Unavailable, 0, false));

            return Task.FromResult(new LogQueryResult(
                Entries: returnsEntry ? [new("l1", DateTimeOffset.UtcNow, LogSourceKind.WinForgeAudit, "App", LogSeverity.Warning, 1, "Warn")] : [],
                SourceStatuses: statuses,
                IsTruncated: isTruncated,
                TotalScanned: isTruncated ? 200 : 1,
                IsElevated: true,
                QueriedAtUtc: DateTimeOffset.UtcNow,
                Warnings: []));
        }
    }
}
