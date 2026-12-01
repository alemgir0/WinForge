namespace WinForge.Core.Apps;

public enum CatalogAvailability { Available, Partial, Unavailable, SourceUnavailable, Offline, TimedOut, Error }
public enum PackageIdentityStatus { Verified, Ambiguous, NotMatched, Unavailable }
public enum PackageUpdateStatus { UnknownVersion, UpdateAvailable, UpToDate, NewerInstalled, BlockedOrPinned, Unavailable }
public enum VersionComparison { Unknown, Lesser, Equal, Greater }
public enum VersionComparisonConfidence { Unknown, WinGet }
public enum PackageCompatibilityStatus { NotEvaluated }
public enum PackagePinStatus { NotExposed, PotentiallyBlocked }

public sealed record PackageSourceIdentity(string Id, string Name, string Type);
public sealed record CatalogProductCodeEvidence(string ProductCode, string CatalogVersion);
public sealed record PackageCatalogDiagnostic(string Code, string Message, string? PackageId = null,
    InstallationScope? Scope = null, int? ErrorCode = null);

/// <summary>Structured WinGet results. A composite InstalledVersion alone is not identity proof.</summary>
public sealed record WinGetPackageCandidate(
    string PackageId,
    string PackageName,
    string? Publisher,
    PackageSourceIdentity Source,
    InstallationScope QueryScope,
    string? InstalledVersion,
    InstallationScope? InstalledScope,
    IReadOnlyList<string> InstalledProductCodes,
    IReadOnlyList<CatalogProductCodeEvidence> CatalogProductCodes,
    string? AvailableVersion,
    VersionComparison Comparison,
    bool? IsUpdateAvailable);

public sealed record WinGetCatalogSnapshot(CatalogAvailability Availability,
    IReadOnlyList<WinGetPackageCandidate> Candidates,
    IReadOnlyList<PackageCatalogDiagnostic> Diagnostics,
    DateTimeOffset QueriedAt);

public interface IWinGetCatalogProvider
{
    /// <summary>May contact sources and update WinGet caches; never changes installed software or source configuration.</summary>
    Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken = default);
}

public sealed record PackageResolution(
    string PackageId,
    string PackageName,
    string? Publisher,
    PackageSourceIdentity? Source,
    ApplicationRegistrationIdentity? RegistrationIdentity,
    InstallationScope? Scope,
    string? InstalledVersion,
    string? AvailableVersion,
    PackageIdentityStatus IdentityStatus,
    PackageUpdateStatus UpdateStatus,
    VersionComparisonConfidence ComparisonConfidence,
    PackagePinStatus PinStatus,
    string Evidence,
    DateTimeOffset QueriedAt)
{
    public PackageCompatibilityStatus CompatibilityStatus => PackageCompatibilityStatus.NotEvaluated;
}

public sealed record PackageCatalogCheckResult(IReadOnlyList<PackageResolution> Packages,
    CatalogAvailability Availability, IReadOnlyList<PackageCatalogDiagnostic> Diagnostics, DateTimeOffset QueriedAt);
