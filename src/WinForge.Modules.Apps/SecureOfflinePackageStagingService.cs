using System.IO;
using System.Security.Cryptography;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

/// <summary>
/// Binds fresh independent local trust verification to filesystem staging, then verifies the
/// protected copy again. This is NOT installation preflight/approval; the 040 gate stays closed.
/// ZIP extraction is deliberately not part of this first boundary.
/// </summary>
public sealed class SecureOfflinePackageStagingService(
    OfflinePackageVerificationService verifier,
    ITrustedSignerPolicySecurityInspector policySecurity,
    ISecureDeploymentStagingProvider staging)
{
    public async Task<SecureStagingResult> StageAsync(string packageDirectory, CancellationToken ct = default)
    {
        ISecureDeploymentStagingLease? lease = null;
        try
        {
            var security = await policySecurity.InspectPolicySecurityAsync(ct).ConfigureAwait(false);
            if (!security.PassedReadOnlyChecks)
                return new(new(SecureStagingStatus.UnsafeAcl, security.Diagnostics), null);
            if (!Directory.Exists(packageDirectory))
                return Failure(SecureStagingStatus.UnsupportedSecurityBoundary, "DirectoryStagingRequired", "Only unpacked directory packages are supported for staging.");
            var verified = await verifier.VerifyPackageAsync(packageDirectory, ct).ConfigureAwait(false);
            if (!Trusted(verified)) return Failure(SecureStagingStatus.ValidationFailed, "StagingTrustRejected", "Fresh trusted signature and integrity verification is required.");
            var files = verified.FileResults.Select(f => new SecureStagingFile(f.RelativePath, f.ExpectedSizeBytes, f.ExpectedSha256)).ToList();
            byte[] manifest = await ReadBoundedAsync(Path.Combine(packageDirectory, "package.json"), 10 * 1024 * 1024, ct).ConfigureAwait(false);
            string manifestHash = Convert.ToHexString(SHA256.HashData(manifest));
            if (!manifestHash.Equals(verified.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                return Failure(SecureStagingStatus.HashMismatch, "StagingManifestChanged", "Manifest changed after verification.");
            byte[] signature = await ReadBoundedAsync(Path.Combine(packageDirectory, "package.sig"), 256 * 1024, ct).ConfigureAwait(false);
            files.Add(new("package.json", manifest.Length, manifestHash));
            files.Add(new("package.sig", signature.Length, Convert.ToHexString(SHA256.HashData(signature))));
            var staged = await staging.StageAsync(new(packageDirectory, files), ct).ConfigureAwait(false);
            lease = staged.Lease;
            if (staged.Assessment.Status != SecureStagingStatus.SecureStagingAvailable) return staged;
            if (lease is null)
                return Failure(SecureStagingStatus.Indeterminate, "StagingLeaseMissing", "Staging provider did not return a protected lease.");
            security = await policySecurity.InspectPolicySecurityAsync(ct).ConfigureAwait(false);
            var copied = await verifier.VerifyPackageAsync(lease.DirectoryPath, ct).ConfigureAwait(false);
            if (!security.PassedReadOnlyChecks || !Trusted(copied) ||
                !string.Equals(verified.ManifestSha256, copied.ManifestSha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(verified.SignerKeyId, copied.SignerKeyId, StringComparison.OrdinalIgnoreCase))
            {
                var cleanup = await lease.CleanupAsync().ConfigureAwait(false);
                return new(new(SecureStagingStatus.ValidationFailed,
                    [new("ProtectedPackageVerificationFailed", "Protected package trust/identity changed; execution remains disabled."), .. cleanup.Diagnostics]), null);
            }
            var final = await lease.RevalidateAsync(ct).ConfigureAwait(false);
            if (final.Status == SecureStagingStatus.SecureStagingAvailable) return new(final, lease);
            var failedCleanup = await lease.CleanupAsync().ConfigureAwait(false);
            return new(new(final.Status, [.. final.Diagnostics, .. failedCleanup.Diagnostics]), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            var cleanup = lease is null ? null : await lease.CleanupAsync().ConfigureAwait(false);
            return new(new(ex is OperationCanceledException ? SecureStagingStatus.Cancelled : SecureStagingStatus.Indeterminate,
                [new("PackageStagingFailed", "Package staging failed without granting execution authority.", ErrorCode: ex.HResult), .. cleanup?.Diagnostics ?? []]), null);
        }
    }
    private static bool Trusted(OfflinePackageVerificationResult result) => result is
        { OverallStatus: PackageVerificationStatus.TrustedAndIntact, SignatureStatus: ManifestSignatureStatus.ValidTrusted,
            IntegrityStatus: FileIntegrityStatus.Verified, ManifestSha256: not null, SignerKeyId: not null };
    private static SecureStagingResult Failure(SecureStagingStatus status, string code, string message) => new(new(status, [new(code, message)]), null);
    private static async Task<byte[]> ReadBoundedAsync(string path, int limit, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (file.Length > limit) throw new IOException("Package metadata exceeds its limit.");
        using var result = new MemoryStream();
        byte[] buffer = new byte[4096];
        int count;
        while ((count = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (result.Length + count > limit) throw new IOException("Package metadata grew beyond its limit.");
            result.Write(buffer, 0, count);
        }
        return result.ToArray();
    }
}
