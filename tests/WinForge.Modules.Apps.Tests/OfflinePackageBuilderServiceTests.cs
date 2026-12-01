using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class OfflinePackageBuilderServiceTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly PackageSourceIdentity OfficialSource = new(
        "Microsoft.Winget.Source_8wekyb3d8bbwe",
        "winget",
        "Microsoft.PreIndexed.Package");

    private static CatalogPackageResolutionCandidate CreateCandidate(
        string packageId = "7zip.7zip",
        string name = "7-Zip",
        string? publisher = "Igor Pavlov",
        string? version = "26.05",
        PackageArchitecture requestedArch = PackageArchitecture.X64,
        PackageArchitecture? resolvedArch = PackageArchitecture.X64,
        string? installerType = "wix",
        string? minimumOsVersion = "10.0.17763.0",
        long? estimatedSize = 1_572_864,
        string? expectedSha256 = null,
        bool isWebBootstrap = false,
        bool requiresAgreements = false,
        bool requiresAuth = false,
        IReadOnlyList<PackageDependencyRecord>? dependencies = null,
        string? unresolvedReason = null) =>
        new(
            packageId,
            name,
            publisher,
            OfficialSource,
            version,
            requestedArch,
            resolvedArch,
            installerType,
            NestedInstallerType: null,
            InstallationScope.Machine,
            "en-US",
            minimumOsVersion,
            estimatedSize,
            expectedSha256,
            isWebBootstrap,
            requiresAgreements,
            requiresAuth,
            dependencies ?? [],
            Timestamp,
            unresolvedReason);

    private static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public void CuratedPackages_DefineExactFiveApprovedCatalogCandidates()
    {
        // Test 1: curated package definition test
        Assert.Equal(5, CuratedOfflinePackages.Candidates.Count);
        Assert.Equal(
            ["7zip.7zip", "VideoLAN.VLC", "Notepad++.Notepad++", "Mozilla.Firefox", "Git.Git"],
            CuratedOfflinePackages.Candidates.Select(c => c.PackageId));
    }

    [Fact]
    public async Task AnalyzeAsync_ResolvesExactCatalogIds_PinsExactVersions_AndPreservesLocalIdentityStates()
    {
        // Tests 2, 3, 4, 5, 6: exact catalog ID resolution, Ambiguous/NotMatched preserved, version pinning, x64 selection
        var candidates = new[]
        {
            CreateCandidate("7zip.7zip", "7-Zip", "Igor Pavlov", "26.05", PackageArchitecture.X64, PackageArchitecture.X64, "wix"),
            CreateCandidate("VideoLAN.VLC", "VLC media player", "VideoLAN", "3.0.24", PackageArchitecture.X64, PackageArchitecture.X64, "wix"),
            CreateCandidate("Notepad++.Notepad++", "Notepad++", "Notepad++ Team", "8.9.8.1", PackageArchitecture.X64, PackageArchitecture.X64, "wix"),
            CreateCandidate("Mozilla.Firefox", "Mozilla Firefox", "Mozilla", "159.0", PackageArchitecture.X64, PackageArchitecture.X64, "nullsoft"),
            CreateCandidate("Git.Git", "Git", "The Git Development Community", "2.56.0.4", PackageArchitecture.X64, PackageArchitecture.X64, "inno")
        };

        var reg7Zip = new ApplicationRegistrationIdentity("Windows.UninstallRegistry", @"HKLM\SOFTWARE\7-ZIP [REGISTRY64]");
        var regVlc = new ApplicationRegistrationIdentity("Windows.UninstallRegistry", @"HKLM\SOFTWARE\VLC [REGISTRY64]");
        var regGit = new ApplicationRegistrationIdentity("Windows.UninstallRegistry", @"HKLM\SOFTWARE\GIT_IS1 [REGISTRY64]");

        var observedCorrelation = new PackageCatalogCheckResult(
            [
                new("7zip.7zip", "7-Zip", "Igor Pavlov", OfficialSource, reg7Zip, InstallationScope.Machine,
                    "25.01", "26.05", PackageIdentityStatus.Verified, PackageUpdateStatus.UpdateAvailable,
                    VersionComparisonConfidence.WinGet, PackagePinStatus.NotExposed, "Verified ProductCode", Timestamp),
                new("VideoLAN.VLC", "VLC media player", "VideoLAN", OfficialSource, regVlc, InstallationScope.Machine,
                    "3.0.21", "3.0.24", PackageIdentityStatus.Verified, PackageUpdateStatus.UpdateAvailable,
                    VersionComparisonConfidence.WinGet, PackagePinStatus.NotExposed, "Verified ProductCode", Timestamp),
                new("Git.Git", "Git", "Git", OfficialSource, regGit, InstallationScope.Machine,
                    "2.55.0.3", "2.56.0.4", PackageIdentityStatus.Ambiguous, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "Missing catalog ProductCode", Timestamp),
                new("Notepad++.Notepad++", "Notepad++", "Notepad++ Team", OfficialSource, null, null,
                    null, "8.9.8.1", PackageIdentityStatus.NotMatched, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "No local match", Timestamp),
                new("Mozilla.Firefox", "Mozilla Firefox", "Mozilla", OfficialSource, null, null,
                    null, "159.0", PackageIdentityStatus.NotMatched, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "No local match", Timestamp)
            ],
            CatalogAvailability.Available,
            [],
            Timestamp);

        var resolver = new FakeCatalogResolver(candidates);
        var downloadClient = new FakeDownloadClient();
        var fileSystem = new FakePackageFileSystem();
        var service = new OfflinePackageBuilderService(resolver, downloadClient, fileSystem);

        var request = new OfflinePackageBuildRequest(
            CuratedOfflinePackages.Candidates.Select(c => c.PackageId).ToArray(),
            PackageArchitecture.X64,
            "10.0.26100.0",
            OfflinePackageOutputFormat.Directory,
            @"D:\OfflineOut");

        var analysis = await service.AnalyzeAsync(request, observedCorrelation);

        Assert.True(analysis.CanProceedToDownload);
        Assert.Equal(5, analysis.Items.Count);
        Assert.Equal(0, downloadClient.Calls); // Never downloads during Analyze

        var item7Zip = Assert.Single(analysis.Items, i => i.PackageId == "7zip.7zip");
        Assert.Equal("26.05", item7Zip.PinnedVersion);
        Assert.Equal(PackageArchitecture.X64, item7Zip.ResolvedArchitecture);
        Assert.Equal(PackageIdentityStatus.Verified, item7Zip.InstalledIdentityStatus);
        Assert.Equal("25.01", item7Zip.InstalledVersion);

        var itemVlc = Assert.Single(analysis.Items, i => i.PackageId == "VideoLAN.VLC");
        Assert.Equal("3.0.24", itemVlc.PinnedVersion);
        Assert.Equal(PackageIdentityStatus.Verified, itemVlc.InstalledIdentityStatus);

        // Git remains Ambiguous even though selected for download
        var itemGit = Assert.Single(analysis.Items, i => i.PackageId == "Git.Git");
        Assert.Equal("2.56.0.4", itemGit.PinnedVersion);
        Assert.Equal(PackageResolutionStatus.ReadyToDownload, itemGit.ResolutionStatus);
        Assert.Equal(PackageIdentityStatus.Ambiguous, itemGit.InstalledIdentityStatus);

        // Notepad++ and Firefox remain NotMatched even though selected for download
        var itemNpp = Assert.Single(analysis.Items, i => i.PackageId == "Notepad++.Notepad++");
        Assert.Equal("8.9.8.1", itemNpp.PinnedVersion);
        Assert.Equal(PackageResolutionStatus.ReadyToDownload, itemNpp.ResolutionStatus);
        Assert.Equal(PackageIdentityStatus.NotMatched, itemNpp.InstalledIdentityStatus);
        Assert.Null(itemNpp.InstalledRegistrationIdentity);

        var itemFirefox = Assert.Single(analysis.Items, i => i.PackageId == "Mozilla.Firefox");
        Assert.Equal("159.0", itemFirefox.PinnedVersion);
        Assert.Equal(PackageResolutionStatus.ReadyToDownload, itemFirefox.ResolutionStatus);
        Assert.Equal(PackageIdentityStatus.NotMatched, itemFirefox.InstalledIdentityStatus);
        Assert.Null(itemFirefox.InstalledRegistrationIdentity);
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("LATEST")]
    [InlineData("")]
    [InlineData(null)]
    public async Task AnalyzeAsync_RejectsUnpinnedOrLatestVersionMarkers(string? unpinnedVersion)
    {
        // Test 5: version pinning test — never allow a moving "latest" marker
        var resolver = new FakeCatalogResolver([
            CreateCandidate("7zip.7zip", version: unpinnedVersion)
        ]);
        var service = new OfflinePackageBuilderService(resolver, new FakeDownloadClient(), new FakePackageFileSystem());

        var analysis = await service.AnalyzeAsync(new(
            ["7zip.7zip"],
            PackageArchitecture.X64,
            "10.0.26100.0",
            OfflinePackageOutputFormat.Directory,
            @"D:\OfflineOut"));

        Assert.False(analysis.CanProceedToDownload);
        var item = Assert.Single(analysis.Items);
        Assert.Equal(PackageResolutionStatus.Unresolved, item.ResolutionStatus);
        Assert.Equal(OfflineReadinessStatus.NotDownloadable, item.ReadinessStatus);
    }

    [Fact]
    public async Task AnalyzeAsync_HandlesUnsupportedArchitecture_UnsupportedOs_MissingMetadata_AndAgreementsOrAuth()
    {
        // Tests 7, 8, 9, 34: unsupported architecture, unsupported OS, missing installer metadata, no auto agreement/auth
        var candidates = new[]
        {
            CreateCandidate("Pkg.UnsupportedArch", resolvedArch: PackageArchitecture.Arm64, requestedArch: PackageArchitecture.X64),
            CreateCandidate("Pkg.UnsupportedOs", minimumOsVersion: "10.0.26100.0"),
            CreateCandidate("Pkg.MissingMetadata", installerType: null, resolvedArch: PackageArchitecture.X64),
            CreateCandidate("Pkg.NeedsAgreements", requiresAgreements: true),
            CreateCandidate("Pkg.NeedsAuth", requiresAuth: true),
            CreateCandidate("Pkg.StoreApp", installerType: "msstore")
        };

        var resolver = new FakeCatalogResolver(candidates);
        var service = new OfflinePackageBuilderService(resolver, new FakeDownloadClient(), new FakePackageFileSystem());

        var analysis = await service.AnalyzeAsync(new(
            candidates.Select(c => c.PackageId).ToArray(),
            PackageArchitecture.X64,
            "10.0.19045.0",
            OfflinePackageOutputFormat.Directory,
            @"D:\OfflineOut"));

        Assert.False(analysis.CanProceedToDownload);

        var archItem = Assert.Single(analysis.Items, i => i.PackageId == "Pkg.UnsupportedArch");
        Assert.Equal(PackageResolutionStatus.Unsupported, archItem.ResolutionStatus);
        Assert.Contains(archItem.Limitations, l => l.Kind == PackageLimitationKind.UnsupportedArchitecture && l.IsBlocking);

        var osItem = Assert.Single(analysis.Items, i => i.PackageId == "Pkg.UnsupportedOs");
        Assert.Equal(PackageResolutionStatus.Unsupported, osItem.ResolutionStatus);
        Assert.Contains(osItem.Limitations, l => l.Kind == PackageLimitationKind.UnsupportedWindowsVersion && l.IsBlocking);

        var metaItem = Assert.Single(analysis.Items, i => i.PackageId == "Pkg.MissingMetadata");
        Assert.Equal(PackageResolutionStatus.Unresolved, metaItem.ResolutionStatus);
        Assert.Contains(metaItem.Limitations, l => l.Kind == PackageLimitationKind.MissingInstallerMetadata && l.IsBlocking);

        var agreeItem = Assert.Single(analysis.Items, i => i.PackageId == "Pkg.NeedsAgreements");
        Assert.Equal(PackageResolutionStatus.Unsupported, agreeItem.ResolutionStatus);
        Assert.Contains(agreeItem.Limitations, l => l.Kind == PackageLimitationKind.PackageAgreementsRequired && l.IsBlocking);

        var authItem = Assert.Single(analysis.Items, i => i.PackageId == "Pkg.NeedsAuth");
        Assert.Equal(PackageResolutionStatus.Unsupported, authItem.ResolutionStatus);
        Assert.Contains(authItem.Limitations, l => l.Kind == PackageLimitationKind.AuthenticationRequired && l.IsBlocking);

        var storeItem = Assert.Single(analysis.Items, i => i.PackageId == "Pkg.StoreApp");
        Assert.Equal(PackageResolutionStatus.Unsupported, storeItem.ResolutionStatus);
        Assert.Contains(storeItem.Limitations, l => l.Kind == PackageLimitationKind.StoreLicensingRequired && l.IsBlocking);
    }

    [Theory]
    [InlineData(OfflinePackageOutputFormat.Directory)]
    [InlineData(OfflinePackageOutputFormat.UsbDirectory)]
    [InlineData(OfflinePackageOutputFormat.ZipArchive)]
    public async Task BuildAsync_DownloadsVerifiesSha256_WritesManifest_FinalizesAtomically_AndCleansUpStaging(
        OfflinePackageOutputFormat outputFormat)
    {
        // Tests 10, 15, 25, 26, 30, 31, 33, 35, 36: download success, SHA-256 calculation, atomic finalization,
        // staging cleanup, folder/USB/ZIP output generation, no execution
        byte[] installerBytes = Encoding.UTF8.GetBytes("FAKE-7ZIP-MSI-BINARY-PAYLOAD-26.05");
        string expectedSha256 = ComputeSha256Hex(installerBytes);

        var resolver = new FakeCatalogResolver([
            CreateCandidate("7zip.7zip", "7-Zip", "Igor Pavlov", "26.05", expectedSha256: expectedSha256)
        ]);
        var fileSystem = new FakePackageFileSystem();
        var downloadClient = new FakeDownloadClient((req, _) =>
        {
            fileSystem.StageMemoryFile(req.StagingDirectory, "7z2605-x64.msi", installerBytes);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile("7z2605-x64.msi", "7z2605-x64.msi", installerBytes.Length, expectedSha256)],
                UpstreamExpectedSha256: expectedSha256,
                ResolvedInstallerType: "wix",
                MinimumOsVersion: "10.0.17763.0"));
        });

        var service = new OfflinePackageBuilderService(resolver, downloadClient, fileSystem);
        string dest = outputFormat == OfflinePackageOutputFormat.ZipArchive
            ? @"E:\Offline\WinForge-Offline-Package.zip"
            : @"E:\Offline";

        var analysis = await service.AnalyzeAsync(new(
            ["7zip.7zip"],
            PackageArchitecture.X64,
            "10.0.26100.0",
            outputFormat,
            dest));

        Assert.True(analysis.CanProceedToDownload);
        var buildResult = await service.BuildAsync(analysis);

        Assert.True(buildResult.IsSuccess);
        Assert.NotNull(buildResult.OutputPath);
        Assert.NotNull(buildResult.Manifest);
        Assert.Empty(buildResult.Diagnostics);
        Assert.Single(fileSystem.DeletedStagingRoots); // Temporary staging cleaned up!
        Assert.Single(fileSystem.FinalizedOutputs);

        var manifest = buildResult.Manifest!;
        Assert.Equal(OfflineDeploymentPackageSchema.SchemaType, manifest.SchemaType);
        Assert.Equal(1, manifest.SchemaVersion);
        Assert.Equal(PackageTrustStatus.UnsignedManifestNotTrusted, manifest.TrustStatus);
        Assert.Null(manifest.BundledRuntime);

        var pkgEntry = Assert.Single(manifest.Packages);
        Assert.Equal("7zip.7zip", pkgEntry.PackageId);
        Assert.Equal("26.05", pkgEntry.PinnedVersion);
        Assert.Equal("x64", pkgEntry.TargetArchitecture);
        Assert.Equal(ChecksumVerificationStatus.UpstreamHashVerified, pkgEntry.ChecksumVerificationStatus);
        Assert.Equal(OfflineReadinessStatus.CandidateNotProvenOfflineReady, pkgEntry.ReadinessStatus);

        var fileEntry = Assert.Single(pkgEntry.Files);
        Assert.Equal("installers/7zip.7zip/26.05/x64/7z2605-x64.msi", fileEntry.RelativePath);
        Assert.Equal(expectedSha256, fileEntry.Sha256);
        Assert.Equal(expectedSha256, fileEntry.UpstreamExpectedSha256);
        Assert.Equal(ChecksumVerificationStatus.UpstreamHashVerified, fileEntry.ChecksumVerificationStatus);

        // Verify deterministic JSON serialization does not contain "latest"
        string json = OfflinePackageBuilderService.SerializeManifest(manifest);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("WinForge.OfflineDeploymentPackage", doc.RootElement.GetProperty("schemaType").GetString());
        Assert.Equal("UnsignedManifestNotTrusted", doc.RootElement.GetProperty("trustStatus").GetString());
        Assert.DoesNotContain("\"latest\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BuildAsync_RejectsUpstreamSha256Mismatch_AndCleansUpStagingWithoutFinalizing()
    {
        // Test 16 & 26: upstream SHA-256 mismatch rejection + partial download cleanup
        byte[] tamperedBytes = Encoding.UTF8.GetBytes("TAMPERED-INSTALLER-CONTENT");
        string expectedHash = new string('a', 64);

        var resolver = new FakeCatalogResolver([CreateCandidate("7zip.7zip", expectedSha256: expectedHash)]);
        var fileSystem = new FakePackageFileSystem();
        var downloadClient = new FakeDownloadClient((req, _) =>
        {
            fileSystem.StageMemoryFile(req.StagingDirectory, "7z2605-x64.msi", tamperedBytes);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile("7z2605-x64.msi", "7z2605-x64.msi", tamperedBytes.Length, expectedHash)],
                UpstreamExpectedSha256: expectedHash));
        });

        var service = new OfflinePackageBuilderService(resolver, downloadClient, fileSystem);
        var analysis = await service.AnalyzeAsync(new(
            ["7zip.7zip"],
            PackageArchitecture.X64,
            "10.0.26100.0",
            OfflinePackageOutputFormat.Directory,
            @"D:\OfflineOut"));

        var result = await service.BuildAsync(analysis);

        Assert.False(result.IsSuccess);
        Assert.Null(result.OutputPath);
        Assert.Null(result.Manifest);
        Assert.Contains(result.Diagnostics, d => d.Code == "UpstreamHashMismatch");
        var pkgStatus = Assert.Single(result.PackageStatuses);
        Assert.Equal(PackageDownloadStatus.Failed, pkgStatus.DownloadStatus);
        Assert.Equal(ChecksumVerificationStatus.VerificationFailed, pkgStatus.ChecksumStatus);
        Assert.Empty(fileSystem.FinalizedOutputs);
        Assert.Single(fileSystem.DeletedStagingRoots);
    }

    [Fact]
    public async Task BuildAsync_RecordsHashRecordedOnly_WhenUpstreamHashIsUnavailable()
    {
        // Test 17: unknown upstream hash recorded as HashRecordedOnly
        byte[] installerBytes = Encoding.UTF8.GetBytes("INSTALLER-WITHOUT-UPSTREAM-HASH");
        string computedSha256 = ComputeSha256Hex(installerBytes);

        var resolver = new FakeCatalogResolver([CreateCandidate("7zip.7zip", expectedSha256: null)]);
        var fileSystem = new FakePackageFileSystem();
        var downloadClient = new FakeDownloadClient((req, _) =>
        {
            fileSystem.StageMemoryFile(req.StagingDirectory, "7z2605-x64.msi", installerBytes);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile("7z2605-x64.msi", "7z2605-x64.msi", installerBytes.Length, UpstreamExpectedSha256: null)],
                UpstreamExpectedSha256: null));
        });

        var service = new OfflinePackageBuilderService(resolver, downloadClient, fileSystem);
        var analysis = await service.AnalyzeAsync(new(
            ["7zip.7zip"],
            PackageArchitecture.X64,
            "10.0.26100.0",
            OfflinePackageOutputFormat.Directory,
            @"D:\OfflineOut"));

        var result = await service.BuildAsync(analysis);

        Assert.True(result.IsSuccess);
        var pkgEntry = Assert.Single(result.Manifest!.Packages);
        Assert.Equal(ChecksumVerificationStatus.HashRecordedOnly, pkgEntry.ChecksumVerificationStatus);
        Assert.Equal(OfflineReadinessStatus.ReadyWithKnownLimitations, pkgEntry.ReadinessStatus);
        var fileEntry = Assert.Single(pkgEntry.Files);
        Assert.Equal(computedSha256, fileEntry.Sha256);
        Assert.Null(fileEntry.UpstreamExpectedSha256);
        Assert.Equal(ChecksumVerificationStatus.HashRecordedOnly, fileEntry.ChecksumVerificationStatus);
    }

    [Fact]
    public async Task BuildAsync_HandlesDownloadFailure_Timeout_Cancellation_AndMissingFileAfterExitZero()
    {
        // Tests 11, 12, 13, 14: download failure, cancellation, timeout, process exit 0 with missing file
        var resolver = new FakeCatalogResolver([CreateCandidate("7zip.7zip")]);
        var fileSystem = new FakePackageFileSystem();

        // 1. Download Failure
        var failClient = new FakeDownloadClient((_, _) => Task.FromResult(new PackageDownloadAdapterResult(
            PackageDownloadStatus.Failed, [], ErrorCode: "WinGetDownloadFailed", ErrorMessage: "Network unreachable", ExitCode: -1)));
        var failService = new OfflinePackageBuilderService(resolver, failClient, fileSystem);
        var analysis = await failService.AnalyzeAsync(new(["7zip.7zip"], PackageArchitecture.X64, "10.0.26100.0", OfflinePackageOutputFormat.Directory, @"D:\Out"));
        var failResult = await failService.BuildAsync(analysis);
        Assert.False(failResult.IsSuccess);
        Assert.Contains(failResult.Diagnostics, d => d.Code == "WinGetDownloadFailed");

        // 2. Download Timeout
        var timeoutClient = new FakeDownloadClient((_, _) => Task.FromResult(new PackageDownloadAdapterResult(
            PackageDownloadStatus.TimedOut, [], ErrorCode: "DownloadTimedOut", ErrorMessage: "Timed out after 10 minutes.")));
        var timeoutService = new OfflinePackageBuilderService(resolver, timeoutClient, fileSystem);
        var timeoutResult = await timeoutService.BuildAsync(analysis);
        Assert.False(timeoutResult.IsSuccess);
        Assert.Contains(timeoutResult.Diagnostics, d => d.Code == "DownloadTimedOut");
        Assert.Equal(PackageDownloadStatus.TimedOut, Assert.Single(timeoutResult.PackageStatuses).DownloadStatus);

        // 3. Process exit 0 with missing file in staging
        var missingFileClient = new FakeDownloadClient((_, _) => Task.FromResult(new PackageDownloadAdapterResult(
            PackageDownloadStatus.Downloaded,
            [new StagedInstallerFile("nonexistent.msi", "nonexistent.msi", 1024)])));
        var missingFileService = new OfflinePackageBuilderService(resolver, missingFileClient, fileSystem);
        var missingFileResult = await missingFileService.BuildAsync(analysis);
        Assert.False(missingFileResult.IsSuccess);
        Assert.Contains(missingFileResult.Diagnostics, d => d.Code == "MissingDownloadedFile");

        // 4. Cancellation cleans up staging
        using var cts = new CancellationTokenSource();
        var cancelClient = new FakeDownloadClient(async (_, token) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new PackageDownloadAdapterResult(PackageDownloadStatus.Canceled, []);
        });
        var cancelService = new OfflinePackageBuilderService(resolver, cancelClient, fileSystem);
        int cleanedBefore = fileSystem.DeletedStagingRoots.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelService.BuildAsync(analysis, cancellationToken: cts.Token));
        Assert.Equal(cleanedBefore + 1, fileSystem.DeletedStagingRoots.Count);
    }

    [Fact]
    public async Task BuildAsync_CapturesDependencies_ReportsUnbundledDependencies_AndFlagsWebBootstrapInstallers()
    {
        // Tests 18, 19, 20: dependency capture, missing dependency reported as limitation, web/bootstrap installer limitation
        byte[] mainBytes = Encoding.UTF8.GetBytes("MAIN-BURN-BOOTSTRAP-INSTALLER");
        byte[] depBytes = Encoding.UTF8.GetBytes("BUNDLED-DEPENDENCY-INSTALLER");
        string mainSha = ComputeSha256Hex(mainBytes);
        string depSha = ComputeSha256Hex(depBytes);

        var declaredDeps = new[]
        {
            new PackageDependencyRecord(PackageDependencyKind.Package, "Microsoft.VCRedist.2015+.x64", "14.40.0.0"),
            new PackageDependencyRecord(PackageDependencyKind.WindowsFeature, "NetFx3"),
            new PackageDependencyRecord(PackageDependencyKind.External, "EnterpriseCertRoot")
        };

        var resolver = new FakeCatalogResolver([
            CreateCandidate(
                "Git.Git",
                "Git",
                "Git",
                "2.56.0.4",
                installerType: "burn",
                expectedSha256: mainSha,
                isWebBootstrap: true,
                dependencies: declaredDeps)
        ]);
        var fileSystem = new FakePackageFileSystem();
        var downloadClient = new FakeDownloadClient((req, _) =>
        {
            fileSystem.StageMemoryFile(req.StagingDirectory, "Git-2.56.0.4-64-bit.exe", mainBytes);
            fileSystem.StageMemoryFile(req.StagingDirectory, "Dependencies/vc_redist.x64.exe", depBytes);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [
                    new StagedInstallerFile("Git-2.56.0.4-64-bit.exe", "Git-2.56.0.4-64-bit.exe", mainBytes.Length, mainSha),
                    new StagedInstallerFile("Dependencies/vc_redist.x64.exe", "vc_redist.x64.exe", depBytes.Length, depSha, IsDependency: true, DependencyPackageId: "Microsoft.VCRedist.2015+.x64")
                ],
                UpstreamExpectedSha256: mainSha,
                ResolvedInstallerType: "burn",
                IsWebBootstrapInstaller: true,
                DiscoveredDependencies: declaredDeps));
        });

        var service = new OfflinePackageBuilderService(resolver, downloadClient, fileSystem);
        var analysis = await service.AnalyzeAsync(new(
            ["Git.Git"],
            PackageArchitecture.X64,
            "10.0.26100.0",
            OfflinePackageOutputFormat.Directory,
            @"D:\OfflineOut"));

        var result = await service.BuildAsync(analysis);
        Assert.True(result.IsSuccess);

        var pkg = Assert.Single(result.Manifest!.Packages);
        Assert.Equal(OfflineReadinessStatus.ReadyWithKnownLimitations, pkg.ReadinessStatus);

        // Bundled dependency has relative path and SHA-256 recorded
        var bundledDep = Assert.Single(pkg.Dependencies, d => d.Id == "Microsoft.VCRedist.2015+.x64");
        Assert.True(bundledDep.IsIncludedInPackage);
        Assert.Equal("dependencies/Git.Git/vc_redist.x64.exe", bundledDep.RelativeFilePath);
        Assert.Equal(depSha, bundledDep.Sha256);

        // Unbundled WindowsFeature and External dependencies produce explicit limitations
        Assert.Contains(pkg.Limitations, l => l.Kind == PackageLimitationKind.WindowsFeatureRequired);
        Assert.Contains(pkg.Limitations, l => l.Kind == PackageLimitationKind.MissingDependencies);
        Assert.Contains(pkg.Limitations, l => l.Kind == PackageLimitationKind.WebBootstrapInstaller);
    }

    [Fact]
    public async Task BuildAsync_RejectsPathTraversal_ReparsePoints_Fat32Over4GiB_OutputCollision_UsbDisconnect_AndDiskFull()
    {
        // Tests 21, 22, 23, 24, 27, 28, 29, 32
        var resolver = new FakeCatalogResolver([CreateCandidate("7zip.7zip")]);

        // 1. Invalid destination path (Test 32)
        var serviceInvalidPath = new OfflinePackageBuilderService(resolver, new FakeDownloadClient(), new FakePackageFileSystem());
        var badAnalysis = await serviceInvalidPath.AnalyzeAsync(new(["7zip.7zip"], PackageArchitecture.X64, "10.0.26100.0", OfflinePackageOutputFormat.Directory, "   "));
        Assert.False(badAnalysis.CanProceedToDownload);
        Assert.Contains(badAnalysis.Diagnostics, d => d.Code == "InvalidDestinationPath");

        var validAnalysis = await serviceInvalidPath.AnalyzeAsync(new(["7zip.7zip"], PackageArchitecture.X64, "10.0.26100.0", OfflinePackageOutputFormat.UsbDirectory, @"F:\USB"));
        Assert.True(validAnalysis.CanProceedToDownload);

        // 2. Path traversal rejection (Test 22)
        var traversalFs = new FakePackageFileSystem
        {
            OnInspectStagedFile = (_, _) => throw new IOException("Path traversal detected.", unchecked((int)0x800700A1))
        };
        var traversalClient = new FakeDownloadClient((_, _) => Task.FromResult(new PackageDownloadAdapterResult(
            PackageDownloadStatus.Downloaded, [new StagedInstallerFile(@"..\..\evil.exe", "evil.exe", 100)])));
        var traversalResult = await new OfflinePackageBuilderService(resolver, traversalClient, traversalFs).BuildAsync(validAnalysis);
        Assert.False(traversalResult.IsSuccess);
        Assert.Contains(traversalResult.Diagnostics, d => d.Code == "PathTraversalRejected");

        // 3. Symlink / Reparse point rejection (Test 23)
        var reparseFs = new FakePackageFileSystem
        {
            OnInspectStagedFile = (_, _) => throw new IOException("Reparse point rejected.", unchecked((int)0x80071126))
        };
        var normalClient = new FakeDownloadClient((req, _) =>
        {
            reparseFs.StageMemoryFile(req.StagingDirectory, "7z.msi", [1, 2, 3]);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded, [new StagedInstallerFile("7z.msi", "7z.msi", 3)]));
        });
        var reparseResult = await new OfflinePackageBuilderService(resolver, normalClient, reparseFs).BuildAsync(validAnalysis);
        Assert.False(reparseResult.IsSuccess);
        Assert.Contains(reparseResult.Diagnostics, d => d.Code == "ReparsePointRejected");

        // 4. FAT32 4 GiB limit check (Test 29)
        var fat32Fs = new FakePackageFileSystem
        {
            VolumeInfo = new TargetVolumeInfo(@"F:\", IsReady: true, IsRemovable: true, "FAT32", 32L * 1024 * 1024 * 1024),
            OnInspectStagedFile = (root, rel) => new StagedFileInspection(
                Path.Combine(root, rel), rel, "huge.msi", 5_000_000_000L, new string('b', 64))
        };
        var fat32Result = await new OfflinePackageBuilderService(resolver, normalClient, fat32Fs).BuildAsync(validAnalysis);
        Assert.False(fat32Result.IsSuccess);
        Assert.Contains(fat32Result.Diagnostics, d => d.Code == "Fat32FileSizeLimitExceeded");

        // 5. USB disconnect simulation (Test 27)
        var usbDisconnectedFs = new FakePackageFileSystem
        {
            VolumeInfo = new TargetVolumeInfo(@"F:\", IsReady: false, IsRemovable: true, null, 0)
        };
        var usbResult = await new OfflinePackageBuilderService(resolver, normalClient, usbDisconnectedFs).BuildAsync(validAnalysis);
        Assert.False(usbResult.IsSuccess);
        Assert.Contains(usbResult.Diagnostics, d => d.Code == "UsbDriveDisconnected");

        // 6. Output collision rejection (Test 24)
        var collisionFs = new FakePackageFileSystem
        {
            OnFinalize = () => throw new IOException("Target already exists.", unchecked((int)0x80070050))
        };
        var collisionClient = new FakeDownloadClient((req, _) =>
        {
            collisionFs.StageMemoryFile(req.StagingDirectory, "7z.msi", [1, 2, 3, 4]);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded, [new StagedInstallerFile("7z.msi", "7z.msi", 4)]));
        });
        var collisionResult = await new OfflinePackageBuilderService(resolver, collisionClient, collisionFs).BuildAsync(validAnalysis);
        Assert.False(collisionResult.IsSuccess);
        Assert.Contains(collisionResult.Diagnostics, d => d.Code == "OutputCollision");

        // 7. Disk full simulation (Test 28)
        var diskFullFs = new FakePackageFileSystem
        {
            OnFinalize = () => throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))
        };
        var diskFullClient = new FakeDownloadClient((req, _) =>
        {
            diskFullFs.StageMemoryFile(req.StagingDirectory, "7z.msi", [1, 2, 3, 4]);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded, [new StagedInstallerFile("7z.msi", "7z.msi", 4)]));
        });
        var diskFullResult = await new OfflinePackageBuilderService(resolver, diskFullClient, diskFullFs).BuildAsync(validAnalysis);
        Assert.False(diskFullResult.IsSuccess);
        Assert.Contains(diskFullResult.Diagnostics, d => d.Code == "DiskFull");
    }

    [Fact]
    public async Task BuildAsync_RejectsUnmappedExecutableInStaging_AndSupportsOptionalWinForgeExeBundling()
    {
        var resolver = new FakeCatalogResolver([CreateCandidate("7zip.7zip")]);
        var fs = new FakePackageFileSystem();

        // 1. Reject unexpected file extension in staging (e.g., .bat or .ps1)
        var badExtClient = new FakeDownloadClient((req, _) =>
        {
            fs.StageMemoryFile(req.StagingDirectory, "autorun.bat", Encoding.UTF8.GetBytes("@echo off"));
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile("autorun.bat", "autorun.bat", 9)]));
        });
        var service = new OfflinePackageBuilderService(resolver, badExtClient, fs);
        var analysis = await service.AnalyzeAsync(new(["7zip.7zip"], PackageArchitecture.X64, "10.0.26100.0", OfflinePackageOutputFormat.Directory, @"D:\Out"));
        var badExtResult = await service.BuildAsync(analysis);
        Assert.False(badExtResult.IsSuccess);
        Assert.Contains(badExtResult.Diagnostics, d => d.Code == "UnmappedExecutableRejected");

        // 2. Bundle optional WinForge.exe and reject non-WinForge.exe names
        string fakeExeDir = fs.CreateStagingDirectory("exe_test");
        string validExePath = Path.Combine(fakeExeDir, "WinForge.exe");
        string invalidExePath = Path.Combine(fakeExeDir, "OtherTool.exe");
        byte[] exeBytes = Encoding.UTF8.GetBytes("FAKE-WINFORGE-PORTABLE-EXE");
        File.WriteAllBytes(validExePath, exeBytes);
        File.WriteAllBytes(invalidExePath, exeBytes);

        var okClient = new FakeDownloadClient((req, _) =>
        {
            fs.StageMemoryFile(req.StagingDirectory, "7z.msi", [1, 2, 3, 4]);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile("7z.msi", "7z.msi", 4)]));
        });
        var okService = new OfflinePackageBuilderService(resolver, okClient, fs);

        var invalidExeResult = await okService.BuildAsync(analysis, optionalWinForgeExecutablePath: invalidExePath);
        Assert.False(invalidExeResult.IsSuccess);
        Assert.Contains(invalidExeResult.Diagnostics, d => d.Code == "InvalidBundledExecutable");

        var bundledResult = await okService.BuildAsync(analysis, optionalWinForgeExecutablePath: validExePath);
        Assert.True(bundledResult.IsSuccess);
        Assert.NotNull(bundledResult.Manifest!.BundledRuntime);
        Assert.Equal("tools/WinForge.exe", bundledResult.Manifest.BundledRuntime!.RelativePath);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(exeBytes)), bundledResult.Manifest.BundledRuntime.Sha256);
        Assert.Equal("UnsignedCopiedExecutableNotVerified", bundledResult.Manifest.BundledRuntime.TrustStatus);
    }

    private sealed class FakeCatalogResolver(IReadOnlyList<CatalogPackageResolutionCandidate> candidates) : IOfflinePackageCatalogResolver
    {
        public Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
            IReadOnlyList<string> packageIds,
            PackageArchitecture targetArchitecture,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matched = candidates
                .Where(c => packageIds.Contains(c.PackageId, StringComparer.OrdinalIgnoreCase))
                .ToArray();
            return Task.FromResult(new OfflinePackageCatalogResolutionResult(
                CatalogAvailability.Available,
                matched,
                [],
                Timestamp));
        }
    }

    private sealed class FakeDownloadClient(
        Func<PackageDownloadRequest, CancellationToken, Task<PackageDownloadAdapterResult>>? handler = null) : IOfflinePackageDownloadClient
    {
        public int Calls { get; private set; }

        public Task<PackageDownloadAdapterResult> DownloadAsync(
            PackageDownloadRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            if (handler is not null)
                return handler(request, cancellationToken);

            return Task.FromResult(new PackageDownloadAdapterResult(PackageDownloadStatus.Failed, []));
        }
    }

    private sealed class FakePackageFileSystem : IOfflinePackageFileSystem
    {
        private readonly string _tempBase = Path.Combine(Path.GetTempPath(), "WinForgeTests_" + Guid.NewGuid().ToString("N"));
        public TargetVolumeInfo VolumeInfo { get; set; } = new(@"D:\", IsReady: true, IsRemovable: false, "NTFS", 100L * 1024 * 1024 * 1024);
        public Func<string, string, StagedFileInspection>? OnInspectStagedFile { get; set; }
        public Action? OnFinalize { get; set; }
        public List<string> DeletedStagingRoots { get; } = [];
        public List<string> FinalizedOutputs { get; } = [];

        public TargetVolumeInfo InspectDestinationVolume(string destinationPath) => VolumeInfo;

        public string CreateStagingDirectory(string prefix)
        {
            string path = Path.Combine(_tempBase, prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        public void DeleteDirectoryIfExists(string directoryPath)
        {
            DeletedStagingRoots.Add(directoryPath);
            if (Directory.Exists(directoryPath))
            {
                try { Directory.Delete(directoryPath, recursive: true); } catch { }
            }
        }

        public void StageMemoryFile(string stagingDir, string relativePath, byte[] bytes)
        {
            string full = Path.Combine(stagingDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
        }

        public Task<StagedFileInspection> InspectAndHashStagedFileAsync(
            string stagingRootDirectory,
            string relativeFilePath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (OnInspectStagedFile is not null)
                return Task.FromResult(OnInspectStagedFile(stagingRootDirectory, relativeFilePath));

            string full = Path.Combine(stagingRootDirectory, relativeFilePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
                throw new FileNotFoundException("Missing staged file", full);

            byte[] bytes = File.ReadAllBytes(full);
            string sha = ComputeSha256Hex(bytes);
            return Task.FromResult(new StagedFileInspection(full, relativeFilePath, Path.GetFileName(full), bytes.Length, sha));
        }

        public Task<StagedFileInspection> InspectExternalFileAsync(
            string filePath,
            CancellationToken cancellationToken = default)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            return Task.FromResult(new StagedFileInspection(filePath, Path.GetFileName(filePath), Path.GetFileName(filePath), bytes.Length, ComputeSha256Hex(bytes)));
        }

        public Task<string> FinalizePackageOutputAsync(
            string stagingPackageRootDirectory,
            string destinationPath,
            string packageFolderName,
            OfflinePackageOutputFormat outputFormat,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OnFinalize?.Invoke();
            string finalPath = outputFormat == OfflinePackageOutputFormat.ZipArchive
                ? destinationPath
                : Path.Combine(destinationPath, packageFolderName);
            FinalizedOutputs.Add(finalPath);
            return Task.FromResult(finalPath);
        }
    }
}
