using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using WinForge.App.ViewModels;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.App.Tests.ViewModels;

public sealed class OfflineDeploymentDryRunViewModelTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public OfflineDeploymentDryRunViewModelTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_M040B_VM_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public async Task DryRunPreflight_PopulatesItems_WhileExecutionRemainsUnconditionallyDisabled()
    {
        using var rsa = RSA.Create(2048);
        var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(rsa, "WinForge Release Signer", notBeforeUtc: FixedNow.AddDays(-1), notAfterUtc: FixedNow.AddDays(30));
        var signer = new WindowsPackageSigner([keyEntry], () => FixedNow);
        var policy = new SingleTrustedPolicyProvider(new TrustedSignerEntry(
            keyEntry.Identity.KeyId,
            keyEntry.Identity.PublicKeySpkiBase64,
            keyEntry.Identity.DisplayName,
            keyEntry.Identity.NotBeforeUtc,
            keyEntry.Identity.NotAfterUtc));
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new FixedAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new WindowsVerifiedPackageFileSystem());

        string pkgDir = CreateSignedPackage("Signed7ZipMsi", "7zip.7zip", "7-Zip", "24.08", "msi", "7z.msi");
        var signResult = await verifier.SignPreparedPackageAsync(pkgDir, keyEntry.Identity.KeyId);
        Assert.True(signResult.IsSuccess);

        var planningService = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(verifier, new PassingPolicySecurityInspector()),
            new ApprovedInstallerRecipeRegistry(),
            () => FixedNow);

        var builderService = new OfflinePackageBuilderService(
            new StubCatalogResolver(),
            new StubDownloadClient(),
            new WindowsOfflinePackageFileSystem());

        var vm = new OfflinePackageBuilderViewModel(
            builderService,
            verificationService: verifier,
            deploymentPlanningService: planningService);

        Assert.False(vm.IsDeploymentExecutionEnabled);
        Assert.False(vm.CanApplyDeployment);
        Assert.False(vm.ExecuteOfflineDeploymentCommand.CanExecute(null));

        vm.VerificationPackagePath = pkgDir;
        Assert.True(vm.CanPlanDryRun);

        var plan = await vm.PlanOfflineDeploymentDryRunAsync();

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.False(plan.IsDeploymentAuthorized);
        Assert.True(vm.HasDryRunPlan);
        Assert.False(vm.HasDryRunError);
        var item = Assert.Single(vm.DryRunItems);
        Assert.Equal("7zip.7zip", item.PackageId);
        Assert.Equal(OfflineDeploymentPlanItemStatus.EligibleForDryRunOnly, item.Status);
        Assert.False(vm.IsDeploymentExecutionEnabled);
        Assert.False(vm.CanApplyDeployment);
        Assert.False(vm.ExecuteOfflineDeploymentCommand.CanExecute(null));

        // Changing the target package path must clear stale dry-run and verification results immediately.
        vm.VerificationPackagePath = Path.Combine(_tempRoot, "OtherPackage");
        Assert.Null(vm.DryRunPlan);
        Assert.False(vm.HasDryRunPlan);
        Assert.Empty(vm.DryRunItems);
        Assert.Null(vm.LastVerificationResult);
        Assert.False(vm.HasVerificationResult);
        Assert.Null(vm.DryRunErrorMessage);
    }

    [Fact]
    public async Task DryRunAndVerify_SynchronizeVerificationBannerAndClearStaleDryRunState()
    {
        using var rsa = RSA.Create(2048);
        var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(rsa, "WinForge Release Signer", notBeforeUtc: FixedNow.AddDays(-1), notAfterUtc: FixedNow.AddDays(30));
        var signer = new WindowsPackageSigner([keyEntry], () => FixedNow);
        var policy = new SingleTrustedPolicyProvider(new TrustedSignerEntry(
            keyEntry.Identity.KeyId,
            keyEntry.Identity.PublicKeySpkiBase64,
            keyEntry.Identity.DisplayName,
            keyEntry.Identity.NotBeforeUtc,
            keyEntry.Identity.NotAfterUtc));
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new FixedAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new WindowsVerifiedPackageFileSystem());

        string pkgDir = CreateSignedPackage("StateSync7Zip", "7zip.7zip", "7-Zip", "24.08", "msi", "7z.msi");
        Assert.True((await verifier.SignPreparedPackageAsync(pkgDir, keyEntry.Identity.KeyId)).IsSuccess);

        var planningService = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(verifier, new PassingPolicySecurityInspector()),
            new ApprovedInstallerRecipeRegistry(),
            () => FixedNow);
        var vm = new OfflinePackageBuilderViewModel(
            new OfflinePackageBuilderService(new StubCatalogResolver(), new StubDownloadClient(), new WindowsOfflinePackageFileSystem()),
            verificationService: verifier,
            deploymentPlanningService: planningService);

        vm.VerificationPackagePath = pkgDir;
        await vm.PlanOfflineDeploymentDryRunAsync();
        Assert.True(vm.HasDryRunPlan);
        Assert.Equal(1, vm.DryRunPlan!.RecipeMatchedCount);

        // Tamper installer binary after dry-run: re-verifying must clear stale DryRunPlan,
        // and re-running dry-run must update LastVerificationResult + VerificationErrorMessage + VerificationStatusMessage.
        File.WriteAllText(Path.Combine(pkgDir, "installers", "7zip.7zip", "7z.msi"), "corrupted-bytes");
        await vm.VerifyPackageAsync();
        Assert.Null(vm.DryRunPlan);
        Assert.False(vm.HasDryRunPlan);
        Assert.Empty(vm.DryRunItems);
        Assert.True(vm.HasVerificationError);

        await vm.PlanOfflineDeploymentDryRunAsync();
        Assert.NotNull(vm.LastVerificationResult);
        Assert.Equal(PackageVerificationStatus.Corrupted, vm.LastVerificationResult.OverallStatus);
        Assert.True(vm.HasVerificationError);
        Assert.Contains("Corrupted", vm.VerificationStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.HasDryRunError);
        var item = Assert.Single(vm.DryRunItems);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, item.Status);
        Assert.Null(item.MatchedRecipe);
    }

    [Fact]
    public async Task DryRunPreflight_HandlesExceptionsAndCancellationSafely()
    {
        var verifier = new OfflinePackageVerificationService(new SingleTrustedPolicyProvider(new TrustedSignerEntry("k", "AAAA", "S")));
        var throwingPreflight = new OfflineDeploymentSecurityPreflight(verifier, new ThrowingPolicySecurityInspector());
        var planningService = new OfflineDeploymentPlanningService(throwingPreflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);
        var vm = new OfflinePackageBuilderViewModel(
            new OfflinePackageBuilderService(new StubCatalogResolver(), new StubDownloadClient(), new WindowsOfflinePackageFileSystem()),
            verificationService: verifier,
            deploymentPlanningService: planningService);

        vm.VerificationPackagePath = _tempRoot;
        var failed = await vm.PlanOfflineDeploymentDryRunAsync();
        Assert.Null(failed);
        Assert.False(vm.IsPlanningDryRun);
        Assert.True(vm.HasDryRunError);
        Assert.Null(vm.DryRunPlan);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = await vm.PlanOfflineDeploymentDryRunAsync(cts.Token);
        Assert.Null(canceled);
        Assert.False(vm.IsPlanningDryRun);
        Assert.Contains("canceled", vm.DryRunStatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FixedAuthenticodeInspector(InstallerAuthenticodeStatus status) : IInstallerAuthenticodeInspector
    {
        public Task<InstallerAuthenticodeInspectResult> InspectFileHandleAsync(
            SafeFileHandle fileHandle, string fullFilePath, CancellationToken cancellationToken = default) =>
            InspectFileAsync(fullFilePath, cancellationToken);

        public Task<InstallerAuthenticodeInspectResult> InspectFileAsync(string fullFilePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InstallerAuthenticodeInspectResult(status, "WinForge Test Publisher"));
    }

    private sealed class ThrowingPolicySecurityInspector : ITrustedSignerPolicySecurityInspector
    {
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated policy ACL I/O error.");
    }

    private string CreateSignedPackage(
        string folderName,
        string packageId,
        string displayName,
        string pinnedVersion,
        string installerType,
        string fileName)
    {
        string pkgDir = Path.Combine(_tempRoot, folderName);
        string installersDir = Path.Combine(pkgDir, "installers", packageId);
        Directory.CreateDirectory(installersDir);

        byte[] payload = Encoding.UTF8.GetBytes("inert-msi-bytes");
        string relPath = $"installers/{packageId}/{fileName}";
        File.WriteAllBytes(Path.Combine(pkgDir, relPath.Replace('/', Path.DirectorySeparatorChar)), payload);
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var fileRecord = new OfflinePackageFileRecord(
            relPath, fileName, payload.Length, sha, sha,
            ChecksumVerificationStatus.UpstreamHashVerified, "WinGetManifestSha256");

        var entry = new OfflinePackageManifestEntry(
            PackageId: packageId,
            PackageName: displayName,
            Publisher: "Test Publisher",
            Source: new PackageSourceIdentity("winget", "winget", "Microsoft.PreIndexed.Package"),
            PinnedVersion: pinnedVersion,
            TargetArchitecture: "x64",
            ResolvedArchitecture: "x64",
            InstallerType: installerType,
            Scope: InstallationScope.Machine,
            Locale: "en-US",
            MinimumOsVersion: "10.0.0.0",
            Files: [fileRecord],
            Dependencies: [],
            ChecksumVerificationStatus: ChecksumVerificationStatus.UpstreamHashVerified,
            ReadinessStatus: OfflineReadinessStatus.CandidateNotProvenOfflineReady,
            Limitations: [],
            CatalogResolvedAtUtc: FixedNow,
            DownloadedAtUtc: FixedNow);

        var manifest = new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            FixedNow,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.19045.0", "x64"),
            BundledRuntime: null,
            Packages: [entry]);

        File.WriteAllBytes(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));
        return pkgDir;
    }

    private sealed class PassingPolicySecurityInspector : ITrustedSignerPolicySecurityInspector
    {
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicySecurityResult(true, []));
    }

    private sealed class SingleTrustedPolicyProvider(TrustedSignerEntry entry) : ITrustedSignerPolicyProvider
    {
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicyLoadResult(true, "Single", [entry], []));
    }

    private sealed class StubCatalogResolver : IOfflinePackageCatalogResolver
    {
        public Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
            IReadOnlyList<string> packageIds,
            PackageArchitecture targetArchitecture,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OfflinePackageCatalogResolutionResult(CatalogAvailability.Available, [], [], FixedNow));
    }

    private sealed class StubDownloadClient : IOfflinePackageDownloadClient
    {
        public Task<PackageDownloadAdapterResult> DownloadAsync(
            PackageDownloadRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
