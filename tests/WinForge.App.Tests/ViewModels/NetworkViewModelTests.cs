using WinForge.App.ViewModels;
using WinForge.Core.Network;
using WinForge.Core.Remediation;
using WinForge.Modules.Network;

namespace WinForge.App.Tests.ViewModels;

public sealed class NetworkViewModelTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RefreshSearchFilterAndPartialWarning_WorkDeterministically()
    {
        var adapters = new[]
        {
            MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]),
            MakeAdapter("{2}", "Wi-Fi", false, ["10.0.0.8"])
        };
        var vm = CreateViewModel(new FakeInventoryProvider(new NetworkInventoryResult(
            adapters,
            IsPartial: true,
            [new NetworkInventoryDiagnostic("Partial", "One adapter property unreadable")],
            FixedNow)));

        await vm.RefreshAsync();

        Assert.True(vm.HasCollected);
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal(1, vm.UpCount);
        Assert.True(vm.HasWarning);
        Assert.Equal(2, vm.Adapters.Count);
        Assert.Equal("Ethernet", vm.SelectedAdapter?.Name);

        vm.SelectedStatusFilter = vm.StatusFilterOptions.Single(o => o.Status == NetworkAdapterFilterStatus.Down);
        Assert.Single(vm.Adapters);
        Assert.Equal("Wi-Fi", vm.Adapters[0].Name);

        vm.SearchText = "192.168.1.50";
        Assert.True(vm.HasNoSearchResults);
    }

    [Fact]
    public async Task RefreshCanceled_RetainsPriorSnapshot()
    {
        var adapter = MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]);
        var provider = new SequenceInventoryProvider(
            new NetworkInventoryResult([adapter], false, [], FixedNow));
        var vm = CreateViewModel(provider);

        await vm.RefreshAsync();
        Assert.Single(vm.Adapters);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await vm.RefreshAsync(cts.Token);

        Assert.Single(vm.Adapters);
        Assert.Contains("canceled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DiagnosticsAndDnsWorkflow_EnforcesCanApplyAndRollbackGating()
    {
        var adapter = MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]);
        var vm = CreateViewModel(new FakeInventoryProvider(new NetworkInventoryResult([adapter], false, [], FixedNow)), canApplyPlan: false);

        await vm.RefreshAsync();
        var report = await vm.RunDiagnosticsAsync();
        Assert.NotNull(report);
        Assert.Contains("DNS OK", vm.DiagnosticSummaryText);

        // Non-applicable plan keeps Apply disabled
        var blockedPlan = await vm.PlanDnsChangeAsync();
        Assert.NotNull(blockedPlan);
        Assert.False(blockedPlan.CanApply);
        Assert.False(vm.CanApplyDnsChange);
        Assert.False(vm.ApplyDnsChangeCommand.CanExecute(null));

        // Applicable plan enables Apply, and successful apply captures backup for Rollback
        var applicableVm = CreateViewModel(new FakeInventoryProvider(new NetworkInventoryResult([adapter], false, [], FixedNow)), canApplyPlan: true);
        await applicableVm.RefreshAsync();
        var goodPlan = await applicableVm.PlanDnsChangeAsync();
        Assert.True(goodPlan?.CanApply);
        Assert.True(applicableVm.ApplyDnsChangeCommand.CanExecute(null));
        Assert.False(applicableVm.RollbackDnsChangeCommand.CanExecute(null));

        var applied = await applicableVm.ApplyDnsChangeAsync();
        Assert.True(applied?.ApiSucceeded);
        Assert.True(applicableVm.RollbackDnsChangeCommand.CanExecute(null));

        var rolledBack = await applicableVm.RollbackDnsChangeAsync();
        Assert.Equal(RemediationRollbackStatus.Succeeded, rolledBack?.RollbackStatus);
        Assert.False(applicableVm.RollbackDnsChangeCommand.CanExecute(null));
    }

    [Fact]
    public async Task DnsPlanInvalidation_OnFilterSelectionChangeApplyRollbackAndRefresh_WorksDeterministically()
    {
        var adapters = new[]
        {
            MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]),
            MakeAdapter("{2}", "Wi-Fi", false, ["10.0.0.8"])
        };
        var vm = CreateViewModel(new FakeInventoryProvider(new NetworkInventoryResult(adapters, false, [], FixedNow)), canApplyPlan: true);

        await vm.RefreshAsync();
        Assert.NotNull(await vm.PlanDnsChangeAsync());
        Assert.True(vm.HasDnsPlan);
        Assert.True(vm.CanApplyDnsChange);
        Assert.NotEmpty(vm.DnsPlanItems);
        Assert.Contains("IPv4: 192.168.1.50", vm.SelectedAdapterIpDetailsText);

        // Changing status filter changes SelectedAdapter from Ethernet to Wi-Fi and invalidates CurrentDnsPlan.
        vm.SelectedStatusFilter = vm.StatusFilterOptions.Single(o => o.Status == NetworkAdapterFilterStatus.Down);
        Assert.Equal("Wi-Fi", vm.SelectedAdapter?.Name);
        Assert.Null(vm.CurrentDnsPlan);
        Assert.False(vm.CanApplyDnsChange);

        // Plan + Apply invalidates stale CurrentDnsPlan afterwards.
        Assert.NotNull(await vm.PlanDnsChangeAsync());
        Assert.NotNull(await vm.ApplyDnsChangeAsync());
        Assert.Null(vm.CurrentDnsPlan);
        Assert.False(vm.CanApplyDnsChange);
        Assert.True(vm.CanRollbackDnsChange);

        // Refresh invalidates CurrentDnsPlan as well.
        Assert.NotNull(await vm.PlanDnsChangeAsync());
        await vm.RefreshAsync();
        Assert.Null(vm.CurrentDnsPlan);
    }

    [Fact]
    public async Task CancelReadOnlyOperations_DoesNotCancelInFlightDnsApply()
    {
        var adapter = MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]);
        var gateProvider = new GatedDnsProvider();
        var vm = new NetworkViewModel(
            new NetworkInventoryService(new FakeInventoryProvider(new NetworkInventoryResult([adapter], false, [], FixedNow)), () => FixedNow),
            new NetworkDiagnosticsService(new FakeDiagnosticsProvider(), () => FixedNow),
            new NetworkDnsRemediationService(gateProvider));

        await vm.RefreshAsync();
        Assert.NotNull(await vm.PlanDnsChangeAsync());

        Task<DnsRemediationApplyResult?> applyTask = vm.ApplyDnsChangeAsync();
        await gateProvider.EnteredApply.Task;

        vm.CancelReadOnlyOperations();
        gateProvider.ReleaseApply.TrySetResult();

        DnsRemediationApplyResult? result = await applyTask;
        Assert.NotNull(result);
        Assert.True(result.ApiSucceeded);
        Assert.False(gateProvider.ApplyWasCanceled);
    }

    [Fact]
    public async Task ProviderExceptions_AreContainedGracefullyAcrossOperations()
    {
        var adapter = MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]);
        var throwingVm = new NetworkViewModel(
            new NetworkInventoryService(new ThrowingInventoryProvider(), () => FixedNow),
            new NetworkDiagnosticsService(new ThrowingDiagnosticsProvider(), () => FixedNow),
            new NetworkDnsRemediationService(new FakeDnsProvider(canApply: true)));

        await throwingVm.RefreshAsync();
        Assert.False(throwingVm.IsLoading);
        Assert.True(throwingVm.HasError);

        var diagReport = await throwingVm.RunDiagnosticsAsync();
        Assert.NotNull(diagReport);
        Assert.False(diagReport.DnsProbe.Succeeded);
        Assert.False(throwingVm.IsRunningDiagnostics);
        Assert.True(throwingVm.HasDiagnosticError);

        var dnsThrowingVm = new NetworkViewModel(
            new NetworkInventoryService(new FakeInventoryProvider(new NetworkInventoryResult([adapter], false, [], FixedNow)), () => FixedNow),
            new NetworkDiagnosticsService(new FakeDiagnosticsProvider(), () => FixedNow),
            new NetworkDnsRemediationService(new ThrowingDnsProvider()));
        await dnsThrowingVm.RefreshAsync();
        var failedPlan = await dnsThrowingVm.PlanDnsChangeAsync();
        Assert.NotNull(failedPlan);
        Assert.False(failedPlan.CanApply);
        Assert.False(dnsThrowingVm.CanApplyDnsChange);
        Assert.False(dnsThrowingVm.IsApplyingDns);
        Assert.Contains("failed", dnsThrowingVm.DnsWorkflowStatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class GatedDnsProvider : INetworkDnsRemediationProvider
    {
        public TaskCompletionSource EnteredApply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseApply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ApplyWasCanceled { get; private set; }

        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default)
        {
            var backup = new DnsConfigurationBackup(request.AdapterId, request.AdapterName, true, [], FixedNow);
            return Task.FromResult(new DnsRemediationPlan(
                request.AdapterId, request.AdapterName, request.Mode, request.TargetDnsServers,
                CanApply: true, RequiresElevation: true, ValidationErrors: [],
                PlanItems: [new RemediationPlanItem { Layer = "IPv4 DNS", SettingName = "Mode", CurrentValue = "DHCP", TargetValue = "Static", Action = RemediationAction.Update }],
                BackupPreview: backup,
                Summary: "Ready"));
        }

        public async Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default)
        {
            EnteredApply.TrySetResult();
            await ReleaseApply.Task.WaitAsync(cancellationToken);
            ApplyWasCanceled = cancellationToken.IsCancellationRequested;
            return new DnsRemediationApplyResult(
                true, RemediationVerificationStatus.Succeeded, plan.TargetDnsServers, false,
                RemediationRollbackStatus.Available, plan.BackupPreview, 0, "Applied", []);
        }

        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DnsRemediationRollbackResult(true, RemediationVerificationStatus.Succeeded, backup.PreviousDnsServers, backup.WasDhcpDns, RemediationRollbackStatus.Succeeded, 0, "Rolled back", []));
    }

    private sealed class ThrowingInventoryProvider : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Inventory failure");
    }

    private sealed class ThrowingDiagnosticsProvider : INetworkDiagnosticsProvider
    {
        public Task<NetworkDiagnosticReport> RunDiagnosticsAsync(NetworkDiagnosticRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Diagnostics failure");
    }

    private sealed class ThrowingDnsProvider : INetworkDnsRemediationProvider
    {
        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Plan failure");

        public Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Apply failure");

        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Rollback failure");
    }

    private static NetworkViewModel CreateViewModel(INetworkInventoryProvider inventoryProvider, bool canApplyPlan = true) =>
        new(
            new NetworkInventoryService(inventoryProvider, () => FixedNow),
            new NetworkDiagnosticsService(new FakeDiagnosticsProvider(), () => FixedNow),
            new NetworkDnsRemediationService(new FakeDnsProvider(canApplyPlan)));

    private static NetworkAdapterInfo MakeAdapter(string id, string name, bool isUp, string[] ipv4) =>
        new(id, name, $"{name} NIC", "Ethernet", isUp ? "Up" : "Down", isUp, 1_000_000_000, "00-11-22-33-44-55",
            true, ipv4, [], [], ["192.168.1.1"]);

    private sealed class FakeInventoryProvider(NetworkInventoryResult result) : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class SequenceInventoryProvider(NetworkInventoryResult first) : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(first);
        }
    }

    private sealed class FakeDiagnosticsProvider : INetworkDiagnosticsProvider
    {
        public Task<NetworkDiagnosticReport> RunDiagnosticsAsync(NetworkDiagnosticRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new NetworkDiagnosticReport(
                request.HostName,
                FixedNow,
                new DnsResolutionProbeResult(request.HostName, true, ["20.1.2.3"], 8),
                new TcpConnectivityProbeResult(request.HostName, request.Port, true, 12, "20.1.2.3:443"),
                new PingProbeResult(request.HostName, true, "Success", 15, "20.1.2.3"),
                []));
    }

    private sealed class FakeDnsProvider(bool canApply) : INetworkDnsRemediationProvider
    {
        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default)
        {
            var backup = new DnsConfigurationBackup(request.AdapterId, request.AdapterName, true, [], FixedNow);
            return Task.FromResult(new DnsRemediationPlan(
                request.AdapterId, request.AdapterName, request.Mode, request.TargetDnsServers,
                CanApply: canApply,
                RequiresElevation: true,
                ValidationErrors: canApply ? [] : ["Administrator privileges required."],
                PlanItems:
                [
                    new RemediationPlanItem
                    {
                        Layer = "IPv4 DNS",
                        SettingName = "DNS Assignment Mode",
                        CurrentValue = "Automatic (DHCP)",
                        TargetValue = "Static",
                        Action = RemediationAction.Update
                    }
                ],
                BackupPreview: backup,
                Summary: canApply ? "Ready" : "Elevation required"));
        }

        public Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DnsRemediationApplyResult(
                true, RemediationVerificationStatus.Succeeded, plan.TargetDnsServers, false,
                RemediationRollbackStatus.Available, plan.BackupPreview, 0, "Applied", []));

        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DnsRemediationRollbackResult(
                true, RemediationVerificationStatus.Succeeded, backup.PreviousDnsServers, backup.WasDhcpDns,
                RemediationRollbackStatus.Succeeded, 0, "Rolled back", []));
    }

    [Fact]
    public async Task ApplyDnsChangeAsync_WhenCanceledMidApplyReturningBackup_PreservesLastBackupForRollback()
    {
        using var cts = new CancellationTokenSource();
        var adapter = MakeAdapter("{1}", "Ethernet", true, ["192.168.1.50"]);
        var vm = new NetworkViewModel(
            new NetworkInventoryService(new FakeInventoryProvider(new NetworkInventoryResult([adapter], false, [], FixedNow)), () => FixedNow),
            new NetworkDiagnosticsService(new FakeDiagnosticsProvider(), () => FixedNow),
            new NetworkDnsRemediationService(new MidCancelDnsProvider(cts)));

        await vm.RefreshAsync();
        Assert.NotNull(await vm.PlanDnsChangeAsync());

        DnsRemediationApplyResult? result = await vm.ApplyDnsChangeAsync(cts.Token);
        Assert.NotNull(result);
        Assert.True(vm.CanRollbackDnsChange);
        Assert.NotNull(vm.LastBackup);
        Assert.Same(result, vm.LastApplyResult);
    }

    private sealed class MidCancelDnsProvider(CancellationTokenSource ctsToCancel) : INetworkDnsRemediationProvider
    {
        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DnsRemediationPlan(
                request.AdapterId, request.AdapterName, request.Mode, request.TargetDnsServers,
                true, true, [], [],
                new DnsConfigurationBackup(request.AdapterId, request.AdapterName, true, [], FixedNow),
                "Ready"));

        public Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default)
        {
            ctsToCancel.Cancel();
            return Task.FromResult(new DnsRemediationApplyResult(
                false,
                RemediationVerificationStatus.Partial,
                plan.TargetDnsServers,
                false,
                RemediationRollbackStatus.Available,
                plan.BackupPreview,
                -1,
                "Canceled after mutation",
                [new("ApplyCanceled", "Mid-apply canceled.", plan.AdapterId)]));
        }

        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DnsRemediationRollbackResult(
                true, RemediationVerificationStatus.Succeeded, backup.PreviousDnsServers, backup.WasDhcpDns,
                RemediationRollbackStatus.Succeeded, 0, "Rolled back", []));
    }
}
