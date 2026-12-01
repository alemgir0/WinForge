namespace WinForge.Core.Apps;

public enum SecureStagingStatus
{
    SecureStagingAvailable,
    CleanedUp,
    UnsafeStagingRoot,
    UnsafeOwnership,
    UnsafeAcl,
    UntrustedWritableAncestor,
    ReparsePointDetected,
    FileIdentityMismatch,
    HashMismatch,
    UnsafeFilesystem,
    UnsupportedSecurityBoundary,
    ValidationFailed,
    Cancelled,
    Indeterminate
}

/// <summary>Expected bytes from fresh trusted-manifest verification, not executable instructions.</summary>
public sealed record SecureStagingFile(string RelativePath, long Length, string Sha256);

/// <summary>Filesystem copying only. The caller must independently validate local signer trust.</summary>
public sealed record SecureStagingRequest(string SourceDirectory, IReadOnlyList<SecureStagingFile> Files);

public sealed record StagedFileIdentity(string RelativePath, ulong VolumeSerialNumber, string FileId,
    long Length, string Sha256);

public sealed record SecureStagingAssessment(SecureStagingStatus Status,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics)
{
    public bool IsDeploymentAuthorized => false;
}

public sealed record SecureStagingResult(SecureStagingAssessment Assessment, ISecureDeploymentStagingLease? Lease);

/// <summary>
/// Keeps handles alive while staged content is retained. Disposal cleans only recorded owned objects.
/// A passing revalidation is not permission to execute or proof that CreateProcess uses these handles.
/// </summary>
public interface ISecureDeploymentStagingLease : IAsyncDisposable
{
    string DirectoryPath { get; }
    IReadOnlyList<StagedFileIdentity> Files { get; }
    Task<SecureStagingAssessment> RevalidateAsync(CancellationToken cancellationToken = default);
    Task<SecureStagingAssessment> CleanupAsync();
}

public interface ISecureDeploymentStagingProvider
{
    Task<SecureStagingResult> StageAsync(SecureStagingRequest request, CancellationToken cancellationToken = default);
}
