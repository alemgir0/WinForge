namespace WinForge.Core.Apps;

public static class OfflineDeploymentPackageSchema
{
    public const string SchemaType = "WinForge.OfflineDeploymentPackage";
    public const int CurrentVersion = 1;
    public const string ManifestFileName = "package.json";
    public const string DefaultPackageFolderName = "WinForge-Offline-Package";
    public const string TrustNotice =
        "Manifest is unsigned. File SHA-256 values record observed content or upstream manifest comparison only and do not establish publisher signature trust or deployment authorization.";
    public const string CompletionNotice =
        "Package prepared for transfer. Offline trust verification and installation are not available in this milestone.";
}

public enum PackageArchitecture
{
    X64,
    X86,
    Arm64,
    Neutral
}

public enum OfflinePackageOutputFormat
{
    Directory,
    UsbDirectory,
    ZipArchive
}

public enum PackageResolutionStatus
{
    ReadyToDownload,
    ReadyWithLimitations,
    Unsupported,
    Unresolved
}

public enum PackageDownloadStatus
{
    NotStarted,
    Queued,
    Downloading,
    Validating,
    Downloaded,
    Failed,
    Canceled,
    TimedOut,
    Skipped
}

public enum ChecksumVerificationStatus
{
    UpstreamHashVerified,
    HashRecordedOnly,
    VerificationUnavailable,
    VerificationFailed
}

public enum OfflineReadinessStatus
{
    CandidateNotProvenOfflineReady,
    ReadyWithKnownLimitations,
    NotDownloadable
}

public enum PackageTrustStatus
{
    UnsignedManifestNotTrusted
}

public enum PackageLimitationKind
{
    OfflineInstallNotProven,
    WebBootstrapInstaller,
    ArchitectureAmbiguity,
    UnsupportedArchitecture,
    UnsupportedWindowsVersion,
    UnknownDependencies,
    MissingDependencies,
    WindowsFeatureRequired,
    StoreLicensingRequired,
    UnsupportedInstallerType,
    PackageAgreementsRequired,
    AuthenticationRequired,
    MissingInstallerMetadata
}

public enum PackageDependencyKind
{
    Package,
    WindowsFeature,
    WindowsLibrary,
    External
}

public sealed record CuratedOfflinePackageCandidate(string PackageId, string DisplayName);

public sealed record PackageLimitation(
    PackageLimitationKind Kind,
    string Message,
    bool IsBlocking = false);

public sealed record PackageDependencyRecord(
    PackageDependencyKind Kind,
    string Id,
    string? MinimumVersion = null,
    bool IsIncludedInPackage = false,
    string? RelativeFilePath = null,
    string? Sha256 = null,
    long? FileSizeBytes = null,
    string? Notes = null);

public sealed record CatalogPackageResolutionCandidate(
    string PackageId,
    string PackageName,
    string? Publisher,
    PackageSourceIdentity? Source,
    string? PinnedVersion,
    PackageArchitecture RequestedArchitecture,
    PackageArchitecture? ResolvedArchitecture,
    string? InstallerType,
    string? NestedInstallerType,
    InstallationScope? Scope,
    string? Locale,
    string? MinimumOsVersion,
    long? EstimatedSizeBytes,
    string? ExpectedSha256,
    bool IsWebBootstrapInstaller,
    bool RequiresPackageAgreements,
    bool RequiresAuthentication,
    IReadOnlyList<PackageDependencyRecord> DeclaredDependencies,
    DateTimeOffset ResolvedAtUtc,
    string? UnresolvedReason = null);

public sealed record OfflinePackageCatalogResolutionResult(
    CatalogAvailability Availability,
    IReadOnlyList<CatalogPackageResolutionCandidate> Candidates,
    IReadOnlyList<PackageCatalogDiagnostic> Diagnostics,
    DateTimeOffset ResolvedAtUtc);

/// <summary>
/// Separates (A) user-selected catalog package identity from (B) observed local installed-application identity.
/// </summary>
public sealed record OfflinePackagePlanItem(
    string PackageId,
    string PackageName,
    string? Publisher,
    PackageSourceIdentity? Source,
    string? PinnedVersion,
    PackageArchitecture TargetArchitecture,
    PackageArchitecture? ResolvedArchitecture,
    string TargetOsVersion,
    string? MinimumOsVersion,
    string? InstallerType,
    InstallationScope? Scope,
    string? Locale,
    long? EstimatedSizeBytes,
    string? ExpectedSha256,
    IReadOnlyList<PackageDependencyRecord> Dependencies,
    PackageResolutionStatus ResolutionStatus,
    OfflineReadinessStatus ReadinessStatus,
    IReadOnlyList<PackageLimitation> Limitations,
    DateTimeOffset ResolvedAtUtc,
    PackageIdentityStatus InstalledIdentityStatus,
    ApplicationRegistrationIdentity? InstalledRegistrationIdentity,
    string? InstalledVersion);

public sealed record OfflinePackageBuildRequest(
    IReadOnlyList<string> PackageIds,
    PackageArchitecture TargetArchitecture,
    string TargetOsVersion,
    OfflinePackageOutputFormat OutputFormat,
    string DestinationPath,
    string? PackageFolderName = null,
    string? OptionalWinForgeExecutablePath = null);

public sealed record OfflinePackageAnalysisResult(
    bool CanProceedToDownload,
    IReadOnlyList<OfflinePackagePlanItem> Items,
    PackageArchitecture TargetArchitecture,
    string TargetOsVersion,
    OfflinePackageOutputFormat OutputFormat,
    string DestinationPath,
    long? TotalKnownEstimatedSizeBytes,
    bool HasUnknownSizes,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics,
    DateTimeOffset AnalyzedAtUtc);

public sealed record PackageDownloadRequest(
    string PackageId,
    string SourceName,
    string PinnedVersion,
    PackageArchitecture Architecture,
    string StagingDirectory,
    string? InstallerType = null,
    string? Locale = null,
    InstallationScope? Scope = null);

public sealed record StagedInstallerFile(
    string RelativePathInStaging,
    string FileName,
    long FileSizeBytes,
    string? UpstreamExpectedSha256 = null,
    bool IsDependency = false,
    string? DependencyPackageId = null);

public sealed record PackageDownloadAdapterResult(
    PackageDownloadStatus Status,
    IReadOnlyList<StagedInstallerFile> DownloadedFiles,
    string? UpstreamExpectedSha256 = null,
    string? ResolvedInstallerType = null,
    string? MinimumOsVersion = null,
    bool? IsWebBootstrapInstaller = null,
    IReadOnlyList<PackageDependencyRecord>? DiscoveredDependencies = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    int? ExitCode = null);

public sealed record OfflinePackageFileRecord(
    string RelativePath,
    string FileName,
    long FileSizeBytes,
    string Sha256,
    string? UpstreamExpectedSha256,
    ChecksumVerificationStatus ChecksumVerificationStatus,
    string ChecksumProvenance);

public sealed record BundledRuntimeFileRecord(
    string RelativePath,
    string FileName,
    long FileSizeBytes,
    string Sha256,
    string TrustStatus);

public sealed record OfflinePackageManifestEntry(
    string PackageId,
    string PackageName,
    string? Publisher,
    PackageSourceIdentity Source,
    string PinnedVersion,
    string TargetArchitecture,
    string ResolvedArchitecture,
    string InstallerType,
    InstallationScope? Scope,
    string? Locale,
    string? MinimumOsVersion,
    IReadOnlyList<OfflinePackageFileRecord> Files,
    IReadOnlyList<PackageDependencyRecord> Dependencies,
    ChecksumVerificationStatus ChecksumVerificationStatus,
    OfflineReadinessStatus ReadinessStatus,
    IReadOnlyList<PackageLimitation> Limitations,
    DateTimeOffset CatalogResolvedAtUtc,
    DateTimeOffset DownloadedAtUtc);

public sealed record OfflineDeploymentPackageManifest(
    string SchemaType,
    int SchemaVersion,
    DateTimeOffset CreatedAtUtc,
    OfflineInventoryProducer Producer,
    PackageTrustStatus TrustStatus,
    string TrustNotice,
    OfflineInventoryTarget Target,
    BundledRuntimeFileRecord? BundledRuntime,
    IReadOnlyList<OfflinePackageManifestEntry> Packages);

public sealed record OfflinePackageItemBuildStatus(
    string PackageId,
    string PackageName,
    string? PinnedVersion,
    PackageDownloadStatus DownloadStatus,
    ChecksumVerificationStatus ChecksumStatus,
    OfflineReadinessStatus ReadinessStatus,
    IReadOnlyList<OfflinePackageFileRecord> Files,
    IReadOnlyList<PackageDependencyRecord> Dependencies,
    IReadOnlyList<PackageLimitation> Limitations,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record OfflinePackageBuildProgress(
    string PackageId,
    PackageDownloadStatus Status,
    string Message,
    int CompletedCount,
    int TotalCount);

public sealed record OfflinePackageBuildLimits
{
    public static OfflinePackageBuildLimits Default { get; } = new();

    public long MaxSingleInstallerSizeBytes { get; init; } = 4_294_967_295L;
    public long MaxTotalPackageSizeBytes { get; init; } = 16L * 1024 * 1024 * 1024;
    public long Fat32MaxFileSizeBytes { get; init; } = 4_294_967_295L;
    public long MinimumFreeSpaceReserveBytes { get; init; } = 64L * 1024 * 1024;
    public int MaxRelativePathLength { get; init; } = 180;
    public int MaxFullTargetPathLength { get; init; } = 240;
    public TimeSpan PerPackageDownloadTimeout { get; init; } = TimeSpan.FromMinutes(10);
}

public sealed record OfflinePackageBuildResult(
    bool IsSuccess,
    string? OutputPath,
    OfflinePackageOutputFormat OutputFormat,
    OfflineDeploymentPackageManifest? Manifest,
    IReadOnlyList<OfflinePackageItemBuildStatus> PackageStatuses,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics,
    DateTimeOffset CompletedAtUtc);

public sealed record TargetVolumeInfo(
    string RootPath,
    bool IsReady,
    bool IsRemovable,
    string? FileSystemFormat,
    long AvailableFreeSpaceBytes);

public sealed record StagedFileInspection(
    string FullPath,
    string RelativePathInStaging,
    string FileName,
    long FileSizeBytes,
    string Sha256);

public interface IOfflinePackageCatalogResolver
{
    Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
        IReadOnlyList<string> packageIds,
        PackageArchitecture targetArchitecture,
        CancellationToken cancellationToken = default);
}

public interface IOfflinePackageDownloadClient
{
    Task<PackageDownloadAdapterResult> DownloadAsync(
        PackageDownloadRequest request,
        CancellationToken cancellationToken = default);
}

public interface IOfflinePackageFileSystem
{
    TargetVolumeInfo InspectDestinationVolume(string destinationPath);

    string CreateStagingDirectory(string prefix);

    void DeleteDirectoryIfExists(string directoryPath);

    Task<StagedFileInspection> InspectAndHashStagedFileAsync(
        string stagingRootDirectory,
        string relativeFilePath,
        CancellationToken cancellationToken = default);

    Task<StagedFileInspection> InspectExternalFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<string> FinalizePackageOutputAsync(
        string stagingPackageRootDirectory,
        string destinationPath,
        string packageFolderName,
        OfflinePackageOutputFormat outputFormat,
        CancellationToken cancellationToken = default);
}
