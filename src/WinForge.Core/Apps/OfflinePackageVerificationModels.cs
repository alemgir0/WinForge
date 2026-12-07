using Microsoft.Win32.SafeHandles;

namespace WinForge.Core.Apps;

public static class OfflinePackageSignatureSchema
{
    public const string SchemaType = "WinForge.OfflinePackageSignature";
    public const int CurrentVersion = 1;
    public const string SignatureFileName = "package.sig";
    public const string AlgorithmRsaPssSha256 = "RSA-PSS-SHA256";
    public const int MinimumRsaKeySizeBits = 2048;

    public const string TrustedSignerPolicySchemaType = "WinForge.TrustedSignerPolicy";
    public const int TrustedSignerPolicyVersion = 1;
    public const string DefaultTrustedSignerPolicyFileName = "trusted-signers.json";

    public const string VerificationOnlyNotice =
        "Verification complete. Offline package installation and updates are not available in this milestone (Milestone 040 must revalidate package bytes immediately before use).";
}

public enum ManifestSignatureStatus
{
    ValidTrusted,
    ValidUntrusted,
    Missing,
    Invalid,
    Unsupported
}

public enum FileIntegrityStatus
{
    Verified,
    Failed,
    Incomplete,
    Unavailable
}

public enum PackageVerificationStatus
{
    TrustedAndIntact,
    IntegrityOnly,
    UntrustedSigner,
    InvalidSignature,
    Corrupted,
    Unsupported,
    Incomplete
}

public enum SignerCertificateValidityStatus
{
    NotApplicable,
    Valid,
    Expired,
    NotYetValid,
    Invalid,
    Unknown
}

public enum OfflineRevocationStatus
{
    RevocationUnknownOffline,
    NotApplicable
}

public enum InstallerAuthenticodeStatus
{
    ValidSignatureOfflineRevocationUnknown,
    UnsignedExecutable,
    InvalidSignature,
    UntrustedOrUnknownPublisher,
    CertificateExpired,
    NotApplicable,
    NotEvaluated
}

public sealed record OfflinePackageSignerMetadata(
    string? DisplayName = null,
    string? CertificateThumbprint = null,
    DateTimeOffset? NotBeforeUtc = null,
    DateTimeOffset? NotAfterUtc = null,
    string? PublicKeySpkiBase64 = null);

/// <summary>
/// Detached signature envelope stored in package.sig.
/// All metadata inside this envelope is untrusted until verified against the local trusted-signer policy.
/// </summary>
public sealed record OfflinePackageSignatureEnvelope(
    string SchemaType,
    int SchemaVersion,
    string Algorithm,
    string KeyId,
    string ManifestSha256,
    DateTimeOffset SignedAtUtc,
    string SignatureBase64,
    OfflinePackageSignerMetadata? SignerMetadata = null);

public sealed record TrustedSignerEntry(
    string KeyId,
    string PublicKeySpkiBase64,
    string DisplayName,
    DateTimeOffset? NotBeforeUtc = null,
    DateTimeOffset? NotAfterUtc = null,
    string? CertificateThumbprint = null,
    string? Notes = null);

public sealed record TrustedSignerPolicyDocument(
    string SchemaType,
    int SchemaVersion,
    IReadOnlyList<TrustedSignerEntry> TrustedSigners);

public sealed record TrustedSignerPolicyLoadResult(
    bool IsValid,
    string? SourceDescription,
    IReadOnlyList<TrustedSignerEntry> TrustedSigners,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics);

public sealed record SigningKeyIdentity(
    string KeyId,
    string DisplayName,
    string PublicKeySpkiBase64,
    string? CertificateThumbprint = null,
    DateTimeOffset? NotBeforeUtc = null,
    DateTimeOffset? NotAfterUtc = null);

public sealed record InstallerAuthenticodeInspectResult(
    InstallerAuthenticodeStatus Status,
    string? PublisherDisplayName = null,
    string? CertificateThumbprint = null,
    DateTimeOffset? NotBeforeUtc = null,
    DateTimeOffset? NotAfterUtc = null,
    OfflineRevocationStatus RevocationStatus = OfflineRevocationStatus.RevocationUnknownOffline,
    int? NativeStatusCode = null,
    string? DiagnosticMessage = null);

public sealed record VerifiedPackageFileEntry(
    string RelativePath,
    string FileName,
    string? PackageId,
    bool IsDependency,
    bool IsBundledRuntime,
    long ExpectedSizeBytes,
    long? ActualSizeBytes,
    string ExpectedSha256,
    string? ActualSha256,
    bool IsIntegrityVerified,
    ChecksumVerificationStatus UpstreamProvenanceStatus,
    InstallerAuthenticodeInspectResult AuthenticodeResult,
    string? FailureCode = null,
    string? FailureMessage = null);

public sealed record VerifiedPackageDescriptor(
    string PackageId,
    string PackageName,
    string? PinnedVersion,
    string? InstallerType,
    string? PrimaryRelativePath,
    string? PrimaryExpectedSha256,
    int InstallerFileCount = 1,
    bool HasUnbundledDependency = false);

/// <summary>
/// Verification snapshot for handoff to future Milestone 040.
/// Never grants permanent execution authorization; Milestone 040 must revalidate immediately before use.
/// </summary>
public sealed record OfflinePackageVerificationReceipt(
    Guid ReceiptId,
    string PackageSourcePath,
    string ManifestSha256,
    PackageVerificationStatus VerificationStatus,
    ManifestSignatureStatus SignatureStatus,
    FileIntegrityStatus IntegrityStatus,
    string? VerifiedSignerKeyId,
    string? VerifiedSignerDisplayName,
    IReadOnlyDictionary<string, string> VerifiedFileHashes,
    DateTimeOffset VerifiedAtUtc,
    bool IsDeploymentAuthorized = false);

public sealed record OfflinePackageVerificationLimits
{
    public static OfflinePackageVerificationLimits Default { get; } = new();

    public long MaxManifestBytes { get; init; } = 10 * 1024 * 1024;
    public long MaxSignatureBytes { get; init; } = 256 * 1024;
    public int MaxJsonDepth { get; init; } = 16;
    public int MaxZipEntryCount { get; init; } = 512;
    public long MaxSingleFileSizeBytes { get; init; } = 4_294_967_295L;
    public long MaxTotalUncompressedBytes { get; init; } = 16L * 1024 * 1024 * 1024;
    public double MaxZipCompressionRatio { get; init; } = 100.0;
    public long CompressionRatioCheckThresholdBytes { get; init; } = 1024 * 1024;
    public int MaxRelativePathLength { get; init; } = 180;
}

public sealed record OfflinePackageVerificationResult(
    PackageVerificationStatus OverallStatus,
    ManifestSignatureStatus SignatureStatus,
    FileIntegrityStatus IntegrityStatus,
    ChecksumVerificationStatus UpstreamProvenanceSummary,
    SignerCertificateValidityStatus CertificateValidityStatus,
    OfflineRevocationStatus RevocationStatus,
    string PackageSourcePath,
    string? PackageName,
    DateTimeOffset? PackageCreatedAtUtc,
    string? PackageSchema,
    PackageTrustStatus? ManifestTrustStatus,
    string? SignerKeyId,
    string? SignerDisplayName,
    string? ManifestSha256,
    int InstallerCount,
    int DependencyCount,
    IReadOnlyList<VerifiedPackageFileEntry> FileResults,
    IReadOnlyList<PackageLimitation> PackageLimitations,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics,
    OfflinePackageVerificationReceipt? Receipt,
    DateTimeOffset VerifiedAtUtc,
    bool IsDeploymentAuthorized = false,
    IReadOnlyList<VerifiedPackageDescriptor>? PackageDescriptors = null);

public sealed record OfflinePackageSigningResult(
    bool IsSuccess,
    string? SignatureFilePath,
    OfflinePackageSignatureEnvelope? Envelope,
    OfflinePackageVerificationResult? PostSignVerification,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics,
    DateTimeOffset CompletedAtUtc);

public interface ITrustedSignerPolicyProvider
{
    Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default);
}

public interface IOfflinePackageSigner
{
    Task<IReadOnlyList<SigningKeyIdentity>> GetAvailableSigningIdentitiesAsync(CancellationToken cancellationToken = default);

    Task<OfflinePackageSignatureEnvelope> SignManifestBytesAsync(
        ReadOnlyMemory<byte> exactManifestUtf8Bytes,
        string selectedKeyId,
        CancellationToken cancellationToken = default);
}

public interface IVerifiedPackageFileSystem
{
    bool TryPinDirectory(
        string directoryPath,
        out IDisposable? pinHandle,
        out string canonicalDirectoryPath,
        out bool isReparseOrUnsafe,
        out int errorCode);

    bool TryOpenVerifiedFileForRead(
        string filePath,
        string canonicalRootPrefix,
        string canonicalParentPrefix,
        out SafeFileHandle? fileHandle,
        out long fileLength,
        out bool isReparseOrUnsafe,
        out int errorCode);

    // Successful publication transfers the still-open file handle to the caller.
    bool TryWriteNewFileAtomically(
        IDisposable directoryPin,
        string canonicalDirectoryPath,
        string targetFileName,
        ReadOnlySpan<byte> bytes,
        out SafeFileHandle? publishedFile,
        out bool isUnsafe,
        out int errorCode,
        out int cleanupErrorCode);

    bool TryVerifyPublishedFile(
        IDisposable directoryPin,
        string targetFileName,
        SafeFileHandle publishedFile,
        out int errorCode);

    bool TryDeleteOwnedFile(SafeFileHandle publishedFile, out int errorCode);
}

public interface IInstallerAuthenticodeInspector
{
    Task<InstallerAuthenticodeInspectResult> InspectFileAsync(
        string fullFilePath,
        CancellationToken cancellationToken = default);

    Task<InstallerAuthenticodeInspectResult> InspectFileHandleAsync(
        SafeFileHandle fileHandle,
        string fullFilePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new InstallerAuthenticodeInspectResult(
            Status: InstallerAuthenticodeStatus.NotEvaluated,
            RevocationStatus: OfflineRevocationStatus.NotApplicable,
            DiagnosticMessage: "The configured Authenticode inspector does not support verified file handles."));
    }
}
