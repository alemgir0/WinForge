using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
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
    private static readonly TimeSpan AsyncOperationTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultSettlementTimeout = TimeSpan.FromSeconds(5);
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

    [Fact]
    public async Task BuildPackage_LateProgressAfterSuccess_DoesNotOverwriteTerminalState_WhileActiveProgressApplies()
    {
        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-BINARY-R21-01");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([
            Candidate("7zip.7zip", "7-Zip", "26.05", sha),
            Candidate("Git.Git", "Git", "2.56.0.4", sha)
        ]);
        var fs = new FakeFileSystem();

        var download1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDownload1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var downloader = new FakeDownloader(async (req, token) =>
        {
            if (string.Equals(req.PackageId, "7zip.7zip", StringComparison.OrdinalIgnoreCase))
            {
                download1Entered.TrySetResult();
                await allowDownload1.Task.WaitAsync(token);
            }

            fs.WriteStagedFile(req.StagingDirectory, $"{req.PackageId}.msi", payload);
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile($"{req.PackageId}.msi", $"{req.PackageId}.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha);
        });

        var vm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, downloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        vm.ClearSelectionCommand.Execute(null);
        var vm7Zip = vm.Packages.Single(p => p.PackageId == "7zip.7zip");
        var vmGit = vm.Packages.Single(p => p.PackageId == "Git.Git");
        vm7Zip.IsSelected = true;
        vmGit.IsSelected = true;

        Task<OfflinePackageBuildResult?>? activeTask = null;
        await ExecuteWithOwnedCleanupAsync(
            async () =>
            {
                await vm.AnalyzeAsync();
                Assert.True(vm.CanBuildPackage);

                var ctx = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctx, () => vm.BuildPackageAsync());
                await WaitStageAsync(download1Entered.Task, "R2.1-01:Download1Entered", vm, ctx);

                // Positive control: active progress callback captured and applied while build is in-flight
                Assert.True(vm.IsBuilding);
                Assert.Equal(1, ctx.CapturedCount);
                Assert.Equal(1, ctx.QueuedCount);
                Assert.Equal(PackageDownloadStatus.Queued, vm7Zip.DownloadStatus);

                Assert.True(ctx.FlushOne());
                Assert.Equal(1, ctx.DeliveredCount);
                Assert.Equal(0, ctx.QueuedCount);
                Assert.Equal(PackageDownloadStatus.Downloading, vm7Zip.DownloadStatus);
                Assert.Equal("Downloading 7-Zip (26.05)…", vm.StatusMessage);
                Assert.Equal(0, vm.CompletedPackageCount);

                allowDownload1.TrySetResult();
                OfflinePackageBuildResult? result = await WaitStageAsync(activeTask, "R2.1-01:OperationCompleted", vm, ctx);
                activeTask = null;

                Assert.NotNull(result);
                Assert.True(result!.IsSuccess);
                Assert.NotNull(result.Manifest);
                Assert.False(vm.IsBuilding);
                Assert.Equal(2, vm.CompletedPackageCount);
                Assert.True(vm.HasCompletedOutput);
                string expectedOutputPath = result.OutputPath!;
                string expectedStatus = $"Offline package built at '{expectedOutputPath}' (2 package(s) verified).";
                string expectedTrustNotice = $"{result.Manifest!.TrustStatus}: {result.Manifest.TrustNotice}";
                Assert.Equal(expectedOutputPath, vm.CompletedOutputPath);
                Assert.Equal(expectedStatus, vm.StatusMessage);
                Assert.Equal(OfflineDeploymentPackageSchema.CompletionNotice, vm.CompletionNotice);
                Assert.Equal(expectedTrustNotice, vm.TrustStatusNotice);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);
                Assert.Equal(6, ctx.CapturedCount);
                Assert.Equal(5, ctx.QueuedCount);

                string stagingDir = Assert.Single(fs.CreatedStagingDirectories);
                Assert.Contains(stagingDir, fs.DeletedStagingDirectories);
                Assert.False(Directory.Exists(stagingDir));

                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.Equal(5, ctx.FlushAll());
                    Assert.Equal(6, ctx.DeliveredCount);
                    Assert.Equal(0, ctx.QueuedCount);
                    Assert.Empty(changes);
                }

                // Re-assert exact terminal success state after stale progress delivery
                Assert.False(vm.IsBuilding);
                Assert.Equal(2, vm.CompletedPackageCount);
                Assert.True(vm.HasCompletedOutput);
                Assert.Equal(expectedOutputPath, vm.CompletedOutputPath);
                Assert.Equal(expectedStatus, vm.StatusMessage);
                Assert.Equal(OfflineDeploymentPackageSchema.CompletionNotice, vm.CompletionNotice);
                Assert.Equal(expectedTrustNotice, vm.TrustStatusNotice);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);
            },
            () => SettleInFlightOperationAsync(vm, activeTask, fs, download1Entered, allowDownload1));
    }

    [Fact]
    public async Task BuildPackage_LateProgressAfterFailure_PreservesFailedStatusAndRetryCapability()
    {
        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-BINARY-R21-02");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([
            Candidate("7zip.7zip", "7-Zip", "26.05", sha),
            Candidate("Git.Git", "Git", "2.56.0.4", sha)
        ]);
        var fs = new FakeFileSystem();

        int gitAttempts = 0;
        var downloader = new FakeDownloader((req, _) =>
        {
            if (string.Equals(req.PackageId, "Git.Git", StringComparison.OrdinalIgnoreCase) &&
                Interlocked.Increment(ref gitAttempts) == 1)
            {
                return Task.FromResult(new PackageDownloadAdapterResult(
                    PackageDownloadStatus.Failed,
                    [],
                    ErrorCode: "TransientNetworkError",
                    ErrorMessage: "Connection reset by peer."));
            }

            fs.WriteStagedFile(req.StagingDirectory, $"{req.PackageId}.msi", payload);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile($"{req.PackageId}.msi", $"{req.PackageId}.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha));
        });

        var vm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, downloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        vm.ClearSelectionCommand.Execute(null);
        var vm7Zip = vm.Packages.Single(p => p.PackageId == "7zip.7zip");
        var vmGit = vm.Packages.Single(p => p.PackageId == "Git.Git");
        vm7Zip.IsSelected = true;
        vmGit.IsSelected = true;

        Task<OfflinePackageBuildResult?>? activeTask = null;
        await ExecuteWithOwnedCleanupAsync(
            async () =>
            {
                await vm.AnalyzeAsync();

                var ctx1 = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctx1, () => vm.BuildPackageAsync());
                OfflinePackageBuildResult? firstResult = await WaitStageAsync(activeTask, "R2.1-02:OperationAFailedBuild", vm, ctx1);
                activeTask = null;

                const string expectedFailureStatus = "Offline package build failed. Temporary staging was cleaned up.";
                Assert.NotNull(firstResult);
                Assert.False(firstResult!.IsSuccess);
                Assert.Equal(PackageDownloadStatus.Failed, vmGit.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(1, vm.CompletedPackageCount);
                Assert.Equal(expectedFailureStatus, vm.StatusMessage);
                Assert.True(vm.HasFailedPackages);
                Assert.True(vm.CanRetryFailed);
                Assert.True(vm.RetryFailedCommand.CanExecute(null));
                Assert.Equal(4, ctx1.CapturedCount);
                Assert.Equal(4, ctx1.QueuedCount);

                string firstStagingDir = Assert.Single(fs.CreatedStagingDirectories);
                Assert.Contains(firstStagingDir, fs.DeletedStagingDirectories);
                Assert.False(Directory.Exists(firstStagingDir));

                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.Equal(4, ctx1.FlushAll());
                    Assert.Equal(4, ctx1.DeliveredCount);
                    Assert.Equal(0, ctx1.QueuedCount);
                    Assert.Empty(changes);
                }

                Assert.Equal(PackageDownloadStatus.Failed, vmGit.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(1, vm.CompletedPackageCount);
                Assert.True(vm.HasFailedPackages);
                Assert.True(vm.CanRetryFailed);
                Assert.True(vm.RetryFailedCommand.CanExecute(null));
                Assert.Equal(expectedFailureStatus, vm.StatusMessage);

                var ctx2 = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctx2, () => vm.RetryFailedPackagesAsync());
                OfflinePackageBuildResult? retryResult = await WaitStageAsync(activeTask, "R2.1-02:RetryOperationBCompleted", vm, ctx2);
                activeTask = null;

                Assert.NotNull(retryResult);
                Assert.True(retryResult!.IsSuccess);
                Assert.True(vm.HasCompletedOutput);
                Assert.Equal(2, vm.CompletedPackageCount);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);
                Assert.False(vm.HasFailedPackages);
                Assert.False(vm.CanRetryFailed);
                Assert.Equal(6, ctx2.CapturedCount);
                Assert.Equal(6, ctx2.QueuedCount);

                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.Equal(6, ctx2.FlushAll());
                    Assert.Equal(6, ctx2.DeliveredCount);
                    Assert.Equal(0, ctx2.QueuedCount);
                    Assert.Empty(changes);
                }

                Assert.True(vm.HasCompletedOutput);
                Assert.Equal(2, vm.CompletedPackageCount);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);
                Assert.False(vm.CanRetryFailed);
            },
            () => SettleInFlightOperationAsync(vm, activeTask, fs));
    }

    [Fact]
    public async Task BuildPackage_LateProgressAfterCancellation_PreservesCanceledState()
    {
        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-BINARY-R21-03");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([Candidate("7zip.7zip", "7-Zip", "26.05", sha)]);
        var fs = new FakeFileSystem();

        var downloadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloader = new FakeDownloader(async (_, token) =>
        {
            downloadEntered.TrySetResult();
            var waitTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => waitTcs.TrySetCanceled(token));
            await waitTcs.Task;
            return new PackageDownloadAdapterResult(PackageDownloadStatus.Canceled, []);
        });

        var vm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, downloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        vm.ClearSelectionCommand.Execute(null);
        var vmItem = vm.Packages.Single(p => p.PackageId == "7zip.7zip");
        vmItem.IsSelected = true;

        Task<OfflinePackageBuildResult?>? activeTask = null;
        await ExecuteWithOwnedCleanupAsync(
            async () =>
            {
                await vm.AnalyzeAsync();

                var ctx = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctx, () => vm.BuildPackageAsync());
                await WaitStageAsync(downloadEntered.Task, "R2.1-03:CancelDownloadEntered", vm, ctx);

                Assert.True(vm.IsBuilding);
                Assert.True(vm.CancelCommand.CanExecute(null));
                Assert.Equal(1, ctx.CapturedCount);
                Assert.Equal(1, ctx.QueuedCount);
                Assert.Equal(PackageDownloadStatus.Queued, vmItem.DownloadStatus);

                vm.Cancel();
                OfflinePackageBuildResult? canceledResult = await WaitStageAsync(activeTask, "R2.1-03:CancelOperationSettled", vm, ctx);
                activeTask = null;

                const string expectedCancelStatus = "Offline package build canceled. Temporary staging was cleaned up.";
                Assert.Null(canceledResult);
                Assert.False(vm.IsBuilding);
                Assert.Equal(PackageDownloadStatus.Canceled, vmItem.DownloadStatus);
                Assert.Equal(expectedCancelStatus, vm.StatusMessage);
                Assert.False(vm.HasCompletedOutput);
                Assert.False(vm.HasError);
                Assert.False(vm.CanRetryFailed);

                string stagingDir = Assert.Single(fs.CreatedStagingDirectories);
                Assert.Contains(stagingDir, fs.DeletedStagingDirectories);
                Assert.False(Directory.Exists(stagingDir));

                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.Equal(1, ctx.FlushAll());
                    Assert.Equal(1, ctx.DeliveredCount);
                    Assert.Equal(0, ctx.QueuedCount);
                    Assert.Empty(changes);
                }

                Assert.False(vm.IsBuilding);
                Assert.Equal(PackageDownloadStatus.Canceled, vmItem.DownloadStatus);
                Assert.Equal(expectedCancelStatus, vm.StatusMessage);
                Assert.False(vm.HasCompletedOutput);
                Assert.False(vm.HasError);
                Assert.False(vm.CanRetryFailed);
            },
            () => SettleInFlightOperationAsync(vm, activeTask, fs, downloadEntered));
    }

    [Fact]
    public async Task BuildPackage_LateProgressAfterOutputCollision_PreservesCollisionAndStagingDistinction()
    {
        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-BINARY-R21-04");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([Candidate("7zip.7zip", "7-Zip", "26.05", sha)]);
        var fs = new FakeFileSystem((_, _, _, _, _) =>
            throw new IOException("Destination package folder already exists.", unchecked((int)0x80070050)));

        var downloader = new FakeDownloader((req, _) =>
        {
            fs.WriteStagedFile(req.StagingDirectory, $"{req.PackageId}.msi", payload);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile($"{req.PackageId}.msi", $"{req.PackageId}.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha));
        });

        var vm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, downloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        vm.ClearSelectionCommand.Execute(null);
        var vmItem = vm.Packages.Single(p => p.PackageId == "7zip.7zip");
        vmItem.IsSelected = true;

        Task<OfflinePackageBuildResult?>? activeTask = null;
        await ExecuteWithOwnedCleanupAsync(
            async () =>
            {
                await vm.AnalyzeAsync();

                var ctx = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctx, () => vm.BuildPackageAsync());
                OfflinePackageBuildResult? result = await WaitStageAsync(activeTask, "R2.1-04:OutputCollisionBuild", vm, ctx);
                activeTask = null;

                const string expectedCollisionStatus =
                    "Offline package build stopped: destination already exists (no files overwritten; temporary staging cleaned up).";

                void AssertCollisionState()
                {
                    Assert.False(vm.HasCompletedOutput);
                    Assert.Null(vm.CompletedOutputPath);
                    Assert.Equal(string.Empty, vm.VerificationPackagePath);
                    Assert.Null(vm.CompletionNotice);
                    Assert.Null(vm.TrustStatusNotice);
                    Assert.True(vm.HasError);
                    Assert.Contains("[OutputCollision]", vm.ErrorMessage);
                    Assert.Equal(expectedCollisionStatus, vm.StatusMessage);
                    Assert.Equal(PackageDownloadStatus.Downloaded, vmItem.DownloadStatus);
                    Assert.Equal(1, vm.CompletedPackageCount);
                    Assert.False(vm.HasFailedPackages);
                    Assert.False(vm.CanRetryFailed);
                }

                Assert.NotNull(result);
                Assert.False(result!.IsSuccess);
                Assert.Null(result.OutputPath);
                Assert.Null(result.Manifest);
                Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "OutputCollision", StringComparison.Ordinal));
                AssertCollisionState();

                string stagingDir = Assert.Single(fs.CreatedStagingDirectories);
                Assert.Contains(stagingDir, fs.DeletedStagingDirectories);
                Assert.False(Directory.Exists(stagingDir));
                Assert.Equal(3, ctx.CapturedCount);
                Assert.Equal(3, ctx.QueuedCount);

                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.Equal(3, ctx.FlushAll());
                    Assert.Equal(3, ctx.DeliveredCount);
                    Assert.Equal(0, ctx.QueuedCount);
                    Assert.Empty(changes);
                }

                AssertCollisionState();
            },
            () => SettleInFlightOperationAsync(vm, activeTask, fs));
    }

    [Fact]
    public async Task BuildPackage_CrossOperationIsolation_StaleCallbacksFromOperationACannotCorruptActiveOrCompletedOperationB()
    {
        byte[] payload = Encoding.UTF8.GetBytes("INSTALLER-BINARY-R21-05");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var resolver = new FakeResolver([
            Candidate("7zip.7zip", "7-Zip", "26.05", sha),
            Candidate("Git.Git", "Git", "2.56.0.4", sha)
        ]);
        var fs = new FakeFileSystem();

        int sevenZipAttempts = 0;
        int gitAttempts = 0;
        var downloadBEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDownloadB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var downloader = new FakeDownloader(async (req, token) =>
        {
            if (string.Equals(req.PackageId, "7zip.7zip", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref sevenZipAttempts) == 2)
                {
                    downloadBEntered.TrySetResult();
                    await allowDownloadB.Task.WaitAsync(token);
                }
            }
            else if (string.Equals(req.PackageId, "Git.Git", StringComparison.OrdinalIgnoreCase) &&
                     Interlocked.Increment(ref gitAttempts) == 1)
            {
                return new PackageDownloadAdapterResult(
                    PackageDownloadStatus.Failed,
                    [],
                    ErrorCode: "TransientNetworkError",
                    ErrorMessage: "Connection reset by peer.");
            }

            fs.WriteStagedFile(req.StagingDirectory, $"{req.PackageId}.msi", payload);
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile($"{req.PackageId}.msi", $"{req.PackageId}.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha);
        });

        var vm = new OfflinePackageBuilderViewModel(new OfflinePackageBuilderService(resolver, downloader, fs))
        {
            DestinationPath = @"E:\Out"
        };
        vm.ClearSelectionCommand.Execute(null);
        var vm7Zip = vm.Packages.Single(p => p.PackageId == "7zip.7zip");
        var vmGit = vm.Packages.Single(p => p.PackageId == "Git.Git");
        vm7Zip.IsSelected = true;
        vmGit.IsSelected = true;

        Task<OfflinePackageBuildResult?>? activeTask = null;
        await ExecuteWithOwnedCleanupAsync(
            async () =>
            {
                await vm.AnalyzeAsync();

                // Operation A fails on Git.Git, leaving 4 unflushed callbacks in ctxA
                var ctxA = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctxA, () => vm.BuildPackageAsync());
                OfflinePackageBuildResult? resultA = await WaitStageAsync(activeTask, "R2.1-05:OperationAFailedBuild", vm, ctxA);
                activeTask = null;

                Assert.NotNull(resultA);
                Assert.False(resultA!.IsSuccess);
                Assert.True(vm.CanRetryFailed);
                Assert.Equal(4, ctxA.CapturedCount);
                Assert.Equal(4, ctxA.QueuedCount);

                // Start Operation B (RetryFailedPackagesAsync) under ctxB and pause on 7-Zip download
                var ctxB = new DeferredProgressSynchronizationContext();
                activeTask = StartWithSyncContext(ctxB, () => vm.RetryFailedPackagesAsync());
                await WaitStageAsync(downloadBEntered.Task, "R2.1-05:OperationBDownloadEntered", vm, ctxB);

                Assert.True(vm.IsBuilding);
                Assert.Equal(PackageDownloadStatus.Queued, vm7Zip.DownloadStatus);
                Assert.Equal(0, vm.CompletedPackageCount);
                Assert.Equal(1, ctxB.CapturedCount);
                Assert.Equal(1, ctxB.QueuedCount);

                // While B is active (Queued), flush 2 stale callbacks from A -> zero property changes
                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.True(ctxA.FlushOne());
                    Assert.True(ctxA.FlushOne());
                    Assert.Empty(changes);
                }

                Assert.Equal(PackageDownloadStatus.Queued, vm7Zip.DownloadStatus);
                Assert.Equal(0, vm.CompletedPackageCount);

                // Deliver B's own active callback -> applies cleanly
                Assert.True(ctxB.FlushOne());
                Assert.Equal(PackageDownloadStatus.Downloading, vm7Zip.DownloadStatus);
                Assert.Equal("Downloading 7-Zip (26.05)…", vm.StatusMessage);
                Assert.Equal(0, vm.CompletedPackageCount);

                // While B is Downloading, flush A's 3rd conflicting callback (7-Zip Downloaded, CompletedCount=1) -> zero changes
                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.True(ctxA.FlushOne());
                    Assert.Empty(changes);
                }

                Assert.Equal(PackageDownloadStatus.Downloading, vm7Zip.DownloadStatus);
                Assert.Equal("Downloading 7-Zip (26.05)…", vm.StatusMessage);
                Assert.Equal(0, vm.CompletedPackageCount);

                // Complete B
                allowDownloadB.TrySetResult();
                OfflinePackageBuildResult? resultB = await WaitStageAsync(activeTask, "R2.1-05:OperationBCompleted", vm, ctxB);
                activeTask = null;

                Assert.NotNull(resultB);
                Assert.True(resultB!.IsSuccess);
                Assert.False(vm.IsBuilding);
                Assert.Equal(2, vm.CompletedPackageCount);
                Assert.True(vm.HasCompletedOutput);
                string expectedStatusB = vm.StatusMessage;
                string? expectedOutputB = vm.CompletedOutputPath;
                string? expectedTrustB = vm.TrustStatusNotice;
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);

                // Flush remaining 1 stale callback from A and 5 remaining callbacks from B -> zero changes
                using (var changes = ObservePropertyChanges(vm))
                {
                    Assert.Equal(1, ctxA.FlushAll());
                    Assert.Equal(5, ctxB.FlushAll());
                    Assert.Equal(4, ctxA.DeliveredCount);
                    Assert.Equal(0, ctxA.QueuedCount);
                    Assert.Equal(6, ctxB.DeliveredCount);
                    Assert.Equal(0, ctxB.QueuedCount);
                    Assert.Empty(changes);
                }

                Assert.False(vm.IsBuilding);
                Assert.Equal(2, vm.CompletedPackageCount);
                Assert.True(vm.HasCompletedOutput);
                Assert.Equal(expectedOutputB, vm.CompletedOutputPath);
                Assert.Equal(expectedStatusB, vm.StatusMessage);
                Assert.Equal(OfflineDeploymentPackageSchema.CompletionNotice, vm.CompletionNotice);
                Assert.Equal(expectedTrustB, vm.TrustStatusNotice);
                Assert.Equal(PackageDownloadStatus.Downloaded, vm7Zip.DownloadStatus);
                Assert.Equal(PackageDownloadStatus.Downloaded, vmGit.DownloadStatus);
            },
            () => SettleInFlightOperationAsync(vm, activeTask, fs, downloadBEntered, allowDownloadB));
    }

    [Fact]
    public async Task SettlementCleanup_WhenOperationSettlesWithinBudget_DisposesResourcesExactlyOnce()
    {
        var fs = new FakeFileSystem();
        string stagingDir = fs.CreateStagingDirectory("r23_settle_ok");
        Assert.True(Directory.Exists(fs.TempRoot));
        Assert.True(Directory.Exists(stagingDir));
        Assert.Equal(0, fs.DisposeCount);

        var opTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var budgetTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        OperationSettlementResult settlement = await SettleInFlightOperationAsync(
            cancelOperation: () => opTcs.TrySetResult(),
            inFlightTask: opTcs.Task,
            fs: fs,
            settlementBudgetTask: budgetTcs.Task);

        Assert.Equal(OperationSettlementStatus.Completed, settlement.Status);
        Assert.True(settlement.ResourcesDisposedImmediately);
        Assert.False(settlement.OwnershipTransferredToDeferredCleanup);
        Assert.Null(settlement.RetainedTempRoot);
        Assert.Null(settlement.DeferredCleanupTask);
        Assert.Null(settlement.ObservedTaskException);
        Assert.True(settlement.CleanupSucceeded);
        Assert.Empty(settlement.CancellationErrors);
        Assert.Empty(settlement.CleanupErrors);
        Assert.Equal(1, fs.DisposeCount);
        Assert.False(Directory.Exists(fs.TempRoot));

        fs.Dispose();
        Assert.Equal(1, fs.DisposeCount);
    }

    [Fact]
    public async Task SettlementCleanup_WhenOperationFaultsOrCancelsWithinBudget_ObservesOutcomeAndDisposesOnce()
    {
        // Sub-case A: Faulted within budget
        var faultFs = new FakeFileSystem();
        faultFs.CreateStagingDirectory("r23_fault");
        var faultOpTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var faultBudgetTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        OperationSettlementResult faultSettlement = await SettleInFlightOperationAsync(
            cancelOperation: () => faultOpTcs.TrySetException(new InvalidOperationException("Controlled operation fault")),
            inFlightTask: faultOpTcs.Task,
            fs: faultFs,
            settlementBudgetTask: faultBudgetTcs.Task);

        Assert.Equal(OperationSettlementStatus.Faulted, faultSettlement.Status);
        var faultAggregate = Assert.IsType<AggregateException>(faultSettlement.ObservedTaskException);
        Assert.Contains(faultAggregate.InnerExceptions, e => e is InvalidOperationException && e.Message.Contains("Controlled operation fault", StringComparison.Ordinal));
        Assert.True(faultSettlement.ResourcesDisposedImmediately);
        Assert.False(faultSettlement.OwnershipTransferredToDeferredCleanup);
        Assert.True(faultSettlement.CleanupSucceeded);
        Assert.Equal(1, faultFs.DisposeCount);
        Assert.False(Directory.Exists(faultFs.TempRoot));

        // Sub-case B: Canceled within budget
        var cancelFs = new FakeFileSystem();
        cancelFs.CreateStagingDirectory("r23_cancel");
        var cancelGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelBudgetTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task WaitForGateAsync(TaskCompletionSource gate) => await gate.Task;
        Task cancelInFlight = WaitForGateAsync(cancelGate);

        OperationSettlementResult cancelSettlement = await SettleInFlightOperationAsync(
            cancelOperation: static () => { },
            inFlightTask: cancelInFlight,
            fs: cancelFs,
            settlementBudgetTask: cancelBudgetTcs.Task,
            gates: [cancelGate]);

        Assert.Equal(OperationSettlementStatus.Canceled, cancelSettlement.Status);
        Assert.Null(cancelSettlement.ObservedTaskException);
        Assert.True(cancelSettlement.ResourcesDisposedImmediately);
        Assert.False(cancelSettlement.OwnershipTransferredToDeferredCleanup);
        Assert.True(cancelSettlement.CleanupSucceeded);
        Assert.Equal(1, cancelFs.DisposeCount);
        Assert.False(Directory.Exists(cancelFs.TempRoot));
    }

    [Fact]
    public async Task SettlementCleanup_WhenBudgetExpiresWhileTaskIncomplete_RetainsResourcesUntilLateCompletion_ThenDisposesOnce()
    {
        var fs = new FakeFileSystem();
        string stagingDir = fs.CreateStagingDirectory("r23_late_complete");
        var opTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var budgetTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        budgetTcs.SetResult();
        OperationSettlementResult settlement = await SettleInFlightOperationAsync(
            cancelOperation: static () => { },
            inFlightTask: opTcs.Task,
            fs: fs,
            settlementBudgetTask: budgetTcs.Task);

        Assert.Equal(OperationSettlementStatus.TimedOutStillRunning, settlement.Status);
        Assert.False(settlement.CleanupSucceeded);
        Assert.False(settlement.ResourcesDisposedImmediately);
        Assert.True(settlement.OwnershipTransferredToDeferredCleanup);
        Assert.Equal(fs.TempRoot, settlement.RetainedTempRoot);
        Assert.NotNull(settlement.DeferredCleanupTask);
        Assert.Equal(0, fs.DisposeCount);
        Assert.True(Directory.Exists(fs.TempRoot));
        Assert.True(Directory.Exists(stagingDir));

        opTcs.SetResult();
        DeferredCleanupOutcome outcome = await settlement.DeferredCleanupTask!.WaitAsync(AsyncOperationTimeout);

        Assert.True(settlement.DeferredCleanupTask.IsCompletedSuccessfully);
        Assert.Equal(OperationSettlementStatus.Completed, outcome.FinalStatus);
        Assert.Null(outcome.ObservedTaskException);
        Assert.True(outcome.DisposedResources);
        Assert.Null(outcome.CleanupError);
        Assert.Equal(1, fs.DisposeCount);
        Assert.False(Directory.Exists(fs.TempRoot));

        fs.Dispose();
        Assert.Equal(1, fs.DisposeCount);
    }

    [Fact]
    public async Task SettlementCleanup_WhenBudgetExpiresAndTaskFaultsLate_RetainsResources_ObservesLateFault_AndDisposesOnce()
    {
        var fs = new FakeFileSystem();
        string stagingDir = fs.CreateStagingDirectory("r23_late_fault");
        var opTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var budgetTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        budgetTcs.SetResult();
        OperationSettlementResult settlement = await SettleInFlightOperationAsync(
            cancelOperation: static () => { },
            inFlightTask: opTcs.Task,
            fs: fs,
            settlementBudgetTask: budgetTcs.Task);

        Assert.Equal(OperationSettlementStatus.TimedOutStillRunning, settlement.Status);
        Assert.False(settlement.CleanupSucceeded);
        Assert.False(settlement.ResourcesDisposedImmediately);
        Assert.True(settlement.OwnershipTransferredToDeferredCleanup);
        Assert.Equal(fs.TempRoot, settlement.RetainedTempRoot);
        Assert.NotNull(settlement.DeferredCleanupTask);
        Assert.Equal(0, fs.DisposeCount);
        Assert.True(Directory.Exists(fs.TempRoot));
        Assert.True(Directory.Exists(stagingDir));

        opTcs.SetException(new InvalidOperationException("Late background fault"));
        DeferredCleanupOutcome outcome = await settlement.DeferredCleanupTask!.WaitAsync(AsyncOperationTimeout);

        Assert.True(settlement.DeferredCleanupTask.IsCompletedSuccessfully);
        Assert.Equal(OperationSettlementStatus.Faulted, outcome.FinalStatus);
        var lateAggregate = Assert.IsType<AggregateException>(outcome.ObservedTaskException);
        Assert.Contains(lateAggregate.InnerExceptions, e => e is InvalidOperationException && e.Message.Contains("Late background fault", StringComparison.Ordinal));
        Assert.True(outcome.DisposedResources);
        Assert.Null(outcome.CleanupError);
        Assert.Equal(1, fs.DisposeCount);
        Assert.False(Directory.Exists(fs.TempRoot));

        fs.Dispose();
        Assert.Equal(1, fs.DisposeCount);
    }

    [Fact]
    public async Task SettlementCleanup_WhenCancellationThrows_StillCancelsGatesSettlesAndDisposesOnce()
    {
        var fs = new FakeFileSystem();
        fs.CreateStagingDirectory("r23_cancel_throw");
        var gate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var budgetTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        static async Task WaitForGateAsync(TaskCompletionSource gate) => await gate.Task;
        Task inFlightTask = WaitForGateAsync(gate2);

        OperationSettlementResult settlement = await SettleInFlightOperationAsync(
            cancelOperation: () => throw new InvalidOperationException("Simulated cancel throw"),
            inFlightTask: inFlightTask,
            fs: fs,
            settlementBudgetTask: budgetTcs.Task,
            gates: [gate1, gate2]);

        Exception cancelError = Assert.Single(settlement.CancellationErrors);
        Assert.Contains("Simulated cancel throw", cancelError.Message);
        Assert.True(gate1.Task.IsCanceled);
        Assert.True(gate2.Task.IsCanceled);
        Assert.Equal(OperationSettlementStatus.Canceled, settlement.Status);
        Assert.True(settlement.ResourcesDisposedImmediately);
        Assert.False(settlement.CleanupSucceeded);
        Assert.Equal(1, fs.DisposeCount);
        Assert.False(Directory.Exists(fs.TempRoot));
    }

    [Fact]
    public async Task SettlementCleanup_WhenPrimaryTestAndCleanupBothFail_PreservesPrimaryFailureAndRecordsSeparateDiagnostics()
    {
        // Sub-case A: Both primary test body and cleanup fail -> primary failure preserved, cleanup diagnostics attached
        var fsA = new FakeFileSystem(deleteDirectoryOverride: _ => throw new IOException("Simulated directory lock"));
        fsA.CreateStagingDirectory("r23_locked_a");
        OperationSettlementResult? capturedSettlement = null;
        try
        {
            var primaryEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ExecuteWithOwnedCleanupAsync(
                    testBody: () => Task.FromException(new InvalidOperationException("Primary test assertion failure")),
                    cleanupAsync: () => SettleInFlightOperationAsync(static () => { }, null, fsA),
                    onCleanupCompleted: s => capturedSettlement = s));

            Assert.Equal("Primary test assertion failure", primaryEx.Message);
            string cleanupDiag = Assert.IsType<string>(primaryEx.Data["CleanupDiagnostics"]);
            Assert.False(string.IsNullOrWhiteSpace(cleanupDiag));
            Assert.Contains("Simulated directory lock", cleanupDiag);
            Assert.NotNull(capturedSettlement);
            Assert.False(capturedSettlement!.CleanupSucceeded);
            Assert.False(capturedSettlement.ResourcesDisposedImmediately);
            Assert.Equal(fsA.TempRoot, capturedSettlement.RetainedTempRoot);
            Assert.Contains(capturedSettlement.CleanupErrors, e => e.Message.Contains("Simulated directory lock", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(fsA.TempRoot))
                Directory.Delete(fsA.TempRoot, recursive: true);
        }

        // Sub-case B: Primary test succeeds, cleanup fails -> cleanup failure surfaces (never silently succeeds)
        var fsB = new FakeFileSystem(deleteDirectoryOverride: _ => throw new IOException("Silent failure must surface"));
        fsB.CreateStagingDirectory("r23_locked_b");
        try
        {
            var cleanupEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ExecuteWithOwnedCleanupAsync(
                    testBody: () => Task.CompletedTask,
                    cleanupAsync: () => SettleInFlightOperationAsync(static () => { }, null, fsB)));

            Assert.Contains("Silent failure must surface", cleanupEx.Message);
        }
        finally
        {
            if (Directory.Exists(fsB.TempRoot))
                Directory.Delete(fsB.TempRoot, recursive: true);
        }

        // Sub-case C: Canonical containment prevents deleting anything outside test-owned unique temporary root
        var fsC = new FakeFileSystem();
        try
        {
            Assert.Throws<InvalidOperationException>(() => fsC.DeleteDirectoryIfExists(Path.GetTempPath()));
        }
        finally
        {
            fsC.Dispose();
        }

        Assert.Equal(1, fsC.DisposeCount);
    }

    private static async Task WaitStageAsync(
        Task task,
        string stage,
        OfflinePackageBuilderViewModel vm,
        DeferredProgressSynchronizationContext ctx)
    {
        try
        {
            await task.WaitAsync(AsyncOperationTimeout);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(
                $"Timed out after {AsyncOperationTimeout.TotalSeconds:0.#}s at stage '{stage}' (isBuilding={vm.IsBuilding}, captured={ctx.CapturedCount}, queued={ctx.QueuedCount}, delivered={ctx.DeliveredCount}, status='{vm.StatusMessage}').",
                ex);
        }
    }

    private static async Task<T> WaitStageAsync<T>(
        Task<T> task,
        string stage,
        OfflinePackageBuilderViewModel vm,
        DeferredProgressSynchronizationContext ctx)
    {
        try
        {
            return await task.WaitAsync(AsyncOperationTimeout);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(
                $"Timed out after {AsyncOperationTimeout.TotalSeconds:0.#}s at stage '{stage}' (isBuilding={vm.IsBuilding}, captured={ctx.CapturedCount}, queued={ctx.QueuedCount}, delivered={ctx.DeliveredCount}, status='{vm.StatusMessage}').",
                ex);
        }
    }

    private enum OperationSettlementStatus
    {
        NoInFlightOperation,
        Completed,
        Canceled,
        Faulted,
        TimedOutStillRunning
    }

    private sealed record DeferredCleanupOutcome(
        OperationSettlementStatus FinalStatus,
        Exception? ObservedTaskException,
        bool DisposedResources,
        Exception? CleanupError);

    private sealed record OperationSettlementResult(
        OperationSettlementStatus Status,
        bool ResourcesDisposedImmediately,
        bool OwnershipTransferredToDeferredCleanup,
        string? RetainedTempRoot,
        Task<DeferredCleanupOutcome>? DeferredCleanupTask,
        Exception? ObservedTaskException,
        IReadOnlyList<Exception> CancellationErrors,
        IReadOnlyList<Exception> CleanupErrors)
    {
        public bool CleanupSucceeded =>
            Status != OperationSettlementStatus.TimedOutStillRunning &&
            CancellationErrors.Count == 0 &&
            CleanupErrors.Count == 0;

        public string FormatDiagnostics()
        {
            string cancelSummary = CancellationErrors.Count == 0
                ? "none"
                : string.Join("; ", CancellationErrors.Select(e => $"{e.GetType().Name}: {e.Message}"));
            string cleanupSummary = CleanupErrors.Count == 0
                ? "none"
                : string.Join("; ", CleanupErrors.Select(e => $"{e.GetType().Name}: {e.Message}"));
            return $"Status={Status}, ResourcesDisposedImmediately={ResourcesDisposedImmediately}, " +
                   $"OwnershipTransferredToDeferredCleanup={OwnershipTransferredToDeferredCleanup}, " +
                   $"RetainedTempRoot='{RetainedTempRoot ?? "<none>"}', " +
                   $"CancellationErrors({CancellationErrors.Count})=[{cancelSummary}], " +
                   $"CleanupErrors({CleanupErrors.Count})=[{cleanupSummary}]";
        }
    }

    private static async Task ExecuteWithOwnedCleanupAsync(
        Func<Task> testBody,
        Func<Task<OperationSettlementResult>> cleanupAsync,
        Action<OperationSettlementResult>? onCleanupCompleted = null)
    {
        Exception? primaryFailure = null;
        try
        {
            await testBody();
        }
        catch (Exception ex)
        {
            primaryFailure = ex;
        }

        OperationSettlementResult settlement = await cleanupAsync();
        onCleanupCompleted?.Invoke(settlement);

        if (primaryFailure is not null)
        {
            if (!settlement.CleanupSucceeded && !primaryFailure.Data.IsReadOnly)
                primaryFailure.Data["CleanupDiagnostics"] = settlement.FormatDiagnostics();

            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }

        if (!settlement.CleanupSucceeded)
            throw new InvalidOperationException($"Owned test cleanup failed: {settlement.FormatDiagnostics()}");
    }

    private static Task<OperationSettlementResult> SettleInFlightOperationAsync(
        OfflinePackageBuilderViewModel vm,
        Task? inFlightTask,
        FakeFileSystem fs,
        params TaskCompletionSource[] gates) =>
        SettleInFlightOperationAsync(
            vm.Cancel,
            inFlightTask,
            fs,
            settlementBudgetTask: null,
            settlementTimeout: null,
            gates);

    private static async Task<OperationSettlementResult> SettleInFlightOperationAsync(
        Action cancelOperation,
        Task? inFlightTask,
        FakeFileSystem fs,
        Task? settlementBudgetTask = null,
        TimeSpan? settlementTimeout = null,
        params TaskCompletionSource[] gates)
    {
        if (inFlightTask is null)
        {
            bool disposed = fs.TryDisposeOwnedTempRoot(out _);
            return new OperationSettlementResult(
                OperationSettlementStatus.NoInFlightOperation,
                ResourcesDisposedImmediately: disposed,
                OwnershipTransferredToDeferredCleanup: false,
                RetainedTempRoot: disposed ? null : fs.TempRoot,
                DeferredCleanupTask: null,
                ObservedTaskException: null,
                CancellationErrors: [],
                CleanupErrors: fs.CleanupErrors);
        }

        var cancellationErrors = new List<Exception>();
        if (!inFlightTask.IsCompleted)
        {
            try
            {
                cancelOperation();
            }
            catch (Exception ex)
            {
                cancellationErrors.Add(ex);
            }

            foreach (TaskCompletionSource gate in gates)
            {
                try
                {
                    gate.TrySetCanceled();
                }
                catch (Exception ex)
                {
                    cancellationErrors.Add(ex);
                }
            }
        }

        if (!inFlightTask.IsCompleted)
        {
            using var budgetCts = new CancellationTokenSource();
            Task budgetTask = settlementBudgetTask ?? Task.Delay(settlementTimeout ?? DefaultSettlementTimeout, budgetCts.Token);
            await Task.WhenAny(inFlightTask, budgetTask);
            if (settlementBudgetTask is null)
            {
                budgetCts.Cancel();
                try
                {
                    await budgetTask;
                }
                catch (OperationCanceledException)
                {
                    // Expected when inFlightTask settles before the default budget expires.
                }
            }
        }

        if (inFlightTask.IsCompleted)
        {
            (OperationSettlementStatus status, Exception? observedException) = ObserveCompletedTaskOutcome(inFlightTask);
            bool disposed = fs.TryDisposeOwnedTempRoot(out _);
            return new OperationSettlementResult(
                status,
                ResourcesDisposedImmediately: disposed,
                OwnershipTransferredToDeferredCleanup: false,
                RetainedTempRoot: disposed ? null : fs.TempRoot,
                DeferredCleanupTask: null,
                ObservedTaskException: observedException,
                CancellationErrors: cancellationErrors,
                CleanupErrors: fs.CleanupErrors);
        }

        Task<DeferredCleanupOutcome> deferredCleanupTask = AttachDeferredCleanup(inFlightTask, fs);
        return new OperationSettlementResult(
            OperationSettlementStatus.TimedOutStillRunning,
            ResourcesDisposedImmediately: false,
            OwnershipTransferredToDeferredCleanup: true,
            RetainedTempRoot: fs.TempRoot,
            DeferredCleanupTask: deferredCleanupTask,
            ObservedTaskException: null,
            CancellationErrors: cancellationErrors,
            CleanupErrors: fs.CleanupErrors);
    }

    private static (OperationSettlementStatus Status, Exception? ObservedException) ObserveCompletedTaskOutcome(Task completedTask)
    {
        if (completedTask.IsFaulted)
        {
            // Accessing .Exception marks the fault as observed so TaskScheduler.UnobservedTaskException is never raised.
            Exception? observed = completedTask.Exception;
            return (OperationSettlementStatus.Faulted, observed);
        }

        if (completedTask.IsCanceled)
            return (OperationSettlementStatus.Canceled, null);

        return (OperationSettlementStatus.Completed, null);
    }

    // Limitation: If the test host exits before a timed-out background task completes, this deferred
    // continuation cannot execute and the unique %TEMP%\WinForgeVmTest_<guid> directory remains retained
    // rather than corrupting active work.
    private static Task<DeferredCleanupOutcome> AttachDeferredCleanup(Task inFlightTask, FakeFileSystem fs) =>
        inFlightTask.ContinueWith(
            static (completedTask, state) =>
            {
                var ownedFs = (FakeFileSystem)state!;
                OperationSettlementStatus finalStatus = OperationSettlementStatus.Completed;
                Exception? observedException = null;
                bool disposed = false;
                Exception? cleanupError = null;

                try
                {
                    (finalStatus, observedException) = ObserveCompletedTaskOutcome(completedTask);
                    disposed = ownedFs.TryDisposeOwnedTempRoot(out cleanupError);
                }
                catch (Exception ex)
                {
                    cleanupError ??= ex;
                }

                return new DeferredCleanupOutcome(finalStatus, observedException, disposed, cleanupError);
            },
            fs,
            CancellationToken.None,
            TaskContinuationOptions.RunContinuationsAsynchronously,
            TaskScheduler.Default);

    private static Task<OfflinePackageBuildResult?> StartWithSyncContext(
        SynchronizationContext context,
        Func<Task<OfflinePackageBuildResult?>> start)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            return start();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static PropertyChangeObserver ObservePropertyChanges(OfflinePackageBuilderViewModel vm) => new(vm);

    private sealed class PropertyChangeObserver : IEnumerable<string>, IDisposable
    {
        private readonly OfflinePackageBuilderViewModel _vm;
        private readonly object _gate = new();
        private readonly List<string> _changes = [];

        public PropertyChangeObserver(OfflinePackageBuilderViewModel vm)
        {
            _vm = vm;
            _vm.PropertyChanged += OnVmPropertyChanged;
            foreach (var pkg in _vm.Packages)
                pkg.PropertyChanged += OnPackagePropertyChanged;
        }

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            lock (_gate)
                _changes.Add($"VM.{e.PropertyName}");
        }

        private void OnPackagePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            string id = sender is SelectableOfflinePackageItem item ? item.PackageId : "Unknown";
            lock (_gate)
                _changes.Add($"Package[{id}].{e.PropertyName}");
        }

        public IEnumerator<string> GetEnumerator()
        {
            List<string> snapshot;
            lock (_gate)
                snapshot = [.. _changes];
            return snapshot.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Dispose()
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            foreach (var pkg in _vm.Packages)
                pkg.PropertyChanged -= OnPackagePropertyChanged;
        }
    }

    private sealed class DeferredProgressSynchronizationContext : SynchronizationContext
    {
        private readonly object _gate = new();
        private readonly Queue<(SendOrPostCallback Callback, OfflinePackageBuildProgress Progress)> _queue = new();
        private int _capturedCount;
        private int _deliveredCount;

        public int CapturedCount
        {
            get { lock (_gate) return _capturedCount; }
        }

        public int DeliveredCount
        {
            get { lock (_gate) return _deliveredCount; }
        }

        public int QueuedCount
        {
            get { lock (_gate) return _queue.Count; }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (state is OfflinePackageBuildProgress progress &&
                d.Target is IProgress<OfflinePackageBuildProgress>)
            {
                lock (_gate)
                {
                    _queue.Enqueue((d, progress));
                    _capturedCount++;
                }

                return;
            }

            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                d(state);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public bool FlushOne()
        {
            (SendOrPostCallback Callback, OfflinePackageBuildProgress Progress) item;
            lock (_gate)
            {
                if (_queue.Count == 0)
                    return false;

                item = _queue.Dequeue();
            }

            item.Callback(item.Progress);
            lock (_gate)
                _deliveredCount++;
            return true;
        }

        public int FlushAll()
        {
            int delivered = 0;
            while (FlushOne())
                delivered++;
            return delivered;
        }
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

    private sealed class FakeFileSystem(
        Func<string, string, string, OfflinePackageOutputFormat, CancellationToken, Task<string>>? finalizeHandler = null,
        Action<string>? deleteDirectoryOverride = null)
        : IOfflinePackageFileSystem, IDisposable
    {
        private readonly string _normalizedTempRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WinForgeVmTest_" + Guid.NewGuid().ToString("N"))));
        private readonly object _gate = new();
        private readonly List<string> _createdStagingDirectories = [];
        private readonly List<string> _deletedStagingDirectories = [];
        private readonly List<Exception> _cleanupErrors = [];
        private int _disposed;
        private int _disposeCount;

        public string TempRoot => _normalizedTempRoot;
        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public IReadOnlyList<string> CreatedStagingDirectories
        {
            get { lock (_gate) return _createdStagingDirectories.ToArray(); }
        }

        public IReadOnlyList<string> DeletedStagingDirectories
        {
            get { lock (_gate) return _deletedStagingDirectories.ToArray(); }
        }

        public IReadOnlyList<Exception> CleanupErrors
        {
            get { lock (_gate) return _cleanupErrors.ToArray(); }
        }

        public TargetVolumeInfo InspectDestinationVolume(string destinationPath) =>
            new(@"E:\", true, true, "NTFS", 64L * 1024 * 1024 * 1024);

        public string CreateStagingDirectory(string prefix)
        {
            string dir = Path.Combine(_normalizedTempRoot, prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            lock (_gate)
                _createdStagingDirectories.Add(dir);
            return dir;
        }

        public void DeleteDirectoryIfExists(string directoryPath)
        {
            string safePath = EnsureWithinOwnedTempRoot(directoryPath);
            lock (_gate)
                _deletedStagingDirectories.Add(directoryPath);

            if (Directory.Exists(safePath))
            {
                try
                {
                    Directory.Delete(safePath, recursive: true);
                }
                catch (Exception ex)
                {
                    RecordCleanupError(ex);
                }
            }

            try
            {
                if (Directory.Exists(_normalizedTempRoot) &&
                    !Directory.EnumerateFileSystemEntries(_normalizedTempRoot).Any())
                {
                    EnsureOwnedTempRootIsSafeToDelete();
                    Directory.Delete(_normalizedTempRoot, recursive: false);
                }
            }
            catch (Exception ex)
            {
                RecordCleanupError(ex);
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
            finalizeHandler is not null
                ? finalizeHandler(stagingPackageRootDirectory, destinationPath, packageFolderName, outputFormat, cancellationToken)
                : Task.FromResult(Path.Combine(destinationPath, packageFolderName));

        public bool TryDisposeOwnedTempRoot(out Exception? error)
        {
            error = null;
            if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
                return false;

            Interlocked.Increment(ref _disposeCount);
            try
            {
                EnsureOwnedTempRootIsSafeToDelete();
                if (Directory.Exists(_normalizedTempRoot))
                {
                    if (deleteDirectoryOverride is not null)
                        deleteDirectoryOverride(_normalizedTempRoot);
                    else
                        Directory.Delete(_normalizedTempRoot, recursive: true);
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                RecordCleanupError(ex);
                return false;
            }
        }

        public void Dispose() => TryDisposeOwnedTempRoot(out _);

        private string EnsureWithinOwnedTempRoot(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
                throw new InvalidOperationException("Staging directory path must not be empty.");

            string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
            string rootWithSeparator = _normalizedTempRoot + Path.DirectorySeparatorChar;
            if (!string.Equals(candidate, _normalizedTempRoot, StringComparison.OrdinalIgnoreCase) &&
                !candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Refusing to delete path '{candidate}' outside test-owned temporary root '{_normalizedTempRoot}'.");
            }

            return candidate;
        }

        private void EnsureOwnedTempRootIsSafeToDelete()
        {
            string canonicalTempBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            string expectedParent = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(_normalizedTempRoot) ?? string.Empty);
            string leafName = Path.GetFileName(_normalizedTempRoot);

            if (!string.Equals(expectedParent, canonicalTempBase, StringComparison.OrdinalIgnoreCase) ||
                !leafName.StartsWith("WinForgeVmTest_", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Refusing to delete unexpected temp root '{_normalizedTempRoot}' (expected child of '{canonicalTempBase}' prefixed with 'WinForgeVmTest_').");
            }
        }

        private void RecordCleanupError(Exception ex)
        {
            lock (_gate)
                _cleanupErrors.Add(ex);
        }
    }
}
