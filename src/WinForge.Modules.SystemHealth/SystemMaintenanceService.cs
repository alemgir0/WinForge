using WinForge.Core.SystemHealth;

namespace WinForge.Modules.SystemHealth;

public sealed class SystemMaintenanceService
{
    public const int MinAllowedAgeDays = 1;
    public const int MaxAllowedAgeDays = 3650;

    private readonly ISystemMaintenanceProvider _provider;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public SystemMaintenanceService(
        ISystemMaintenanceProvider provider,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public static IReadOnlyList<string> ValidatePlanRequest(TempCleanupPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var errors = new List<string>();
        if (!Enum.IsDefined(request.Scope))
            errors.Add($"Unsupported temporary cleanup scope '{request.Scope}'.");

        if (request.MinimumAgeDays < MinAllowedAgeDays || request.MinimumAgeDays > MaxAllowedAgeDays)
            errors.Add($"Minimum file age must be between {MinAllowedAgeDays} and {MaxAllowedAgeDays} days.");

        return errors;
    }

    public async Task<TempCleanupPlan> PlanTempCleanupAsync(
        TempCleanupPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> errors = ValidatePlanRequest(request);
        if (errors.Count > 0)
        {
            return new TempCleanupPlan(
                Scope: request.Scope,
                MinimumAgeDays: request.MinimumAgeDays,
                CutoffUtc: _utcNowProvider().ToUniversalTime(),
                CanApply: false,
                ValidationErrors: errors,
                Targets: [],
                TotalEligibleBytes: 0,
                TotalEligibleFiles: 0,
                Summary: string.Join(" ", errors));
        }

        try
        {
            return await _provider.PlanTempCleanupAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TempCleanupPlan(
                Scope: request.Scope,
                MinimumAgeDays: request.MinimumAgeDays,
                CutoffUtc: _utcNowProvider().ToUniversalTime(),
                CanApply: false,
                ValidationErrors: [$"Temp cleanup planning failed: {ex.Message}"],
                Targets: [],
                TotalEligibleBytes: 0,
                TotalEligibleFiles: 0,
                Summary: $"Temp cleanup planning failed: {ex.Message}");
        }
    }

    public async Task<TempCleanupResult> ExecuteTempCleanupAsync(
        TempCleanupPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> requestErrors = ValidatePlanRequest(new TempCleanupPlanRequest(plan.Scope, plan.MinimumAgeDays));
        if (!plan.CanApply || plan.ValidationErrors.Count > 0 || requestErrors.Count > 0 || plan.TotalEligibleFiles <= 0)
        {
            string reason = requestErrors.Concat(plan.ValidationErrors).FirstOrDefault()
                ?? (plan.TotalEligibleFiles <= 0 ? "No eligible files to clean." : plan.Summary);

            return new TempCleanupResult(
                Succeeded: false,
                IsPartial: false,
                DeletedFileCount: 0,
                FreedBytes: 0,
                SkippedLockedOrAccessDeniedCount: 0,
                SkippedReparsePointCount: 0,
                Diagnostics: [new SystemInventoryDiagnostic("PlanNotApplicable", reason)],
                Summary: $"Refused temp cleanup: {reason}",
                CompletedAtUtc: _utcNowProvider());
        }

        try
        {
            return await _provider.ExecuteTempCleanupAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TempCleanupResult(
                Succeeded: false,
                IsPartial: false,
                DeletedFileCount: 0,
                FreedBytes: 0,
                SkippedLockedOrAccessDeniedCount: 0,
                SkippedReparsePointCount: 0,
                Diagnostics: [new SystemInventoryDiagnostic("ProviderError", ex.Message, null, ex.HResult)],
                Summary: $"Temp cleanup execution failed: {ex.Message}",
                CompletedAtUtc: _utcNowProvider());
        }
    }

    public async Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(
        SystemIntegrityCheckKind kind,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Enum.IsDefined(kind))
        {
            return new SystemIntegrityCheckResult(
                Kind: kind,
                Executed: false,
                Succeeded: false,
                RequiresElevation: false,
                NativeExitCode: null,
                Summary: $"Unsupported integrity check kind '{kind}'.",
                OutputExcerpt: null,
                Diagnostics: [new SystemInventoryDiagnostic("InvalidCheckKind", $"Unsupported check kind '{kind}'.")],
                CompletedAtUtc: _utcNowProvider());
        }

        try
        {
            return await _provider.RunReadOnlyIntegrityCheckAsync(kind, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SystemIntegrityCheckResult(
                Kind: kind,
                Executed: false,
                Succeeded: false,
                RequiresElevation: false,
                NativeExitCode: null,
                Summary: $"Read-only integrity check failed: {ex.Message}",
                OutputExcerpt: null,
                Diagnostics: [new SystemInventoryDiagnostic("ProviderError", ex.Message, null, ex.HResult)],
                CompletedAtUtc: _utcNowProvider());
        }
    }
}
