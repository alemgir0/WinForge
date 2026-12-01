using System.IO;
using System.Security.Cryptography;
using System.Text;
using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.App.Tests.ViewModels;

public sealed class OfflinePackageBuilderViewModelTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 11, 6, 13, 30, 0, TimeSpan.Zero);
    private static readonly PackageSourceIdentity OfficialSource = new(
        "Microsoft.Winget.Source_8wekyb3d8bbwe",
        "winget",
        "Microsoft.PreIndexed.Package");

    private static CatalogPackageResolutionCandidate Candidate(string id, string name, string version, string? expectedSha = null) =>
        new(
            id,
            name,
            "Vendor",
            OfficialSource,
            version,
            PackageArchitecture.X64,
            PackageArchitecture.X64,
            "wix",
            null,
            InstallationScope.Machine,
            "en-US",
            "10.0.17763.0",
            1024 * 1024,
            expectedSha,
            false,
            false,
            false,
            [],
            Timestamp);

    private static InstalledApplication LocalApp(string code, string name, string? version = "1.0", string? publisher = "Vendor",
        InstallationScope scope = InstallationScope.Machine)
    {
        string hive = scope == InstallationScope.Machine ? "HKLM" : "HKCU";
        string view = scope == InstallationScope.Machine ? "Registry64" : "Shared";
        string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + code;
        return new InstalledApplication(
            new ApplicationRegistrationIdentity("Windows.UninstallRegistry", $"{hive}\\{keyPath} [{view}]".ToUpperInvariant()),
            name,
            version,
            publisher,
            scope,
            new InstalledApplicationMetadata { RegistryLocation = new(hive, keyPath, view) },
            Timestamp);
    }

    [Fact]
    public async Task Selection_AnalyzeWithoutDownloading_BuildConfirmation_AndPreservationOfLocalIdentityAndInventory()
    {
        // Tests 3, 4, 37, 40: UI/ViewModel selection, Analyze never downloads, Build only after confirmation,
        // Ambiguous/NotMatched preserved, local inventory and catalog check unaffected
        var localApps = new[]
        {
            LocalApp("7-Zip", "7-Zip", "25.01", "Igor Pavlov"),
            LocalApp("Git_is1", "Git", "2.55.0.3", "Git")
        };
        var inventoryProvider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new(localApps, [], Timestamp)
        };

        var catalogSnapshot = new WinGetCatalogSnapshot(
            CatalogAvailability.Available,
            [
                new("7zip.7zip", "7-Zip", "Igor Pavlov", OfficialSource, InstallationScope.Machine,
                    "25.01", InstallationScope.Machine, ["7-Zip"], [new("7-Zip", "26.05")], "26.05", VersionComparison.Greater, true),
                new("Git.Git", "Git", "Git", OfficialSource, InstallationScope.Machine,
                    "2.55.0.3", InstallationScope.Machine, ["Git_is1"], [], "2.56.0.4", VersionComparison.Greater, true)
            ],
            [],
            Timestamp);
        var catalogProvider = new FakeCatalogProvider(catalogSnapshot);

        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-BINARY-PAYLOAD");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([
            Candidate("7zip.7zip", "7-Zip", "26.05", sha),
            Candidate("VideoLAN.VLC", "VLC media player", "3.0.24", sha),
            Candidate("Notepad++.Notepad++", "Notepad++", "8.9.8.1", sha),
            Candidate("Mozilla.Firefox", "Mozilla Firefox", "159.0", sha),
            Candidate("Git.Git", "Git", "2.56.0.4", sha)
        ]);
        var fs = new FakeFileSystem();
        var downloader = new FakeDownloader((req, _) =>
        {
            fs.WriteStagedFile(req.StagingDirectory, $"{req.PackageId}.msi", payload);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile($"{req.PackageId}.msi", $"{req.PackageId}.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha));
        });

        var builderService = new OfflinePackageBuilderService(resolver, downloader, fs);
        var appsVm = new AppsViewModel(
            new InstalledApplicationInventoryService(inventoryProvider),
            new PackageCatalogService(catalogProvider),
            offlinePackageBuilderService: builderService,
            selectPackageDestinationPath: _ => @"E:\USB_Offline");

        await appsVm.RefreshAsync();
        await appsVm.Catalog!.CheckAsync();

        // Switch to Offline Package Builder view
        appsVm.ShowPackageBuilderCommand.Execute(null);
        Assert.True(appsVm.IsViewingPackageBuilder);
        Assert.False(appsVm.IsViewingLocalInventory);
        Assert.Equal("OFFLINE PACKAGE BUILDER", appsVm.CurrentInventoryModeTitle);

        var pb = appsVm.PackageBuilder;
        Assert.Equal(5, pb.Packages.Count);
        Assert.Equal(PackageArchitecture.X64, pb.SelectedArchitecture);

        // Select only 7-Zip (Verified), Git (Ambiguous), and Notepad++ (NotMatched)
        pb.ClearSelectionCommand.Execute(null);
        Assert.All(pb.Packages, p => Assert.False(p.IsSelected));
        Assert.False(pb.CanAnalyze);

        pb.Packages.Single(p => p.PackageId == "7zip.7zip").IsSelected = true;
        pb.Packages.Single(p => p.PackageId == "Git.Git").IsSelected = true;
        pb.Packages.Single(p => p.PackageId == "Notepad++.Notepad++").IsSelected = true;

        pb.BrowseDestinationCommand.Execute(null);
        Assert.Equal(@"E:\USB_Offline", pb.DestinationPath);
        Assert.True(pb.CanAnalyze);
        Assert.False(pb.CanBuildPackage);

        // Step 1: Analyze (must NEVER invoke downloader)
        await pb.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(0, downloader.Calls);
        Assert.True(pb.CanBuildPackage);

        var vm7Zip = pb.Packages.Single(p => p.PackageId == "7zip.7zip");
        var vmGit = pb.Packages.Single(p => p.PackageId == "Git.Git");
        var vmNpp = pb.Packages.Single(p => p.PackageId == "Notepad++.Notepad++");

        Assert.Equal(PackageIdentityStatus.Verified, vm7Zip.ObservedInstalledIdentityStatus);
        Assert.Equal(PackageIdentityStatus.Ambiguous, vmGit.ObservedInstalledIdentityStatus);
        Assert.Equal(PackageIdentityStatus.NotMatched, vmNpp.ObservedInstalledIdentityStatus);
        Assert.Equal("26.05", vm7Zip.PinnedVersion);
        Assert.Equal("2.56.0.4", vmGit.PinnedVersion);
        Assert.Equal("8.9.8.1", vmNpp.PinnedVersion);
        Assert.Equal(PackageDownloadStatus.Queued, vm7Zip.DownloadStatus);

        // Step 2: Confirm Build / Download Package
        await pb.BuildPackageCommand.ExecuteAsync(null);
        Assert.Equal(3, downloader.Calls);
        Assert.True(pb.HasCompletedOutput);
        Assert.Equal(OfflineDeploymentPackageSchema.CompletionNotice, pb.CompletionNotice);
        Assert.Contains("UnsignedManifestNotTrusted", pb.TrustStatusNotice);

        // Verify local identity statuses were NEVER converted to Verified for Git or Notepad++
        Assert.Equal(PackageIdentityStatus.Ambiguous, vmGit.ObservedInstalledIdentityStatus);
        Assert.Equal(PackageIdentityStatus.NotMatched, vmNpp.ObservedInstalledIdentityStatus);
        Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);
        Assert.Equal(PackageDownloadStatus.Downloaded, vmNpp.DownloadStatus);
        Assert.Equal(ChecksumVerificationStatus.UpstreamHashVerified, vm7Zip.ChecksumStatus);

        // Verify local inventory and catalog check remain completely unaffected
        appsVm.ShowLocalInventoryCommand.Execute(null);
        Assert.True(appsVm.IsViewingLocalInventory);
        Assert.Equal(2, appsVm.TotalCount);
        Assert.Equal(PackageIdentityStatus.Ambiguous, appsVm.Catalog.Packages.Single(p => p.PackageId == "Git.Git").IdentityStatus);
        Assert.Equal(PackageIdentityStatus.NotMatched, appsVm.Catalog.Packages.Single(p => p.PackageId == "Notepad++.Notepad++").IdentityStatus);
    }

    [Fact]
    public async Task BuildPackage_SupportsCancellation_ErrorHandling_AndRetryFailedPackages()
    {
        // Tests 38 & 39: progress/cancellation, error handling, and retry failed packages
        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-PAYLOAD");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([Candidate("7zip.7zip", "7-Zip", "26.05", sha)]);
        var fs = new FakeFileSystem();

        // 1. Cancellation during build
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelDownloader = new FakeDownloader(async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new PackageDownloadAdapterResult(PackageDownloadStatus.Canceled, []);
        });
        var cancelVm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, cancelDownloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        cancelVm.ClearSelectionCommand.Execute(null);
        cancelVm.Packages[0].IsSelected = true;

        await cancelVm.AnalyzeAsync();
        var buildTask = cancelVm.BuildPackageAsync();
        await entered.Task;
        Assert.True(cancelVm.IsBuilding);
        Assert.True(cancelVm.CancelCommand.CanExecute(null));
        cancelVm.Cancel();
        var canceledResult = await buildTask;
        Assert.Null(canceledResult);
        Assert.False(cancelVm.IsBuilding);
        Assert.Equal(PackageDownloadStatus.Canceled, cancelVm.Packages[0].DownloadStatus);

        // 2. Failure on first attempt, then success on RetryFailedCommand
        int attempt = 0;
        var retryDownloader = new FakeDownloader((req, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                return Task.FromResult(new PackageDownloadAdapterResult(
                    PackageDownloadStatus.Failed,
                    [],
                    ErrorCode: "TransientNetworkError",
                    ErrorMessage: "Connection reset by peer."));
            }

            fs.WriteStagedFile(req.StagingDirectory, "7z2605-x64.msi", payload);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile("7z2605-x64.msi", "7z2605-x64.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha));
        });

        var retryVm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, retryDownloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        retryVm.ClearSelectionCommand.Execute(null);
        retryVm.Packages[0].IsSelected = true;

        await retryVm.AnalyzeAsync();
        var firstBuild = await retryVm.BuildPackageAsync();
        Assert.NotNull(firstBuild);
        Assert.False(firstBuild.IsSuccess);
        Assert.True(retryVm.HasError);
        Assert.Contains("TransientNetworkError", retryVm.ErrorMessage);
        Assert.True(retryVm.HasFailedPackages);
        Assert.True(retryVm.CanRetryFailed);

        var retryBuild = await retryVm.RetryFailedPackagesAsync();
        Assert.NotNull(retryBuild);
        Assert.True(retryBuild.IsSuccess);
        Assert.False(retryVm.HasError);
        Assert.False(retryVm.HasFailedPackages);
        Assert.Equal(OfflineDeploymentPackageSchema.CompletionNotice, retryVm.CompletionNotice);
    }

    private sealed class FakeCatalogProvider(WinGetCatalogSnapshot snapshot) : IWinGetCatalogProvider
    {
        public Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);
    }

    private sealed class FakeResolver(IReadOnlyList<CatalogPackageResolutionCandidate> candidates) : IOfflinePackageCatalogResolver
    {
        public Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
            IReadOnlyList<string> packageIds,
            PackageArchitecture targetArchitecture,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OfflinePackageCatalogResolutionResult(
                CatalogAvailability.Available,
                candidates.Where(c => packageIds.Contains(c.PackageId, StringComparer.OrdinalIgnoreCase)).ToArray(),
                [],
                Timestamp));
    }

    private sealed class FakeDownloader(
        Func<PackageDownloadRequest, CancellationToken, Task<PackageDownloadAdapterResult>> handler) : IOfflinePackageDownloadClient
    {
        public int Calls { get; private set; }
        public Task<PackageDownloadAdapterResult> DownloadAsync(PackageDownloadRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return handler(request, cancellationToken);
        }
    }

    private sealed class FakeFileSystem : IOfflinePackageFileSystem
    {
        private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "WinForgeVmTest_" + Guid.NewGuid().ToString("N"));

        public TargetVolumeInfo InspectDestinationVolume(string destinationPath) =>
            new(@"E:\", true, true, "NTFS", 64L * 1024 * 1024 * 1024);

        public string CreateStagingDirectory(string prefix)
        {
            string dir = Path.Combine(_tempRoot, prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public void DeleteDirectoryIfExists(string directoryPath)
        {
            if (Directory.Exists(_tempRoot))
            {
                try { Directory.Delete(_tempRoot, true); } catch { }
            }
        }

        public void WriteStagedFile(string stagingDir, string fileName, byte[] bytes)
        {
            Directory.CreateDirectory(stagingDir);
            File.WriteAllBytes(Path.Combine(stagingDir, fileName), bytes);
        }

        public Task<StagedFileInspection> InspectAndHashStagedFileAsync(
            string stagingRootDirectory,
            string relativeFilePath,
            CancellationToken cancellationToken = default)
        {
            string full = Path.Combine(stagingRootDirectory, relativeFilePath);
            byte[] bytes = File.ReadAllBytes(full);
            return Task.FromResult(new StagedFileInspection(
                full,
                relativeFilePath,
                Path.GetFileName(full),
                bytes.Length,
                Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }

        public Task<StagedFileInspection> InspectExternalFileAsync(string filePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> FinalizePackageOutputAsync(
            string stagingPackageRootDirectory,
            string destinationPath,
            string packageFolderName,
            OfflinePackageOutputFormat outputFormat,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Path.Combine(destinationPath, packageFolderName));
    }
}
