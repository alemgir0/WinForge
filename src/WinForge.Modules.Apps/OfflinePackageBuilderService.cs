using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

public static class CuratedOfflinePackages
{
    public static IReadOnlyList<CuratedOfflinePackageCandidate> Candidates { get; } = Array.AsReadOnly(new CuratedOfflinePackageCandidate[]
    {
        new("7zip.7zip", "7-Zip"),
        new("VideoLAN.VLC", "VLC media player"),
        new("Notepad++.Notepad++", "Notepad++"),
        new("Mozilla.Firefox", "Mozilla Firefox"),
        new("Git.Git", "Git for Windows")
    });
}

/// <summary>
/// Plans, downloads, verifies, and assembles offline deployment packages without executing installers or mutating Windows state.
/// </summary>
public sealed class OfflinePackageBuilderService(
    IOfflinePackageCatalogResolver catalogResolver,
    IOfflinePackageDownloadClient downloadClient,
    IOfflinePackageFileSystem fileSystem,
    OfflinePackageBuildLimits? limits = null)
{
    private const int ErrorFileExistsHResult = unchecked((int)0x80070050);
    private const int ErrorDiskFullHResult = unchecked((int)0x80070070);
    private const int ErrorFileTooLargeHResult = unchecked((int)0x800700DF);
    private const int ErrorReparsePointHResult = unchecked((int)0x80071126);
    private const int ErrorPathTraversalHResult = unchecked((int)0x800700A1);

    private static readonly Version MinimumSupportedWindowsVersion = new(10, 0, 17763, 0);
    private static readonly HashSet<string> SupportedInstallerTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "inno", "nullsoft", "msi", "wix", "zip", "msix", "burn", "portable"
    };
    private static readonly HashSet<string> AllowedInstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".zip", ".cab", ".mst"
    };
    private static readonly JsonWriterOptions ManifestWriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private readonly IOfflinePackageCatalogResolver _catalogResolver = catalogResolver ?? throw new ArgumentNullException(nameof(catalogResolver));
    private readonly IOfflinePackageDownloadClient _downloadClient = downloadClient ?? throw new ArgumentNullException(nameof(downloadClient));
    private readonly IOfflinePackageFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly OfflinePackageBuildLimits _limits = limits ?? OfflinePackageBuildLimits.Default;

    public async Task<OfflinePackageAnalysisResult> AnalyzeAsync(
        OfflinePackageBuildRequest request,
        PackageCatalogCheckResult? observedCatalogCorrelation = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var analyzedAt = DateTimeOffset.UtcNow;
        var diagnostics = new List<OfflineInventoryDiagnostic>();

        if (!IsValidDestinationPath(request.DestinationPath, out string? pathError))
        {
            diagnostics.Add(new("InvalidDestinationPath", pathError!, "destinationPath"));
        }

        if (!TryValidateTargetOsVersion(request.TargetOsVersion, out var targetOsVersion, out string? osError))
        {
            diagnostics.Add(new("UnsupportedWindowsVersion", osError!, "targetOsVersion"));
        }

        if (request.TargetArchitecture is not (PackageArchitecture.X64 or PackageArchitecture.X86 or PackageArchitecture.Arm64))
        {
            diagnostics.Add(new("UnsupportedArchitecture", $"Target architecture '{request.TargetArchitecture}' is not supported.", "targetArchitecture"));
        }

        string[] requestedIds = (request.PackageIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (requestedIds.Length == 0)
        {
            diagnostics.Add(new("NoPackagesSelected", "Select at least one catalog package to analyze.", "packageIds"));
        }

        if (diagnostics.Count > 0)
        {
            return new OfflinePackageAnalysisResult(
                CanProceedToDownload: false,
                Items: [],
                request.TargetArchitecture,
                request.TargetOsVersion,
                request.OutputFormat,
                request.DestinationPath,
                TotalKnownEstimatedSizeBytes: null,
                HasUnknownSizes: true,
                diagnostics,
                analyzedAt);
        }

        OfflinePackageCatalogResolutionResult catalogResolution;
        try
        {
            catalogResolution = await _catalogResolver.ResolveAsync(
                requestedIds,
                request.TargetArchitecture,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new OfflinePackageAnalysisResult(
                CanProceedToDownload: false,
                Items: [],
                request.TargetArchitecture,
                request.TargetOsVersion,
                request.OutputFormat,
                request.DestinationPath,
                TotalKnownEstimatedSizeBytes: null,
                HasUnknownSizes: true,
                [new("CatalogResolutionFailed", "Failed to query WinGet catalog for package analysis.", ErrorCode: ex.HResult)],
                analyzedAt);
        }

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var d in catalogResolution.Diagnostics)
        {
            diagnostics.Add(new(d.Code, d.Message, d.PackageId, d.ErrorCode));
        }

        var planItems = new List<OfflinePackagePlanItem>(requestedIds.Length);
        foreach (string requestedId in requestedIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (installedStatus, installedRegId, installedVer) =
                LookupObservedInstalledIdentity(requestedId, observedCatalogCorrelation);

            var matchingCandidates = catalogResolution.Candidates
                .Where(c => string.Equals(c.PackageId, requestedId, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (matchingCandidates.Length == 0)
            {
                planItems.Add(CreateUnresolvedPlanItem(
                    requestedId,
                    request.TargetArchitecture,
                    request.TargetOsVersion,
                    "Catalog metadata was unavailable or the package ID was not found.",
                    analyzedAt,
                    installedStatus,
                    installedRegId,
                    installedVer));
                continue;
            }

            if (matchingCandidates.Length > 1)
            {
                planItems.Add(CreateUnresolvedPlanItem(
                    requestedId,
                    request.TargetArchitecture,
                    request.TargetOsVersion,
                    "Multiple catalog candidates matched the package ID; resolution is ambiguous.",
                    analyzedAt,
                    installedStatus,
                    installedRegId,
                    installedVer));
                continue;
            }

            var candidate = matchingCandidates[0];
            planItems.Add(EvaluateCandidate(
                candidate,
                request.TargetArchitecture,
                request.TargetOsVersion,
                targetOsVersion!,
                installedStatus,
                installedRegId,
                installedVer));
        }

        long knownBytes = planItems
            .Where(i => i.EstimatedSizeBytes.HasValue && i.EstimatedSizeBytes.Value > 0)
            .Sum(i => i.EstimatedSizeBytes!.Value);
        bool hasUnknownSizes = planItems.Any(i => !i.EstimatedSizeBytes.HasValue);
        bool canProceed = planItems.Count > 0 &&
                          planItems.All(i => i.ResolutionStatus is PackageResolutionStatus.ReadyToDownload or PackageResolutionStatus.ReadyWithLimitations);

        return new OfflinePackageAnalysisResult(
            canProceed,
            planItems,
            request.TargetArchitecture,
            request.TargetOsVersion,
            request.OutputFormat,
            request.DestinationPath,
            knownBytes > 0 ? knownBytes : null,
            hasUnknownSizes,
            diagnostics,
            analyzedAt);
    }

    public async Task<OfflinePackageBuildResult> BuildAsync(
        OfflinePackageAnalysisResult analysis,
        string? packageFolderName = null,
        string? optionalWinForgeExecutablePath = null,
        IProgress<OfflinePackageBuildProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidDestinationPath(analysis.DestinationPath, out string? pathError))
        {
            return FailBuild(analysis.OutputFormat, [], "InvalidDestinationPath", pathError!, "destinationPath");
        }

        if (analysis.Items.Count == 0 || !analysis.CanProceedToDownload)
        {
            return FailBuild(
                analysis.OutputFormat,
                [],
                "PackagePlanNotDownloadable",
                "Cannot build offline package because one or more selected items are unresolved or unsupported.");
        }

        TargetVolumeInfo volume;
        try
        {
            volume = _fileSystem.InspectDestinationVolume(analysis.DestinationPath);
        }
        catch (Exception ex)
        {
            return FailBuild(analysis.OutputFormat, [], "InvalidDestinationPath", "Destination path could not be inspected.", "destinationPath", ex.HResult);
        }

        if (!volume.IsReady)
        {
            string code = analysis.OutputFormat == OfflinePackageOutputFormat.UsbDirectory || volume.IsRemovable
                ? "UsbDriveDisconnected"
                : "DestinationUnavailable";
            return FailBuild(analysis.OutputFormat, [], code, "Target storage volume or USB drive is disconnected or not ready.", "destinationPath");
        }

        string effectiveFolderName = string.IsNullOrWhiteSpace(packageFolderName)
            ? OfflineDeploymentPackageSchema.DefaultPackageFolderName
            : packageFolderName.Trim();

        string outerStagingRoot = _fileSystem.CreateStagingDirectory("offline_pkg_build");
        try
        {
            string assembledRoot = Path.Combine(outerStagingRoot, "assembled");
            Directory.CreateDirectory(assembledRoot);
            Directory.CreateDirectory(Path.Combine(assembledRoot, "installers"));
            Directory.CreateDirectory(Path.Combine(assembledRoot, "dependencies"));
            Directory.CreateDirectory(Path.Combine(assembledRoot, "metadata"));

            var itemStatuses = new List<OfflinePackageItemBuildStatus>(analysis.Items.Count);
            var manifestEntries = new List<OfflinePackageManifestEntry>(analysis.Items.Count);
            var diagnostics = new List<OfflineInventoryDiagnostic>();
            var seenManifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int totalItems = analysis.Items.Count;
            int completedItems = 0;

            foreach (var item in analysis.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new OfflinePackageBuildProgress(
                    item.PackageId,
                    PackageDownloadStatus.Downloading,
                    $"Downloading {item.PackageName} ({item.PinnedVersion})…",
                    completedItems,
                    totalItems));

                string itemDownloadStaging = Path.Combine(
                    outerStagingRoot,
                    "downloads",
                    SanitizeSegment(item.PackageId));
                Directory.CreateDirectory(itemDownloadStaging);

                var downloadRequest = new PackageDownloadRequest(
                    item.PackageId,
                    item.Source!.Name,
                    item.PinnedVersion!,
                    item.TargetArchitecture,
                    itemDownloadStaging,
                    item.InstallerType,
                    item.Locale,
                    item.Scope);

                PackageDownloadAdapterResult downloadResult;
                try
                {
                    downloadResult = await _downloadClient.DownloadAsync(downloadRequest, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    downloadResult = new PackageDownloadAdapterResult(
                        PackageDownloadStatus.Failed,
                        [],
                        ErrorCode: "DownloadException",
                        ErrorMessage: "Unexpected failure during package download.",
                        ExitCode: ex.HResult);
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (downloadResult.Status != PackageDownloadStatus.Downloaded ||
                    downloadResult.DownloadedFiles.Count == 0)
                {
                    string errCode = downloadResult.ErrorCode ?? (downloadResult.Status == PackageDownloadStatus.TimedOut ? "DownloadTimedOut" : "DownloadFailed");
                    string errMsg = downloadResult.ErrorMessage ?? $"Failed to download '{item.PackageId}'.";
                    diagnostics.Add(new(errCode, errMsg, item.PackageId, downloadResult.ExitCode));
                    itemStatuses.Add(new OfflinePackageItemBuildStatus(
                        item.PackageId,
                        item.PackageName,
                        item.PinnedVersion,
                        downloadResult.Status == PackageDownloadStatus.Downloaded ? PackageDownloadStatus.Failed : downloadResult.Status,
                        ChecksumVerificationStatus.VerificationUnavailable,
                        OfflineReadinessStatus.NotDownloadable,
                        [],
                        item.Dependencies,
                        item.Limitations,
                        errCode,
                        errMsg));
                    continue;
                }

                // Check discovered MinimumOsVersion against target OS version
                string? effectiveMinOs = downloadResult.MinimumOsVersion ?? item.MinimumOsVersion;
                if (!string.IsNullOrWhiteSpace(effectiveMinOs) &&
                    Version.TryParse(effectiveMinOs, out var minOs) &&
                    Version.TryParse(analysis.TargetOsVersion, out var targetOs) &&
                    targetOs < minOs)
                {
                    string msg = $"Package '{item.PackageId}' requires minimum Windows version {minOs}, which is newer than target {targetOs}.";
                    diagnostics.Add(new("UnsupportedWindowsVersion", msg, item.PackageId));
                    itemStatuses.Add(new OfflinePackageItemBuildStatus(
                        item.PackageId,
                        item.PackageName,
                        item.PinnedVersion,
                        PackageDownloadStatus.Failed,
                        ChecksumVerificationStatus.VerificationUnavailable,
                        OfflineReadinessStatus.NotDownloadable,
                        [],
                        item.Dependencies,
                        [.. item.Limitations, new(PackageLimitationKind.UnsupportedWindowsVersion, msg, IsBlocking: true)],
                        "UnsupportedWindowsVersion",
                        msg));
                    continue;
                }

                progress?.Report(new OfflinePackageBuildProgress(
                    item.PackageId,
                    PackageDownloadStatus.Validating,
                    $"Validating and hashing {item.PackageName}…",
                    completedItems,
                    totalItems));

                var fileRecords = new List<OfflinePackageFileRecord>();
                var dependencyRecords = MergeDependencies(item.Dependencies, downloadResult.DiscoveredDependencies);
                var limitations = new List<PackageLimitation>(item.Limitations);
                bool itemFailed = false;
                string? itemErrorCode = null;
                string? itemErrorMessage = null;

                string safePkgId = SanitizeSegment(item.PackageId);
                string safeVersion = SanitizeSegment(item.PinnedVersion!);
                string safeArch = FormatArchitecture(item.TargetArchitecture);

                foreach (var stagedFile in downloadResult.DownloadedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    StagedFileInspection inspected;
                    try
                    {
                        inspected = await _fileSystem.InspectAndHashStagedFileAsync(
                            itemDownloadStaging,
                            stagedFile.RelativePathInStaging,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        itemFailed = true;
                        itemErrorCode = MapStagingErrorCode(ex);
                        itemErrorMessage = ex.Message;
                        diagnostics.Add(new(itemErrorCode, itemErrorMessage, item.PackageId, ex.HResult));
                        break;
                    }

                    string ext = Path.GetExtension(inspected.FileName);
                    if (string.IsNullOrWhiteSpace(ext) || !AllowedInstallerExtensions.Contains(ext))
                    {
                        itemFailed = true;
                        itemErrorCode = "UnmappedExecutableRejected";
                        itemErrorMessage = $"Unexpected or unsupported file '{inspected.FileName}' in staging directory.";
                        diagnostics.Add(new(itemErrorCode, itemErrorMessage, item.PackageId));
                        break;
                    }

                    if (string.Equals(volume.FileSystemFormat, "FAT32", StringComparison.OrdinalIgnoreCase) &&
                        inspected.FileSizeBytes > _limits.Fat32MaxFileSizeBytes)
                    {
                        itemFailed = true;
                        itemErrorCode = "Fat32FileSizeLimitExceeded";
                        itemErrorMessage = $"File '{inspected.FileName}' ({inspected.FileSizeBytes} bytes) exceeds the FAT32 4 GiB limit.";
                        diagnostics.Add(new(itemErrorCode, itemErrorMessage, item.PackageId));
                        break;
                    }

                    string? expectedHash = !string.IsNullOrWhiteSpace(stagedFile.UpstreamExpectedSha256)
                        ? stagedFile.UpstreamExpectedSha256.Trim().ToLowerInvariant()
                        : !stagedFile.IsDependency && !string.IsNullOrWhiteSpace(downloadResult.UpstreamExpectedSha256)
                            ? downloadResult.UpstreamExpectedSha256.Trim().ToLowerInvariant()
                            : !stagedFile.IsDependency && !string.IsNullOrWhiteSpace(item.ExpectedSha256)
                                ? item.ExpectedSha256.Trim().ToLowerInvariant()
                                : null;

                    ChecksumVerificationStatus fileChecksumStatus;
                    string provenance;
                    if (!string.IsNullOrWhiteSpace(expectedHash))
                    {
                        if (string.Equals(inspected.Sha256, expectedHash, StringComparison.OrdinalIgnoreCase))
                        {
                            fileChecksumStatus = ChecksumVerificationStatus.UpstreamHashVerified;
                            provenance = "WinGetManifestSha256";
                        }
                        else
                        {
                            itemFailed = true;
                            itemErrorCode = "UpstreamHashMismatch";
                            itemErrorMessage = $"SHA-256 mismatch for '{inspected.FileName}'. Expected '{expectedHash}', computed '{inspected.Sha256}'.";
                            diagnostics.Add(new(itemErrorCode, itemErrorMessage, item.PackageId));
                            fileRecords.Add(new OfflinePackageFileRecord(
                                "",
                                inspected.FileName,
                                inspected.FileSizeBytes,
                                inspected.Sha256,
                                expectedHash,
                                ChecksumVerificationStatus.VerificationFailed,
                                "WinGetManifestSha256Mismatch"));
                            break;
                        }
                    }
                    else
                    {
                        fileChecksumStatus = ChecksumVerificationStatus.HashRecordedOnly;
                        provenance = "ComputedFromDownloadedFileOnly";
                    }

                    string safeFileName = SanitizeSegment(inspected.FileName);
                    string targetRelativePath = stagedFile.IsDependency
                        ? $"dependencies/{safePkgId}/{safeFileName}"
                        : $"installers/{safePkgId}/{safeVersion}/{safeArch}/{safeFileName}";

                    if (!seenManifestPaths.Add(targetRelativePath))
                    {
                        itemFailed = true;
                        itemErrorCode = "DuplicateManifestPath";
                        itemErrorMessage = $"Conflicting relative package path '{targetRelativePath}'.";
                        diagnostics.Add(new(itemErrorCode, itemErrorMessage, item.PackageId));
                        break;
                    }

                    string destInAssembled = Path.Combine(
                        assembledRoot,
                        targetRelativePath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(destInAssembled)!);
                    File.Copy(inspected.FullPath, destInAssembled, overwrite: false);

                    if (stagedFile.IsDependency)
                    {
                        AssociateDownloadedDependency(
                            dependencyRecords,
                            stagedFile.DependencyPackageId,
                            inspected.FileName,
                            targetRelativePath,
                            inspected.Sha256,
                            inspected.FileSizeBytes);
                    }
                    else
                    {
                        fileRecords.Add(new OfflinePackageFileRecord(
                            targetRelativePath,
                            safeFileName,
                            inspected.FileSizeBytes,
                            inspected.Sha256,
                            expectedHash,
                            fileChecksumStatus,
                            provenance));
                    }
                }

                if (itemFailed || fileRecords.Count == 0)
                {
                    ChecksumVerificationStatus failedChecksum = fileRecords.Any(f => f.ChecksumVerificationStatus == ChecksumVerificationStatus.VerificationFailed)
                        ? ChecksumVerificationStatus.VerificationFailed
                        : ChecksumVerificationStatus.VerificationUnavailable;

                    itemStatuses.Add(new OfflinePackageItemBuildStatus(
                        item.PackageId,
                        item.PackageName,
                        item.PinnedVersion,
                        PackageDownloadStatus.Failed,
                        failedChecksum,
                        OfflineReadinessStatus.NotDownloadable,
                        fileRecords,
                        dependencyRecords,
                        limitations,
                        itemErrorCode ?? "ValidationFailed",
                        itemErrorMessage ?? "Package validation failed."));
                    continue;
                }

                if (downloadResult.IsWebBootstrapInstaller == true &&
                    limitations.All(l => l.Kind != PackageLimitationKind.WebBootstrapInstaller))
                {
                    limitations.Add(new PackageLimitation(
                        PackageLimitationKind.WebBootstrapInstaller,
                        "Downloaded installer appears to be a bootstrap/stub installer and may require internet connectivity during installation."));
                }

                if (downloadResult.DiscoveredDependencies is not null)
                {
                    limitations.RemoveAll(l => l.Kind == PackageLimitationKind.UnknownDependencies);
                }

                EvaluateDependencyLimitations(dependencyRecords, limitations);

                ChecksumVerificationStatus overallChecksum = fileRecords.All(f => f.ChecksumVerificationStatus == ChecksumVerificationStatus.UpstreamHashVerified)
                    ? ChecksumVerificationStatus.UpstreamHashVerified
                    : ChecksumVerificationStatus.HashRecordedOnly;

                bool hasExtraLimitations = limitations.Any(l =>
                    l.Kind is not (PackageLimitationKind.OfflineInstallNotProven or PackageLimitationKind.UnknownDependencies));
                OfflineReadinessStatus finalReadiness = hasExtraLimitations || overallChecksum != ChecksumVerificationStatus.UpstreamHashVerified
                    ? OfflineReadinessStatus.ReadyWithKnownLimitations
                    : OfflineReadinessStatus.CandidateNotProvenOfflineReady;

                string effectiveInstallerType = !string.IsNullOrWhiteSpace(downloadResult.ResolvedInstallerType)
                    ? downloadResult.ResolvedInstallerType!
                    : item.InstallerType ?? "unknown";

                var manifestEntry = new OfflinePackageManifestEntry(
                    item.PackageId,
                    item.PackageName,
                    item.Publisher,
                    item.Source!,
                    item.PinnedVersion!,
                    FormatArchitecture(item.TargetArchitecture),
                    FormatArchitecture(item.ResolvedArchitecture ?? item.TargetArchitecture),
                    effectiveInstallerType,
                    item.Scope,
                    item.Locale,
                    effectiveMinOs,
                    fileRecords,
                    dependencyRecords,
                    overallChecksum,
                    finalReadiness,
                    limitations,
                    item.ResolvedAtUtc,
                    DateTimeOffset.UtcNow);

                manifestEntries.Add(manifestEntry);
                itemStatuses.Add(new OfflinePackageItemBuildStatus(
                    item.PackageId,
                    item.PackageName,
                    item.PinnedVersion,
                    PackageDownloadStatus.Downloaded,
                    overallChecksum,
                    finalReadiness,
                    fileRecords,
                    dependencyRecords,
                    limitations));

                completedItems++;
                progress?.Report(new OfflinePackageBuildProgress(
                    item.PackageId,
                    PackageDownloadStatus.Downloaded,
                    $"Verified {item.PackageName} ({item.PinnedVersion}).",
                    completedItems,
                    totalItems));
            }

            if (diagnostics.Count > 0 || manifestEntries.Count != analysis.Items.Count)
            {
                return new OfflinePackageBuildResult(
                    IsSuccess: false,
                    OutputPath: null,
                    analysis.OutputFormat,
                    Manifest: null,
                    itemStatuses,
                    diagnostics,
                    DateTimeOffset.UtcNow);
            }

            BundledRuntimeFileRecord? bundledRuntime = null;
            if (!string.IsNullOrWhiteSpace(optionalWinForgeExecutablePath))
            {
                try
                {
                    var exeInspection = await _fileSystem.InspectExternalFileAsync(
                        optionalWinForgeExecutablePath,
                        cancellationToken).ConfigureAwait(false);

                    if (!string.Equals(exeInspection.FileName, "WinForge.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        return FailBuild(
                            analysis.OutputFormat,
                            itemStatuses,
                            "InvalidBundledExecutable",
                            "Only an existing 'WinForge.exe' file may be bundled as an optional tool.",
                            "optionalWinForgeExecutablePath");
                    }

                    string toolsDir = Path.Combine(assembledRoot, "tools");
                    Directory.CreateDirectory(toolsDir);
                    File.Copy(exeInspection.FullPath, Path.Combine(toolsDir, "WinForge.exe"), overwrite: false);

                    bundledRuntime = new BundledRuntimeFileRecord(
                        "tools/WinForge.exe",
                        "WinForge.exe",
                        exeInspection.FileSizeBytes,
                        exeInspection.Sha256,
                        "UnsignedCopiedExecutableNotVerified");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return FailBuild(
                        analysis.OutputFormat,
                        itemStatuses,
                        MapStagingErrorCode(ex),
                        "Failed to validate or copy optional WinForge.exe.",
                        "optionalWinForgeExecutablePath",
                        ex.HResult);
                }
            }

            var manifest = new OfflineDeploymentPackageManifest(
                OfflineDeploymentPackageSchema.SchemaType,
                OfflineDeploymentPackageSchema.CurrentVersion,
                DateTimeOffset.UtcNow,
                new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
                PackageTrustStatus.UnsignedManifestNotTrusted,
                OfflineDeploymentPackageSchema.TrustNotice,
                new OfflineInventoryTarget(
                    OfflineInventorySchema.WindowsOsFamily,
                    analysis.TargetOsVersion,
                    FormatArchitecture(analysis.TargetArchitecture)),
                bundledRuntime,
                manifestEntries
                    .OrderBy(e => e.PackageId, StringComparer.OrdinalIgnoreCase)
                    .ToArray());

            byte[] manifestBytes = SerializeManifestToUtf8Bytes(manifest);
            string manifestPath = Path.Combine(assembledRoot, OfflineDeploymentPackageSchema.ManifestFileName);
            await File.WriteAllBytesAsync(manifestPath, manifestBytes, cancellationToken).ConfigureAwait(false);

            string finalOutputPath;
            try
            {
                finalOutputPath = await _fileSystem.FinalizePackageOutputAsync(
                    assembledRoot,
                    analysis.DestinationPath,
                    effectiveFolderName,
                    analysis.OutputFormat,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string errCode = MapFinalizationErrorCode(ex, analysis.OutputFormat, volume.IsRemovable);
                diagnostics.Add(new(errCode, ex.Message, "destinationPath", ex.HResult));
                return new OfflinePackageBuildResult(
                    IsSuccess: false,
                    OutputPath: null,
                    analysis.OutputFormat,
                    Manifest: null,
                    itemStatuses,
                    diagnostics,
                    DateTimeOffset.UtcNow);
            }

            return new OfflinePackageBuildResult(
                IsSuccess: true,
                finalOutputPath,
                analysis.OutputFormat,
                manifest,
                itemStatuses,
                [],
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _fileSystem.DeleteDirectoryIfExists(outerStagingRoot);
        }
    }

    public static byte[] SerializeManifestToUtf8Bytes(OfflineDeploymentPackageManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, ManifestWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("schemaType", manifest.SchemaType);
            writer.WriteNumber("schemaVersion", manifest.SchemaVersion);
            writer.WriteString("createdAtUtc", manifest.CreatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

            writer.WritePropertyName("producer");
            writer.WriteStartObject();
            writer.WriteString("name", manifest.Producer.Name);
            writer.WriteNumber("schemaVersion", manifest.Producer.SchemaVersion);
            writer.WriteEndObject();

            writer.WriteString("trustStatus", manifest.TrustStatus.ToString());
            writer.WriteString("trustNotice", manifest.TrustNotice);

            writer.WritePropertyName("target");
            writer.WriteStartObject();
            writer.WriteString("osFamily", manifest.Target.OsFamily);
            writer.WriteString("osVersion", manifest.Target.OsVersion);
            writer.WriteString("architecture", manifest.Target.Architecture);
            writer.WriteEndObject();

            writer.WritePropertyName("bundledRuntime");
            if (manifest.BundledRuntime is not null)
            {
                writer.WriteStartObject();
                writer.WriteString("relativePath", manifest.BundledRuntime.RelativePath);
                writer.WriteString("fileName", manifest.BundledRuntime.FileName);
                writer.WriteNumber("fileSizeBytes", manifest.BundledRuntime.FileSizeBytes);
                writer.WriteString("sha256", manifest.BundledRuntime.Sha256);
                writer.WriteString("trustStatus", manifest.BundledRuntime.TrustStatus);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WritePropertyName("packages");
            writer.WriteStartArray();
            foreach (var pkg in manifest.Packages)
            {
                writer.WriteStartObject();
                writer.WriteString("packageId", pkg.PackageId);
                writer.WriteString("packageName", pkg.PackageName);
                WriteNullableString(writer, "publisher", pkg.Publisher);

                writer.WritePropertyName("source");
                writer.WriteStartObject();
                writer.WriteString("id", pkg.Source.Id);
                writer.WriteString("name", pkg.Source.Name);
                writer.WriteString("type", pkg.Source.Type);
                writer.WriteEndObject();

                writer.WriteString("pinnedVersion", pkg.PinnedVersion);
                writer.WriteString("targetArchitecture", pkg.TargetArchitecture);
                writer.WriteString("resolvedArchitecture", pkg.ResolvedArchitecture);
                writer.WriteString("installerType", pkg.InstallerType);
                WriteNullableString(writer, "scope", pkg.Scope?.ToString());
                WriteNullableString(writer, "locale", pkg.Locale);
                WriteNullableString(writer, "minimumOsVersion", pkg.MinimumOsVersion);

                writer.WritePropertyName("files");
                writer.WriteStartArray();
                foreach (var file in pkg.Files)
                {
                    writer.WriteStartObject();
                    writer.WriteString("relativePath", file.RelativePath);
                    writer.WriteString("fileName", file.FileName);
                    writer.WriteNumber("fileSizeBytes", file.FileSizeBytes);
                    writer.WriteString("sha256", file.Sha256);
                    WriteNullableString(writer, "upstreamExpectedSha256", file.UpstreamExpectedSha256);
                    writer.WriteString("checksumVerificationStatus", file.ChecksumVerificationStatus.ToString());
                    writer.WriteString("checksumProvenance", file.ChecksumProvenance);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WritePropertyName("dependencies");
                writer.WriteStartArray();
                foreach (var dep in pkg.Dependencies)
                {
                    writer.WriteStartObject();
                    writer.WriteString("kind", dep.Kind.ToString());
                    writer.WriteString("id", dep.Id);
                    WriteNullableString(writer, "minimumVersion", dep.MinimumVersion);
                    writer.WriteBoolean("isIncludedInPackage", dep.IsIncludedInPackage);
                    WriteNullableString(writer, "relativeFilePath", dep.RelativeFilePath);
                    WriteNullableString(writer, "sha256", dep.Sha256);
                    if (dep.FileSizeBytes.HasValue)
                        writer.WriteNumber("fileSizeBytes", dep.FileSizeBytes.Value);
                    else
                        writer.WriteNull("fileSizeBytes");
                    WriteNullableString(writer, "notes", dep.Notes);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WriteString("checksumVerificationStatus", pkg.ChecksumVerificationStatus.ToString());
                writer.WriteString("readinessStatus", pkg.ReadinessStatus.ToString());

                writer.WritePropertyName("limitations");
                writer.WriteStartArray();
                foreach (var lim in pkg.Limitations)
                {
                    writer.WriteStartObject();
                    writer.WriteString("kind", lim.Kind.ToString());
                    writer.WriteString("message", lim.Message);
                    writer.WriteBoolean("isBlocking", lim.IsBlocking);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WriteString("catalogResolvedAtUtc", pkg.CatalogResolvedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                writer.WriteString("downloadedAtUtc", pkg.DownloadedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.Flush();
        }

        string text = Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(text);
    }

    public static string SerializeManifest(OfflineDeploymentPackageManifest manifest) =>
        Encoding.UTF8.GetString(SerializeManifestToUtf8Bytes(manifest));

    private static OfflinePackagePlanItem EvaluateCandidate(
        CatalogPackageResolutionCandidate candidate,
        PackageArchitecture targetArchitecture,
        string targetOsVersionText,
        Version targetOsVersion,
        PackageIdentityStatus installedStatus,
        ApplicationRegistrationIdentity? installedRegId,
        string? installedVersion)
    {
        var limitations = new List<PackageLimitation>
        {
            new(PackageLimitationKind.OfflineInstallNotProven,
                "Downloading an installer does not by itself prove complete offline installability on the target PC.")
        };

        if (!string.IsNullOrWhiteSpace(candidate.UnresolvedReason) ||
            candidate.Source is null ||
            string.IsNullOrWhiteSpace(candidate.PinnedVersion) ||
            string.Equals(candidate.PinnedVersion.Trim(), "latest", StringComparison.OrdinalIgnoreCase))
        {
            limitations.Add(new(
                PackageLimitationKind.MissingInstallerMetadata,
                candidate.UnresolvedReason ?? "Package version or source could not be pinned.",
                IsBlocking: true));

            return new OfflinePackagePlanItem(
                candidate.PackageId,
                candidate.PackageName,
                candidate.Publisher,
                candidate.Source,
                candidate.PinnedVersion,
                targetArchitecture,
                candidate.ResolvedArchitecture,
                targetOsVersionText,
                candidate.MinimumOsVersion,
                candidate.InstallerType,
                candidate.Scope,
                candidate.Locale,
                candidate.EstimatedSizeBytes,
                candidate.ExpectedSha256,
                candidate.DeclaredDependencies,
                PackageResolutionStatus.Unresolved,
                OfflineReadinessStatus.NotDownloadable,
                limitations,
                candidate.ResolvedAtUtc,
                installedStatus,
                installedRegId,
                installedVersion);
        }

        if (string.IsNullOrWhiteSpace(candidate.InstallerType))
        {
            if (candidate.ResolvedArchitecture is null)
            {
                limitations.Add(new(
                    PackageLimitationKind.UnsupportedArchitecture,
                    $"No applicable installer is available for target architecture '{FormatArchitecture(targetArchitecture)}'.",
                    IsBlocking: true));
                return BuildPlanItem(candidate, targetArchitecture, targetOsVersionText,
                    PackageResolutionStatus.Unsupported, OfflineReadinessStatus.NotDownloadable,
                    limitations, installedStatus, installedRegId, installedVersion);
            }

            limitations.Add(new(
                PackageLimitationKind.MissingInstallerMetadata,
                "Installer type metadata is missing.",
                IsBlocking: true));
            return BuildPlanItem(candidate, targetArchitecture, targetOsVersionText,
                PackageResolutionStatus.Unresolved, OfflineReadinessStatus.NotDownloadable,
                limitations, installedStatus, installedRegId, installedVersion);
        }

        if (string.Equals(candidate.InstallerType, "msstore", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(candidate.Source.Name, "msstore", StringComparison.OrdinalIgnoreCase))
        {
            limitations.Add(new(
                PackageLimitationKind.StoreLicensingRequired,
                "Microsoft Store packages require Store licensing and cannot be mixed with desktop installer offline packages.",
                IsBlocking: true));
        }

        if (!SupportedInstallerTypes.Contains(candidate.InstallerType))
        {
            limitations.Add(new(
                PackageLimitationKind.UnsupportedInstallerType,
                $"Installer type '{candidate.InstallerType}' is not supported for offline desktop packaging.",
                IsBlocking: true));
        }

        if (candidate.ResolvedArchitecture is null ||
            (candidate.ResolvedArchitecture != targetArchitecture &&
             candidate.ResolvedArchitecture != PackageArchitecture.Neutral))
        {
            limitations.Add(new(
                PackageLimitationKind.UnsupportedArchitecture,
                $"Package does not provide a compatible installer for architecture '{FormatArchitecture(targetArchitecture)}'.",
                IsBlocking: true));
        }
        else if (candidate.ResolvedArchitecture == PackageArchitecture.Neutral &&
                 targetArchitecture != PackageArchitecture.Neutral)
        {
            limitations.Add(new(
                PackageLimitationKind.ArchitectureAmbiguity,
                "Catalog resolved a 'neutral' architecture installer rather than a dedicated native architecture installer."));
        }

        if (!string.IsNullOrWhiteSpace(candidate.MinimumOsVersion) &&
            Version.TryParse(candidate.MinimumOsVersion, out var minOs) &&
            targetOsVersion < minOs)
        {
            limitations.Add(new(
                PackageLimitationKind.UnsupportedWindowsVersion,
                $"Package requires minimum Windows version {minOs}, which exceeds target {targetOsVersion}.",
                IsBlocking: true));
        }

        if (candidate.RequiresPackageAgreements)
        {
            limitations.Add(new(
                PackageLimitationKind.PackageAgreementsRequired,
                "Package requires interactive agreement acceptance; WinForge never accepts agreements automatically.",
                IsBlocking: true));
        }

        if (candidate.RequiresAuthentication)
        {
            limitations.Add(new(
                PackageLimitationKind.AuthenticationRequired,
                "Package download requires authentication; WinForge never performs automatic authentication.",
                IsBlocking: true));
        }

        if (candidate.IsWebBootstrapInstaller ||
            string.Equals(candidate.InstallerType, "burn", StringComparison.OrdinalIgnoreCase))
        {
            limitations.Add(new(
                PackageLimitationKind.WebBootstrapInstaller,
                "Installer is a Burn/bootstrap bundle and may attempt online payload downloads during installation."));
        }

        foreach (var dep in candidate.DeclaredDependencies)
        {
            if (dep.Kind == PackageDependencyKind.WindowsFeature)
            {
                limitations.Add(new(
                    PackageLimitationKind.WindowsFeatureRequired,
                    $"Requires Windows feature '{dep.Id}', which is not installed or bundled during package creation."));
            }
            else if (dep.Kind is PackageDependencyKind.External or PackageDependencyKind.WindowsLibrary)
            {
                limitations.Add(new(
                    PackageLimitationKind.MissingDependencies,
                    $"Requires {dep.Kind} dependency '{dep.Id}', which must be satisfied separately on the target machine."));
            }
        }

        if (candidate.DeclaredDependencies.Count == 0)
        {
            limitations.Add(new(
                PackageLimitationKind.UnknownDependencies,
                "Full dependency metadata will be inspected from the downloaded WinGet manifest during staging."));
        }

        if (limitations.Any(l => l.IsBlocking))
        {
            return BuildPlanItem(candidate, targetArchitecture, targetOsVersionText,
                PackageResolutionStatus.Unsupported, OfflineReadinessStatus.NotDownloadable,
                limitations, installedStatus, installedRegId, installedVersion);
        }

        bool hasConcreteLimitations = limitations.Any(l =>
            l.Kind is PackageLimitationKind.WebBootstrapInstaller
                or PackageLimitationKind.ArchitectureAmbiguity
                or PackageLimitationKind.WindowsFeatureRequired
                or PackageLimitationKind.MissingDependencies) ||
            candidate.DeclaredDependencies.Count > 0;

        return BuildPlanItem(
            candidate,
            targetArchitecture,
            targetOsVersionText,
            hasConcreteLimitations ? PackageResolutionStatus.ReadyWithLimitations : PackageResolutionStatus.ReadyToDownload,
            hasConcreteLimitations ? OfflineReadinessStatus.ReadyWithKnownLimitations : OfflineReadinessStatus.CandidateNotProvenOfflineReady,
            limitations,
            installedStatus,
            installedRegId,
            installedVersion);
    }

    private static OfflinePackagePlanItem BuildPlanItem(
        CatalogPackageResolutionCandidate candidate,
        PackageArchitecture targetArchitecture,
        string targetOsVersionText,
        PackageResolutionStatus resolutionStatus,
        OfflineReadinessStatus readinessStatus,
        IReadOnlyList<PackageLimitation> limitations,
        PackageIdentityStatus installedStatus,
        ApplicationRegistrationIdentity? installedRegId,
        string? installedVersion) =>
        new(
            candidate.PackageId,
            candidate.PackageName,
            candidate.Publisher,
            candidate.Source,
            candidate.PinnedVersion,
            targetArchitecture,
            candidate.ResolvedArchitecture,
            targetOsVersionText,
            candidate.MinimumOsVersion,
            candidate.InstallerType,
            candidate.Scope,
            candidate.Locale,
            candidate.EstimatedSizeBytes,
            candidate.ExpectedSha256,
            candidate.DeclaredDependencies,
            resolutionStatus,
            readinessStatus,
            limitations,
            candidate.ResolvedAtUtc,
            installedStatus,
            installedRegId,
            installedVersion);

    private static OfflinePackagePlanItem CreateUnresolvedPlanItem(
        string packageId,
        PackageArchitecture targetArchitecture,
        string targetOsVersion,
        string reason,
        DateTimeOffset timestamp,
        PackageIdentityStatus installedStatus,
        ApplicationRegistrationIdentity? installedRegId,
        string? installedVersion) =>
        new(
            packageId,
            packageId,
             null,
            null,
            null,
            targetArchitecture,
            null,
            targetOsVersion,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            PackageResolutionStatus.Unresolved,
            OfflineReadinessStatus.NotDownloadable,
            [new(PackageLimitationKind.MissingInstallerMetadata, reason, IsBlocking: true)],
            timestamp,
            installedStatus,
            installedRegId,
            installedVersion);

    private static (
        PackageIdentityStatus Status,
        ApplicationRegistrationIdentity? RegistrationIdentity,
        string? InstalledVersion) LookupObservedInstalledIdentity(
            string packageId,
            PackageCatalogCheckResult? observedCatalogCorrelation)
    {
        if (observedCatalogCorrelation is null)
        {
            return (PackageIdentityStatus.Unavailable, null, null);
        }

        var rows = observedCatalogCorrelation.Packages
            .Where(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (rows.Length == 0)
        {
            return (PackageIdentityStatus.Unavailable, null, null);
        }

        if (rows.Length == 1 && rows[0].IdentityStatus == PackageIdentityStatus.Verified)
        {
            return (PackageIdentityStatus.Verified, rows[0].RegistrationIdentity, rows[0].InstalledVersion);
        }

        var ambiguous = rows.FirstOrDefault(r => r.IdentityStatus == PackageIdentityStatus.Ambiguous);
        if (ambiguous is not null || rows.Length > 1)
        {
            return (PackageIdentityStatus.Ambiguous, ambiguous?.RegistrationIdentity, ambiguous?.InstalledVersion);
        }

        if (rows.Any(r => r.IdentityStatus == PackageIdentityStatus.NotMatched))
        {
            return (PackageIdentityStatus.NotMatched, null, null);
        }

        return (PackageIdentityStatus.Unavailable, null, null);
    }

    private static List<PackageDependencyRecord> MergeDependencies(
        IReadOnlyList<PackageDependencyRecord> planned,
        IReadOnlyList<PackageDependencyRecord>? discovered)
    {
        var merged = new List<PackageDependencyRecord>(planned);
        if (discovered is null)
            return merged;

        foreach (var dep in discovered)
        {
            if (merged.All(m => !(m.Kind == dep.Kind && string.Equals(m.Id, dep.Id, StringComparison.OrdinalIgnoreCase))))
            {
                merged.Add(dep);
            }
        }

        return merged;
    }

    private static void AssociateDownloadedDependency(
        List<PackageDependencyRecord> dependencies,
        string? dependencyPackageId,
        string fileName,
        string targetRelativePath,
        string sha256,
        long fileSizeBytes)
    {
        int matchIndex = -1;
        if (!string.IsNullOrWhiteSpace(dependencyPackageId))
        {
            matchIndex = dependencies.FindIndex(d =>
                d.Kind == PackageDependencyKind.Package &&
                string.Equals(d.Id, dependencyPackageId, StringComparison.OrdinalIgnoreCase));
        }

        if (matchIndex < 0)
        {
            matchIndex = dependencies.FindIndex(d =>
                d.Kind == PackageDependencyKind.Package &&
                !d.IsIncludedInPackage);
        }

        if (matchIndex >= 0)
        {
            var existing = dependencies[matchIndex];
            dependencies[matchIndex] = existing with
            {
                IsIncludedInPackage = true,
                RelativeFilePath = targetRelativePath,
                Sha256 = sha256,
                FileSizeBytes = fileSizeBytes
            };
        }
        else
        {
            string id = !string.IsNullOrWhiteSpace(dependencyPackageId)
                ? dependencyPackageId
                : Path.GetFileNameWithoutExtension(fileName);
            dependencies.Add(new PackageDependencyRecord(
                PackageDependencyKind.Package,
                id,
                MinimumVersion: null,
                IsIncludedInPackage: true,
                RelativeFilePath: targetRelativePath,
                Sha256: sha256,
                FileSizeBytes: fileSizeBytes));
        }
    }

    private static void EvaluateDependencyLimitations(
        IReadOnlyList<PackageDependencyRecord> dependencies,
        List<PackageLimitation> limitations)
    {
        foreach (var dep in dependencies)
        {
            if (dep.Kind == PackageDependencyKind.WindowsFeature &&
                limitations.All(l => !(l.Kind == PackageLimitationKind.WindowsFeatureRequired && l.Message.Contains(dep.Id, StringComparison.OrdinalIgnoreCase))))
            {
                limitations.Add(new PackageLimitation(
                    PackageLimitationKind.WindowsFeatureRequired,
                    $"Requires Windows feature '{dep.Id}'. Windows features are not installed or bundled during package preparation."));
            }
            else if (!dep.IsIncludedInPackage &&
                     limitations.All(l => !(l.Kind == PackageLimitationKind.MissingDependencies && l.Message.Contains(dep.Id, StringComparison.OrdinalIgnoreCase))))
            {
                limitations.Add(new PackageLimitation(
                    PackageLimitationKind.MissingDependencies,
                    $"Dependency '{dep.Id}' ({dep.Kind}) was not bundled in the offline package; offline installation is not guaranteed."));
            }
        }
    }

    private static bool IsValidDestinationPath(string? destinationPath, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(destinationPath) || destinationPath.Contains('\0'))
        {
            error = "A valid destination path is required.";
            return false;
        }

        string trimmed = destinationPath.Trim();
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = "Destination path contains invalid path characters.";
            return false;
        }

        try
        {
            string full = Path.GetFullPath(trimmed);
            if (string.IsNullOrWhiteSpace(Path.GetPathRoot(full)))
            {
                error = "Destination path must include a valid root volume.";
                return false;
            }

            return true;
        }
        catch
        {
            error = "Destination path is malformed.";
            return false;
        }
    }

    private static bool TryValidateTargetOsVersion(string? rawVersion, out Version? parsed, out string? error)
    {
        parsed = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawVersion) || !Version.TryParse(rawVersion.Trim(), out var ver))
        {
            error = $"Target OS version '{rawVersion}' is not a valid version string.";
            return false;
        }

        if (ver < MinimumSupportedWindowsVersion)
        {
            error = $"Target OS version '{ver}' is older than minimum supported Windows 10 version {MinimumSupportedWindowsVersion}.";
            return false;
        }

        parsed = ver;
        return true;
    }

    private static string MapStagingErrorCode(Exception ex) =>
        ex switch
        {
            IOException ioEx when ioEx.HResult == ErrorReparsePointHResult => "ReparsePointRejected",
            IOException ioEx when ioEx.HResult == ErrorPathTraversalHResult => "PathTraversalRejected",
            IOException ioEx when ioEx.HResult == ErrorFileTooLargeHResult => "FileSizeLimitExceeded",
            FileNotFoundException => "MissingDownloadedFile",
            InvalidDataException => "EmptyDownloadedFile",
            _ => "StagingValidationFailed"
        };

    private static string MapFinalizationErrorCode(
        Exception ex,
        OfflinePackageOutputFormat format,
        bool isRemovable) =>
        ex switch
        {
            DriveNotFoundException => format == OfflinePackageOutputFormat.UsbDirectory || isRemovable ? "UsbDriveDisconnected" : "DestinationUnavailable",
            IOException ioEx when ioEx.HResult == ErrorFileExistsHResult => "OutputCollision",
            IOException ioEx when ioEx.HResult == ErrorDiskFullHResult => "DiskFull",
            IOException ioEx when ioEx.HResult == ErrorFileTooLargeHResult => "Fat32FileSizeLimitExceeded",
            PathTooLongException => "PathTooLong",
            DirectoryNotFoundException => format == OfflinePackageOutputFormat.UsbDirectory || isRemovable ? "UsbDriveDisconnected" : "DirectoryNotFound",
            UnauthorizedAccessException or SecurityException => "AccessDenied",
            _ => "FinalizationFailed"
        };

    private static OfflinePackageBuildResult FailBuild(
        OfflinePackageOutputFormat format,
        IReadOnlyList<OfflinePackageItemBuildStatus> statuses,
        string code,
        string message,
        string? field = null,
        int? errorCode = null) =>
        new(false, null, format, null, statuses, [new(code, message, field, errorCode)], DateTimeOffset.UtcNow);

    private static string SanitizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";

        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim()
            .Select(ch => invalid.Contains(ch) || char.IsControl(ch) || ch is '/' or '\\' ? '_' : ch)
            .ToArray();
        string cleaned = new string(chars).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or ".." ? "unknown" : cleaned;
    }

    public static string FormatArchitecture(PackageArchitecture arch) =>
        arch switch
        {
            PackageArchitecture.X64 => "x64",
            PackageArchitecture.X86 => "x86",
            PackageArchitecture.Arm64 => "arm64",
            _ => "neutral"
        };

    private static void WriteNullableString(Utf8JsonWriter writer, string propertyName, string? value)
    {
        if (value is not null)
            writer.WriteString(propertyName, value);
        else
            writer.WriteNull(propertyName);
    }
}
