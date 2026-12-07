using WinForge.Core.Remediation;
using WinForge.Core.WindowsConfig;

namespace WinForge.Modules.Windows;

public sealed class WindowsTweakService
{
    private readonly IWindowsTweakProvider _provider;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public WindowsTweakService(
        IWindowsTweakProvider provider,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<WindowsTweakDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await _provider.DetectAsync(WindowsTweakCatalog.AllTweaks, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WindowsTweakDetectionResult(
                Environment: new WindowsEnvironmentContext(0, "Unknown", false),
                Tweaks: [],
                IsPartial: true,
                Diagnostics: [new WindowsConfigDiagnostic("DetectionFailed", $"Failed to detect Windows tweak states: {ex.Message}", null, ex.HResult)],
                DetectedAtUtc: _utcNowProvider());
        }
    }

    public async Task<WindowsTweakPlan> PlanAsync(
        IReadOnlyList<string> tweakIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tweakIds);
        cancellationToken.ThrowIfCancellationRequested();

        (IReadOnlyList<WindowsTweakDefinition> selected, IReadOnlyList<string> validationErrors) = ResolveAndValidateIds(tweakIds);
        if (validationErrors.Count > 0)
        {
            return new WindowsTweakPlan(
                RequestedTweakIds: tweakIds,
                Environment: new WindowsEnvironmentContext(0, "Unknown", false),
                CanApply: false,
                RequiresElevation: selected.Any(t => t.RequiresAdmin),
                RequiresExplorerRestart: selected.Any(t => t.RequiresExplorerRestart),
                RequiresReboot: selected.Any(t => t.RequiresReboot),
                ValidationErrors: validationErrors,
                PlanItems: [],
                BackupPreviews: [],
                Summary: string.Join(" ", validationErrors));
        }

        try
        {
            return await _provider.PlanAsync(selected, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WindowsTweakPlan(
                RequestedTweakIds: selected.Select(t => t.Id).ToArray(),
                Environment: new WindowsEnvironmentContext(0, "Unknown", false),
                CanApply: false,
                RequiresElevation: selected.Any(t => t.RequiresAdmin),
                RequiresExplorerRestart: selected.Any(t => t.RequiresExplorerRestart),
                RequiresReboot: selected.Any(t => t.RequiresReboot),
                ValidationErrors: [$"Failed to plan Windows tweaks: {ex.Message}"],
                PlanItems: [],
                BackupPreviews: [],
                Summary: $"Failed to plan Windows tweaks: {ex.Message}");
        }
    }

    public async Task<WindowsTweakApplyResult> ApplyAsync(
        WindowsTweakPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        (IReadOnlyList<WindowsTweakDefinition> selected, IReadOnlyList<string> idErrors) = ResolveAndValidateIds(plan.RequestedTweakIds ?? []);
        var combinedErrors = plan.ValidationErrors.Concat(idErrors).Distinct(StringComparer.Ordinal).ToList();

        if (!plan.CanApply || combinedErrors.Count > 0 || selected.Count == 0)
        {
            string reason = combinedErrors.Count > 0
                ? string.Join(" ", combinedErrors)
                : plan.Summary;
            return new WindowsTweakApplyResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                Backups: [],
                PostApplyStates: [],
                Diagnostics: [new WindowsConfigDiagnostic("PlanNotApplicable", reason)],
                Summary: $"Refused Windows tweak apply: {reason}",
                CompletedAtUtc: _utcNowProvider());
        }

        try
        {
            return await _provider.ApplyAsync(plan, selected, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WindowsTweakApplyResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                Backups: [],
                PostApplyStates: [],
                Diagnostics: [new WindowsConfigDiagnostic("ProviderError", ex.Message, null, ex.HResult)],
                Summary: $"Windows tweak apply failed: {ex.Message}",
                CompletedAtUtc: _utcNowProvider());
        }
    }

    public async Task<WindowsTweakRollbackResult> RollbackAsync(
        IReadOnlyList<WindowsTweakBackup> backups,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backups);
        cancellationToken.ThrowIfCancellationRequested();

        if (backups.Count == 0)
        {
            return new WindowsTweakRollbackResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                RollbackStatus: RemediationRollbackStatus.Unavailable,
                PostRollbackStates: [],
                Diagnostics: [new WindowsConfigDiagnostic("NoBackupsProvided", "At least one tweak backup is required for rollback.")],
                Summary: "Rollback refused: no backups provided.",
                CompletedAtUtc: _utcNowProvider());
        }

        (IReadOnlyList<WindowsTweakDefinition> _, IReadOnlyList<string> idErrors) =
            ResolveAndValidateIds(backups.Select(b => b.TweakId).ToArray());

        if (idErrors.Count > 0)
        {
            string reason = string.Join(" ", idErrors);
            return new WindowsTweakRollbackResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                RollbackStatus: RemediationRollbackStatus.Unavailable,
                PostRollbackStates: [],
                Diagnostics: [new WindowsConfigDiagnostic("InvalidBackup", reason)],
                Summary: $"Rollback refused: {reason}",
                CompletedAtUtc: _utcNowProvider());
        }

        try
        {
            return await _provider.RollbackAsync(backups, WindowsTweakCatalog.AllTweaks, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WindowsTweakRollbackResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                RollbackStatus: RemediationRollbackStatus.Failed,
                PostRollbackStates: [],
                Diagnostics: [new WindowsConfigDiagnostic("ProviderError", ex.Message, null, ex.HResult)],
                Summary: $"Windows tweak rollback failed: {ex.Message}",
                CompletedAtUtc: _utcNowProvider());
        }
    }

    public IReadOnlyList<TweakDetectionState> QueryTweaks(
        IReadOnlyList<TweakDetectionState> tweaks,
        string? searchText,
        string? category,
        TweakRiskLevel? riskLevel)
    {
        ArgumentNullException.ThrowIfNull(tweaks);

        IEnumerable<TweakDetectionState> filtered = tweaks;
        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(t => string.Equals(t.Definition.Category, category.Trim(), StringComparison.OrdinalIgnoreCase));

        if (riskLevel.HasValue)
            filtered = filtered.Where(t => t.Definition.RiskLevel == riskLevel.Value);

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            string q = searchText.Trim();
            filtered = filtered.Where(t =>
                t.Definition.Id.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Definition.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Definition.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Definition.Category.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return filtered.ToArray();
    }

    private static (IReadOnlyList<WindowsTweakDefinition> Selected, IReadOnlyList<string> Errors) ResolveAndValidateIds(
        IReadOnlyList<string> tweakIds)
    {
        var errors = new List<string>();
        var selected = new List<WindowsTweakDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (tweakIds.Count == 0)
        {
            errors.Add("At least one tweak must be selected.");
            return (selected, errors);
        }

        foreach (string rawId in tweakIds)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                errors.Add("Blank tweak identifier is not permitted.");
                continue;
            }

            string id = rawId.Trim();
            if (WindowsTweakCatalog.ExcludedTweakIds.Contains(id))
            {
                errors.Add($"Tweak '{id}' is permanently excluded by WinForge security/safety policy.");
                continue;
            }

            WindowsTweakDefinition? def = WindowsTweakCatalog.FindById(id);
            if (def is null)
            {
                errors.Add($"Unknown tweak identifier '{id}'.");
                continue;
            }

            if (seen.Add(def.Id))
                selected.Add(def);
        }

        return (selected, errors);
    }
}
