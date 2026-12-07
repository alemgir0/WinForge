using WinForge.Core.SystemHealth;
using WinForge.Modules.SystemHealth;

namespace WinForge.Modules.SystemHealth.Tests;

public sealed class SystemMaintenanceServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(4000)]
    public async Task PlanTempCleanupAsync_OutOfRangeAge_FailsValidationWithoutCallingProvider(int badAgeDays)
    {
        var provider = new FakeMaintenanceProvider();
        var service = new SystemMaintenanceService(provider, () => FixedNow);

        var plan = await service.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, badAgeDays));

        Assert.False(plan.CanApply);
        Assert.NotEmpty(plan.ValidationErrors);
        Assert.False(provider.PlanCalled);
    }

    [Fact]
    public async Task ExecuteTempCleanupAsync_RefusesNonApplicableOrEmptyPlanWithoutCallingProvider()
    {
        var provider = new FakeMaintenanceProvider();
        var service = new SystemMaintenanceService(provider, () => FixedNow);

        var nonApplicable = new TempCleanupPlan(TempCleanupScope.UserTemp, 7, FixedNow, CanApply: false, ["Blocked"], [], 0, 0, "Blocked");
        var res1 = await service.ExecuteTempCleanupAsync(nonApplicable);
        Assert.False(res1.Succeeded);
        Assert.False(provider.ExecuteCalled);

        var forgedEmpty = new TempCleanupPlan(TempCleanupScope.UserTemp, 7, FixedNow, CanApply: true, [], [], 0, 0, "Nothing");
        var res2 = await service.ExecuteTempCleanupAsync(forgedEmpty);
        Assert.False(res2.Succeeded);
        Assert.False(provider.ExecuteCalled);
    }

    [Fact]
    public async Task PlanExecuteIntegrityCheck_InvalidEnumProviderExceptionAndCancellation_HandledSafely()
    {
        var provider = new ThrowingMaintenanceProvider();
        var service = new SystemMaintenanceService(provider, () => FixedNow);

        var badCheck = await service.RunReadOnlyIntegrityCheckAsync((SystemIntegrityCheckKind)99);
        Assert.False(badCheck.Executed);
        Assert.Contains(badCheck.Diagnostics, d => d.Code == "InvalidCheckKind");

        var failedPlan = await service.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, 7));
        Assert.False(failedPlan.CanApply);

        var failedCheck = await service.RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind.SfcVerifyOnly);
        Assert.False(failedCheck.Succeeded);
        Assert.Contains(failedCheck.Diagnostics, d => d.Code == "ProviderError");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind.DismCheckHealth, cts.Token));
    }

    private sealed class FakeMaintenanceProvider : ISystemMaintenanceProvider
    {
        public bool PlanCalled { get; private set; }
        public bool ExecuteCalled { get; private set; }

        public Task<TempCleanupPlan> PlanTempCleanupAsync(TempCleanupPlanRequest request, CancellationToken cancellationToken = default)
        {
            PlanCalled = true;
            return Task.FromResult(new TempCleanupPlan(request.Scope, request.MinimumAgeDays, FixedNow.AddDays(-request.MinimumAgeDays), true, [], [], 1024, 2, "Ready"));
        }

        public Task<TempCleanupResult> ExecuteTempCleanupAsync(TempCleanupPlan plan, CancellationToken cancellationToken = default)
        {
            ExecuteCalled = true;
            return Task.FromResult(new TempCleanupResult(true, false, 2, 1024, 0, 0, [], "Cleaned", FixedNow));
        }

        public Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind kind, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemIntegrityCheckResult(kind, true, true, false, 0, "OK", null, [], FixedNow));
    }

    private sealed class ThrowingMaintenanceProvider : ISystemMaintenanceProvider
    {
        public Task<TempCleanupPlan> PlanTempCleanupAsync(TempCleanupPlanRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Plan error");

        public Task<TempCleanupResult> ExecuteTempCleanupAsync(TempCleanupPlan plan, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Execute error");

        public Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind kind, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Integrity error");
    }
}
