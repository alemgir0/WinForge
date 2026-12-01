using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

/// <summary>
/// Performs 100% offline integrity, detached-signature, trusted-signer policy, and installer provenance
/// verification for WinForge offline deployment packages (directories, USB folders, and ZIP archives),
/// as well as explicit user-triggered detached manifest signing.
/// Never executes installers, never accesses the network, and never auto-enrolls signing keys into local trust policy.
/// </summary>
public sealed class OfflinePackageVerificationService
{
    private static readonly JsonWriterOptions SignatureWriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle",
        ".bat", ".cmd", ".ps1", ".vbs", ".js", ".wsf", ".scr", ".com", ".dll", ".sys"
    };

    private readonly ITrustedSignerPolicyProvider _policyProvider;
    private readonly IOfflinePackageSigner? _packageSigner;
    private readonly IInstallerAuthenticodeInspector? _authenticodeInspector;
    private readonly OfflinePackageVerificationLimits _limits;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public OfflinePackageVerificationService(
        ITrustedSignerPolicyProvider policyProvider,
        IOfflinePackageSigner? packageSigner = null,
        IInstallerAuthenticodeInspector? authenticodeInspector = null,
        OfflinePackageVerificationLimits? limits = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        ArgumentNullException.ThrowIfNull(policyProvider);
        _policyProvider = policyProvider;
        _packageSigner = packageSigner;
        _authenticodeInspector = authenticodeInspector;
        _limits = limits ?? OfflinePackageVerificationLimits.Default;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<SigningKeyIdentity>> GetAvailableSigningIdentitiesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_packageSigner is null)
            return [];

        return await _packageSigner.GetAvailableSigningIdentitiesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<OfflinePackageVerificationResult> VerifyPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(packagePath))
        {
            return CreateEarlyFailureResult(
                packagePath ?? "",
                PackageVerificationStatus.Incomplete,
                ManifestSignatureStatus.Missing,
                FileIntegrityStatus.Unavailable,
                [new("InvalidPackagePath", "Package path is required.", "packagePath")]);
        }

        string trimmedPath = packagePath.Trim();
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmedPath);
        }
        catch (Exception ex)
        {
            return CreateEarlyFailureResult(
                trimmedPath,
                PackageVerificationStatus.Corrupted,
                ManifestSignatureStatus.Missing,
                FileIntegrityStatus.Failed,
                [new("InvalidPackagePath", $"Package path is malformed: {ex.Message}", "packagePath", ex.HResult)]);
        }

        if (File.Exists(fullPath) &&
            string.Equals(Path.GetFileName(fullPath), OfflineDeploymentPackageSchema.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            string? parentDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                fullPath = parentDir;
        }

        if (Directory.Exists(fullPath))
        {
            return await VerifyDirectoryPackageAsync(fullPath, cancellationToken).ConfigureAwait(false);
        }

        if (File.Exists(fullPath))
        {
            return await VerifyZipPackageAsync(fullPath, cancellationToken).ConfigureAwait(false);
        }

        return CreateEarlyFailureResult(
            fullPath,
            PackageVerificationStatus.Incomplete,
            ManifestSignatureStatus.Missing,
            FileIntegrityStatus.Unavailable,
            [new("PackageSourceNotFound", $"Package directory or archive '{fullPath}' does not exist.", "packagePath")]);
    }

    public async Task<OfflinePackageSigningResult> SignPreparedPackageAsync(
        string packageDirectoryPath,
        string selectedKeyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<OfflineInventoryDiagnostic>();

        if (string.IsNullOrWhiteSpace(packageDirectoryPath))
        {
            diagnostics.Add(new("InvalidPackagePath", "Package directory path is required for signing.", "packageDirectoryPath"));
            return new OfflinePackageSigningResult(false, null, null, null, diagnostics, _utcNowProvider());
        }

        if (string.IsNullOrWhiteSpace(selectedKeyId))
        {
            diagnostics.Add(new("SigningKeyNotSelected", "An explicit signing key identifier must be selected by the user.", "selectedKeyId"));
            return new OfflinePackageSigningResult(false, null, null, null, diagnostics, _utcNowProvider());
        }

        if (_packageSigner is null)
        {
            diagnostics.Add(new("SigningIdentityUnavailable", "No package signing provider is configured.", "selectedKeyId"));
            return new OfflinePackageSigningResult(false, null, null, null, diagnostics, _utcNowProvider());
        }

        string fullDirPath;
        try
        {
            fullDirPath = Path.GetFullPath(packageDirectoryPath.Trim());
        }
        catch (Exception ex)
        {
            diagnostics.Add(new("InvalidPackagePath", $"Package directory path is invalid: {ex.Message}", "packageDirectoryPath", ex.HResult));
            return new OfflinePackageSigningResult(false, null, null, null, diagnostics, _utcNowProvider());
        }

        if (File.Exists(fullDirPath) &&
            string.Equals(Path.GetFileName(fullDirPath), OfflineDeploymentPackageSchema.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            fullDirPath = Path.GetDirectoryName(fullDirPath) ?? fullDirPath;
        }

        if (!Directory.Exists(fullDirPath))
        {
            diagnostics.Add(new("PackageDirectoryNotFound", "Only unpacked directory packages can be signed directly.", fullDirPath));
            return new OfflinePackageSigningResult(false, null, null, null, diagnostics, _utcNowProvider());
        }

        string sigPath = Path.Combine(fullDirPath, OfflinePackageSignatureSchema.SignatureFileName);
        if (File.Exists(sigPath))
        {
            diagnostics.Add(new("SignatureFileAlreadyExists", $"Detached signature '{OfflinePackageSignatureSchema.SignatureFileName}' already exists and will not be overwritten automatically.", sigPath));
            return new OfflinePackageSigningResult(false, null, null, null, diagnostics, _utcNowProvider());
        }

        OfflinePackageVerificationResult preVerification = await VerifyDirectoryPackageAsync(fullDirPath, cancellationToken).ConfigureAwait(false);
        if (preVerification.IntegrityStatus != FileIntegrityStatus.Verified ||
            preVerification.OverallStatus != PackageVerificationStatus.IntegrityOnly)
        {
            diagnostics.Add(new(
                "CannotSignUnverifiedPackage",
                $"Package integrity must be fully verified before signing (current status: {preVerification.OverallStatus}, integrity: {preVerification.IntegrityStatus}).",
                fullDirPath));
            diagnostics.AddRange(preVerification.Diagnostics.Where(d => d.Code != "MissingManifestSignature"));
            return new OfflinePackageSigningResult(false, null, null, preVerification, diagnostics, _utcNowProvider());
        }

        string manifestPath = Path.Combine(fullDirPath, OfflineDeploymentPackageSchema.ManifestFileName);
        byte[] exactManifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken).ConfigureAwait(false);

        OfflinePackageSignatureEnvelope envelope;
        try
        {
            envelope = await _packageSigner.SignManifestBytesAsync(
                exactManifestBytes,
                selectedKeyId.Trim(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            diagnostics.Add(new("SigningFailed", $"Failed to sign manifest with key '{selectedKeyId}': {ex.Message}", "selectedKeyId", ex.HResult));
            return new OfflinePackageSigningResult(false, null, null, preVerification, diagnostics, _utcNowProvider());
        }

        byte[] signatureFileBytes = SerializeSignatureEnvelopeToUtf8Bytes(envelope);
        string tempSigPath = Path.Combine(fullDirPath, $"{OfflinePackageSignatureSchema.SignatureFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var fs = new FileStream(tempSigPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await fs.WriteAsync(signatureFileBytes, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempSigPath, sigPath, overwrite: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            diagnostics.Add(new("SignatureWriteFailed", $"Failed to write '{OfflinePackageSignatureSchema.SignatureFileName}' atomically: {ex.Message}", sigPath, ex.HResult));
            return new OfflinePackageSigningResult(false, null, envelope, preVerification, diagnostics, _utcNowProvider());
        }
        finally
        {
            try
            {
                if (File.Exists(tempSigPath))
                    File.Delete(tempSigPath);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }

        OfflinePackageVerificationResult postVerification = await VerifyDirectoryPackageAsync(fullDirPath, cancellationToken).ConfigureAwait(false);
        if (postVerification.IntegrityStatus != FileIntegrityStatus.Verified ||
            postVerification.SignatureStatus is not (ManifestSignatureStatus.ValidTrusted or ManifestSignatureStatus.ValidUntrusted))
        {
            try
            {
                if (File.Exists(sigPath))
                    File.Delete(sigPath);
            }
            catch
            {
                // Best-effort rollback of invalid signature file.
            }

            diagnostics.Add(new(
                "PostSignVerificationFailed",
                $"Post-signing verification failed with signature status '{postVerification.SignatureStatus}'.",
                sigPath));
            diagnostics.AddRange(postVerification.Diagnostics);
            return new OfflinePackageSigningResult(false, null, envelope, postVerification, diagnostics, _utcNowProvider());
        }

        return new OfflinePackageSigningResult(
            IsSuccess: true,
            SignatureFilePath: sigPath,
            Envelope: envelope,
            PostSignVerification: postVerification,
            Diagnostics: postVerification.Diagnostics,
            CompletedAtUtc: _utcNowProvider());
    }

    public static byte[] SerializeSignatureEnvelopeToUtf8Bytes(OfflinePackageSignatureEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, SignatureWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("schemaType", envelope.SchemaType);
            writer.WriteNumber("schemaVersion", envelope.SchemaVersion);
            writer.WriteString("algorithm", envelope.Algorithm);
            writer.WriteString("keyId", envelope.KeyId);
            writer.WriteString("manifestSha256", envelope.ManifestSha256);
            writer.WriteString("signedAtUtc", envelope.SignedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("signatureBase64", envelope.SignatureBase64);

            writer.WritePropertyName("signerMetadata");
            if (envelope.SignerMetadata is not null)
            {
                writer.WriteStartObject();
                WriteNullableString(writer, "displayName", envelope.SignerMetadata.DisplayName);
                WriteNullableString(writer, "certificateThumbprint", envelope.SignerMetadata.CertificateThumbprint);
                WriteNullableString(writer, "notBeforeUtc", envelope.SignerMetadata.NotBeforeUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                WriteNullableString(writer, "notAfterUtc", envelope.SignerMetadata.NotAfterUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                WriteNullableString(writer, "publicKeySpkiBase64", envelope.SignerMetadata.PublicKeySpkiBase64);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WriteEndObject();
            writer.Flush();
        }

        string json = Encoding.UTF8.GetString(ms.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(json);
    }

    private async Task<OfflinePackageVerificationResult> VerifyDirectoryPackageAsync(
        string directoryPath,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<OfflineInventoryDiagnostic>();
        string packageName = Path.GetFileName(directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        var rootDirInfo = new DirectoryInfo(directoryPath);
        if ((rootDirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            diagnostics.Add(new("ReparsePointRejected", "Package root directory is a symlink or reparse point.", directoryPath));
            return CreateEarlyFailureResult(directoryPath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        string manifestPath = Path.Combine(directoryPath, OfflineDeploymentPackageSchema.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            diagnostics.Add(new("MissingPackageManifest", $"Required '{OfflineDeploymentPackageSchema.ManifestFileName}' was not found in package directory.", directoryPath));
            return CreateEarlyFailureResult(directoryPath, PackageVerificationStatus.Incomplete, ManifestSignatureStatus.Missing, FileIntegrityStatus.Incomplete, diagnostics, packageName);
        }

        var manifestFileInfo = new FileInfo(manifestPath);
        if ((manifestFileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            diagnostics.Add(new("ReparsePointRejected", $"Manifest '{OfflineDeploymentPackageSchema.ManifestFileName}' is a symlink or reparse point.", manifestPath));
            return CreateEarlyFailureResult(directoryPath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        if (manifestFileInfo.Length <= 0 || manifestFileInfo.Length > _limits.MaxManifestBytes)
        {
            diagnostics.Add(new("ManifestFileSizeOutOfBounds", $"Manifest '{OfflineDeploymentPackageSchema.ManifestFileName}' size ({manifestFileInfo.Length} bytes) is outside allowed bounds.", manifestPath));
            return CreateEarlyFailureResult(directoryPath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        byte[] exactManifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        string manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(exactManifestBytes));

        byte[]? rawSignatureBytes = null;
        string sigPath = Path.Combine(directoryPath, OfflinePackageSignatureSchema.SignatureFileName);
        if (File.Exists(sigPath))
        {
            var sigInfo = new FileInfo(sigPath);
            if ((sigInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                diagnostics.Add(new("ReparsePointRejected", $"Signature file '{OfflinePackageSignatureSchema.SignatureFileName}' is a symlink or reparse point.", sigPath));
                return CreateEarlyFailureResult(directoryPath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Invalid, FileIntegrityStatus.Failed, diagnostics, packageName, manifestSha256);
            }

            if (sigInfo.Length <= 0 || sigInfo.Length > _limits.MaxSignatureBytes)
            {
                diagnostics.Add(new("SignatureFileSizeOutOfBounds", $"Signature file '{OfflinePackageSignatureSchema.SignatureFileName}' size ({sigInfo.Length} bytes) exceeds limit.", sigPath));
                return CreateEarlyFailureResult(directoryPath, PackageVerificationStatus.InvalidSignature, ManifestSignatureStatus.Invalid, FileIntegrityStatus.Failed, diagnostics, packageName, manifestSha256);
            }

            rawSignatureBytes = await File.ReadAllBytesAsync(sigPath, cancellationToken).ConfigureAwait(false);
        }

        SignatureEvaluationResult sigEval = await EvaluateDetachedSignatureAsync(
            exactManifestBytes,
            manifestSha256,
            rawSignatureBytes,
            cancellationToken).ConfigureAwait(false);
        diagnostics.AddRange(sigEval.Diagnostics);

        ManifestParseResult manifestParse = ParseAndValidateManifest(exactManifestBytes, packageName);
        diagnostics.AddRange(manifestParse.Diagnostics);

        if (manifestParse.IsUnsupportedSchema)
        {
            return BuildFinalResult(
                directoryPath,
                manifestParse,
                manifestSha256,
                sigEval,
                FileIntegrityStatus.Failed,
                ChecksumVerificationStatus.VerificationUnavailable,
                [],
                diagnostics,
                forceUnsupported: true);
        }

        if (!manifestParse.IsValid)
        {
            return BuildFinalResult(
                directoryPath,
                manifestParse,
                manifestSha256,
                sigEval,
                FileIntegrityStatus.Failed,
                ChecksumVerificationStatus.VerificationUnavailable,
                [],
                diagnostics);
        }

        bool hasReparsePointSubdir = CheckSubdirectoriesForReparsePoints(rootDirInfo, diagnostics);
        var fileResults = new List<VerifiedPackageFileEntry>();
        bool anyFileFailed = hasReparsePointSubdir || manifestParse.HasInvalidFileSpecification;
        bool anyFileMissing = manifestParse.HasMissingBundledDependency;

        var expectedRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            OfflineDeploymentPackageSchema.ManifestFileName,
            OfflinePackageSignatureSchema.SignatureFileName
        };

        foreach (var expected in manifestParse.ExpectedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedRel = NormalizeRelativePath(expected.RelativePath);
            expectedRelativePaths.Add(normalizedRel);

            string fullCandidatePath = Path.GetFullPath(Path.Combine(directoryPath, normalizedRel));
            string rootWithSep = directoryPath.EndsWith(Path.DirectorySeparatorChar)
                ? directoryPath
                : directoryPath + Path.DirectorySeparatorChar;

            if (!fullCandidatePath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                anyFileFailed = true;
                diagnostics.Add(new("PathTraversalRejected", $"File path '{expected.RelativePath}' escapes package root directory.", expected.RelativePath));
                fileResults.Add(CreateFailedFileEntry(expected, null, null, "PathTraversalRejected", "Path escapes package root."));
                continue;
            }

            if (!File.Exists(fullCandidatePath))
            {
                anyFileMissing = true;
                string missingCode = expected.IsDependency ? "MissingDependencyFile" : "MissingInstallerFile";
                string missingMsg = expected.IsDependency
                    ? $"Required dependency file '{expected.RelativePath}' is missing."
                    : $"Required installer file '{expected.RelativePath}' is missing.";
                diagnostics.Add(new(missingCode, missingMsg, expected.RelativePath));
                fileResults.Add(CreateFailedFileEntry(expected, null, null, missingCode, missingMsg));
                continue;
            }

            var fileInfo = new FileInfo(fullCandidatePath);
            if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                anyFileFailed = true;
                diagnostics.Add(new("ReparsePointRejected", $"Packaged file '{expected.RelativePath}' is a symlink or reparse point.", expected.RelativePath));
                fileResults.Add(CreateFailedFileEntry(expected, null, null, "ReparsePointRejected", "Symlinks and reparse points are forbidden."));
                continue;
            }

            long actualSize = fileInfo.Length;
            if (actualSize > _limits.MaxSingleFileSizeBytes)
            {
                anyFileFailed = true;
                diagnostics.Add(new("FileSizeExceedsLimit", $"File '{expected.RelativePath}' ({actualSize} bytes) exceeds maximum allowed size.", expected.RelativePath));
                fileResults.Add(CreateFailedFileEntry(expected, actualSize, null, "FileSizeExceedsLimit", "File exceeds maximum allowed size."));
                continue;
            }

            string actualSha256;
            await using (var fs = new FileStream(fullCandidatePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                byte[] hashBytes = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
                actualSha256 = Convert.ToHexStringLower(hashBytes);
            }

            InstallerAuthenticodeInspectResult authResult = await InspectAuthenticodeIfSupportedAsync(
                fullCandidatePath,
                expected.FileName,
                cancellationToken).ConfigureAwait(false);

            if (actualSize != expected.ExpectedSizeBytes)
            {
                anyFileFailed = true;
                string msg = $"File '{expected.RelativePath}' size mismatch: expected {expected.ExpectedSizeBytes} bytes, found {actualSize} bytes.";
                diagnostics.Add(new("FileSizeMismatch", msg, expected.RelativePath));
                fileResults.Add(new VerifiedPackageFileEntry(
                    expected.RelativePath,
                    expected.FileName,
                    expected.PackageId,
                    expected.IsDependency,
                    expected.IsBundledRuntime,
                    expected.ExpectedSizeBytes,
                    actualSize,
                    expected.ExpectedSha256,
                    actualSha256,
                    IsIntegrityVerified: false,
                    expected.UpstreamProvenanceStatus,
                    authResult,
                    "FileSizeMismatch",
                    msg));
                continue;
            }

            if (!string.Equals(actualSha256, expected.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                anyFileFailed = true;
                string msg = $"File '{expected.RelativePath}' SHA-256 mismatch: expected {expected.ExpectedSha256}, computed {actualSha256}.";
                diagnostics.Add(new("FileHashMismatch", msg, expected.RelativePath));
                fileResults.Add(new VerifiedPackageFileEntry(
                    expected.RelativePath,
                    expected.FileName,
                    expected.PackageId,
                    expected.IsDependency,
                    expected.IsBundledRuntime,
                    expected.ExpectedSizeBytes,
                    actualSize,
                    expected.ExpectedSha256,
                    actualSha256,
                    IsIntegrityVerified: false,
                    expected.UpstreamProvenanceStatus,
                    authResult,
                    "FileHashMismatch",
                    msg));
                continue;
            }

            fileResults.Add(new VerifiedPackageFileEntry(
                expected.RelativePath,
                expected.FileName,
                expected.PackageId,
                expected.IsDependency,
                expected.IsBundledRuntime,
                expected.ExpectedSizeBytes,
                actualSize,
                expected.ExpectedSha256,
                actualSha256,
                IsIntegrityVerified: true,
                expected.UpstreamProvenanceStatus,
                authResult));
        }

        if (ScanDirectoryForUnmanifestedFiles(directoryPath, expectedRelativePaths, diagnostics))
        {
            anyFileFailed = true;
        }

        FileIntegrityStatus integrityStatus = anyFileFailed
            ? FileIntegrityStatus.Failed
            : anyFileMissing
                ? FileIntegrityStatus.Incomplete
                : FileIntegrityStatus.Verified;

        ChecksumVerificationStatus provenanceSummary = SummarizeUpstreamProvenance(fileResults, manifestParse.PackageLevelProvenance);

        return BuildFinalResult(
            directoryPath,
            manifestParse,
            manifestSha256,
            sigEval,
            integrityStatus,
            provenanceSummary,
            fileResults,
            diagnostics);
    }

    private async Task<OfflinePackageVerificationResult> VerifyZipPackageAsync(
        string zipFilePath,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<OfflineInventoryDiagnostic>();
        string packageName = Path.GetFileNameWithoutExtension(zipFilePath);

        var zipInfo = new FileInfo(zipFilePath);
        if ((zipInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            diagnostics.Add(new("ReparsePointRejected", "ZIP archive is a symlink or reparse point.", zipFilePath));
            return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        await using var fileStream = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using ZipArchive archive = TryOpenZipArchive(fileStream, zipFilePath, diagnostics, out bool zipCorrupted);
        if (zipCorrupted)
        {
            return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        if (archive.Entries.Count > _limits.MaxZipEntryCount)
        {
            diagnostics.Add(new("ExcessiveZipEntryCount", $"ZIP archive contains {archive.Entries.Count} entries, exceeding maximum allowed {_limits.MaxZipEntryCount}.", zipFilePath));
            return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        var entriesByNormalizedPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long declaredTotalUncompressed = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!TryValidateZipEntrySafety(entry, _limits, out string normalizedEntryPath, out bool isDirectoryEntry, out OfflineInventoryDiagnostic? entryDiagnostic))
            {
                diagnostics.Add(entryDiagnostic!);
                return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
            }

            if (isDirectoryEntry)
                continue;

            if (!entriesByNormalizedPath.TryAdd(normalizedEntryPath, entry))
            {
                diagnostics.Add(new("DuplicateZipEntryPath", $"ZIP archive contains duplicate or case-colliding entry '{entry.FullName}'.", entry.FullName));
                return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
            }

            declaredTotalUncompressed += entry.Length;
            if (declaredTotalUncompressed > _limits.MaxTotalUncompressedBytes)
            {
                diagnostics.Add(new("ZipTotalUncompressedSizeExceeded", $"ZIP archive declared uncompressed size exceeds limit of {_limits.MaxTotalUncompressedBytes} bytes.", zipFilePath));
                return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
            }
        }

        if (!entriesByNormalizedPath.TryGetValue(OfflineDeploymentPackageSchema.ManifestFileName, out ZipArchiveEntry? manifestEntry))
        {
            diagnostics.Add(new("MissingPackageManifest", $"Required '{OfflineDeploymentPackageSchema.ManifestFileName}' was not found in ZIP archive root.", zipFilePath));
            return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Incomplete, ManifestSignatureStatus.Missing, FileIntegrityStatus.Incomplete, diagnostics, packageName);
        }

        byte[]? exactManifestBytes = await ReadBoundedZipEntryBytesAsync(
            manifestEntry,
            _limits.MaxManifestBytes,
            "ManifestFileSizeOutOfBounds",
            diagnostics,
            cancellationToken).ConfigureAwait(false);

        if (exactManifestBytes is null)
        {
            return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.Corrupted, ManifestSignatureStatus.Missing, FileIntegrityStatus.Failed, diagnostics, packageName);
        }

        string manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(exactManifestBytes));

        byte[]? rawSignatureBytes = null;
        if (entriesByNormalizedPath.TryGetValue(OfflinePackageSignatureSchema.SignatureFileName, out ZipArchiveEntry? sigEntry))
        {
            rawSignatureBytes = await ReadBoundedZipEntryBytesAsync(
                sigEntry,
                _limits.MaxSignatureBytes,
                "SignatureFileSizeOutOfBounds",
                diagnostics,
                cancellationToken).ConfigureAwait(false);

            if (rawSignatureBytes is null)
            {
                return CreateEarlyFailureResult(zipFilePath, PackageVerificationStatus.InvalidSignature, ManifestSignatureStatus.Invalid, FileIntegrityStatus.Failed, diagnostics, packageName, manifestSha256);
            }
        }

        SignatureEvaluationResult sigEval = await EvaluateDetachedSignatureAsync(
            exactManifestBytes,
            manifestSha256,
            rawSignatureBytes,
            cancellationToken).ConfigureAwait(false);
        diagnostics.AddRange(sigEval.Diagnostics);

        ManifestParseResult manifestParse = ParseAndValidateManifest(exactManifestBytes, packageName);
        diagnostics.AddRange(manifestParse.Diagnostics);

        if (manifestParse.IsUnsupportedSchema)
        {
            return BuildFinalResult(
                zipFilePath,
                manifestParse,
                manifestSha256,
                sigEval,
                FileIntegrityStatus.Failed,
                ChecksumVerificationStatus.VerificationUnavailable,
                [],
                diagnostics,
                forceUnsupported: true);
        }

        if (!manifestParse.IsValid)
        {
            return BuildFinalResult(
                zipFilePath,
                manifestParse,
                manifestSha256,
                sigEval,
                FileIntegrityStatus.Failed,
                ChecksumVerificationStatus.VerificationUnavailable,
                [],
                diagnostics);
        }

        var expectedRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            OfflineDeploymentPackageSchema.ManifestFileName,
            OfflinePackageSignatureSchema.SignatureFileName
        };

        var fileResults = new List<VerifiedPackageFileEntry>();
        bool anyFileFailed = manifestParse.HasInvalidFileSpecification;
        bool anyFileMissing = manifestParse.HasMissingBundledDependency;
        long cumulativeActualDecompressedBytes = exactManifestBytes.Length + (rawSignatureBytes?.Length ?? 0);

        foreach (var expected in manifestParse.ExpectedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedRel = NormalizeRelativePath(expected.RelativePath);
            expectedRelativePaths.Add(normalizedRel);

            if (!entriesByNormalizedPath.TryGetValue(normalizedRel, out ZipArchiveEntry? fileEntry))
            {
                anyFileMissing = true;
                string missingCode = expected.IsDependency ? "MissingDependencyFile" : "MissingInstallerFile";
                string missingMsg = expected.IsDependency
                    ? $"Required dependency entry '{expected.RelativePath}' is missing from ZIP archive."
                    : $"Required installer entry '{expected.RelativePath}' is missing from ZIP archive.";
                diagnostics.Add(new(missingCode, missingMsg, expected.RelativePath));
                fileResults.Add(CreateFailedFileEntry(expected, null, null, missingCode, missingMsg));
                continue;
            }

            (bool streamOk, long actualBytes, string? actualSha256, OfflineInventoryDiagnostic? streamDiag) =
                await HashBoundedZipEntryAsync(
                    fileEntry,
                    _limits,
                    cumulativeActualDecompressedBytes,
                    cancellationToken).ConfigureAwait(false);

            if (!streamOk || actualSha256 is null)
            {
                anyFileFailed = true;
                if (streamDiag is not null)
                    diagnostics.Add(streamDiag);
                fileResults.Add(CreateFailedFileEntry(
                    expected,
                    actualBytes > 0 ? actualBytes : null,
                    null,
                    streamDiag?.Code ?? "ZipDecompressionFailed",
                    streamDiag?.Message ?? "Failed to read ZIP entry safely."));
                continue;
            }

            cumulativeActualDecompressedBytes += actualBytes;

            var authResult = new InstallerAuthenticodeInspectResult(
                Status: IsAuthenticodeCandidateExtension(expected.FileName)
                    ? InstallerAuthenticodeStatus.NotEvaluated
                    : InstallerAuthenticodeStatus.NotApplicable,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: IsAuthenticodeCandidateExtension(expected.FileName)
                    ? "Installer is inside a ZIP archive; WinVerifyTrust requires an unpacked file on disk."
                    : "Authenticode inspection is not applicable to this file type.");

            if (actualBytes != expected.ExpectedSizeBytes)
            {
                anyFileFailed = true;
                string msg = $"ZIP entry '{expected.RelativePath}' size mismatch: expected {expected.ExpectedSizeBytes} bytes, found {actualBytes} bytes.";
                diagnostics.Add(new("FileSizeMismatch", msg, expected.RelativePath));
                fileResults.Add(new VerifiedPackageFileEntry(
                    expected.RelativePath,
                    expected.FileName,
                    expected.PackageId,
                    expected.IsDependency,
                    expected.IsBundledRuntime,
                    expected.ExpectedSizeBytes,
                    actualBytes,
                    expected.ExpectedSha256,
                    actualSha256,
                    IsIntegrityVerified: false,
                    expected.UpstreamProvenanceStatus,
                    authResult,
                    "FileSizeMismatch",
                    msg));
                continue;
            }

            if (!string.Equals(actualSha256, expected.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                anyFileFailed = true;
                string msg = $"ZIP entry '{expected.RelativePath}' SHA-256 mismatch: expected {expected.ExpectedSha256}, computed {actualSha256}.";
                diagnostics.Add(new("FileHashMismatch", msg, expected.RelativePath));
                fileResults.Add(new VerifiedPackageFileEntry(
                    expected.RelativePath,
                    expected.FileName,
                    expected.PackageId,
                    expected.IsDependency,
                    expected.IsBundledRuntime,
                    expected.ExpectedSizeBytes,
                    actualBytes,
                    expected.ExpectedSha256,
                    actualSha256,
                    IsIntegrityVerified: false,
                    expected.UpstreamProvenanceStatus,
                    authResult,
                    "FileHashMismatch",
                    msg));
                continue;
            }

            fileResults.Add(new VerifiedPackageFileEntry(
                expected.RelativePath,
                expected.FileName,
                expected.PackageId,
                expected.IsDependency,
                expected.IsBundledRuntime,
                expected.ExpectedSizeBytes,
                actualBytes,
                expected.ExpectedSha256,
                actualSha256,
                IsIntegrityVerified: true,
                expected.UpstreamProvenanceStatus,
                authResult));
        }

        foreach (var kvp in entriesByNormalizedPath)
        {
            if (expectedRelativePaths.Contains(kvp.Key))
                continue;

            anyFileFailed = true;
            string ext = Path.GetExtension(kvp.Key);
            if (ExecutableExtensions.Contains(ext))
            {
                diagnostics.Add(new(
                    "UnmanifestedExecutableRejected",
                    $"ZIP archive contains unmanifested executable or script '{kvp.Value.FullName}'.",
                    kvp.Value.FullName));
            }
            else
            {
                diagnostics.Add(new(
                    "UnmanifestedFileRejected",
                    $"ZIP archive contains unmanifested file '{kvp.Value.FullName}'.",
                    kvp.Value.FullName));
            }
        }

        FileIntegrityStatus integrityStatus = anyFileFailed
            ? FileIntegrityStatus.Failed
            : anyFileMissing
                ? FileIntegrityStatus.Incomplete
                : FileIntegrityStatus.Verified;

        ChecksumVerificationStatus provenanceSummary = SummarizeUpstreamProvenance(fileResults, manifestParse.PackageLevelProvenance);

        return BuildFinalResult(
            zipFilePath,
            manifestParse,
            manifestSha256,
            sigEval,
            integrityStatus,
            provenanceSummary,
            fileResults,
            diagnostics);
    }

    private async Task<SignatureEvaluationResult> EvaluateDetachedSignatureAsync(
        byte[] exactManifestBytes,
        string actualManifestSha256,
        byte[]? rawSignatureBytes,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<OfflineInventoryDiagnostic>();

        if (rawSignatureBytes is null)
        {
            diagnostics.Add(new(
                "MissingManifestSignature",
                "Package does not contain a detached package.sig signature; signer trust cannot be established.",
                OfflinePackageSignatureSchema.SignatureFileName));

            return new SignatureEvaluationResult(
                ManifestSignatureStatus.Missing,
                SignerCertificateValidityStatus.NotApplicable,
                OfflineRevocationStatus.NotApplicable,
                SignerKeyId: null,
                SignerDisplayName: null,
                Diagnostics: diagnostics);
        }

        if (!TryParseSignatureEnvelope(
                rawSignatureBytes,
                _limits.MaxJsonDepth,
                out OfflinePackageSignatureEnvelope? envelope,
                out ManifestSignatureStatus parseFailureStatus,
                out OfflineInventoryDiagnostic? parseDiag))
        {
            if (parseDiag is not null)
                diagnostics.Add(parseDiag);

            return new SignatureEvaluationResult(
                parseFailureStatus,
                SignerCertificateValidityStatus.Invalid,
                OfflineRevocationStatus.NotApplicable,
                SignerKeyId: envelope?.KeyId,
                SignerDisplayName: envelope?.SignerMetadata?.DisplayName,
                Diagnostics: diagnostics);
        }

        string normalizedKeyId = envelope!.KeyId.Trim().ToLowerInvariant();
        string? envelopeDisplayName = envelope.SignerMetadata?.DisplayName;

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(envelope.SignatureBase64);
            if (signatureBytes.Length == 0)
            {
                diagnostics.Add(new("SignatureInvalid", "SignatureBase64 decoded to an empty byte array.", "signatureBase64"));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.Invalid,
                    OfflineRevocationStatus.NotApplicable,
                    normalizedKeyId,
                    envelopeDisplayName,
                    diagnostics);
            }
        }
        catch (FormatException)
        {
            diagnostics.Add(new("SignatureInvalid", "SignatureBase64 in package.sig is not valid Base64.", "signatureBase64"));
            return new SignatureEvaluationResult(
                ManifestSignatureStatus.Invalid,
                SignerCertificateValidityStatus.Invalid,
                OfflineRevocationStatus.NotApplicable,
                normalizedKeyId,
                envelopeDisplayName,
                diagnostics);
        }

        // Validate self-reported SPKI metadata if present to catch keyId mismatches or weak keys early.
        byte[]? envelopeSpkiBytes = null;
        if (!string.IsNullOrWhiteSpace(envelope.SignerMetadata?.PublicKeySpkiBase64))
        {
            if (!TryValidateEnvelopeSpki(
                    envelope.SignerMetadata.PublicKeySpkiBase64,
                    out byte[] parsedSpki,
                    out string computedEnvelopeKeyId,
                    out bool isWeakKey,
                    out string? spkiError))
            {
                if (isWeakKey)
                {
                    diagnostics.Add(new("WeakSigningKeyRejected", spkiError ?? "RSA key size is below minimum required 2048 bits.", "signerMetadata.publicKeySpkiBase64"));
                    return new SignatureEvaluationResult(
                        ManifestSignatureStatus.Unsupported,
                        SignerCertificateValidityStatus.Invalid,
                        OfflineRevocationStatus.NotApplicable,
                        normalizedKeyId,
                        envelopeDisplayName,
                        diagnostics);
                }

                diagnostics.Add(new("SignatureInvalid", spkiError ?? "Invalid publicKeySpkiBase64 in signerMetadata.", "signerMetadata.publicKeySpkiBase64"));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.Invalid,
                    OfflineRevocationStatus.NotApplicable,
                    normalizedKeyId,
                    envelopeDisplayName,
                    diagnostics);
            }

            if (!string.Equals(computedEnvelopeKeyId, normalizedKeyId, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new(
                    "SignerKeyIdMismatch",
                    $"Envelope keyId '{normalizedKeyId}' does not match SHA-256 fingerprint '{computedEnvelopeKeyId}' of signer public key.",
                    "keyId"));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.Invalid,
                    OfflineRevocationStatus.NotApplicable,
                    normalizedKeyId,
                    envelopeDisplayName,
                    diagnostics);
            }

            envelopeSpkiBytes = parsedSpki;
        }

        if (!string.Equals(envelope.ManifestSha256, actualManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new(
                "SignatureInvalid",
                $"Manifest SHA-256 recorded in package.sig ('{envelope.ManifestSha256}') does not match actual package.json SHA-256 ('{actualManifestSha256}').",
                "manifestSha256"));
            return new SignatureEvaluationResult(
                ManifestSignatureStatus.Invalid,
                SignerCertificateValidityStatus.Invalid,
                OfflineRevocationStatus.NotApplicable,
                normalizedKeyId,
                envelopeDisplayName,
                diagnostics);
        }

        TrustedSignerPolicyLoadResult policyResult = await _policyProvider.LoadPolicyAsync(cancellationToken).ConfigureAwait(false);
        diagnostics.AddRange(policyResult.Diagnostics);

        if (!policyResult.IsValid)
            diagnostics.Add(new("InvalidTrustedSignerPolicy", "Invalid local signer policy cannot supply trusted keys."));

        TrustedSignerEntry? trustedSigner = policyResult.IsValid
            ? policyResult.TrustedSigners.FirstOrDefault(
                s => string.Equals(s.KeyId, normalizedKeyId, StringComparison.OrdinalIgnoreCase))
            : null;

        DateTimeOffset nowUtc = _utcNowProvider().ToUniversalTime();

        if (trustedSigner is not null)
        {
            byte[] trustedSpkiBytes = Convert.FromBase64String(trustedSigner.PublicKeySpkiBase64);
            bool signatureValid = VerifyRsaPssSha256(trustedSpkiBytes, exactManifestBytes, signatureBytes);

            if (!signatureValid)
            {
                diagnostics.Add(new(
                    "SignatureInvalid",
                    "Cryptographic RSA-PSS-SHA256 signature verification failed against trusted public key.",
                    OfflinePackageSignatureSchema.SignatureFileName));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.Invalid,
                    OfflineRevocationStatus.NotApplicable,
                    trustedSigner.KeyId,
                    trustedSigner.DisplayName,
                    diagnostics);
            }

            SignerCertificateValidityStatus validity = EvaluateValidityWindow(
                nowUtc,
                trustedSigner.NotBeforeUtc ?? envelope.SignerMetadata?.NotBeforeUtc,
                trustedSigner.NotAfterUtc ?? envelope.SignerMetadata?.NotAfterUtc);

            if (validity == SignerCertificateValidityStatus.Expired)
            {
                diagnostics.Add(new(
                    "CertificateExpired",
                    $"Signer key/certificate for '{trustedSigner.DisplayName}' ({trustedSigner.KeyId}) has expired.",
                    "notAfterUtc"));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.Expired,
                    OfflineRevocationStatus.RevocationUnknownOffline,
                    trustedSigner.KeyId,
                    trustedSigner.DisplayName,
                    diagnostics);
            }

            if (validity == SignerCertificateValidityStatus.NotYetValid)
            {
                diagnostics.Add(new(
                    "CertificateNotYetValid",
                    $"Signer key/certificate for '{trustedSigner.DisplayName}' ({trustedSigner.KeyId}) is not yet valid.",
                    "notBeforeUtc"));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.NotYetValid,
                    OfflineRevocationStatus.RevocationUnknownOffline,
                    trustedSigner.KeyId,
                    trustedSigner.DisplayName,
                    diagnostics);
            }

            diagnostics.Add(new("SignatureValid", "Detached RSA-PSS-SHA256 signature over exact package.json bytes is cryptographically valid.", OfflinePackageSignatureSchema.SignatureFileName));
            diagnostics.Add(new("TrustedSigner", $"Manifest signer '{trustedSigner.DisplayName}' ({trustedSigner.KeyId}) is trusted by local policy.", "keyId"));
            diagnostics.Add(new("RevocationUnknownOffline", "Offline verification cannot query live CRL/OCSP endpoints; revocation status is unknown offline.", "revocation"));

            return new SignatureEvaluationResult(
                ManifestSignatureStatus.ValidTrusted,
                SignerCertificateValidityStatus.Valid,
                OfflineRevocationStatus.RevocationUnknownOffline,
                trustedSigner.KeyId,
                trustedSigner.DisplayName,
                diagnostics);
        }

        // Signer is NOT in the local trusted-signer policy.
        if (envelopeSpkiBytes is not null)
        {
            bool untrustedSigValid = VerifyRsaPssSha256(envelopeSpkiBytes, exactManifestBytes, signatureBytes);
            if (!untrustedSigValid)
            {
                diagnostics.Add(new(
                    "SignatureInvalid",
                    "Cryptographic RSA-PSS-SHA256 signature verification failed.",
                    OfflinePackageSignatureSchema.SignatureFileName));
                return new SignatureEvaluationResult(
                    ManifestSignatureStatus.Invalid,
                    SignerCertificateValidityStatus.Invalid,
                    OfflineRevocationStatus.NotApplicable,
                    normalizedKeyId,
                    envelopeDisplayName,
                    diagnostics);
            }

            SignerCertificateValidityStatus untrustedValidity = EvaluateValidityWindow(
                nowUtc,
                envelope.SignerMetadata?.NotBeforeUtc,
                envelope.SignerMetadata?.NotAfterUtc);

            if (untrustedValidity == SignerCertificateValidityStatus.Expired)
            {
                diagnostics.Add(new("CertificateExpired", $"Untrusted signer certificate/key '{normalizedKeyId}' has expired.", "signerMetadata.notAfterUtc"));
            }

            diagnostics.Add(new("SignatureValid", "Detached RSA-PSS-SHA256 signature is mathematically valid, but the signer is not trusted by local policy.", OfflinePackageSignatureSchema.SignatureFileName));
        }

        if (policyResult.TrustedSigners.Count == 0)
        {
            diagnostics.Add(new(
                "EmptyTrustedSignerPolicy",
                "Local trusted-signer policy contains no trusted signers; failing closed as UntrustedSigner.",
                "trustedSigners"));
        }

        diagnostics.Add(new(
            "UntrustedSigner",
            $"Signer keyId '{normalizedKeyId}' is not present in the local trusted-signer policy.",
            "keyId"));

        return new SignatureEvaluationResult(
            ManifestSignatureStatus.ValidUntrusted,
            envelope.SignerMetadata?.NotAfterUtc.HasValue == true && nowUtc > envelope.SignerMetadata.NotAfterUtc.Value
                ? SignerCertificateValidityStatus.Expired
                : SignerCertificateValidityStatus.Unknown,
            OfflineRevocationStatus.RevocationUnknownOffline,
            normalizedKeyId,
            envelopeDisplayName,
            diagnostics);
    }

    private static bool VerifyRsaPssSha256(
        ReadOnlySpan<byte> spkiBytes,
        ReadOnlySpan<byte> exactManifestBytes,
        ReadOnlySpan<byte> signatureBytes)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(spkiBytes, out int bytesRead);
            if (bytesRead != spkiBytes.Length || rsa.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
                return false;

            return rsa.VerifyData(
                exactManifestBytes,
                signatureBytes,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pss);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static SignerCertificateValidityStatus EvaluateValidityWindow(
        DateTimeOffset nowUtc,
        DateTimeOffset? notBeforeUtc,
        DateTimeOffset? notAfterUtc)
    {
        if (notBeforeUtc.HasValue && nowUtc < notBeforeUtc.Value)
            return SignerCertificateValidityStatus.NotYetValid;

        if (notAfterUtc.HasValue && nowUtc > notAfterUtc.Value)
            return SignerCertificateValidityStatus.Expired;

        return SignerCertificateValidityStatus.Valid;
    }

    private static bool TryValidateEnvelopeSpki(
        string spkiBase64,
        out byte[] spkiBytes,
        out string computedKeyId,
        out bool isWeakKey,
        out string? error)
    {
        spkiBytes = [];
        computedKeyId = "";
        isWeakKey = false;
        error = null;

        try
        {
            spkiBytes = Convert.FromBase64String(spkiBase64.Trim());
        }
        catch (FormatException)
        {
            error = "Signer public key SPKI is not valid Base64.";
            return false;
        }

        if (spkiBytes.Length == 0 || spkiBytes.Length > 16384)
        {
            error = "Signer public key SPKI length is out of bounds.";
            return false;
        }

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(spkiBytes, out int bytesRead);
            if (bytesRead != spkiBytes.Length)
            {
                error = "Signer public key SPKI contains trailing bytes.";
                return false;
            }

            if (rsa.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
            {
                isWeakKey = true;
                error = $"RSA key size ({rsa.KeySize} bits) is below minimum required {OfflinePackageSignatureSchema.MinimumRsaKeySizeBits} bits.";
                return false;
            }

            byte[] canonicalSpki = rsa.ExportSubjectPublicKeyInfo();
            computedKeyId = Convert.ToHexStringLower(SHA256.HashData(canonicalSpki));
            return true;
        }
        catch (CryptographicException)
        {
            error = "Signer public key SPKI is not a valid RSA SubjectPublicKeyInfo structure.";
            return false;
        }
    }

    public static bool TryParseSignatureEnvelope(
        ReadOnlySpan<byte> utf8Bytes,
        int maxDepth,
        out OfflinePackageSignatureEnvelope? envelope,
        out ManifestSignatureStatus failureStatus,
        out OfflineInventoryDiagnostic? diagnostic)
    {
        envelope = null;
        failureStatus = ManifestSignatureStatus.Invalid;
        diagnostic = null;

        if (utf8Bytes.StartsWith(Encoding.UTF8.Preamble))
            utf8Bytes = utf8Bytes[3..];

        if (utf8Bytes.IsEmpty)
        {
            diagnostic = new("MalformedSignatureEnvelope", "Signature file package.sig is empty.", "$");
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(utf8Bytes.ToArray(), new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = maxDepth
            });
        }
        catch (JsonException)
        {
            diagnostic = new("MalformedSignatureEnvelope", "Signature file package.sig is not valid JSON.", "$");
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                diagnostic = new("MalformedSignatureEnvelope", "Root JSON element of package.sig must be an object.", "$");
                return false;
            }

            if (!root.TryGetProperty("schemaType", out var schemaProp) || schemaProp.ValueKind != JsonValueKind.String)
            {
                diagnostic = new("MalformedSignatureEnvelope", "Required string 'schemaType' is missing in package.sig.", "schemaType");
                return false;
            }

            string? schemaType = schemaProp.GetString();
            if (!string.Equals(schemaType, OfflinePackageSignatureSchema.SchemaType, StringComparison.Ordinal))
            {
                failureStatus = ManifestSignatureStatus.Unsupported;
                diagnostic = new("UnsupportedSignatureSchema", $"Unsupported signature schemaType '{schemaType}'.", "schemaType");
                return false;
            }

            if (!root.TryGetProperty("schemaVersion", out var verProp) ||
                verProp.ValueKind != JsonValueKind.Number ||
                !verProp.TryGetInt32(out int schemaVersion))
            {
                diagnostic = new("MalformedSignatureEnvelope", "Required integer 'schemaVersion' is missing in package.sig.", "schemaVersion");
                return false;
            }

            if (schemaVersion != OfflinePackageSignatureSchema.CurrentVersion)
            {
                failureStatus = ManifestSignatureStatus.Unsupported;
                diagnostic = new("UnsupportedSignatureSchemaVersion", $"Unsupported signature schemaVersion '{schemaVersion}'.", "schemaVersion");
                return false;
            }

            if (!root.TryGetProperty("algorithm", out var algProp) || algProp.ValueKind != JsonValueKind.String)
            {
                diagnostic = new("MalformedSignatureEnvelope", "Required string 'algorithm' is missing in package.sig.", "algorithm");
                return false;
            }

            string? algorithm = algProp.GetString();
            if (!string.Equals(algorithm, OfflinePackageSignatureSchema.AlgorithmRsaPssSha256, StringComparison.Ordinal))
            {
                failureStatus = ManifestSignatureStatus.Unsupported;
                diagnostic = new("UnsupportedSignatureAlgorithm", $"Unsupported signature algorithm '{algorithm}'.", "algorithm");
                return false;
            }

            string? keyId = root.TryGetProperty("keyId", out var kProp) && kProp.ValueKind == JsonValueKind.String
                ? kProp.GetString()?.Trim().ToLowerInvariant()
                : null;
            if (!IsValidSha256Hex(keyId))
            {
                diagnostic = new("MalformedSignatureKeyId", "Field 'keyId' must be a 64-character hexadecimal SHA-256 fingerprint.", "keyId");
                return false;
            }

            string? manifestSha256 = root.TryGetProperty("manifestSha256", out var mProp) && mProp.ValueKind == JsonValueKind.String
                ? mProp.GetString()?.Trim().ToLowerInvariant()
                : null;
            if (!IsValidSha256Hex(manifestSha256))
            {
                diagnostic = new("MalformedSignatureEnvelope", "Field 'manifestSha256' must be a 64-character hexadecimal SHA-256 hash.", "manifestSha256");
                return false;
            }

            if (!root.TryGetProperty("signedAtUtc", out var sProp) ||
                sProp.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(sProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset signedAt))
            {
                diagnostic = new("MalformedSignatureEnvelope", "Field 'signedAtUtc' is missing or not a valid timestamp.", "signedAtUtc");
                return false;
            }

            string? signatureBase64 = root.TryGetProperty("signatureBase64", out var sigProp) && sigProp.ValueKind == JsonValueKind.String
                ? sigProp.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(signatureBase64))
            {
                diagnostic = new("MalformedSignatureEnvelope", "Field 'signatureBase64' is missing or empty.", "signatureBase64");
                return false;
            }

            OfflinePackageSignerMetadata? metadata = null;
            if (root.TryGetProperty("signerMetadata", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
            {
                string? displayName = metaProp.TryGetProperty("displayName", out var dProp) && dProp.ValueKind == JsonValueKind.String
                    ? dProp.GetString()
                    : null;
                string? thumbprint = metaProp.TryGetProperty("certificateThumbprint", out var tProp) && tProp.ValueKind == JsonValueKind.String
                    ? tProp.GetString()
                    : null;
                DateTimeOffset? notBefore = null;
                if (metaProp.TryGetProperty("notBeforeUtc", out var nbProp) && nbProp.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(nbProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedNb))
                {
                    notBefore = parsedNb.ToUniversalTime();
                }

                DateTimeOffset? notAfter = null;
                if (metaProp.TryGetProperty("notAfterUtc", out var naProp) && naProp.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(naProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedNa))
                {
                    notAfter = parsedNa.ToUniversalTime();
                }

                string? spkiBase64 = metaProp.TryGetProperty("publicKeySpkiBase64", out var spkiProp) && spkiProp.ValueKind == JsonValueKind.String
                    ? spkiProp.GetString()
                    : null;

                metadata = new OfflinePackageSignerMetadata(displayName, thumbprint, notBefore, notAfter, spkiBase64);
            }

            envelope = new OfflinePackageSignatureEnvelope(
                schemaType!,
                schemaVersion,
                algorithm!,
                keyId!,
                manifestSha256!,
                signedAt.ToUniversalTime(),
                signatureBase64,
                metadata);
            return true;
        }
    }

    private ManifestParseResult ParseAndValidateManifest(byte[] exactManifestBytes, string fallbackPackageName)
    {
        var diagnostics = new List<OfflineInventoryDiagnostic>();
        var expectedFiles = new List<ExpectedPackageFileSpec>();
        var limitations = new List<PackageLimitation>();
        var packageProvenances = new List<ChecksumVerificationStatus>();

        JsonDocument doc;
        try
        {
            ReadOnlyMemory<byte> jsonSlice = exactManifestBytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)
                ? exactManifestBytes.AsMemory(3)
                : exactManifestBytes;

            doc = JsonDocument.Parse(jsonSlice, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = _limits.MaxJsonDepth
            });
        }
        catch (JsonException)
        {
            diagnostics.Add(new("MalformedManifestJson", "Package manifest package.json is not valid JSON.", "$"));
            return ManifestParseResult.Invalid(fallbackPackageName, diagnostics);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(new("MalformedManifestJson", "Root JSON element of package.json must be an object.", "$"));
                return ManifestParseResult.Invalid(fallbackPackageName, diagnostics);
            }

            if (!root.TryGetProperty("schemaType", out var schemaTypeProp) || schemaTypeProp.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new("MissingRequiredManifestField", "Required string 'schemaType' is missing in package.json.", "schemaType"));
                return ManifestParseResult.Invalid(fallbackPackageName, diagnostics);
            }

            string? schemaType = schemaTypeProp.GetString();
            if (!string.Equals(schemaType, OfflineDeploymentPackageSchema.SchemaType, StringComparison.Ordinal))
            {
                diagnostics.Add(new("UnsupportedManifestSchema", $"Unsupported manifest schemaType '{schemaType}'.", "schemaType"));
                return ManifestParseResult.Unsupported(fallbackPackageName, schemaType, diagnostics);
            }

            if (!root.TryGetProperty("schemaVersion", out var verProp) ||
                verProp.ValueKind != JsonValueKind.Number ||
                !verProp.TryGetInt32(out int schemaVersion))
            {
                diagnostics.Add(new("MissingRequiredManifestField", "Required integer 'schemaVersion' is missing in package.json.", "schemaVersion"));
                return ManifestParseResult.Invalid(fallbackPackageName, diagnostics);
            }

            if (schemaVersion != OfflineDeploymentPackageSchema.CurrentVersion)
            {
                diagnostics.Add(new("UnsupportedManifestSchemaVersion", $"Unsupported manifest schemaVersion '{schemaVersion}'.", "schemaVersion"));
                return ManifestParseResult.Unsupported(fallbackPackageName, $"{schemaType}@v{schemaVersion}", diagnostics);
            }

            string formattedSchema = $"{schemaType}@v{schemaVersion}";

            if (!root.TryGetProperty("createdAtUtc", out var createdProp) ||
                createdProp.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(createdProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset createdAtUtc))
            {
                diagnostics.Add(new("MissingRequiredManifestField", "Field 'createdAtUtc' is missing or invalid in package.json.", "createdAtUtc"));
                return ManifestParseResult.Invalid(fallbackPackageName, diagnostics, formattedSchema);
            }

            PackageTrustStatus manifestTrustStatus = PackageTrustStatus.UnsignedManifestNotTrusted;
            if (root.TryGetProperty("trustStatus", out var trustProp) && trustProp.ValueKind == JsonValueKind.String)
            {
                if (!Enum.TryParse(trustProp.GetString(), ignoreCase: false, out manifestTrustStatus))
                {
                    diagnostics.Add(new("InvalidManifestTrustStatus", $"Unrecognized manifest trustStatus '{trustProp.GetString()}'.", "trustStatus"));
                    return ManifestParseResult.Invalid(fallbackPackageName, diagnostics, formattedSchema, createdAtUtc);
                }
            }

            if (!root.TryGetProperty("packages", out var packagesProp) ||
                packagesProp.ValueKind != JsonValueKind.Array ||
                packagesProp.GetArrayLength() == 0)
            {
                diagnostics.Add(new("MissingRequiredManifestField", "Manifest must contain a non-empty 'packages' array.", "packages"));
                return ManifestParseResult.Invalid(fallbackPackageName, diagnostics, formattedSchema, createdAtUtc, manifestTrustStatus);
            }

            var seenNormalizedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool hasInvalidSpec = false;
            bool hasMissingDependency = false;
            int installerCount = 0;
            int dependencyCount = 0;

            if (root.TryGetProperty("bundledRuntime", out var runtimeProp) && runtimeProp.ValueKind == JsonValueKind.Object)
            {
                string? rtRelPath = runtimeProp.TryGetProperty("relativePath", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : null;
                string? rtFileName = runtimeProp.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String ? fn.GetString() : null;
                string? rtSha256 = runtimeProp.TryGetProperty("sha256", out var sh) && sh.ValueKind == JsonValueKind.String ? sh.GetString()?.Trim().ToLowerInvariant() : null;
                long rtSize = runtimeProp.TryGetProperty("fileSizeBytes", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out long sVal) ? sVal : -1;

                if (!TryValidateManifestFileSpec(
                        rtRelPath,
                        rtFileName,
                        rtSize,
                        rtSha256,
                        "bundledRuntime",
                        seenNormalizedPaths,
                        _limits,
                        diagnostics))
                {
                    hasInvalidSpec = true;
                }
                else
                {
                    expectedFiles.Add(new ExpectedPackageFileSpec(
                        rtRelPath!,
                        rtFileName!,
                        PackageId: null,
                        IsDependency: false,
                        IsBundledRuntime: true,
                        rtSize,
                        rtSha256!,
                        ChecksumVerificationStatus.HashRecordedOnly));
                }
            }

            int pkgIndex = 0;
            var seenPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pkgElem in packagesProp.EnumerateArray())
            {
                string pkgField = $"packages[{pkgIndex}]";
                pkgIndex++;

                if (pkgElem.ValueKind != JsonValueKind.Object)
                {
                    diagnostics.Add(new("MalformedManifestPackage", $"Package entry at '{pkgField}' must be an object.", pkgField));
                    hasInvalidSpec = true;
                    continue;
                }

                string? packageId = pkgElem.TryGetProperty("packageId", out var idProp) && idProp.ValueKind == JsonValueKind.String
                    ? idProp.GetString()?.Trim()
                    : null;
                string? pkgName = pkgElem.TryGetProperty("packageName", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                    ? nameProp.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(pkgName))
                {
                    diagnostics.Add(new("MissingRequiredManifestField", $"Package at '{pkgField}' is missing 'packageId' or 'packageName'.", pkgField));
                    hasInvalidSpec = true;
                    continue;
                }

                if (!seenPackageIds.Add(packageId))
                {
                    diagnostics.Add(new("DuplicateManifestEntry", $"Duplicate packageId '{packageId}' in manifest.", $"{pkgField}.packageId"));
                    hasInvalidSpec = true;
                }

                ChecksumVerificationStatus pkgProvenance = ChecksumVerificationStatus.VerificationUnavailable;
                if (pkgElem.TryGetProperty("checksumVerificationStatus", out var csProp) && csProp.ValueKind == JsonValueKind.String)
                {
                    if (!Enum.TryParse(csProp.GetString(), ignoreCase: false, out pkgProvenance))
                        pkgProvenance = ChecksumVerificationStatus.VerificationUnavailable;
                }
                packageProvenances.Add(pkgProvenance);

                if (pkgElem.TryGetProperty("limitations", out var limArray) && limArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var limElem in limArray.EnumerateArray())
                    {
                        if (limElem.ValueKind != JsonValueKind.Object)
                            continue;

                        string? kindStr = limElem.TryGetProperty("kind", out var kP) && kP.ValueKind == JsonValueKind.String ? kP.GetString() : null;
                        string? msgStr = limElem.TryGetProperty("message", out var mP) && mP.ValueKind == JsonValueKind.String ? mP.GetString() : null;
                        bool isBlocking = limElem.TryGetProperty("isBlocking", out var bP) && bP.ValueKind is JsonValueKind.True or JsonValueKind.False && bP.GetBoolean();

                        if (Enum.TryParse(kindStr, ignoreCase: false, out PackageLimitationKind kind) && !string.IsNullOrWhiteSpace(msgStr))
                        {
                            limitations.Add(new PackageLimitation(kind, msgStr, isBlocking));
                        }
                    }
                }

                if (!pkgElem.TryGetProperty("files", out var filesProp) ||
                    filesProp.ValueKind != JsonValueKind.Array ||
                    filesProp.GetArrayLength() == 0)
                {
                    diagnostics.Add(new("MissingInstallerFile", $"Package '{packageId}' does not declare any installer files.", $"{pkgField}.files"));
                    hasInvalidSpec = true;
                }
                else
                {
                    int fileIdx = 0;
                    foreach (var fileElem in filesProp.EnumerateArray())
                    {
                        string fileField = $"{pkgField}.files[{fileIdx}]";
                        fileIdx++;
                        installerCount++;

                        if (fileElem.ValueKind != JsonValueKind.Object)
                        {
                            diagnostics.Add(new("MalformedManifestFile", $"File entry at '{fileField}' must be an object.", fileField));
                            hasInvalidSpec = true;
                            continue;
                        }

                        string? relPath = fileElem.TryGetProperty("relativePath", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : null;
                        string? fileName = fileElem.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String ? fn.GetString() : null;
                        string? sha256 = fileElem.TryGetProperty("sha256", out var sh) && sh.ValueKind == JsonValueKind.String ? sh.GetString()?.Trim().ToLowerInvariant() : null;
                        long fileSize = fileElem.TryGetProperty("fileSizeBytes", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out long sVal) ? sVal : -1;

                        ChecksumVerificationStatus fileProvenance = ChecksumVerificationStatus.VerificationUnavailable;
                        if (fileElem.TryGetProperty("checksumVerificationStatus", out var fcs) && fcs.ValueKind == JsonValueKind.String)
                        {
                            if (!Enum.TryParse(fcs.GetString(), ignoreCase: false, out fileProvenance))
                                fileProvenance = ChecksumVerificationStatus.VerificationUnavailable;
                        }

                        string? upstreamExpected = fileElem.TryGetProperty("upstreamExpectedSha256", out var ue) && ue.ValueKind == JsonValueKind.String
                            ? ue.GetString()?.Trim().ToLowerInvariant()
                            : null;

                        if (fileProvenance == ChecksumVerificationStatus.UpstreamHashVerified &&
                            (!IsValidSha256Hex(upstreamExpected) || !string.Equals(upstreamExpected, sha256, StringComparison.OrdinalIgnoreCase)))
                        {
                            fileProvenance = ChecksumVerificationStatus.VerificationUnavailable;
                        }

                        if (!TryValidateManifestFileSpec(relPath, fileName, fileSize, sha256, fileField, seenNormalizedPaths, _limits, diagnostics))
                        {
                            hasInvalidSpec = true;
                            continue;
                        }

                        expectedFiles.Add(new ExpectedPackageFileSpec(
                            relPath!,
                            fileName!,
                            packageId,
                            IsDependency: false,
                            IsBundledRuntime: false,
                            fileSize,
                            sha256!,
                            fileProvenance));
                    }
                }

                if (pkgElem.TryGetProperty("dependencies", out var depsProp) && depsProp.ValueKind == JsonValueKind.Array)
                {
                    int depIdx = 0;
                    foreach (var depElem in depsProp.EnumerateArray())
                    {
                        string depField = $"{pkgField}.dependencies[{depIdx}]";
                        depIdx++;
                        dependencyCount++;

                        if (depElem.ValueKind != JsonValueKind.Object)
                        {
                            diagnostics.Add(new("MalformedManifestDependency", $"Dependency entry at '{depField}' must be an object.", depField));
                            hasInvalidSpec = true;
                            continue;
                        }

                        string? depId = depElem.TryGetProperty("id", out var dId) && dId.ValueKind == JsonValueKind.String ? dId.GetString()?.Trim() : null;
                        bool isIncluded = depElem.TryGetProperty("isIncludedInPackage", out var incProp) && incProp.ValueKind is JsonValueKind.True or JsonValueKind.False && incProp.GetBoolean();
                        string? depRelPath = depElem.TryGetProperty("relativeFilePath", out var drp) && drp.ValueKind == JsonValueKind.String ? drp.GetString() : null;
                        string? depSha256 = depElem.TryGetProperty("sha256", out var dsh) && dsh.ValueKind == JsonValueKind.String ? dsh.GetString()?.Trim().ToLowerInvariant() : null;
                        long depSize = depElem.TryGetProperty("fileSizeBytes", out var dsz) && dsz.ValueKind == JsonValueKind.Number && dsz.TryGetInt64(out long dsVal) ? dsVal : -1;

                        if (isIncluded || !string.IsNullOrWhiteSpace(depRelPath))
                        {
                            if (string.IsNullOrWhiteSpace(depRelPath))
                            {
                                hasMissingDependency = true;
                                diagnostics.Add(new("MissingDependencyFile", $"Dependency '{depId ?? depField}' is marked included but has no relativeFilePath.", depField));
                                continue;
                            }

                            string depFileName = Path.GetFileName(depRelPath.Replace('/', Path.DirectorySeparatorChar));
                            if (!TryValidateManifestFileSpec(depRelPath, depFileName, depSize, depSha256, depField, seenNormalizedPaths, _limits, diagnostics))
                            {
                                hasInvalidSpec = true;
                                continue;
                            }

                            expectedFiles.Add(new ExpectedPackageFileSpec(
                                depRelPath,
                                depFileName,
                                packageId,
                                IsDependency: true,
                                IsBundledRuntime: false,
                                depSize,
                                depSha256!,
                                ChecksumVerificationStatus.HashRecordedOnly));
                        }
                    }
                }
            }

            return new ManifestParseResult(
                IsValid: true,
                IsUnsupportedSchema: false,
                PackageName: fallbackPackageName,
                CreatedAtUtc: createdAtUtc.ToUniversalTime(),
                SchemaDisplay: formattedSchema,
                ManifestTrustStatus: manifestTrustStatus,
                InstallerCount: installerCount,
                DependencyCount: dependencyCount,
                HasInvalidFileSpecification: hasInvalidSpec,
                HasMissingBundledDependency: hasMissingDependency,
                ExpectedFiles: expectedFiles,
                Limitations: limitations,
                PackageLevelProvenance: packageProvenances,
                Diagnostics: diagnostics);
        }
    }

    private static bool TryValidateManifestFileSpec(
        string? relativePath,
        string? fileName,
        long fileSizeBytes,
        string? sha256,
        string fieldPath,
        Dictionary<string, string> seenNormalizedPaths,
        OfflinePackageVerificationLimits limits,
        List<OfflineInventoryDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            diagnostics.Add(new("MissingRequiredManifestField", $"File entry at '{fieldPath}' is missing 'relativePath'.", $"{fieldPath}.relativePath"));
            return false;
        }

        if (!TryValidateSafeRelativePath(relativePath, limits.MaxRelativePathLength, out string normalizedPath, out string? pathErrorCode, out string? pathErrorMessage))
        {
            diagnostics.Add(new(pathErrorCode!, pathErrorMessage!, $"{fieldPath}.relativePath"));
            return false;
        }

        if (string.Equals(normalizedPath, OfflineDeploymentPackageSchema.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedPath, OfflinePackageSignatureSchema.SignatureFileName, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new("ReservedManifestPath", $"File entry at '{fieldPath}' cannot reference reserved file '{normalizedPath}'.", $"{fieldPath}.relativePath"));
            return false;
        }

        if (seenNormalizedPaths.TryGetValue(normalizedPath, out string? existingRawPath))
        {
            string collisionCode = string.Equals(existingRawPath, relativePath, StringComparison.Ordinal)
                ? "DuplicateManifestEntry"
                : "CaseInsensitivePathCollision";
            diagnostics.Add(new(
                collisionCode,
                $"Manifest contains duplicate or case-colliding path '{relativePath}' (conflicts with '{existingRawPath}').",
                $"{fieldPath}.relativePath"));
            return false;
        }

        seenNormalizedPaths[normalizedPath] = relativePath;

        if (string.IsNullOrWhiteSpace(fileName))
        {
            diagnostics.Add(new("MissingRequiredManifestField", $"File entry at '{fieldPath}' is missing 'fileName'.", $"{fieldPath}.fileName"));
            return false;
        }

        string leafName = Path.GetFileName(normalizedPath);
        if (!string.Equals(leafName, fileName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new("MismatchedManifestFileName", $"File entry at '{fieldPath}' has fileName '{fileName}' that does not match path leaf '{leafName}'.", $"{fieldPath}.fileName"));
            return false;
        }

        if (fileSizeBytes < 0 || fileSizeBytes > limits.MaxSingleFileSizeBytes)
        {
            diagnostics.Add(new("InvalidManifestFileSize", $"File entry at '{fieldPath}' has invalid fileSizeBytes ({fileSizeBytes}).", $"{fieldPath}.fileSizeBytes"));
            return false;
        }

        if (!IsValidSha256Hex(sha256))
        {
            diagnostics.Add(new("InvalidManifestSha256", $"File entry at '{fieldPath}' has invalid SHA-256 '{sha256}'.", $"{fieldPath}.sha256"));
            return false;
        }

        return true;
    }

    internal static bool TryValidateSafeRelativePath(
        string rawPath,
        int maxRelativePathLength,
        out string normalizedPath,
        out string? errorCode,
        out string? errorMessage)
    {
        normalizedPath = "";
        errorCode = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            errorCode = "UnsafeRelativePath";
            errorMessage = "Relative path must not be empty.";
            return false;
        }

        string trimmed = rawPath.Trim();
        if (trimmed.Length > maxRelativePathLength)
        {
            errorCode = "RelativePathTooLong";
            errorMessage = $"Relative path exceeds maximum length of {maxRelativePathLength} characters.";
            return false;
        }

        if (trimmed.Contains(':', StringComparison.Ordinal))
        {
            if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            {
                errorCode = "AbsolutePathRejected";
                errorMessage = $"Drive-qualified path '{rawPath}' is not allowed.";
                return false;
            }

            errorCode = "AlternateDataStreamRejected";
            errorMessage = $"Path '{rawPath}' contains a colon (':' / NTFS Alternate Data Stream) which is forbidden.";
            return false;
        }

        if (trimmed.StartsWith('/') || trimmed.StartsWith('\\') || Path.IsPathRooted(trimmed))
        {
            errorCode = "AbsolutePathRejected";
            errorMessage = $"Rooted or absolute path '{rawPath}' is not allowed.";
            return false;
        }

        string[] segments = trimmed.Split(['/', '\\'], StringSplitOptions.None);
        if (segments.Length == 0)
        {
            errorCode = "UnsafeRelativePath";
            errorMessage = $"Path '{rawPath}' has no valid segments.";
            return false;
        }

        char[] invalidFileChars = Path.GetInvalidFileNameChars();
        var cleanSegments = new List<string>(segments.Length);

        foreach (string seg in segments)
        {
            if (string.IsNullOrWhiteSpace(seg) || seg == ".")
            {
                errorCode = "UnsafeRelativePath";
                errorMessage = $"Path '{rawPath}' contains an empty or '.' segment.";
                return false;
            }

            if (seg == "..")
            {
                errorCode = "PathTraversalRejected";
                errorMessage = $"Parent directory traversal ('..') in '{rawPath}' is forbidden.";
                return false;
            }

            if (seg.EndsWith('.') || seg.EndsWith(' ') || seg.IndexOfAny(invalidFileChars) >= 0)
            {
                errorCode = "UnsafeRelativePath";
                errorMessage = $"Path segment '{seg}' in '{rawPath}' contains invalid Windows filename characters.";
                return false;
            }

            cleanSegments.Add(seg);
        }

        normalizedPath = string.Join(Path.DirectorySeparatorChar, cleanSegments);
        return true;
    }

    private static bool TryValidateZipEntrySafety(
        ZipArchiveEntry entry,
        OfflinePackageVerificationLimits limits,
        out string normalizedPath,
        out bool isDirectoryEntry,
        out OfflineInventoryDiagnostic? diagnostic)
    {
        normalizedPath = "";
        isDirectoryEntry = false;
        diagnostic = null;

        string rawEntryName = entry.FullName;
        if (string.IsNullOrWhiteSpace(rawEntryName))
        {
            diagnostic = new("ZipSlipOrUnsafeEntryPath", "ZIP archive contains an entry with an empty path.", "$");
            return false;
        }

        // Check symlink / reparse point flags in ZIP external attributes.
        int externalAttrs = entry.ExternalAttributes;
        bool isWindowsReparsePoint = (externalAttrs & 0x400) != 0; // FILE_ATTRIBUTE_REPARSE_POINT
        int unixMode = (externalAttrs >> 16) & 0xF000;
        bool isUnixSymlink = unixMode == 0xA000;

        if (isWindowsReparsePoint || isUnixSymlink)
        {
            diagnostic = new("ReparsePointRejected", $"ZIP entry '{rawEntryName}' carries symlink or reparse-point attributes.", rawEntryName);
            return false;
        }

        bool endsWithSlash = rawEntryName.EndsWith('/') || rawEntryName.EndsWith('\\');
        string candidatePath = endsWithSlash ? rawEntryName.TrimEnd('/', '\\') : rawEntryName;

        if (!TryValidateSafeRelativePath(candidatePath, limits.MaxRelativePathLength, out normalizedPath, out string? pathErrCode, out string? pathErrMsg))
        {
            string mappedCode = pathErrCode == "PathTraversalRejected" ? "ZipSlipRejected" : pathErrCode!;
            diagnostic = new(mappedCode, $"Unsafe ZIP entry path '{rawEntryName}': {pathErrMsg}", rawEntryName);
            return false;
        }

        if (endsWithSlash)
        {
            if (entry.Length != 0)
            {
                diagnostic = new("CorruptedZipArchive", $"Directory ZIP entry '{rawEntryName}' has non-zero payload length.", rawEntryName);
                return false;
            }

            isDirectoryEntry = true;
            return true;
        }

        if (entry.Length < 0 || entry.Length > limits.MaxSingleFileSizeBytes)
        {
            diagnostic = new("ZipEntryExceedsMaxFileSize", $"ZIP entry '{rawEntryName}' size ({entry.Length} bytes) exceeds per-file limit.", rawEntryName);
            return false;
        }

        if (entry.Length >= limits.CompressionRatioCheckThresholdBytes)
        {
            double ratio = entry.CompressedLength <= 0
                ? double.PositiveInfinity
                : (double)entry.Length / entry.CompressedLength;

            if (ratio > limits.MaxZipCompressionRatio)
            {
                diagnostic = new("ZipCompressionRatioExceeded", $"ZIP entry '{rawEntryName}' compression ratio ({ratio:F1}:1) exceeds maximum allowed {limits.MaxZipCompressionRatio}:1.", rawEntryName);
                return false;
            }
        }

        return true;
    }

    private static async Task<byte[]?> ReadBoundedZipEntryBytesAsync(
        ZipArchiveEntry entry,
        long maxAllowedBytes,
        string errorCode,
        List<OfflineInventoryDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (entry.Length <= 0 || entry.Length > maxAllowedBytes)
        {
            diagnostics.Add(new(errorCode, $"ZIP entry '{entry.FullName}' size ({entry.Length} bytes) is outside allowed limit ({maxAllowedBytes} bytes).", entry.FullName));
            return null;
        }

        try
        {
            await using Stream entryStream = entry.Open();
            using var ms = new MemoryStream((int)Math.Min(entry.Length, 65536));
            byte[] buffer = new byte[8192];
            long totalRead = 0;

            while (true)
            {
                int read = await entryStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                totalRead += read;
                if (totalRead > maxAllowedBytes)
                {
                    diagnostics.Add(new(errorCode, $"ZIP entry '{entry.FullName}' decompressed stream exceeded {maxAllowedBytes} bytes.", entry.FullName));
                    return null;
                }

                ms.Write(buffer, 0, read);
            }

            if (totalRead == 0)
            {
                diagnostics.Add(new(errorCode, $"ZIP entry '{entry.FullName}' is empty.", entry.FullName));
                return null;
            }

            return ms.ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            diagnostics.Add(new("CorruptedZipArchive", $"Failed to decompress ZIP entry '{entry.FullName}': {ex.Message}", entry.FullName, ex.HResult));
            return null;
        }
    }

    private static async Task<(bool IsSuccess, long ActualBytes, string? Sha256, OfflineInventoryDiagnostic? Diagnostic)> HashBoundedZipEntryAsync(
        ZipArchiveEntry entry,
        OfflinePackageVerificationLimits limits,
        long currentCumulativeBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            await using Stream entryStream = entry.Open();
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            long totalRead = 0;

            while (true)
            {
                int read = await entryStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                totalRead += read;
                if (totalRead > limits.MaxSingleFileSizeBytes)
                {
                    return (false, totalRead, null, new("ZipEntryExceedsMaxFileSize", $"ZIP entry '{entry.FullName}' exceeded maximum per-file decompressed size ({limits.MaxSingleFileSizeBytes} bytes).", entry.FullName));
                }

                if (currentCumulativeBytes + totalRead > limits.MaxTotalUncompressedBytes)
                {
                    return (false, totalRead, null, new("ZipTotalUncompressedSizeExceeded", $"ZIP archive decompressed stream exceeded maximum total size ({limits.MaxTotalUncompressedBytes} bytes).", entry.FullName));
                }

                if (totalRead >= limits.CompressionRatioCheckThresholdBytes)
                {
                    double ratio = entry.CompressedLength <= 0
                        ? double.PositiveInfinity
                        : (double)totalRead / entry.CompressedLength;

                    if (ratio > limits.MaxZipCompressionRatio)
                    {
                        return (false, totalRead, null, new("ZipCompressionRatioExceeded", $"ZIP entry '{entry.FullName}' exceeded maximum compression ratio ({limits.MaxZipCompressionRatio}:1).", entry.FullName));
                    }
                }

                sha256.AppendData(buffer.AsSpan(0, read));
            }

            string hexHash = Convert.ToHexStringLower(sha256.GetHashAndReset());
            return (true, totalRead, hexHash, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, 0, null, new("CorruptedZipArchive", $"ZIP entry '{entry.FullName}' decompression failed: {ex.Message}", entry.FullName, ex.HResult));
        }
    }

    private static ZipArchive TryOpenZipArchive(
        FileStream fileStream,
        string zipFilePath,
        List<OfflineInventoryDiagnostic> diagnostics,
        out bool zipCorrupted)
    {
        try
        {
            zipCorrupted = false;
            return new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (Exception ex)
        {
            zipCorrupted = true;
            diagnostics.Add(new("CorruptedZipArchive", $"Archive '{zipFilePath}' is not a valid ZIP archive: {ex.Message}", zipFilePath, ex.HResult));
            return null!;
        }
    }

    private static bool CheckSubdirectoriesForReparsePoints(
        DirectoryInfo rootDir,
        List<OfflineInventoryDiagnostic> diagnostics)
    {
        bool foundReparse = false;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            DirectoryInfo current = stack.Pop();
            DirectoryInfo[] subDirs;
            try
            {
                subDirs = current.GetDirectories();
            }
            catch (Exception ex)
            {
                diagnostics.Add(new("DirectoryEnumerationFailed", $"Failed to inspect directory '{current.FullName}': {ex.Message}", current.FullName, ex.HResult));
                foundReparse = true;
                continue;
            }

            foreach (var sub in subDirs)
            {
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    diagnostics.Add(new("ReparsePointRejected", $"Subdirectory '{sub.FullName}' is a symlink or reparse point.", sub.FullName));
                    foundReparse = true;
                    continue;
                }

                stack.Push(sub);
            }
        }

        return foundReparse;
    }

    private static bool ScanDirectoryForUnmanifestedFiles(
        string rootDirectoryPath,
        HashSet<string> expectedRelativePaths,
        List<OfflineInventoryDiagnostic> diagnostics)
    {
        bool foundUnmanifested = false;
        var rootInfo = new DirectoryInfo(rootDirectoryPath);
        var stack = new Stack<DirectoryInfo>();
        stack.Push(rootInfo);

        while (stack.Count > 0)
        {
            DirectoryInfo current = stack.Pop();
            foreach (var sub in current.GetDirectories())
            {
                if ((sub.Attributes & FileAttributes.ReparsePoint) == 0)
                    stack.Push(sub);
            }

            foreach (var file in current.GetFiles())
            {
                string relPath = NormalizeRelativePath(Path.GetRelativePath(rootDirectoryPath, file.FullName));
                if (expectedRelativePaths.Contains(relPath))
                    continue;

                foundUnmanifested = true;
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    diagnostics.Add(new("ReparsePointRejected", $"Unmanifested file '{relPath}' is a symlink or reparse point.", relPath));
                }
                else if (ExecutableExtensions.Contains(file.Extension))
                {
                    diagnostics.Add(new("UnmanifestedExecutableRejected", $"Package directory contains unmanifested executable or script '{relPath}'.", relPath));
                }
                else
                {
                    diagnostics.Add(new("UnmanifestedFileRejected", $"Package directory contains unmanifested file '{relPath}'.", relPath));
                }
            }
        }

        return foundUnmanifested;
    }

    private async Task<InstallerAuthenticodeInspectResult> InspectAuthenticodeIfSupportedAsync(
        string fullFilePath,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (!IsAuthenticodeCandidateExtension(fileName))
        {
            return new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotApplicable,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "Authenticode inspection is only applicable to .exe and .msi files.");
        }

        if (_authenticodeInspector is null)
        {
            return new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "No Authenticode inspector is configured.");
        }

        return await _authenticodeInspector.InspectFileAsync(fullFilePath, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsAuthenticodeCandidateExtension(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase);
    }

    private static ChecksumVerificationStatus SummarizeUpstreamProvenance(
        IReadOnlyList<VerifiedPackageFileEntry> fileResults,
        IReadOnlyList<ChecksumVerificationStatus> packageLevelProvenance)
    {
        var installerFiles = fileResults.Where(f => !f.IsDependency && !f.IsBundledRuntime).ToList();
        if (installerFiles.Count == 0)
            return ChecksumVerificationStatus.VerificationUnavailable;

        if (installerFiles.Any(f => !f.IsIntegrityVerified || f.UpstreamProvenanceStatus == ChecksumVerificationStatus.VerificationFailed) ||
            packageLevelProvenance.Any(p => p == ChecksumVerificationStatus.VerificationFailed))
        {
            return ChecksumVerificationStatus.VerificationFailed;
        }

        if (installerFiles.All(f => f.UpstreamProvenanceStatus == ChecksumVerificationStatus.UpstreamHashVerified) &&
            packageLevelProvenance.All(p => p == ChecksumVerificationStatus.UpstreamHashVerified))
        {
            return ChecksumVerificationStatus.UpstreamHashVerified;
        }

        if (installerFiles.Any(f => f.UpstreamProvenanceStatus == ChecksumVerificationStatus.VerificationUnavailable) ||
            packageLevelProvenance.Any(p => p == ChecksumVerificationStatus.VerificationUnavailable))
        {
            return ChecksumVerificationStatus.VerificationUnavailable;
        }

        return ChecksumVerificationStatus.HashRecordedOnly;
    }

    private OfflinePackageVerificationResult BuildFinalResult(
        string packageSourcePath,
        ManifestParseResult manifestParse,
        string manifestSha256,
        SignatureEvaluationResult sigEval,
        FileIntegrityStatus integrityStatus,
        ChecksumVerificationStatus provenanceSummary,
        IReadOnlyList<VerifiedPackageFileEntry> fileResults,
        IReadOnlyList<OfflineInventoryDiagnostic> diagnostics,
        bool forceUnsupported = false)
    {
        PackageVerificationStatus overallStatus = ClassifyOverallStatus(
            sigEval.SignatureStatus,
            integrityStatus,
            forceUnsupported);

        DateTimeOffset verifiedAtUtc = _utcNowProvider().ToUniversalTime();

        OfflinePackageVerificationReceipt? receipt = null;
        if (integrityStatus == FileIntegrityStatus.Verified &&
            overallStatus is PackageVerificationStatus.TrustedAndIntact or PackageVerificationStatus.IntegrityOnly or PackageVerificationStatus.UntrustedSigner)
        {
            var verifiedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in fileResults.Where(f => f.IsIntegrityVerified && f.ActualSha256 is not null))
            {
                verifiedHashes[NormalizeRelativePath(file.RelativePath)] = file.ActualSha256!;
            }

            receipt = new OfflinePackageVerificationReceipt(
                ReceiptId: Guid.NewGuid(),
                PackageSourcePath: packageSourcePath,
                ManifestSha256: manifestSha256,
                VerificationStatus: overallStatus,
                SignatureStatus: sigEval.SignatureStatus,
                IntegrityStatus: integrityStatus,
                VerifiedSignerKeyId: sigEval.SignatureStatus == ManifestSignatureStatus.ValidTrusted ? sigEval.SignerKeyId : null,
                VerifiedSignerDisplayName: sigEval.SignatureStatus == ManifestSignatureStatus.ValidTrusted ? sigEval.SignerDisplayName : null,
                VerifiedFileHashes: verifiedHashes,
                VerifiedAtUtc: verifiedAtUtc,
                IsDeploymentAuthorized: false);
        }

        return new OfflinePackageVerificationResult(
            OverallStatus: overallStatus,
            SignatureStatus: sigEval.SignatureStatus,
            IntegrityStatus: integrityStatus,
            UpstreamProvenanceSummary: provenanceSummary,
            CertificateValidityStatus: sigEval.CertificateValidityStatus,
            RevocationStatus: sigEval.RevocationStatus,
            PackageSourcePath: packageSourcePath,
            PackageName: manifestParse.PackageName,
            PackageCreatedAtUtc: manifestParse.CreatedAtUtc,
            PackageSchema: manifestParse.SchemaDisplay,
            ManifestTrustStatus: manifestParse.ManifestTrustStatus,
            SignerKeyId: sigEval.SignerKeyId,
            SignerDisplayName: sigEval.SignerDisplayName,
            ManifestSha256: manifestSha256,
            InstallerCount: manifestParse.InstallerCount,
            DependencyCount: manifestParse.DependencyCount,
            FileResults: fileResults,
            PackageLimitations: manifestParse.Limitations,
            Diagnostics: diagnostics,
            Receipt: receipt,
            VerifiedAtUtc: verifiedAtUtc,
            IsDeploymentAuthorized: false);
    }

    internal static PackageVerificationStatus ClassifyOverallStatus(
        ManifestSignatureStatus signatureStatus,
        FileIntegrityStatus integrityStatus,
        bool forceUnsupported = false)
    {
        if (forceUnsupported || signatureStatus == ManifestSignatureStatus.Unsupported)
            return PackageVerificationStatus.Unsupported;

        if (signatureStatus == ManifestSignatureStatus.Invalid)
            return PackageVerificationStatus.InvalidSignature;

        if (integrityStatus == FileIntegrityStatus.Failed)
            return PackageVerificationStatus.Corrupted;

        if (integrityStatus is FileIntegrityStatus.Incomplete or FileIntegrityStatus.Unavailable)
            return PackageVerificationStatus.Incomplete;

        return signatureStatus switch
        {
            ManifestSignatureStatus.ValidTrusted => PackageVerificationStatus.TrustedAndIntact,
            ManifestSignatureStatus.ValidUntrusted => PackageVerificationStatus.UntrustedSigner,
            ManifestSignatureStatus.Missing => PackageVerificationStatus.IntegrityOnly,
            _ => PackageVerificationStatus.InvalidSignature
        };
    }

    private OfflinePackageVerificationResult CreateEarlyFailureResult(
        string packageSourcePath,
        PackageVerificationStatus overallStatus,
        ManifestSignatureStatus signatureStatus,
        FileIntegrityStatus integrityStatus,
        IReadOnlyList<OfflineInventoryDiagnostic> diagnostics,
        string? packageName = null,
        string? manifestSha256 = null)
    {
        return new OfflinePackageVerificationResult(
            OverallStatus: overallStatus,
            SignatureStatus: signatureStatus,
            IntegrityStatus: integrityStatus,
            UpstreamProvenanceSummary: ChecksumVerificationStatus.VerificationUnavailable,
            CertificateValidityStatus: SignerCertificateValidityStatus.NotApplicable,
            RevocationStatus: OfflineRevocationStatus.NotApplicable,
            PackageSourcePath: packageSourcePath,
            PackageName: packageName,
            PackageCreatedAtUtc: null,
            PackageSchema: null,
            ManifestTrustStatus: null,
            SignerKeyId: null,
            SignerDisplayName: null,
            ManifestSha256: manifestSha256,
            InstallerCount: 0,
            DependencyCount: 0,
            FileResults: [],
            PackageLimitations: [],
            Diagnostics: diagnostics,
            Receipt: null,
            VerifiedAtUtc: _utcNowProvider().ToUniversalTime(),
            IsDeploymentAuthorized: false);
    }

    private static VerifiedPackageFileEntry CreateFailedFileEntry(
        ExpectedPackageFileSpec expected,
        long? actualSize,
        string? actualSha256,
        string failureCode,
        string failureMessage)
    {
        return new VerifiedPackageFileEntry(
            expected.RelativePath,
            expected.FileName,
            expected.PackageId,
            expected.IsDependency,
            expected.IsBundledRuntime,
            expected.ExpectedSizeBytes,
            actualSize,
            expected.ExpectedSha256,
            actualSha256,
            IsIntegrityVerified: false,
            expected.UpstreamProvenanceStatus,
            new InstallerAuthenticodeInspectResult(
                InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable),
            failureCode,
            failureMessage);
    }

    private static string NormalizeRelativePath(string relativePath) =>
        relativePath.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    private static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != 64)
            return false;

        foreach (char c in value)
        {
            bool isHex = (c >= '0' && c <= '9') ||
                         (c >= 'a' && c <= 'f') ||
                         (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }

        return true;
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string propertyName, string? value)
    {
        if (value is null)
            writer.WriteNull(propertyName);
        else
            writer.WriteString(propertyName, value);
    }

    private sealed record SignatureEvaluationResult(
        ManifestSignatureStatus SignatureStatus,
        SignerCertificateValidityStatus CertificateValidityStatus,
        OfflineRevocationStatus RevocationStatus,
        string? SignerKeyId,
        string? SignerDisplayName,
        IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics);

    private sealed record ExpectedPackageFileSpec(
        string RelativePath,
        string FileName,
        string? PackageId,
        bool IsDependency,
        bool IsBundledRuntime,
        long ExpectedSizeBytes,
        string ExpectedSha256,
        ChecksumVerificationStatus UpstreamProvenanceStatus);

    private sealed record ManifestParseResult(
        bool IsValid,
        bool IsUnsupportedSchema,
        string PackageName,
        DateTimeOffset? CreatedAtUtc,
        string? SchemaDisplay,
        PackageTrustStatus? ManifestTrustStatus,
        int InstallerCount,
        int DependencyCount,
        bool HasInvalidFileSpecification,
        bool HasMissingBundledDependency,
        IReadOnlyList<ExpectedPackageFileSpec> ExpectedFiles,
        IReadOnlyList<PackageLimitation> Limitations,
        IReadOnlyList<ChecksumVerificationStatus> PackageLevelProvenance,
        IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics)
    {
        public static ManifestParseResult Invalid(
            string packageName,
            IReadOnlyList<OfflineInventoryDiagnostic> diagnostics,
            string? schemaDisplay = null,
            DateTimeOffset? createdAtUtc = null,
            PackageTrustStatus? trustStatus = null) =>
            new(false, false, packageName, createdAtUtc, schemaDisplay, trustStatus, 0, 0, true, false, [], [], [], diagnostics);

        public static ManifestParseResult Unsupported(
            string packageName,
            string? schemaDisplay,
            IReadOnlyList<OfflineInventoryDiagnostic> diagnostics) =>
            new(false, true, packageName, null, schemaDisplay, null, 0, 0, false, false, [], [], [], diagnostics);
    }
}
