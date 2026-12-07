using System.IO;
using System.Security.Cryptography;
using System.Text;
using WinForge.App.ViewModels;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.App.Tests.ViewModels;

public sealed class OfflinePackageVerificationViewModelTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    public OfflinePackageVerificationViewModelTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_M039_VM_{Guid.NewGuid():N}");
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
    public async Task RefreshSigningKeysAsync_DoesNotAutoSelectFirstKey_RequiresExplicitSelection()
    {
        using var rsa1 = RSA.Create(2048);
        using var rsa2 = RSA.Create(2048);
        var key1 = InMemoryRsaSigningKey.CreateFromRsa(rsa1, "Alpha Signing Cert");
        var key2 = InMemoryRsaSigningKey.CreateFromRsa(rsa2, "Beta Signing Cert");

        var signer = new WindowsPackageSigner([key1, key2], () => FixedNow);
        var policy = new EmptyPolicyProvider();
        var verificationService = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow);

        string pkgDir = CreateValidUnsignedPackage("ExplicitKeyPkg");
        var vm = CreateViewModel(verificationService);
        vm.VerificationPackagePath = pkgDir;

        var keys = await vm.RefreshSigningKeysAsync();

        Assert.Equal(2, keys.Count);
        Assert.Null(vm.SelectedSigningKey);
        Assert.False(vm.CanSignPackage);

        vm.SelectedSigningKey = keys[0];
        Assert.True(vm.CanSignPackage);
    }

    [Fact]
    public async Task VerifyAndSignWorkflow_UpdatesViewModelSummaryAndNeverAuthorizesInstall()
    {
        using var rsa = RSA.Create(2048);
        var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(rsa, "WinForge Ops Signer", notBeforeUtc: FixedNow.AddDays(-1), notAfterUtc: FixedNow.AddDays(30));
        var signer = new WindowsPackageSigner([keyEntry], () => FixedNow);
        var policy = new SingleTrustedPolicyProvider(new TrustedSignerEntry(
            keyEntry.Identity.KeyId,
            keyEntry.Identity.PublicKeySpkiBase64,
            keyEntry.Identity.DisplayName,
            keyEntry.Identity.NotBeforeUtc,
            keyEntry.Identity.NotAfterUtc));
        var verificationService = new OfflinePackageVerificationService(
            policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new WindowsVerifiedPackageFileSystem());

        string pkgDir = CreateValidUnsignedPackage("SignAndVerifyVmPkg");
        var vm = CreateViewModel(verificationService, selectVerifyPath: _ => pkgDir);

        vm.BrowseVerifyFolderCommand.Execute(null);
        Assert.Equal(pkgDir, vm.VerificationPackagePath);
        Assert.True(vm.CanVerifyPackage);

        // 1. Verify unsigned package -> IntegrityOnly
        var unsignedVerify = await vm.VerifyPackageAsync();
        Assert.NotNull(unsignedVerify);
        Assert.Equal("IntegrityOnly", vm.VerifiedOverallStatusText);
        Assert.Equal("Missing", vm.VerifiedSignatureStatusText);
        Assert.Equal("Verified", vm.VerifiedFileIntegrityStatusText);
        Assert.Equal("UpstreamHashVerified", vm.VerifiedUpstreamProvenanceText);
        Assert.Equal(1, vm.VerifiedInstallerCount);
        Assert.Equal(0, vm.VerifiedDependencyCount);
        Assert.False(vm.HasVerificationError);
        Assert.False(unsignedVerify.IsDeploymentAuthorized);

        // 2. Load keys, select key explicitly, and sign
        await vm.RefreshSigningKeysAsync();
        vm.SelectedSigningKey = vm.AvailableSigningKeys.Single();

        var signResult = await vm.SignPreparedPackageAsync();
        Assert.NotNull(signResult);
        Assert.True(signResult.IsSuccess);
        Assert.Equal("TrustedAndIntact", vm.VerifiedOverallStatusText);
        Assert.Equal("ValidTrusted", vm.VerifiedSignatureStatusText);
        Assert.Equal("Verified", vm.VerifiedFileIntegrityStatusText);
        Assert.Contains("WinForge Ops Signer", vm.VerifiedSignerIdentityText, StringComparison.Ordinal);
        Assert.False(vm.HasVerificationError);
        Assert.Equal(OfflinePackageSignatureSchema.VerificationOnlyNotice, vm.VerificationOnlyNotice);

        // Confirm no Install or Update commands exist on OfflinePackageBuilderViewModel
        var commandProps = typeof(OfflinePackageBuilderViewModel)
            .GetProperties()
            .Where(p => typeof(System.Windows.Input.ICommand).IsAssignableFrom(p.PropertyType))
            .Select(p => p.Name)
            .ToArray();
        Assert.DoesNotContain(commandProps, n => n.Contains("Install", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(commandProps, n => n.Contains("Update", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task VerifyPackageAsync_WhenTampered_PopulatesVerificationErrorAndDiagnostics()
    {
        var verificationService = new OfflinePackageVerificationService(new EmptyPolicyProvider(), utcNowProvider: () => FixedNow);
        string pkgDir = CreateValidUnsignedPackage("TamperedVmPkg");

        string installerPath = Path.Combine(pkgDir, "installers", "7zip.7zip", "26.05", "x64", "7z2605-x64.exe");
        await File.WriteAllBytesAsync(installerPath, "CORRUPTED_BYTES"u8.ToArray());

        var vm = CreateViewModel(verificationService);
        vm.VerificationPackagePath = pkgDir;

        var result = await vm.VerifyPackageAsync();

        Assert.NotNull(result);
        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.True(vm.HasVerificationError);
        Assert.Contains("FileSizeMismatch", vm.VerificationErrorMessage, StringComparison.Ordinal);
        Assert.Contains("FileSizeMismatch", vm.VerificationDiagnosticsText, StringComparison.Ordinal);
    }

    private OfflinePackageBuilderViewModel CreateViewModel(
        OfflinePackageVerificationService verificationService,
        Func<bool, string?>? selectVerifyPath = null)
    {
        var builderService = new OfflinePackageBuilderService(
            new StubCatalogResolver(),
            new StubDownloadClient(),
            new WindowsOfflinePackageFileSystem());

        return new OfflinePackageBuilderViewModel(
            builderService,
            verificationService: verificationService,
            selectVerificationPackagePath: selectVerifyPath);
    }

    private string CreateValidUnsignedPackage(string folderName)
    {
        string pkgDir = Path.Combine(_tempRoot, folderName);
        string installerRelPath = "installers/7zip.7zip/26.05/x64/7z2605-x64.exe";
        string installerFullPath = Path.Combine(pkgDir, installerRelPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(installerFullPath)!);

        byte[] payload = Encoding.UTF8.GetBytes($"MZ-PAYLOAD-{folderName}");
        File.WriteAllBytes(installerFullPath, payload);
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var fileRecord = new OfflinePackageFileRecord(
            installerRelPath,
            "7z2605-x64.exe",
            payload.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        var entry = new OfflinePackageManifestEntry(
            PackageId: "7zip.7zip",
            PackageName: "7-Zip",
            Publisher: "Igor Pavlov",
            Source: new PackageSourceIdentity("winget", "winget", "Microsoft.PreIndexed.Package"),
            PinnedVersion: "26.05",
            TargetArchitecture: "x64",
            ResolvedArchitecture: "x64",
            InstallerType: "exe",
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

    private sealed class EmptyPolicyProvider : ITrustedSignerPolicyProvider
    {
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicyLoadResult(true, "Empty", [], []));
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
