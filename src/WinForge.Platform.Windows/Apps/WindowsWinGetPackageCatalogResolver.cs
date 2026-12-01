using Microsoft.Management.Deployment;
using Windows.System;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

internal interface IWinGetPackageResolutionClient
{
    Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
        IReadOnlyList<string> packageIds,
        PackageArchitecture targetArchitecture,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves structured catalog metadata for Offline Package Builder using the official Microsoft.Management.Deployment COM API.
/// Never downloads installers, never mutates sources, and never accepts agreements automatically.
/// </summary>
public sealed class WindowsWinGetPackageCatalogResolver : IOfflinePackageCatalogResolver
{
    private readonly IWinGetPackageResolutionClient _client;
    private readonly TimeSpan _timeout;
    private int _active;

    public WindowsWinGetPackageCatalogResolver()
        : this(new WinGetComPackageResolutionClient(), TimeSpan.FromSeconds(60))
    {
    }

    internal WindowsWinGetPackageCatalogResolver(IWinGetPackageResolutionClient client, TimeSpan timeout)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _timeout = timeout;
    }

    public async Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
        IReadOnlyList<string> packageIds,
        PackageArchitecture targetArchitecture,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(packageIds);
        string[] ids = packageIds.ToArray();
        if (ids.Length == 0)
        {
            return new OfflinePackageCatalogResolutionResult(
                CatalogAvailability.Available,
                [],
                [],
                DateTimeOffset.UtcNow);
        }

        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            return Failure(CatalogAvailability.Unavailable, "Busy", "A previous WinGet catalog resolution is still finishing.");
        }

        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var token = timeout.Token;
        var worker = Task.Run(() => _client.ResolveAsync(ids, targetArchitecture, token), token);
        _ = worker.ContinueWith(completed =>
        {
            _ = completed.Exception;
            timeout.Dispose();
            Interlocked.Exchange(ref _active, 0);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        try
        {
            return await worker.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(CatalogAvailability.TimedOut, "Timeout", "WinGet package resolution exceeded its time limit.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failure(CatalogAvailability.Unavailable, "ApiUnavailable",
                "The WinGet COM API is unavailable or incompatible. No repair or installation was attempted.", ex.HResult);
        }
    }

    private static OfflinePackageCatalogResolutionResult Failure(
        CatalogAvailability availability,
        string code,
        string message,
        int? errorCode = null) =>
        new(availability, [], [new(code, message, ErrorCode: errorCode)], DateTimeOffset.UtcNow);
}

internal sealed class WinGetComPackageResolutionClient : IWinGetPackageResolutionClient
{
    public async Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
        IReadOnlyList<string> packageIds,
        PackageArchitecture targetArchitecture,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timestamp = DateTimeOffset.UtcNow;
        var candidates = new List<CatalogPackageResolutionCandidate>();
        var diagnostics = new List<PackageCatalogDiagnostic>();

        var manager = new PackageManager();
        var sources = Copy(manager.GetPackageCatalogs())
            .Where(reference => reference.Info.Id == WinGetComCatalogClient.CommunitySourceId &&
                                reference.Info.Type == "Microsoft.PreIndexed.Package")
            .ToArray();

        if (sources.Length != 1)
        {
            return new(
                CatalogAvailability.SourceUnavailable,
                [],
                [new("SourceUnavailable", "Exactly one configured official WinGet community source is required. Sources were not changed.")],
                timestamp);
        }

        var reference = sources[0];
        var source = new PackageSourceIdentity(reference.Info.Id, reference.Info.Name, reference.Info.Type);
        if (reference.SourceAgreements.Count > 0 && !reference.AcceptSourceAgreements)
        {
            return new(
                CatalogAvailability.SourceUnavailable,
                [],
                [new("SourceAgreementsRequired", "The configured source requires agreements; WinForge does not accept them automatically.")],
                timestamp);
        }

        PackageCatalog catalog;
        try
        {
            var connection = await reference.ConnectAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (connection.Status != ConnectResultStatus.Ok || connection.PackageCatalog is null)
            {
                return new(
                    CatalogAvailability.SourceUnavailable,
                    [],
                    [new("SourceConnectionFailed", $"WinGet source connection failed ({connection.Status}).", ErrorCode: connection.ExtendedErrorCode?.HResult)],
                    timestamp);
            }

            catalog = connection.PackageCatalog;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new(
                CatalogAvailability.SourceUnavailable,
                [],
                [new("SourceConnectionFailed", "WinGet source connection failed; the computer may be offline or the source unavailable.", ErrorCode: ex.HResult)],
                timestamp);
        }

        foreach (string id in packageIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var findOptions = new FindPackagesOptions { ResultLimit = 10 };
                findOptions.Filters.Add(new PackageMatchFilter
                {
                    Field = PackageMatchField.Id,
                    Option = PackageFieldMatchOption.EqualsCaseInsensitive,
                    Value = id
                });

                var result = await catalog.FindPackagesAsync(findOptions).AsTask(cancellationToken).ConfigureAwait(false);
                if (result.Status != FindPackagesResultStatus.Ok || result.WasLimitExceeded)
                {
                    diagnostics.Add(new("PackageQueryFailed", $"Exact ID query failed or was truncated ({result.Status}).", id, ErrorCode: result.ExtendedErrorCode?.HResult));
                    continue;
                }

                var exactMatches = Copy(result.Matches)
                    .Select(m => m.CatalogPackage)
                    .Where(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                if (exactMatches.Length == 0)
                {
                    candidates.Add(new CatalogPackageResolutionCandidate(
                        id, id, null, source, null, targetArchitecture, null, null, null, null, null, null,
                        null, null, false, false, false, [], timestamp, "The exact package ID was not found in the community source."));
                    continue;
                }

                if (exactMatches.Length > 1)
                {
                    candidates.Add(new CatalogPackageResolutionCandidate(
                        id, id, null, source, null, targetArchitecture, null, null, null, null, null, null,
                        null, null, false, false, false, [], timestamp, "Multiple catalog packages matched the requested ID; selection is ambiguous."));
                    continue;
                }

                var package = exactMatches[0];
                var defaultVersion = package.DefaultInstallVersion;
                if (defaultVersion is null || string.IsNullOrWhiteSpace(defaultVersion.Version))
                {
                    candidates.Add(new CatalogPackageResolutionCandidate(
                        package.Id, package.Name, null, source, null, targetArchitecture, null, null, null, null, null, null,
                        null, null, false, false, false, [], timestamp, "No default install version is available for this package."));
                    continue;
                }

                var versionId = Copy(package.AvailableVersions)
                    .FirstOrDefault(v => string.Equals(v.Version, defaultVersion.Version, StringComparison.Ordinal));

                var metadata = defaultVersion.GetCatalogPackageMetadata();
                bool requiresAgreements = metadata is not null && metadata.Agreements.Count > 0;
                string? publisher = Text(defaultVersion.Publisher) ?? Text(metadata?.Publisher);
                string? metadataLocale = Text(metadata?.Locale);

                var installer = FindApplicableInstaller(defaultVersion, versionId, targetArchitecture, out var resolvedArch);
                string? installerType = installer is null ? null : FormatInstallerType(installer.InstallerType);
                string? nestedType = installer is null || installer.NestedInstallerType == PackageInstallerType.Unknown
                    ? null
                    : FormatInstallerType(installer.NestedInstallerType);
                InstallationScope? scope = installer is null ? null : MapScope(installer.Scope);
                string? locale = Text(installer?.Locale) ?? metadataLocale;
                bool requiresAuth = installer?.AuthenticationInfo is not null &&
                                    installer.AuthenticationInfo.AuthenticationType != AuthenticationType.None;
                bool isBootstrap = installer?.InstallerType == PackageInstallerType.Burn;

                candidates.Add(new CatalogPackageResolutionCandidate(
                    package.Id,
                    package.Name,
                    publisher,
                    source,
                    defaultVersion.Version,
                    targetArchitecture,
                    resolvedArch,
                    installerType,
                    nestedType,
                    scope,
                    locale,
                    MinimumOsVersion: null,
                    EstimatedSizeBytes: null,
                    ExpectedSha256: null,
                    IsWebBootstrapInstaller: isBootstrap,
                    RequiresPackageAgreements: requiresAgreements,
                    RequiresAuthentication: requiresAuth,
                    DeclaredDependencies: [],
                    ResolvedAtUtc: timestamp));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                diagnostics.Add(new("PackageQueryFailed", "WinGet package metadata resolution failed.", id, ErrorCode: ex.HResult));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var availability = diagnostics.Count == 0
            ? CatalogAvailability.Available
            : candidates.Count > 0 ? CatalogAvailability.Partial : CatalogAvailability.SourceUnavailable;
        return new(availability, candidates.ToArray(), diagnostics.ToArray(), timestamp);
    }

    private static PackageInstallerInfo? FindApplicableInstaller(
        PackageVersionInfo versionInfo,
        PackageVersionId? versionId,
        PackageArchitecture requestedArchitecture,
        out PackageArchitecture? resolvedArchitecture)
    {
        resolvedArchitecture = null;
        var exactOptions = new InstallOptions();
        if (versionId is not null)
            exactOptions.PackageVersionId = versionId;
        exactOptions.AllowedArchitectures.Clear();
        exactOptions.AllowedArchitectures.Add(MapProcessorArchitecture(requestedArchitecture));

        var exactInstaller = versionInfo.GetApplicableInstaller(exactOptions);
        if (exactInstaller is not null)
        {
            resolvedArchitecture = MapFromProcessorArchitecture(exactInstaller.Architecture) ?? requestedArchitecture;
            return exactInstaller;
        }

        if (requestedArchitecture != PackageArchitecture.Neutral)
        {
            var neutralOptions = new InstallOptions();
            if (versionId is not null)
                neutralOptions.PackageVersionId = versionId;
            neutralOptions.AllowedArchitectures.Clear();
            neutralOptions.AllowedArchitectures.Add(ProcessorArchitecture.Neutral);

            var neutralInstaller = versionInfo.GetApplicableInstaller(neutralOptions);
            if (neutralInstaller is not null)
            {
                resolvedArchitecture = PackageArchitecture.Neutral;
                return neutralInstaller;
            }
        }

        return null;
    }

    private const ProcessorArchitecture Arm64ProcessorArchitecture = (ProcessorArchitecture)12;

    private static ProcessorArchitecture MapProcessorArchitecture(PackageArchitecture arch) =>
        arch switch
        {
            PackageArchitecture.X64 => ProcessorArchitecture.X64,
            PackageArchitecture.X86 => ProcessorArchitecture.X86,
            PackageArchitecture.Arm64 => Arm64ProcessorArchitecture,
            _ => ProcessorArchitecture.Neutral
        };

    private static PackageArchitecture? MapFromProcessorArchitecture(ProcessorArchitecture arch) =>
        arch switch
        {
            ProcessorArchitecture.X64 => PackageArchitecture.X64,
            ProcessorArchitecture.X86 => PackageArchitecture.X86,
            Arm64ProcessorArchitecture => PackageArchitecture.Arm64,
            ProcessorArchitecture.Neutral => PackageArchitecture.Neutral,
            _ => null
        };

    private static InstallationScope? MapScope(PackageInstallerScope scope) =>
        scope switch
        {
            PackageInstallerScope.System => InstallationScope.Machine,
            PackageInstallerScope.User => InstallationScope.CurrentUser,
            _ => null
        };

    private static string FormatInstallerType(PackageInstallerType type) =>
        type.ToString().ToLowerInvariant();

    private static T[] Copy<T>(IReadOnlyList<T> items)
    {
        var result = new T[items.Count];
        for (int index = 0; index < result.Length; index++)
            result[index] = items[index];
        return result;
    }

    private static string? Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
