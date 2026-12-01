using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

public static class CuratedPackages
{
    public static IReadOnlyList<string> Ids { get; } = Array.AsReadOnly(new[]
        { "7zip.7zip", "VideoLAN.VLC", "Notepad++.Notepad++", "Mozilla.Firefox", "Git.Git" });
}

public sealed class PackageCatalogService(IWinGetCatalogProvider provider)
{
    private readonly IWinGetCatalogProvider _provider = provider ?? throw new ArgumentNullException(nameof(provider));

    public async Task<PackageCatalogCheckResult> CheckAsync(ApplicationInventoryResult inventory,
        bool offline = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        cancellationToken.ThrowIfCancellationRequested();
        WinGetCatalogSnapshot snapshot;
        if (offline)
            snapshot = new(CatalogAvailability.Offline, [], [new("Offline", "Catalog querying is disabled in offline mode.")], DateTimeOffset.UtcNow);
        else
        {
            try { snapshot = await _provider.QueryAsync(CuratedPackages.Ids, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                snapshot = new(CatalogAvailability.Error, [], [new("ProviderError", "WinGet catalog query failed.", ErrorCode: ex.HResult)], DateTimeOffset.UtcNow);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Resolve(inventory, snapshot, cancellationToken);
    }

    internal static PackageCatalogCheckResult Resolve(ApplicationInventoryResult inventory, WinGetCatalogSnapshot snapshot, CancellationToken token)
    {
        var resolutions = new List<PackageResolution>();
        foreach (string id in CuratedPackages.Ids)
        {
            token.ThrowIfCancellationRequested();
            var candidates = snapshot.Candidates.Where(candidate => string.Equals(candidate.PackageId, id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length == 0)
            {
                bool unavailable = snapshot.Availability != CatalogAvailability.Available || snapshot.Diagnostics.Any(d => d.PackageId is null || d.PackageId == id);
                resolutions.Add(Empty(id, snapshot, unavailable ? PackageIdentityStatus.Unavailable : PackageIdentityStatus.NotMatched,
                    unavailable ? "Catalog unavailable; no identity or update conclusion." : "The exact curated ID was not found in the queried source."));
                continue;
            }

            // A source collision invalidates the target, including candidates from different scopes.
            if (candidates.Select(candidate => candidate.Source).Distinct().Count() != 1 ||
                candidates.GroupBy(candidate => candidate.QueryScope).Any(group => group.Count() > 1))
            {
                resolutions.Add(Empty(id, snapshot, PackageIdentityStatus.Ambiguous, "Multiple source/package matches; no registration was selected."));
                continue;
            }

            bool addedInstalled = false;
            foreach (var candidate in candidates)
            {
                var possible = inventory.Applications.Where(app => RegistrationCode(app) is string code &&
                    candidate.InstalledProductCodes.Contains(code, StringComparer.OrdinalIgnoreCase) && app.Scope == candidate.QueryScope).ToArray();
                if (possible.Length == 0) continue;
                addedInstalled = true;
                foreach (var app in possible)
                {
                    string code = RegistrationCode(app)!;
                    var proof = candidate.CatalogProductCodes.FirstOrDefault(evidence => !string.IsNullOrWhiteSpace(evidence.CatalogVersion) &&
                        string.Equals(evidence.ProductCode, code, StringComparison.OrdinalIgnoreCase));
                    string? problem = snapshot.Diagnostics.Any(d => (d.PackageId is null || string.Equals(d.PackageId, id, StringComparison.OrdinalIgnoreCase)) &&
                        (d.Scope is null || d.Scope == candidate.QueryScope)) ? "Catalog query is incomplete for this package/scope; uniqueness cannot be verified." :
                        inventory.IsPartial ? "Local inventory is partial; uniqueness cannot be verified." :
                        possible.Length != 1 ? "Multiple registry registrations share this ProductCode and scope; registry view/version cannot be selected safely." :
                        candidate.InstalledScope != app.Scope ? "WinGet installed scope is missing or conflicts with the registry scope." :
                        proof is null ? "WinGet installed correlation has no matching catalog ProductCode evidence." :
                        PublisherConflict(app.Publisher, candidate.Publisher) ? "Registry and catalog publishers differ; identity requires review." : null;
                    bool verified = problem is null;
                    var update = verified ? ResolveUpdate(app, candidate) : PackageUpdateStatus.Unavailable;
                    resolutions.Add(new(id, candidate.PackageName, candidate.Publisher, candidate.Source, app.Identity, app.Scope,
                        app.DisplayVersion, candidate.AvailableVersion,
                        verified ? PackageIdentityStatus.Verified : PackageIdentityStatus.Ambiguous, update,
                        verified && update is not PackageUpdateStatus.UnknownVersion and not PackageUpdateStatus.Unavailable
                            ? VersionComparisonConfidence.WinGet : VersionComparisonConfidence.Unknown,
                        update == PackageUpdateStatus.BlockedOrPinned ? PackagePinStatus.PotentiallyBlocked : PackagePinStatus.NotExposed,
                        problem ?? $"Exact installed and catalog ProductCode '{code}' (catalog version '{proof!.CatalogVersion}'), matching scope and one registry registration. Architecture/installer compatibility is not evaluated.",
                        snapshot.QueriedAt));
                }
            }
            if (!addedInstalled)
            {
                var candidate = candidates[0];
                bool queryFailed = snapshot.Diagnostics.Any(d => d.PackageId is null || string.Equals(d.PackageId, id, StringComparison.OrdinalIgnoreCase));
                resolutions.Add(new(id, candidate.PackageName, candidate.Publisher, candidate.Source, null, null, null,
                    candidate.AvailableVersion, queryFailed ? PackageIdentityStatus.Unavailable : PackageIdentityStatus.NotMatched, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed,
                    queryFailed ? "Catalog metadata is incomplete; no installation conclusion was made." :
                    "Exact catalog ID found; no local registration has sufficient installed ProductCode evidence. Display names are not matching evidence.", snapshot.QueriedAt));
            }
        }
        // A registration must never be verified as two curated products.
        var collisions = resolutions.Where(row => row.RegistrationIdentity is not null)
            .GroupBy(row => row.RegistrationIdentity).Where(group => group.Select(row => row.PackageId).Distinct().Count() > 1)
            .Select(group => group.Key).ToHashSet();
        return new(resolutions.Select(row => collisions.Contains(row.RegistrationIdentity) ? row with
        {
            IdentityStatus = PackageIdentityStatus.Ambiguous, UpdateStatus = PackageUpdateStatus.Unavailable,
            ComparisonConfidence = VersionComparisonConfidence.Unknown, Evidence = "One registry registration matched multiple curated products."
        } : row).ToArray(), snapshot.Availability, snapshot.Diagnostics, snapshot.QueriedAt);
    }

    private static PackageResolution Empty(string id, WinGetCatalogSnapshot snapshot, PackageIdentityStatus status, string evidence) =>
        new(id, id, null, null, null, null, null, null, status, PackageUpdateStatus.Unavailable,
            VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, evidence, snapshot.QueriedAt);

    private static string? RegistrationCode(InstalledApplication app)
    {
        var location = app.Metadata.RegistryLocation;
        if (app.Identity.Source != "Windows.UninstallRegistry" || location is null ||
            location.Hive != (app.Scope == InstallationScope.Machine ? "HKLM" : "HKCU") ||
            !string.Equals(app.Identity.Id, $"{location.Hive}\\{location.KeyPath} [{location.View}]".ToUpperInvariant(), StringComparison.Ordinal)) return null;
        return location.KeyPath.Split('\\').LastOrDefault();
    }

    private static bool PublisherConflict(string? installed, string? catalog) =>
        !string.IsNullOrWhiteSpace(installed) && !string.IsNullOrWhiteSpace(catalog) && !string.Equals(installed.Trim(), catalog.Trim(), StringComparison.OrdinalIgnoreCase);

    private static PackageUpdateStatus ResolveUpdate(InstalledApplication app, WinGetPackageCandidate candidate)
    {
        if (!UsableVersion(app.DisplayVersion) || !UsableVersion(candidate.InstalledVersion) || !UsableVersion(candidate.AvailableVersion) ||
            !string.Equals(app.DisplayVersion, candidate.InstalledVersion, StringComparison.Ordinal) || candidate.IsUpdateAvailable is null)
            return PackageUpdateStatus.UnknownVersion;
        return candidate.Comparison switch
        {
            VersionComparison.Greater => candidate.IsUpdateAvailable.Value ? PackageUpdateStatus.UpdateAvailable : PackageUpdateStatus.BlockedOrPinned,
            VersionComparison.Equal when !candidate.IsUpdateAvailable.Value => PackageUpdateStatus.UpToDate,
            VersionComparison.Lesser when !candidate.IsUpdateAvailable.Value => PackageUpdateStatus.NewerInstalled,
            _ => PackageUpdateStatus.UnknownVersion
        };
    }

    private static bool UsableVersion(string? value) => !string.IsNullOrWhiteSpace(value) &&
        !value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && !value.StartsWith('<') && !value.StartsWith('>');
}
