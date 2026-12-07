using Microsoft.Win32.SafeHandles;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class OfflineDeploymentPlanningServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public OfflineDeploymentPlanningServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_M040B_Tests_{Guid.NewGuid():N}");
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
    public async Task PlanDryRunAsync_TrustedPackageAndApprovedRecipe_RemainsFailClosedAndMatchesRecipe()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string pkgDir = CreateSignedDirectoryFixture("Trusted7Zip", "7zip.7zip", "7-Zip", "24.08", "msi", "7z2408-x64.msi", verifier, signer.KeyId);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.False(plan.IsDeploymentAuthorized);
        Assert.True(plan.SecurityPreflight.AreTrustPrerequisitesSatisfied);
        Assert.Equal(1, plan.RecipeMatchedCount);
        var item = Assert.Single(plan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.EligibleForDryRunOnly, item.Status);
        Assert.NotNull(item.MatchedRecipe);
        Assert.False(item.MatchedRecipe.IsExecutionEnabled);
        Assert.Equal(InstallerLaunchKind.MsiExec, item.MatchedRecipe.LaunchKind);
        Assert.Contains(OfflineDeploymentPlanningService.ExecutionDisabledBlocker, item.Blockers);
    }

    [Fact]
    public async Task ExecuteBlockedAsync_UnconditionallyRefusesExecutionEvenWhenDryRunEligible()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string pkgDir = CreateSignedDirectoryFixture("BlockedExec", "Git.Git", "Git for Windows", "2.47.0", "inno", "Git-2.47.0-64-bit.exe", verifier, signer.KeyId);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);
        var attempt = await planner.ExecuteBlockedAsync(plan);

        Assert.False(attempt.Executed);
        Assert.False(attempt.IsDeploymentAuthorized);
        Assert.Equal("DeploymentExecutionDisabled", attempt.BlockCode);
        Assert.Contains(attempt.Diagnostics, d => d.Code == "DeploymentExecutionDisabled");
    }

    [Fact]
    public async Task PlanDryRunAsync_UnapprovedPackageOrMismatchedInstallerType_IsRejectedAsRecipeNotApproved()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        // 7zip.7zip expects 'msi', supply 'exe' -> mismatch must fail closed.
        string pkgDir = CreateSignedDirectoryFixture("WrongType", "7zip.7zip", "7-Zip", "24.08", "exe", "7z.exe", verifier, signer.KeyId);
        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.Equal(0, plan.RecipeMatchedCount);
        var item = Assert.Single(plan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.RecipeNotApproved, item.Status);
        Assert.Null(item.MatchedRecipe);
    }

    [Fact]
    public async Task PlanDryRunAsync_PolicySecurityFailed_MarksItemPackageNotTrusted()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string pkgDir = CreateSignedDirectoryFixture("UnsafePolicy", "VideoLAN.VLC", "VLC", "3.0.21", "nullsoft", "vlc.exe", verifier, signer.KeyId);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: false));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.False(plan.IsDeploymentAuthorized);
        Assert.Empty(plan.Items);
        Assert.Contains(plan.Diagnostics, d => d.Code == "UnsafePolicyAcl");
    }

    [Fact]
    public async Task PlanDryRunAsync_BlankPathAndCancellation_AreHandledSafely()
    {
        var verifier = new OfflinePackageVerificationService(new TestTrustedSignerPolicyProvider([]));
        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var blankPlan = await planner.PlanDryRunAsync("   ");
        Assert.False(blankPlan.CanApply);
        Assert.False(blankPlan.IsDeploymentAuthorized);
        Assert.Contains(blankPlan.Diagnostics, d => d.Code == "InvalidPackagePath");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.PlanDryRunAsync(_tempRoot, cts.Token));
    }

    [Fact]
    public async Task PlanDryRunAsync_BlockingLimitation_MarksUnsupportedAndDoesNotAttachRecipe()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string pkgDir = CreateSignedDirectoryFixture(
            "BlockingLimit",
            "7zip.7zip",
            "7-Zip",
            "24.08",
            "msi",
            "7z2408-x64.msi",
            verifier,
            signer.KeyId,
            limitations: [new { kind = nameof(PackageLimitationKind.OfflineInstallNotProven), message = "Requires online feed.", isBlocking = true }]);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.Equal(0, plan.RecipeMatchedCount);
        var item = Assert.Single(plan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.UnsupportedInstallerType, item.Status);
        Assert.Null(item.MatchedRecipe);
    }

    [Theory]
    [InlineData(InstallerAuthenticodeStatus.InvalidSignature)]
    [InlineData(InstallerAuthenticodeStatus.UnsignedExecutable)]
    [InlineData(InstallerAuthenticodeStatus.UntrustedOrUnknownPublisher)]
    [InlineData(InstallerAuthenticodeStatus.CertificateExpired)]
    public async Task PlanDryRunAsync_FailedAuthenticode_MarksPackageNotTrustedAndClearsRecipe(InstallerAuthenticodeStatus badStatus)
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var authInspector = new TestAuthenticodeInspector(badStatus);
        var verifier = new OfflinePackageVerificationService(policy, signer, authenticodeInspector: authInspector, utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string pkgDir = CreateSignedDirectoryFixture($"BadAuth_{badStatus}", "7zip.7zip", "7-Zip", "24.08", "msi", "7z2408-x64.msi", verifier, signer.KeyId);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.Equal(0, plan.RecipeMatchedCount);
        var item = Assert.Single(plan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, item.Status);
        Assert.Null(item.MatchedRecipe);
    }

    [Fact]
    public async Task PlanDryRunAsync_MultiFileInstallerOrExtensionMismatch_MarksUnsupportedAndClearsRecipe()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        string multiFileDir = CreateSignedDirectoryFixture(
            "MultiFile",
            "7zip.7zip",
            "7-Zip",
            "24.08",
            "msi",
            "7z2408-x64.msi",
            verifier,
            signer.KeyId,
            extraFileName: "helper.msi");

        string badExtDir = CreateSignedDirectoryFixture(
            "ExtMismatch",
            "7zip.7zip",
            "7-Zip",
            "24.08",
            "msi",
            "unexpected-payload.exe",
            verifier,
            signer.KeyId);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var multiPlan = await planner.PlanDryRunAsync(multiFileDir);
        var multiItem = Assert.Single(multiPlan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.UnsupportedInstallerType, multiItem.Status);
        Assert.Null(multiItem.MatchedRecipe);
        Assert.Equal(0, multiPlan.RecipeMatchedCount);

        var extPlan = await planner.PlanDryRunAsync(badExtDir);
        var extItem = Assert.Single(extPlan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.UnsupportedInstallerType, extItem.Status);
        Assert.Null(extItem.MatchedRecipe);
        Assert.Equal(0, extPlan.RecipeMatchedCount);
    }

    [Fact]
    public async Task PlanDryRunAsync_NotEvaluatedAuthenticodeSignedZipAndUnsafeNonBlockingLimitations_FailClosed()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);

        // 1. Authenticode NotEvaluated (no inspector) must NOT become EligibleForDryRunOnly.
        var noAuthVerifier = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string noAuthDir = CreateSignedDirectoryFixture("NoAuth", "7zip.7zip", "7-Zip", "24.08", "msi", "7z2408-x64.msi", noAuthVerifier, signer.KeyId);
        var noAuthPlanner = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(noAuthVerifier, new TestPolicySecurityInspector(passed: true)),
            new ApprovedInstallerRecipeRegistry(),
            () => FixedNow);

        var noAuthPlan = await noAuthPlanner.PlanDryRunAsync(noAuthDir);
        var noAuthItem = Assert.Single(noAuthPlan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, noAuthItem.Status);
        Assert.Null(noAuthItem.MatchedRecipe);
        Assert.Equal(0, noAuthPlan.RecipeMatchedCount);

        // 2. Signed ZIP archive must be rejected for M040B staging dry-run.
        var validVerifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string signedDir = CreateSignedDirectoryFixture("ZipSource", "7zip.7zip", "7-Zip", "24.08", "msi", "7z2408-x64.msi", validVerifier, signer.KeyId);
        string zipPath = Path.Combine(_tempRoot, "Signed7Zip.zip");
        ZipFile.CreateFromDirectory(signedDir, zipPath);

        var validPlanner = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(validVerifier, new TestPolicySecurityInspector(passed: true)),
            new ApprovedInstallerRecipeRegistry(),
            () => FixedNow);
        var zipPlan = await validPlanner.PlanDryRunAsync(zipPath);
        Assert.Contains(zipPlan.Diagnostics, d => d.Code == "UnsupportedPackageFormatForDeployment");
        var zipItem = Assert.Single(zipPlan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, zipItem.Status);
        Assert.Null(zipItem.MatchedRecipe);
        Assert.Equal(0, zipPlan.RecipeMatchedCount);

        // 3. Offline-unsafe limitations (e.g. WebBootstrapInstaller even when isBlocking=false) block recipe matching.
        string webBootDir = CreateSignedDirectoryFixture(
            "WebBoot",
            "7zip.7zip",
            "7-Zip",
            "24.08",
            "msi",
            "7z2408-x64.msi",
            validVerifier,
            signer.KeyId,
            limitations: [new { kind = nameof(PackageLimitationKind.WebBootstrapInstaller), message = "Requires online download", isBlocking = false }]);
        var webBootPlan = await validPlanner.PlanDryRunAsync(webBootDir);
        var webBootItem = Assert.Single(webBootPlan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.UnsupportedInstallerType, webBootItem.Status);
        Assert.Null(webBootItem.MatchedRecipe);
        Assert.Equal(0, webBootPlan.RecipeMatchedCount);
    }

    [Fact]
    public async Task PlanDryRunAsync_BundledExecutableOrScriptDependencyWithoutValidSignature_FailsClosed()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        string pkgDir = Path.Combine(_tempRoot, "BundledScriptDep");
        string installerRel = "installers/7zip.7zip/7z2408-x64.msi";
        string depRel = "dependencies/helper.ps1";
        Directory.CreateDirectory(Path.Combine(pkgDir, "installers", "7zip.7zip"));
        Directory.CreateDirectory(Path.Combine(pkgDir, "dependencies"));

        byte[] installerBytes = Encoding.UTF8.GetBytes("inert-msi-bytes");
        byte[] depBytes = Encoding.UTF8.GetBytes("Write-Output 'inert'");
        await File.WriteAllBytesAsync(Path.Combine(pkgDir, installerRel.Replace('/', Path.DirectorySeparatorChar)), installerBytes);
        await File.WriteAllBytesAsync(Path.Combine(pkgDir, depRel.Replace('/', Path.DirectorySeparatorChar)), depBytes);

        string installerSha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));
        string depSha = Convert.ToHexStringLower(SHA256.HashData(depBytes));

        var manifest = new
        {
            schemaType = OfflineDeploymentPackageSchema.SchemaType,
            schemaVersion = 1,
            createdAtUtc = FixedNow.ToString("O"),
            producer = new { toolName = "WinForge", toolVersion = "2.0.0", operatingSystem = "Windows 11", architecture = "X64" },
            trustStatus = nameof(PackageTrustStatus.UnsignedManifestNotTrusted),
            trustNotice = OfflineDeploymentPackageSchema.TrustNotice,
            target = new { targetArchitecture = "X64", targetOsVersion = "10.0.19045.0" },
            packages = new[]
            {
                new
                {
                    packageId = "7zip.7zip",
                    packageName = "7-Zip",
                    pinnedVersion = "24.08",
                    installerType = "msi",
                    checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified),
                    readinessStatus = nameof(OfflineReadinessStatus.CandidateNotProvenOfflineReady),
                    files = new[]
                    {
                        new
                        {
                            relativePath = installerRel,
                            fileName = "7z2408-x64.msi",
                            fileSizeBytes = (long)installerBytes.Length,
                            sha256 = installerSha,
                            upstreamExpectedSha256 = installerSha,
                            checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified)
                        }
                    },
                    dependencies = new[]
                    {
                        new
                        {
                            id = "helper-script",
                            isIncludedInPackage = true,
                            relativeFilePath = depRel,
                            fileSizeBytes = (long)depBytes.Length,
                            sha256 = depSha
                        }
                    }
                }
            }
        };

        await File.WriteAllTextAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        var signResult = await verifier.SignPreparedPackageAsync(pkgDir, signer.KeyId);
        Assert.True(signResult.IsSuccess);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.False(plan.IsDeploymentAuthorized);
        Assert.Equal(0, plan.RecipeMatchedCount);
        var item = Assert.Single(plan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, item.Status);
        Assert.Contains(item.Blockers, b => b.Contains("bundled dependency/runtime", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PlanDryRunAsync_UnbundledDependencyWithoutExplicitLimitation_BlocksDryRunEligibility()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new TestTrustedSignerPolicyProvider([signer.ToEntry()]);
        var verifier = new OfflinePackageVerificationService(
            policy,
            signer,
            authenticodeInspector: new TestAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        string pkgDir = Path.Combine(_tempRoot, "UnbundledDepNoLimitation");
        string installerRel = "installers/7zip.7zip/7z2408-x64.msi";
        Directory.CreateDirectory(Path.Combine(pkgDir, "installers", "7zip.7zip"));
        byte[] installerBytes = Encoding.UTF8.GetBytes("inert-msi-bytes");
        await File.WriteAllBytesAsync(Path.Combine(pkgDir, installerRel.Replace('/', Path.DirectorySeparatorChar)), installerBytes);
        string installerSha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));

        var manifest = new
        {
            schemaType = OfflineDeploymentPackageSchema.SchemaType,
            schemaVersion = 1,
            createdAtUtc = FixedNow.ToString("O"),
            producer = new { toolName = "WinForge", toolVersion = "2.0.0", operatingSystem = "Windows 11", architecture = "X64" },
            trustStatus = nameof(PackageTrustStatus.UnsignedManifestNotTrusted),
            trustNotice = OfflineDeploymentPackageSchema.TrustNotice,
            target = new { targetArchitecture = "X64", targetOsVersion = "10.0.19045.0" },
            packages = new[]
            {
                new
                {
                    packageId = "7zip.7zip",
                    packageName = "7-Zip",
                    pinnedVersion = "24.08",
                    installerType = "msi",
                    checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified),
                    readinessStatus = nameof(OfflineReadinessStatus.CandidateNotProvenOfflineReady),
                    files = new[]
                    {
                        new
                        {
                            relativePath = installerRel,
                            fileName = "7z2408-x64.msi",
                            fileSizeBytes = (long)installerBytes.Length,
                            sha256 = installerSha,
                            upstreamExpectedSha256 = installerSha,
                            checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified)
                        }
                    },
                    dependencies = new[]
                    {
                        new
                        {
                            id = "external-prereq",
                            isIncludedInPackage = false
                        }
                    }
                }
            }
        };

        await File.WriteAllTextAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        var signResult = await verifier.SignPreparedPackageAsync(pkgDir, signer.KeyId);
        Assert.True(signResult.IsSuccess);

        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true));
        var planner = new OfflineDeploymentPlanningService(preflight, new ApprovedInstallerRecipeRegistry(), () => FixedNow);

        var plan = await planner.PlanDryRunAsync(pkgDir);

        Assert.False(plan.CanApply);
        Assert.False(plan.IsDeploymentAuthorized);
        Assert.Equal(0, plan.RecipeMatchedCount);
        var item = Assert.Single(plan.Items);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, item.Status);
        Assert.Contains(item.Blockers, b => b.Contains("not bundled", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(@"\\attacker\share\pkg")]
    [InlineData(@"\\?\C:\pkg")]
    [InlineData(@"C:\temp\pkg:stream")]
    public async Task PlanDryRunAsync_UncDeviceOrAdsPath_RejectedFailClosed(string unsafePath)
    {
        var verifier = new OfflinePackageVerificationService(new TestTrustedSignerPolicyProvider([]));
        var planner = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true)),
            new ApprovedInstallerRecipeRegistry(),
            () => FixedNow);

        var plan = await planner.PlanDryRunAsync(unsafePath);
        Assert.False(plan.CanApply);
        Assert.False(plan.IsDeploymentAuthorized);
        Assert.Contains(plan.Diagnostics, d => d.Code == "InvalidPackagePath");
    }

    private string CreateSignedDirectoryFixture(
        string folderName,
        string packageId,
        string displayName,
        string pinnedVersion,
        string installerType,
        string fileName,
        OfflinePackageVerificationService verifier,
        string keyId,
        object[]? limitations = null,
        string? extraFileName = null)
    {
        string pkgDir = Path.Combine(_tempRoot, folderName);
        string installersDir = Path.Combine(pkgDir, "installers", packageId);
        Directory.CreateDirectory(installersDir);

        var fileEntries = new List<object>();
        byte[] payload = Encoding.UTF8.GetBytes($"inert-installer-{packageId}");
        string relPath = $"installers/{packageId}/{fileName}";
        File.WriteAllBytes(Path.Combine(pkgDir, relPath.Replace('/', Path.DirectorySeparatorChar)), payload);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(payload));
        fileEntries.Add(new
        {
            relativePath = relPath,
            fileName,
            fileSizeBytes = (long)payload.Length,
            sha256,
            upstreamExpectedSha256 = sha256,
            checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified)
        });

        if (!string.IsNullOrWhiteSpace(extraFileName))
        {
            byte[] extraPayload = Encoding.UTF8.GetBytes($"extra-{packageId}");
            string extraRel = $"installers/{packageId}/{extraFileName}";
            File.WriteAllBytes(Path.Combine(pkgDir, extraRel.Replace('/', Path.DirectorySeparatorChar)), extraPayload);
            string extraSha = Convert.ToHexStringLower(SHA256.HashData(extraPayload));
            fileEntries.Add(new
            {
                relativePath = extraRel,
                fileName = extraFileName,
                fileSizeBytes = (long)extraPayload.Length,
                sha256 = extraSha,
                upstreamExpectedSha256 = extraSha,
                checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified)
            });
        }

        var manifest = new
        {
            schemaType = OfflineDeploymentPackageSchema.SchemaType,
            schemaVersion = 1,
            createdAtUtc = FixedNow.ToString("O"),
            producer = new { toolName = "WinForge", toolVersion = "2.0.0", operatingSystem = "Windows 11", architecture = "X64" },
            trustStatus = nameof(PackageTrustStatus.UnsignedManifestNotTrusted),
            trustNotice = OfflineDeploymentPackageSchema.TrustNotice,
            target = new { targetArchitecture = "X64", targetOsVersion = "10.0.19045.0" },
            packages = new[]
            {
                new
                {
                    packageId,
                    packageName = displayName,
                    pinnedVersion,
                    installerType,
                    checksumVerificationStatus = nameof(ChecksumVerificationStatus.UpstreamHashVerified),
                    readinessStatus = nameof(OfflineReadinessStatus.CandidateNotProvenOfflineReady),
                    limitations = limitations ?? [],
                    files = fileEntries
                }
            }
        };

        File.WriteAllText(Path.Combine(pkgDir, "package.json"), JsonSerializer.Serialize(manifest), new UTF8Encoding(false));
        var signResult = verifier.SignPreparedPackageAsync(pkgDir, keyId).GetAwaiter().GetResult();
        Assert.True(signResult.IsSuccess);
        return pkgDir;
    }

    [Fact]
    public async Task PlanDryRunAsync_PathOnlyInspectorCannotEvaluateVerifiedInstallerHandle()
    {
        using var rsa = RSA.Create(2048);
        var signer = new TestRsaPackageSigner(rsa, "Handle contract fixture", FixedNow);
        var inspector = new PathOnlyAuthenticodeInspector();
        var verifier = new OfflinePackageVerificationService(
            new TestTrustedSignerPolicyProvider([signer.ToEntry()]),
            signer,
            inspector,
            utcNowProvider: () => FixedNow,
            verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string package = CreateSignedDirectoryFixture(
            "PathOnlyInspector", "7zip.7zip", "7-Zip", "24.08", "msi", "7z2408-x64.msi", verifier, signer.KeyId);
        var planner = new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(verifier, new TestPolicySecurityInspector(passed: true)),
            new ApprovedInstallerRecipeRegistry(),
            () => FixedNow);

        OfflinePackageVerificationResult verification = await verifier.VerifyPackageAsync(package);
        var plan = await planner.PlanDryRunAsync(package);

        Assert.Equal(ManifestSignatureStatus.ValidTrusted, verification.SignatureStatus);
        InstallerAuthenticodeInspectResult provenance = Assert.Single(verification.FileResults).AuthenticodeResult;
        Assert.Equal(InstallerAuthenticodeStatus.NotEvaluated, provenance.Status);
        Assert.Equal(OfflineRevocationStatus.NotApplicable, provenance.RevocationStatus);
        Assert.Equal(0, inspector.PathCalls);
        Assert.Equal(OfflineDeploymentPlanItemStatus.PackageNotTrusted, Assert.Single(plan.Items).Status);
        Assert.False(plan.CanApply);
    }

    private sealed class PathOnlyAuthenticodeInspector : IInstallerAuthenticodeInspector
    {
        public int PathCalls { get; private set; }

        public Task<InstallerAuthenticodeInspectResult> InspectFileAsync(string fullFilePath, CancellationToken cancellationToken = default)
        {
            PathCalls++;
            return Task.FromResult(new InstallerAuthenticodeInspectResult(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown));
        }
    }

    private sealed class TestAuthenticodeInspector(InstallerAuthenticodeStatus status) : IInstallerAuthenticodeInspector
    {
        public Task<InstallerAuthenticodeInspectResult> InspectFileHandleAsync(
            SafeFileHandle fileHandle, string fullFilePath, CancellationToken cancellationToken = default) =>
            InspectFileAsync(fullFilePath, cancellationToken);

        public Task<InstallerAuthenticodeInspectResult> InspectFileAsync(string fullFilePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InstallerAuthenticodeInspectResult(status, DiagnosticMessage: $"Simulated {status}"));
    }

    private sealed class TestPolicySecurityInspector(bool passed) : ITrustedSignerPolicySecurityInspector
    {
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicySecurityResult(
                passed,
                passed ? [] : [new OfflineInventoryDiagnostic("UnsafePolicyAcl", "Test policy security failure.")]));
    }

    private sealed class TestTrustedSignerPolicyProvider(IReadOnlyList<TrustedSignerEntry> entries) : ITrustedSignerPolicyProvider
    {
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicyLoadResult(true, "test-policy", entries, []));
    }

    private sealed class TestRsaPackageSigner : IOfflinePackageSigner
    {
        private readonly RSA _rsa;
        private readonly DateTimeOffset _now;
        private readonly SigningKeyIdentity _identity;
        private readonly byte[] _spki;

        public TestRsaPackageSigner(RSA rsa, string displayName, DateTimeOffset now)
        {
            _rsa = rsa;
            _now = now;
            _spki = rsa.ExportSubjectPublicKeyInfo();
            KeyId = Convert.ToHexStringLower(SHA256.HashData(_spki));
            _identity = new SigningKeyIdentity(KeyId, displayName, Convert.ToBase64String(_spki), null, now.AddDays(-1), now.AddDays(30));
        }

        public string KeyId { get; }

        public TrustedSignerEntry ToEntry() => new(
            _identity.KeyId,
            _identity.PublicKeySpkiBase64,
            _identity.DisplayName,
            _identity.NotBeforeUtc,
            _identity.NotAfterUtc);

        public Task<IReadOnlyList<SigningKeyIdentity>> GetAvailableSigningIdentitiesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SigningKeyIdentity>>([_identity]);

        public Task<OfflinePackageSignatureEnvelope> SignManifestBytesAsync(
            ReadOnlyMemory<byte> exactManifestUtf8Bytes,
            string selectedKeyId,
            CancellationToken cancellationToken = default)
        {
            byte[] sig = _rsa.SignData(exactManifestUtf8Bytes.Span, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            string hash = Convert.ToHexStringLower(SHA256.HashData(exactManifestUtf8Bytes.Span));
            return Task.FromResult(new OfflinePackageSignatureEnvelope(
                OfflinePackageSignatureSchema.SchemaType,
                1,
                OfflinePackageSignatureSchema.AlgorithmRsaPssSha256,
                _identity.KeyId,
                hash,
                _now,
                Convert.ToBase64String(sig),
                new OfflinePackageSignerMetadata(_identity.DisplayName, null, _identity.NotBeforeUtc, _identity.NotAfterUtc, _identity.PublicKeySpkiBase64)));
        }
    }
}
