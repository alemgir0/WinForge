using WinForge.App.ViewModels;
using WinForge.Core.SystemHealth;
using WinForge.Modules.SystemHealth;

namespace WinForge.App.Tests.ViewModels;

public sealed class SystemViewModelTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RefreshFilterPlanInvalidationAndCancelReadOnly_WorkDeterministically()
    {
        var snap = new SystemInventorySnapshot(
            "TESTPC", "Windows 11", 26100, "Pro", "X64", "CPU", 8,
            16_000_000_000, 8_000_000_000, TimeSpan.FromHours(2), false,
            [new DiskVolumeInfo("C:\\", "C:\\", "Fixed", "NTFS", "OS", true, 500_000, 200_000)],
            [
                new WindowsServiceHealthInfo("Spooler", "Print Spooler", "Stopped", "Manual", null, true, false, "Down"),
                new WindowsServiceHealthInfo("EventLog", "Windows Event Log", "Running", "Automatic", 100, true, true)
            ],
            false, [], FixedNow);

        var gateProvider = new GatedMaintenanceProvider();
        var vm = new SystemViewModel(
            new SystemInventoryService(new FakeInventoryProvider(snap), () => FixedNow),
            new SystemMaintenanceService(gateProvider, () => FixedNow));

        await vm.RefreshAsync();
        Assert.True(vm.HasCollected);
        Assert.Single(vm.Volumes);
        Assert.Equal(2, vm.Services.Count);

        vm.UnhealthyOnly = true;
        Assert.Equal(["Spooler"], vm.Services.Select(s => s.ServiceName));

        var plan = await vm.PlanCleanupAsync();
        Assert.NotNull(plan);
        Assert.True(vm.HasCleanupPlan);
        Assert.True(vm.CanExecuteCleanup);

        // Changing scope invalidates CurrentCleanupPlan.
        vm.SelectedScopeOption = vm.ScopeOptions[2];
        Assert.Null(vm.CurrentCleanupPlan);
        Assert.False(vm.CanExecuteCleanup);

        // Re-plan, start execute, and ensure CancelReadOnlyOperations does NOT cancel in-flight temp cleanup.
        Assert.NotNull(await vm.PlanCleanupAsync());
        Task<TempCleanupResult?> execTask = vm.ExecuteCleanupAsync();
        await gateProvider.EnteredExecute.Task;

        vm.CancelReadOnlyOperations();
        gateProvider.ReleaseExecute.TrySetResult();

        TempCleanupResult? execRes = await execTask;
        Assert.NotNull(execRes);
        Assert.True(execRes.Succeeded);
        Assert.False(gateProvider.ExecuteCanceled);
        Assert.Null(vm.CurrentCleanupPlan);
    }

    private sealed class FakeInventoryProvider(SystemInventorySnapshot snap) : ISystemInventoryProvider
    {
        public Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default) => Task.FromResult(snap);
    }

    private sealed class GatedMaintenanceProvider : ISystemMaintenanceProvider
    {
        public TaskCompletionSource EnteredExecute { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseExecute { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ExecuteCanceled { get; private set; }

        public Task<TempCleanupPlan> PlanTempCleanupAsync(TempCleanupPlanRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TempCleanupPlan(
                request.Scope, request.MinimumAgeDays, FixedNow.AddDays(-7), true, [],
                [new TempCleanupTargetPreview("User Temp", @"C:\Temp", true, true, false, 2, 2048, 0)],
                2048, 2, "Ready"));

        public async Task<TempCleanupResult> ExecuteTempCleanupAsync(TempCleanupPlan plan, CancellationToken cancellationToken = default)
        {
            EnteredExecute.TrySetResult();
            await ReleaseExecute.Task.WaitAsync(cancellationToken);
            ExecuteCanceled = cancellationToken.IsCancellationRequested;
            return new TempCleanupResult(true, false, 2, 2048, 0, 0, [], "Deleted 2 files", FixedNow);
        }

        public Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind kind, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemIntegrityCheckResult(kind, false, false, true, null, "Elevation required", null, [], FixedNow));
    }
}
