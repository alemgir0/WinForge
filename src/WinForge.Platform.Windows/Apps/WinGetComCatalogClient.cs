using Microsoft.Management.Deployment;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>Only query APIs are used. The official native factory activates the installed WinGet server.</summary>
internal sealed class WinGetComCatalogClient : IWinGetCatalogClient
{
    internal const string CommunitySourceId = "Microsoft.Winget.Source_8wekyb3d8bbwe";
    public async Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timestamp = DateTimeOffset.UtcNow;
        var candidates = new List<WinGetPackageCandidate>();
        var diagnostics = new List<PackageCatalogDiagnostic>();
        var manager = new PackageManager();
        var sources = Copy(manager.GetPackageCatalogs()).Where(reference => reference.Info.Id == CommunitySourceId &&
            reference.Info.Type == "Microsoft.PreIndexed.Package").ToArray();
        if (sources.Length != 1)
            return new(CatalogAvailability.SourceUnavailable, [], [new("SourceUnavailable", "Exactly one configured official WinGet community source is required. Sources were not changed.")], timestamp);

        var reference = sources[0];
        var source = new PackageSourceIdentity(reference.Info.Id, reference.Info.Name, reference.Info.Type);
        // Read the current acceptance state; never set AcceptSourceAgreements or register an agreement handler.
        if (reference.SourceAgreements.Count > 0 && !reference.AcceptSourceAgreements)
            return new(CatalogAvailability.SourceUnavailable, [], [new("SourceAgreementsRequired", "The configured source requires agreements; WinForge does not accept them automatically.")], timestamp);

        foreach (var scope in new[] { InstallationScope.Machine, InstallationScope.CurrentUser })
        {
            cancellationToken.ThrowIfCancellationRequested();
            PackageCatalog? catalog;
            try
            {
                var options = new CreateCompositePackageCatalogOptions
                {
                    CompositeSearchBehavior = CompositeSearchBehavior.RemotePackagesFromAllCatalogs,
                    InstalledScope = scope == InstallationScope.Machine ? PackageInstallScope.System : PackageInstallScope.User
                };
                options.Catalogs.Add(reference);
                var composite = manager.CreateCompositePackageCatalog(options);
                var connection = await composite.ConnectAsync().AsTask(cancellationToken).ConfigureAwait(false);
                if (connection.Status != ConnectResultStatus.Ok || connection.PackageCatalog is null)
                {
                    diagnostics.Add(new("SourceConnectionFailed", $"WinGet source connection failed ({connection.Status}).", Scope: scope, ErrorCode: connection.ExtendedErrorCode?.HResult));
                    continue;
                }
                catalog = connection.PackageCatalog;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                diagnostics.Add(new("SourceConnectionFailed", "WinGet source connection failed; the computer may be offline or the source unavailable.", Scope: scope, ErrorCode: ex.HResult));
                continue;
            }

            foreach (string id in packageIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var options = new FindPackagesOptions { ResultLimit = 20 };
                    options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id, Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = id });
                    var result = await catalog.FindPackagesAsync(options).AsTask(cancellationToken).ConfigureAwait(false);
                    if (result.Status != FindPackagesResultStatus.Ok || result.WasLimitExceeded)
                    {
                        diagnostics.Add(new("PackageQueryFailed", $"Exact ID query failed or was truncated ({result.Status}).", id, scope, result.ExtendedErrorCode?.HResult));
                        continue;
                    }
                    foreach (var match in Copy(result.Matches))
                    {
                        var package = match.CatalogPackage;
                        if (!string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase))
                        {
                            diagnostics.Add(new("UnexpectedPackageId", "The source returned a different package ID; result rejected.", id, scope));
                            continue;
                        }
                        var installed = package.InstalledVersion;
                        var available = package.DefaultInstallVersion;
                        var proof = new List<CatalogProductCodeEvidence>();
                        AddProductCodes(available, proof);
                        // A version-specific MSI ProductCode may differ from the latest release's code.
                        if (installed is not null)
                        {
                            foreach (var version in Copy(package.AvailableVersions))
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if (version.PackageCatalogId == source.Id && string.Equals(version.Version, installed.Version, StringComparison.Ordinal))
                                    AddProductCodes(package.GetPackageVersionInfo(version), proof);
                            }
                        }
                        candidates.Add(new(package.Id, package.Name, Text(available?.Publisher), source, scope,
                            Text(installed?.Version), ParseScope(installed?.GetMetadata(PackageVersionMetadataField.InstalledScope)),
                            installed is null ? [] : Copy(installed.ProductCodes), proof.Distinct().ToArray(), Text(available?.Version),
                            Compare(available, installed), installed is null ? null : package.IsUpdateAvailable));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    diagnostics.Add(new("PackageQueryFailed", "WinGet package metadata query failed; no identity/version conclusion was made.", id, scope, ex.HResult));
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new(diagnostics.Count == 0 ? CatalogAvailability.Available : candidates.Count > 0 ? CatalogAvailability.Partial : CatalogAvailability.SourceUnavailable,
            candidates.ToArray(), diagnostics.ToArray(), timestamp);
    }

    private static VersionComparison Compare(PackageVersionInfo? available, PackageVersionInfo? installed) =>
        available is null || installed is null ? VersionComparison.Unknown : available.CompareToVersion(installed.Version) switch
        {
            CompareResult.Greater => VersionComparison.Greater,
            CompareResult.Equal => VersionComparison.Equal,
            CompareResult.Lesser => VersionComparison.Lesser,
            _ => VersionComparison.Unknown
        };

    private static void AddProductCodes(PackageVersionInfo? version, List<CatalogProductCodeEvidence> proof)
    {
        if (version is null || string.IsNullOrWhiteSpace(version.Version)) return;
        foreach (string code in Copy(version.ProductCodes))
            if (!string.IsNullOrWhiteSpace(code)) proof.Add(new(code, version.Version));
    }

    // WinRT IVectorView index access works across the COM boundary without IIterable QI assumptions.
    private static T[] Copy<T>(IReadOnlyList<T> items)
    {
        var result = new T[items.Count];
        for (int index = 0; index < result.Length; index++) result[index] = items[index];
        return result;
    }

    private static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
    private static InstallationScope? ParseScope(string? scope) => scope switch
    {
        "System" => InstallationScope.Machine,
        "User" => InstallationScope.CurrentUser,
        _ => null
    };
}
