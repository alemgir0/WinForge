using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

public enum ApplicationSort { Name, Publisher, Version }

public sealed class InstalledApplicationInventoryService(IInstalledApplicationInventoryProvider provider)
{
    private readonly IInstalledApplicationInventoryProvider _provider = provider ?? throw new ArgumentNullException(nameof(provider));

    public async Task<ApplicationInventoryResult> CollectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = await _provider.CollectAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // Providers own identity canonicalization. Display names are never deduplication keys.
            return result with { Applications = result.Applications.DistinctBy(app => app.Identity).ToArray() };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new([], [new("InventoryProvider", "Collection", "Installed application discovery failed.", ex.HResult)], DateTimeOffset.UtcNow);
        }
    }

    public static IReadOnlyList<InstalledApplication> Query(IEnumerable<InstalledApplication> applications,
        string? search = null, InstallationScope? scope = null, ApplicationSort sort = ApplicationSort.Name,
        bool descending = false, CancellationToken cancellationToken = default)
    {
        string term = search?.Trim() ?? "";
        var matches = new List<InstalledApplication>();
        foreach (var application in applications)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scope.HasValue && application.Scope != scope.Value) continue;
            if (term.Length > 0 && !Contains(application.DisplayName, term) &&
                !Contains(application.Publisher, term) && !Contains(application.DisplayVersion, term)) continue;
            matches.Add(application);
        }
        Func<InstalledApplication, string?> key = sort switch
        {
            ApplicationSort.Publisher => app => app.Publisher,
            ApplicationSort.Version => app => app.DisplayVersion,
            _ => app => app.DisplayName
        };
        var ordered = descending
            ? matches.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
            : matches.OrderBy(key, StringComparer.OrdinalIgnoreCase);
        // Ordinal comparisons and identity tie-breaks make results independent of culture/input order.
        var result = ordered.ThenBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(app => app.Identity.Source, StringComparer.Ordinal)
            .ThenBy(app => app.Identity.Id, StringComparer.Ordinal).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static bool Contains(string? value, string term) => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}
