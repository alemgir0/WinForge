using WinForge.Core.Remediation;
using WinForge.Core.WindowsConfig;
using WinForge.Modules.Windows;

namespace WinForge.Modules.Windows.Tests;

public sealed class WindowsTweakServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("DisableWindowsDefenderRealtime")]
    [InlineData("DisableHibernation")]
    [InlineData("DisableWindowsSearch")]
    [InlineData("UnknownTweak")]
    public async Task PlanAndForgedApply_RejectExcludedOrUnknownTweakWithoutCallingProvider(string badId)
    {
        var provider = new FakeTweakProvider();
        var service = new WindowsTweakService(provider, () => FixedNow);

        var plan = await service.PlanAsync([badId]);
        Assert.False(plan.CanApply);
        Assert.False(provider.PlanCalled);

        var forgedPlan = new WindowsTweakPlan(
            [badId],
            new WindowsEnvironmentContext(26100, "Pro", true),
            CanApply: true,
            RequiresElevation: false,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            ValidationErrors: [],
            PlanItems: [],
            BackupPreviews: [],
            Summary: "Forged");
        var apply = await service.ApplyAsync(forgedPlan);
        Assert.False(apply.Succeeded);
        Assert.False(provider.ApplyCalled);
    }

    [Fact]
    public async Task RollbackAsync_EmptyOrUnknownBackup_RefusedAndExceptionsContained()
    {
        var provider = new FakeTweakProvider();
        var service = new WindowsTweakService(provider, () => FixedNow);

        var empty = await service.RollbackAsync([]);
        Assert.False(empty.Succeeded);
        Assert.Equal(RemediationRollbackStatus.Unavailable, empty.RollbackStatus);
        Assert.False(provider.RollbackCalled);

        var badBackup = await service.RollbackAsync([new WindowsTweakBackup("DisableWindowsDefenderRealtime", "X", [], FixedNow)]);
        Assert.False(badBackup.Succeeded);
        Assert.False(provider.RollbackCalled);

        var throwing = new WindowsTweakService(new ThrowingTweakProvider(), () => FixedNow);
        var detect = await throwing.DetectAsync();
        Assert.True(detect.IsPartial);
        Assert.Contains(detect.Diagnostics, d => d.Code == "DetectionFailed");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throwing.DetectAsync(cts.Token));
    }

    private sealed class FakeTweakProvider : IWindowsTweakProvider
    {
        public bool PlanCalled { get; private set; }
        public bool ApplyCalled { get; private set; }
        public bool RollbackCalled { get; private set; }

        public Task<WindowsTweakDetectionResult> DetectAsync(IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WindowsTweakDetectionResult(new(26100, "Pro", false), [], false, [], FixedNow));

        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default)
        {
            PlanCalled = true;
            return Task.FromResult(new WindowsTweakPlan(selectedTweaks.Select(t => t.Id).ToArray(), new(26100, "Pro", true), true, false, false, false, [], [], [], "Ready"));
        }

        public Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default)
        {
            ApplyCalled = true;
            return Task.FromResult(new WindowsTweakApplyResult(true, RemediationVerificationStatus.Succeeded, [], [], [], "OK", FixedNow));
        }

        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default)
        {
            RollbackCalled = true;
            return Task.FromResult(new WindowsTweakRollbackResult(true, RemediationVerificationStatus.Succeeded, RemediationRollbackStatus.Succeeded, [], [], "Rolled back", FixedNow));
        }
    }

    private sealed class ThrowingTweakProvider : IWindowsTweakProvider
    {
        public Task<WindowsTweakDetectionResult> DetectAsync(IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Detect failure");
        public Task<WindowsTweakPlan> PlanAsync(IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Plan failure");
        public Task<WindowsTweakApplyResult> ApplyAsync(WindowsTweakPlan plan, IReadOnlyList<WindowsTweakDefinition> selectedTweaks, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Apply failure");
        public Task<WindowsTweakRollbackResult> RollbackAsync(IReadOnlyList<WindowsTweakBackup> backups, IReadOnlyList<WindowsTweakDefinition> catalog, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Rollback failure");
    }
}
