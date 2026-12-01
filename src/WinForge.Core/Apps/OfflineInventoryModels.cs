namespace WinForge.Core.Apps;

public static class OfflineInventorySchema
{
    public const int CurrentVersion = 1;
    public const string ProducerName = "WinForge";
    public const string WindowsOsFamily = "Windows";
    public const string DefaultFileName = "inventory.json";
}

public sealed record OfflineInventoryProducer(string Name, int SchemaVersion);

public sealed record OfflineInventoryTarget(string OsFamily, string OsVersion, string Architecture);

/// <summary>
/// Portable, privacy-minimized application inventory record.
/// VerifiedPackageId, PackageSource, and AvailableVersion are populated only when IdentityStatus is Verified.
/// </summary>
public sealed record OfflineInventoryApplication(
    ApplicationRegistrationIdentity RegistrationIdentity,
    string DisplayName,
    string? DisplayVersion,
    string? Publisher,
    InstallationScope Scope,
    string RegistrationSource,
    string? RegistryView,
    string? VerifiedPackageId,
    PackageSourceIdentity? PackageSource,
    PackageIdentityStatus IdentityStatus,
    PackageUpdateStatus UpdateStatus,
    string? AvailableVersion = null);

public sealed record OfflineInventoryDocument(
    int SchemaVersion,
    DateTimeOffset ExportedAtUtc,
    OfflineInventoryProducer Producer,
    OfflineInventoryTarget Target,
    IReadOnlyList<OfflineInventoryApplication> Applications);

public sealed record OfflineInventoryDiagnostic(
    string Code,
    string Message,
    string? Field = null,
    int? ErrorCode = null);

public sealed record OfflineInventoryValidationLimits
{
    public static OfflineInventoryValidationLimits Default { get; } = new();

    public long MaxFileSizeBytes { get; init; } = 10 * 1024 * 1024;
    public int MaxApplicationCount { get; init; } = 10_000;
    public int MaxJsonDepth { get; init; } = 16;
    public int MaxDisplayNameLength { get; init; } = 512;
    public int MaxVersionLength { get; init; } = 256;
    public int MaxPublisherLength { get; init; } = 512;
    public int MaxIdentitySourceLength { get; init; } = 128;
    public int MaxIdentityIdLength { get; init; } = 1024;
    public int MaxPackageIdLength { get; init; } = 256;
    public int MaxSourceFieldLength { get; init; } = 256;
    public int MaxRegistryViewLength { get; init; } = 32;
    public int MaxTargetFieldLength { get; init; } = 128;
}

public sealed record OfflineInventoryExportResult(
    bool IsSuccess,
    string? DestinationPath,
    OfflineInventoryDocument? Document,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics);

public sealed record OfflineInventoryImportResult(
    bool IsSuccess,
    string? SourcePath,
    OfflineInventoryDocument? Document,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics);

/// <summary>
/// Platform boundary for local target metadata and safe, non-destructive inventory file I/O.
/// </summary>
public interface IOfflineInventoryStore
{
    OfflineInventoryTarget GetLocalTarget();

    Task<string> WriteExportFileAsync(
        string destinationPath,
        ReadOnlyMemory<byte> utf8Json,
        bool allowOverwrite = false,
        CancellationToken cancellationToken = default);

    Task<byte[]> ReadImportFileAsync(
        string sourcePath,
        long maxBytes,
        CancellationToken cancellationToken = default);
}
