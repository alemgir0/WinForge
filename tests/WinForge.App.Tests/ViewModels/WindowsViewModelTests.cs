using WinForge.App.ViewModels;
using WinForge.Core.Remediation;
using WinForge.Core.WindowsConfig;
using WinForge.Modules.Windows;

namespace WinForge.App.Tests.ViewModels;

public sealed class WindowsViewModelTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DetectPresetPlanApplyRollbackAndInvalidation_WorkDeterministically()
    {
        var provider = new FakeTweakProvider();
        var vm = new WindowsViewModel(new WindowsTweakService(provider, () => FixedNow));

        await vm.RefreshAsync();
        Assert.True(vm.HasCollected);
        Assert.Equal(WindowsTweakCatalog.AllTweaks.Count, vm.TotalCount);

        vm.ApplyPreset("Developer");
        Assert.Equal(6, vm.SelectedCount);
        Assert.Null(vm.CurrentPlan);

        var plan = await vm.PlanSelectedAsync();
        Assert.NotNull(plan);
        Assert.True(vm.CanApply);

        // Toggling a tweak item invalidates CurrentPlan immediately.
        vm.FilteredTweaks[0].IsSelected = !vm.FilteredTweaks[0].IsSelected;
        Assert.Null(vm.CurrentPlan);
        Assert.False(vm.CanApply);

        // Plan + Apply -> backups retained, plan invalidated -> Rollback clears backups.
        vm.ApplyPreset("Performance");
        Assert.NotNull(await vm.PlanSelectedAsync());
        Task<WindowsTweakApplyResult?> applyTask = vm.ApplyPlannedAsync();
        await provider.EnteredApply.Task;

        vm.CancelReadOnlyOperations();
        provider.ReleaseApply.TrySetResult();

        var applyResult = await applyTask;
        Assert.NotNull(applyResult);
        Assert.True(applyResult.Succeeded);
        Assert.False(provider.ApplyWasCanceled);
        Assert.Null(vm.CurrentPlan);
        Assert.True(vm.CanRollback);

        var rollbackResult = await vm.RollbackLastAsync();
        Assert.NotNull(rollbackResult);
        Assert.Equal(RemediationRollbackStatus.Succeeded, rollbackResult.RollbackStatus);
        Assert.False(vm.CanRollback);
    }

    [Fact]
    public async Task ApplyPlannedAsync_WhenCanceledMidApplyReturningBackups_PreservesLastBackupsForRollback()
    {
        using var cts = new CancellationTokenSource();
        var provider = new MidCancelTweakProvider(cts);
        var vm = new WindowsViewModel(new WindowsTweakService(provider, () => FixedNow));

        await vm.RefreshAsync();
        vm.ApplyPreset("Performance");
        Assert.NotNull(await vm.PlanSelectedAsync());

        WindowsTweakApplyResult? result = await vm.ApplyPlannedAsync(cts.Token);
        Assert.NotNull(result);
        Assert.True(vm.CanRollback);
        Assert.NotEmpty(vm.LastBackups);
        Assert.Same(result, vm.LastApplyResult);
    }

    private sealed class MidCancelTweakProvider(CancellationTokenSource ctsToCancel) : IWindowsTweakProvider
    {
        public Task<WindowsTweakDetectionResult> DetectAsync(IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WindowsTweakDetectionResult(
                new WindowsEnvironmentContext(26100, "Pro", true),
                catalog.Select(d => new TweakDetectionState(d, TweakComplianceStatus.NotApplied, true, null, [])).ToArray(),
                false, [], FixedNow));

        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WindowsTweakPlan(
                selectedTweaks.Select(t => t.Id).ToArray(),
                new WindowsEnvironmentContext(26100, "Pro", true),
                true, false, false, false, [], [],
                selectedTweaks.Select(t => new WindowsTweakBackup(t.Id, t.Name, [], FixedNow)).ToArray(),
                "Ready"));

        public Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default)
        {
            ctsToCancel.Cancel();
            return Task.FromResult(new WindowsTweakApplyResult(
                false,
                RemediationVerificationStatus.Partial,
                plan.BackupPreviews,
                selectedTweaks.Select(d => new TweakDetectionState(d, TweakComplianceStatus.PartiallyApplied, true, null, [])).ToArray(),
                [new("ApplyCanceled", "Mid-apply canceled.")],
                "Canceled after mutation",
                FixedNow));
        }

        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WindowsTweakRollbackResult(
                true, RemediationVerificationStatus.Succeeded, RemediationRollbackStatus.Succeeded, [], [], "Rolled back", FixedNow));
    }

    private sealed class FakeTweakProvider : IWindowsTweakProvider
    {
        public TaskCompletionSource EnteredApply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseApply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ApplyWasCanceled { get; private set; }

        public Task<WindowsTweakDetectionResult> DetectAsync(IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default)
        {
            var env = new WindowsEnvironmentContext(26100, "Pro", true);
            var states = catalog.Select(d => new TweakDetectionState(d, TweakComplianceStatus.NotApplied, true, null, [])).ToArray();
            return Task.FromResult(new WindowsTweakDetectionResult(env, states, false, [], FixedNow));
        }

        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default)
        {
            var env = new WindowsEnvironmentContext(26100, "Pro", true);
            return Task.FromResult(new WindowsTweakPlan(
                selectedTweaks.Select(t => t.Id).ToArray(),
                env, true, false, false, false, [], [],
                selectedTweaks.Select(t => new WindowsTweakBackup(t.Id, t.Name, [], FixedNow)).ToArray(),
                "Ready"));
        }

        public async Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default)
        {
            EnteredApply.TrySetResult();
            await ReleaseApply.Task.WaitAsync(cancellationToken);
            ApplyWasCanceled = cancellationToken.IsCancellationRequested;
            return new WindowsTweakApplyResult(
                true,
                RemediationVerificationStatus.Succeeded,
                plan.BackupPreviews,
                selectedTweaks.Select(d => new TweakDetectionState(d, TweakComplianceStatus.Applied, true, null, [])).ToArray(),
                [],
                "Applied",
                FixedNow);
        }

        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WindowsTweakRollbackResult(
                true, RemediationVerificationStatus.Succeeded, RemediationRollbackStatus.Succeeded, [], [], "Rolled back", FixedNow));
    }
}
