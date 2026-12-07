using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsOfflinePackageVerificationPlatformTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempRoot;

    public WindowsOfflinePackageVerificationPlatformTests(ITestOutputHelper output)
    {
        _output = output;
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_M039_Platform_{Guid.NewGuid():N}");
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
            // Best-effort cleanup of isolated temp directory.
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseAndValidatePolicyJson_MalformedUnicodeFailsClosed(bool invalidPropertyName)
    {
        byte[] malformed = invalidPropertyName
            ? [.. "{\""u8, 0xc3, .. "\":0}"u8]
            : """{"schemaType":"\uDC00"}"""u8.ToArray();

        TrustedSignerPolicyLoadResult result = WindowsTrustedSignerPolicyProvider.ParseAndValidatePolicyJson(malformed);

        Assert.False(result.IsValid);
        Assert.Empty(result.TrustedSigners);
        Assert.Equal("InvalidTrustedSignerPolicy", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task WindowsTrustedSignerPolicyProvider_WhenPolicyFileMissing_ReturnsEmptyTrustedSignersAndFailsClosed()
    {
        string missingPolicyPath = Path.Combine(_tempRoot, "nonexistent-trusted-signers.json");
        var provider = new WindowsTrustedSignerPolicyProvider(missingPolicyPath);

        TrustedSignerPolicyLoadResult result = await provider.LoadPolicyAsync();

        Assert.True(result.IsValid);
        Assert.Empty(result.TrustedSigners);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task WindowsTrustedSignerPolicyProvider_ValidAndInvalidEntries_ValidatesSpkiAndKeyIdStrictly()
    {
        using var validRsa = RSA.Create(2048);
        byte[] validSpki = validRsa.ExportSubjectPublicKeyInfo();
        string validKeyId = Convert.ToHexStringLower(SHA256.HashData(validSpki));
        string validSpkiBase64 = Convert.ToBase64String(validSpki);

        using var weakRsa = RSA.Create(1024);
        byte[] weakSpki = weakRsa.ExportSubjectPublicKeyInfo();
        string weakKeyId = Convert.ToHexStringLower(SHA256.HashData(weakSpki));
        string weakSpkiBase64 = Convert.ToBase64String(weakSpki);

        string policyJson = $$"""
        {
          "schemaType": "WinForge.TrustedSignerPolicy",
          "schemaVersion": 1,
          "trustedSigners": [
            {
              "keyId": "{{validKeyId}}",
              "publicKeySpkiBase64": "{{validSpkiBase64}}",
              "displayName": "Valid Enterprise Signer"
            },
            {
              "keyId": "{{weakKeyId}}",
              "publicKeySpkiBase64": "{{weakSpkiBase64}}",
              "displayName": "Weak 1024-bit Signer"
            },
            {
              "keyId": "{{new string('0', 64)}}",
              "publicKeySpkiBase64": "{{validSpkiBase64}}",
              "displayName": "Mismatched KeyId Signer"
            }
          ]
        }
        """;

        string policyPath = Path.Combine(_tempRoot, "trusted-signers.json");
        await File.WriteAllTextAsync(policyPath, policyJson, Encoding.UTF8);

        var provider = new WindowsTrustedSignerPolicyProvider(policyPath);
        TrustedSignerPolicyLoadResult result = await provider.LoadPolicyAsync();

        Assert.False(result.IsValid);
        Assert.Empty(result.TrustedSigners);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.All(result.Diagnostics, d => Assert.Equal("InvalidTrustedSignerPolicyEntry", d.Code));

        // Non-string notBeforeUtc/notAfterUtc must also fail validation instead of silently parsing as unbounded.
        string badDatePolicyJson = $$"""
        {
          "schemaType": "WinForge.TrustedSignerPolicy",
          "schemaVersion": 1,
          "trustedSigners": [
            {
              "keyId": "{{validKeyId}}",
              "publicKeySpkiBase64": "{{validSpkiBase64}}",
              "displayName": "Bad Date Kind Signer",
              "notAfterUtc": 1700000000
            }
          ]
        }
        """;
        string badDatePolicyPath = Path.Combine(_tempRoot, "trusted-signers-baddate.json");
        await File.WriteAllTextAsync(badDatePolicyPath, badDatePolicyJson, Encoding.UTF8);

        TrustedSignerPolicyLoadResult badDateResult = await new WindowsTrustedSignerPolicyProvider(badDatePolicyPath).LoadPolicyAsync();
        Assert.False(badDateResult.IsValid);
        Assert.Contains(badDateResult.Diagnostics, d => d.Code == "InvalidTrustedSignerPolicyEntry");

        // Offset-less timestamps must parse deterministically as UTC regardless of thread locale.
        string noOffsetJson = $$"""
        {
          "schemaType": "WinForge.TrustedSignerPolicy",
          "schemaVersion": 1,
          "trustedSigners": [
            {
              "keyId": "{{validKeyId}}",
              "publicKeySpkiBase64": "{{validSpkiBase64}}",
              "displayName": "UTC Date Signer",
              "notBeforeUtc": "2026-12-01T12:00:00"
            }
          ]
        }
        """;
        string noOffsetPath = Path.Combine(_tempRoot, "trusted-signers-nooffset.json");
        await File.WriteAllTextAsync(noOffsetPath, noOffsetJson, Encoding.UTF8);

        var prevCulture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            TrustedSignerPolicyLoadResult utcResult = await new WindowsTrustedSignerPolicyProvider(noOffsetPath).LoadPolicyAsync();
            Assert.True(utcResult.IsValid);
            var parsedEntry = Assert.Single(utcResult.TrustedSigners);
            Assert.Equal(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), parsedEntry.NotBeforeUtc);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public async Task WindowsPackageSigner_WithInMemoryEphemeralKey_SignsExactManifestBytesAndRejectsWeakKeys()
    {
        using var weakRsa = RSA.Create(1024);
        Assert.Throws<ArgumentException>(() =>
            InMemoryRsaSigningKey.CreateFromRsa(weakRsa, "Weak Key"));

        using var strongRsa = RSA.Create(2048);
        var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(strongRsa, "Ephemeral Test Signer");
        var signer = new WindowsPackageSigner([keyEntry]);

        var identities = await signer.GetAvailableSigningIdentitiesAsync();
        Assert.Single(identities);
        Assert.Equal(keyEntry.Identity.KeyId, identities[0].KeyId);

        byte[] exactBytes = "{\"schemaType\":\"WinForge.OfflineDeploymentPackage\",\"schemaVersion\":1}\n"u8.ToArray();
        OfflinePackageSignatureEnvelope envelope = await signer.SignManifestBytesAsync(exactBytes, keyEntry.Identity.KeyId);

        Assert.Equal(OfflinePackageSignatureSchema.SchemaType, envelope.SchemaType);
        Assert.Equal(OfflinePackageSignatureSchema.CurrentVersion, envelope.SchemaVersion);
        Assert.Equal(OfflinePackageSignatureSchema.AlgorithmRsaPssSha256, envelope.Algorithm);
        Assert.Equal(keyEntry.Identity.KeyId, envelope.KeyId);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(exactBytes)), envelope.ManifestSha256);

        byte[] sigBytes = Convert.FromBase64String(envelope.SignatureBase64);
        Assert.True(strongRsa.VerifyData(exactBytes, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }

    [Fact]
    public async Task WindowsAuthenticodeInspector_InspectsUnsignedDummyExeAndNonApplicableFilesOffline()
    {
        var inspector = new WindowsAuthenticodeInspector();

        string txtPath = Path.Combine(_tempRoot, "readme.txt");
        await File.WriteAllTextAsync(txtPath, "hello");
        var txtResult = await inspector.InspectFileAsync(txtPath);
        Assert.Equal(InstallerAuthenticodeStatus.NotApplicable, txtResult.Status);
        Assert.Equal(OfflineRevocationStatus.NotApplicable, txtResult.RevocationStatus);

        string unsignedExePath = Path.Combine(_tempRoot, "unsigned_dummy.exe");
        await File.WriteAllBytesAsync(unsignedExePath, "MZ-DUMMY-UNSIGNED-BINARY"u8.ToArray());
        var exeResult = await inspector.InspectFileAsync(unsignedExePath);
        Assert.Equal(InstallerAuthenticodeStatus.UnsignedExecutable, exeResult.Status);
        Assert.Equal(OfflineRevocationStatus.RevocationUnknownOffline, exeResult.RevocationStatus);

        Assert.Equal(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown, WindowsAuthenticodeInspector.MapNativeStatus(0));
        Assert.Equal(InstallerAuthenticodeStatus.UnsignedExecutable, WindowsAuthenticodeInspector.MapNativeStatus(unchecked((int)0x800B0100)));
        Assert.Equal(InstallerAuthenticodeStatus.CertificateExpired, WindowsAuthenticodeInspector.MapNativeStatus(unchecked((int)0x800B0101)));
        Assert.Equal(InstallerAuthenticodeStatus.UntrustedOrUnknownPublisher, WindowsAuthenticodeInspector.MapNativeStatus(unchecked((int)0x800B0109)));
        Assert.Equal(InstallerAuthenticodeStatus.InvalidSignature, WindowsAuthenticodeInspector.MapNativeStatus(unchecked((int)0x80096010)));
    }

    [WindowsIntegrationFact]
    [Trait("Category", "ReadOnlyPackageVerification")]
    public async Task LiveReadOnlyPackageVerification_WithIsolatedEphemeralPolicy_VerifiesSignedDirectoryAndZipAndRejectsTampering()
    {
        using var ephemeralRsa = RSA.Create(2048);
        var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(
            ephemeralRsa,
            "WinForge Ephemeral Integration Test Signer",
            notBeforeUtc: DateTimeOffset.UtcNow.AddHours(-1),
            notAfterUtc: DateTimeOffset.UtcNow.AddHours(24));

        // Provision public key ONLY into an isolated temporary policy file (never touching %ProgramData% or Windows certificate stores).
        string isolatedPolicyPath = Path.Combine(_tempRoot, "isolated-trusted-signers.json");
        var policyDoc = new
        {
            schemaType = OfflinePackageSignatureSchema.TrustedSignerPolicySchemaType,
            schemaVersion = OfflinePackageSignatureSchema.TrustedSignerPolicyVersion,
            trustedSigners = new[]
            {
                new
                {
                    keyId = keyEntry.Identity.KeyId,
                    publicKeySpkiBase64 = keyEntry.Identity.PublicKeySpkiBase64,
                    displayName = keyEntry.Identity.DisplayName,
                    notBeforeUtc = keyEntry.Identity.NotBeforeUtc?.ToString("O"),
                    notAfterUtc = keyEntry.Identity.NotAfterUtc?.ToString("O")
                }
            }
        };
        await File.WriteAllTextAsync(isolatedPolicyPath, JsonSerializer.Serialize(policyDoc, new JsonSerializerOptions { WriteIndented = true }));

        var policyProvider = new WindowsTrustedSignerPolicyProvider(isolatedPolicyPath);
        var signer = new WindowsPackageSigner([keyEntry]);
        var authenticodeInspector = new WindowsAuthenticodeInspector();
        var verificationService = new OfflinePackageVerificationService(
            policyProvider,
            signer,
            authenticodeInspector,
            verifiedFileSystem: new WindowsVerifiedPackageFileSystem());

        // 1. Create a realistic unpacked offline package directory in _tempRoot
        string pkgDir = Path.Combine(_tempRoot, "WinForge-Offline-Package");
        string installerRelPath = "installers/7zip.7zip/26.05/x64/7z2605-x64.exe";
        string installerFullPath = Path.Combine(pkgDir, installerRelPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(installerFullPath)!);

        byte[] payloadBytes = Encoding.UTF8.GetBytes("MZ-ISOLATED-INTEGRATION-TEST-PAYLOAD-DO-NOT-EXECUTE");
        await File.WriteAllBytesAsync(installerFullPath, payloadBytes);
        string payloadSha256 = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));

        var fileRecord = new OfflinePackageFileRecord(
            installerRelPath,
            "7z2605-x64.exe",
            payloadBytes.Length,
            payloadSha256,
            payloadSha256,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        var manifestEntry = new OfflinePackageManifestEntry(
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
            Limitations:
            [
                new PackageLimitation(
                    PackageLimitationKind.OfflineInstallNotProven,
                    "Downloading an installer does not by itself prove complete offline installability on the target PC.")
            ],
            CatalogResolvedAtUtc: DateTimeOffset.UtcNow,
            DownloadedAtUtc: DateTimeOffset.UtcNow);

        var manifest = new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            DateTimeOffset.UtcNow,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.26100.0", "x64"),
            BundledRuntime: null,
            Packages: [manifestEntry]);

        byte[] manifestBytes = OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest);
        await File.WriteAllBytesAsync(Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName), manifestBytes);

        // 2. Sign the prepared package and verify directory package
        var signResult = await verificationService.SignPreparedPackageAsync(pkgDir, keyEntry.Identity.KeyId);
        Assert.True(signResult.IsSuccess);
        Assert.NotNull(signResult.PostSignVerification);
        Assert.Equal(PackageVerificationStatus.TrustedAndIntact, signResult.PostSignVerification.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidTrusted, signResult.PostSignVerification.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, signResult.PostSignVerification.IntegrityStatus);
        Assert.False(signResult.PostSignVerification.IsDeploymentAuthorized);

        // 3. Create a ZIP archive from the signed directory and verify the ZIP archive
        string zipPath = Path.Combine(_tempRoot, "WinForge-Offline-Package.zip");
        ZipFile.CreateFromDirectory(pkgDir, zipPath);

        var zipVerifyResult = await verificationService.VerifyPackageAsync(zipPath);
        Assert.Equal(PackageVerificationStatus.TrustedAndIntact, zipVerifyResult.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidTrusted, zipVerifyResult.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, zipVerifyResult.IntegrityStatus);

        // 4. Tamper with the installer binary in the directory and confirm rejection as Corrupted
        byte[] tamperedPayload = [.. payloadBytes];
        tamperedPayload[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(installerFullPath, tamperedPayload);

        var tamperedVerifyResult = await verificationService.VerifyPackageAsync(pkgDir);
        Assert.Equal(PackageVerificationStatus.Corrupted, tamperedVerifyResult.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, tamperedVerifyResult.IntegrityStatus);
        Assert.Contains(tamperedVerifyResult.Diagnostics, d => d.Code == "FileHashMismatch");

        _output.WriteLine($"Verified signed package (KeyId={keyEntry.Identity.KeyId}, ManifestSha256={signResult.Envelope?.ManifestSha256}) and confirmed tamper rejection.");
    }

    [Fact]
    public async Task PinnedPackageFileSystem_AndTrustedSignerPolicyProvider_RejectDuplicateJsonHardlinksAndDanglingJunctions()
    {
        // 1. Duplicate JSON keys in trusted-signers.json must fail closed.
        string dupPolicy = """{"schemaType":"WinForge.TrustedSignerPolicy","schemaType":"WinForge.TrustedSignerPolicy","schemaVersion":1,"trustedSigners":[]}""";
        TrustedSignerPolicyLoadResult dupResult = WindowsTrustedSignerPolicyProvider.ParseAndValidatePolicyJson(
            Encoding.UTF8.GetBytes(dupPolicy),
            "dup-test");
        Assert.False(dupResult.IsValid);
        Assert.Empty(dupResult.TrustedSigners);

        // 2. Hardlinked trusted-signers.json must fail closed.
        string backingPolicy = Path.Combine(_tempRoot, "backing-policy.json");
        string hardlinkPolicy = Path.Combine(_tempRoot, "hardlinked-policy.json");
        await File.WriteAllTextAsync(backingPolicy, """{"schemaType":"WinForge.TrustedSignerPolicy","schemaVersion":1,"trustedSigners":[]}""");
        await RunMklinkAsync("/H", hardlinkPolicy, backingPolicy);

        TrustedSignerPolicyLoadResult hardlinkResult = await new WindowsTrustedSignerPolicyProvider(hardlinkPolicy).LoadPolicyAsync();
        Assert.False(hardlinkResult.IsValid);
        Assert.Empty(hardlinkResult.TrustedSigners);
        Assert.Contains(hardlinkResult.Diagnostics, d => d.Code == "PolicyReparsePointRejected");

        // 3. Dangling NTFS junction ancestor on policy path must fail closed even when target does not exist.
        string targetDir = Path.Combine(_tempRoot, "ephemeral-trust-target");
        string junctionParent = Path.Combine(_tempRoot, "junction-trust-parent");
        Directory.CreateDirectory(targetDir);
        await RunMklinkAsync("/J", junctionParent, targetDir);
        Directory.Delete(targetDir);

        string policyUnderDanglingJunction = Path.Combine(junctionParent, "trusted-signers.json");
        TrustedSignerPolicyLoadResult junctionResult = await new WindowsTrustedSignerPolicyProvider(policyUnderDanglingJunction).LoadPolicyAsync();
        Assert.False(junctionResult.IsValid);
        Assert.Empty(junctionResult.TrustedSigners);
        Assert.Contains(junctionResult.Diagnostics, d => d.Code == "PolicyReparsePointRejected");

        // 4. OfflinePackageVerificationService with WindowsVerifiedPackageFileSystem + WindowsAuthenticodeInspector rejects hardlinked installer payload.
        string pkgDir = Path.Combine(_tempRoot, "PinnedPkg");
        string relExe = "installers/tool.exe";
        string fullExe = Path.Combine(pkgDir, "installers", "tool.exe");
        string backingExe = Path.Combine(_tempRoot, "outside-tool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fullExe)!);
        byte[] exeBytes = Encoding.UTF8.GetBytes("MZ-FAKE-PAYLOAD");
        await File.WriteAllBytesAsync(backingExe, exeBytes);
        await RunMklinkAsync("/H", fullExe, backingExe);

        string sha = Convert.ToHexStringLower(SHA256.HashData(exeBytes));
        var manifest = new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            DateTimeOffset.UtcNow,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.26100.0", "x64"),
            BundledRuntime: null,
            Packages:
            [
                new OfflinePackageManifestEntry(
                    "Vendor.Tool", "Tool", "Vendor",
                    new PackageSourceIdentity("winget", "winget", "src"),
                    "1.0", "x64", "x64", "exe", InstallationScope.Machine, "en-US", "10.0.0.0",
                    [new OfflinePackageFileRecord(relExe, "tool.exe", exeBytes.Length, sha, sha, ChecksumVerificationStatus.UpstreamHashVerified, "WinGet")],
                    [], ChecksumVerificationStatus.UpstreamHashVerified, OfflineReadinessStatus.CandidateNotProvenOfflineReady, [],
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            ]);
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var pinnedService = new OfflinePackageVerificationService(
            new WindowsTrustedSignerPolicyProvider(Path.Combine(_tempRoot, "missing.json")),
            new WindowsPackageSigner(),
            new WindowsAuthenticodeInspector(),
            verifiedFileSystem: new WindowsVerifiedPackageFileSystem());

        OfflinePackageVerificationResult hardlinkVerify = await pinnedService.VerifyPackageAsync(pkgDir);
        Assert.Equal(PackageVerificationStatus.Corrupted, hardlinkVerify.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, hardlinkVerify.IntegrityStatus);
        Assert.Contains(hardlinkVerify.Diagnostics, d => d.Code == "ReparsePointRejected");
    }

    [Fact]
    public async Task VerifiedPackageFileSystem_SigningPinLifetime_AuthenticodeHandle_AndHardlinkedZip_EnforceHandleGuarantees()
    {
        using var rsa = RSA.Create(2048);
        var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(
            rsa,
            "Pinned Safe Test",
            notBeforeUtc: DateTimeOffset.UtcNow.AddHours(-1),
            notAfterUtc: DateTimeOffset.UtcNow.AddHours(24));
        string keyId = keyEntry.Identity.KeyId;
        var signer = new WindowsPackageSigner([keyEntry]);
        var policyProvider = new WindowsTrustedSignerPolicyProvider(Path.Combine(_tempRoot, "no-policy.json"));
        var vfs = new WindowsVerifiedPackageFileSystem();
        var auth = new WindowsAuthenticodeInspector();

        // 1. Direct WindowsAuthenticodeInspector.InspectFileHandleAsync on .exe, .txt, and disposed handle.
        string sampleExe = Path.Combine(_tempRoot, "sample-unsigned.exe");
        string sampleTxt = Path.Combine(_tempRoot, "sample.txt");
        await File.WriteAllBytesAsync(sampleExe, Encoding.UTF8.GetBytes("MZ-UNSIGNED"));
        await File.WriteAllTextAsync(sampleTxt, "plain text");

        using (SafeFileHandle exeHandle = File.OpenHandle(sampleExe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            InstallerAuthenticodeInspectResult exeRes = await auth.InspectFileHandleAsync(exeHandle, sampleExe);
            Assert.Equal(InstallerAuthenticodeStatus.UnsignedExecutable, exeRes.Status);
        }

        using (SafeFileHandle txtHandle = File.OpenHandle(sampleTxt, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            InstallerAuthenticodeInspectResult txtRes = await auth.InspectFileHandleAsync(txtHandle, sampleTxt);
            Assert.Equal(InstallerAuthenticodeStatus.NotApplicable, txtRes.Status);
        }

        SafeFileHandle closedHandle = File.OpenHandle(sampleExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        closedHandle.Dispose();
        InstallerAuthenticodeInspectResult invalidRes = await auth.InspectFileHandleAsync(closedHandle, sampleExe);
        Assert.Equal(InstallerAuthenticodeStatus.NotEvaluated, invalidRes.Status);

        // 2. End-to-end SignPreparedPackageAsync + VerifyPackageAsync with WindowsVerifiedPackageFileSystem
        //    plus immediate directory delete after failed SignPreparedPackageAsync (no leaked pin handle).
        string signDir = Path.Combine(_tempRoot, "SignedPinnedPkg");
        string relExe = "installers/app.exe";
        string fullExe = Path.Combine(signDir, "installers", "app.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fullExe)!);
        byte[] exeBytes = Encoding.UTF8.GetBytes("MZ-SIGNED-PIN-TEST");
        await File.WriteAllBytesAsync(fullExe, exeBytes);
        string exeSha = Convert.ToHexStringLower(SHA256.HashData(exeBytes));

        var manifest = new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            DateTimeOffset.UtcNow,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.26100.0", "x64"),
            BundledRuntime: null,
            Packages:
            [
                new OfflinePackageManifestEntry(
                    "Vendor.App", "App", "Vendor",
                    new PackageSourceIdentity("winget", "winget", "src"),
                    "1.0", "x64", "x64", "exe", InstallationScope.Machine, "en-US", "10.0.0.0",
                    [new OfflinePackageFileRecord(relExe, "app.exe", exeBytes.Length, exeSha, exeSha, ChecksumVerificationStatus.UpstreamHashVerified, "WinGet")],
                    [], ChecksumVerificationStatus.UpstreamHashVerified, OfflineReadinessStatus.CandidateNotProvenOfflineReady, [],
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            ]);
        await File.WriteAllBytesAsync(
            Path.Combine(signDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var svc = new OfflinePackageVerificationService(policyProvider, signer, auth, verifiedFileSystem: vfs);
        OfflinePackageSigningResult signOk = await svc.SignPreparedPackageAsync(signDir, keyId);
        Assert.True(signOk.IsSuccess);
        Assert.Empty(Directory.GetFiles(signDir, "*.tmp"));

        // The service and native publication both refuse an existing package.sig.
        string signaturePath = Path.Combine(signDir, OfflinePackageSignatureSchema.SignatureFileName);
        byte[] originalSignature = await File.ReadAllBytesAsync(signaturePath);
        OfflinePackageSigningResult alreadySigned = await svc.SignPreparedPackageAsync(signDir, keyId);
        Assert.Contains(alreadySigned.Diagnostics, d => d.Code == "SignatureFileAlreadyExists");
        Assert.True(vfs.TryPinDirectory(signDir, out IDisposable? pin, out string canonicalDir, out _, out _));
        using (pin!)
        {
            Assert.False(vfs.TryWriteNewFileAtomically(pin!, canonicalDir, OfflinePackageSignatureSchema.SignatureFileName,
                "{}"u8, out _, out _, out _, out int cleanupError));
            Assert.Equal(0, cleanupError);
        }
        Assert.Equal(originalSignature, await File.ReadAllBytesAsync(signaturePath));
        Assert.Empty(Directory.GetFiles(signDir, "*.tmp"));

        // Failed signing (wrong key ID -> failure inside pinned try block) releases signRootPin so Delete succeeds immediately.
        string failSignDir = Path.Combine(_tempRoot, "FailSignPinnedPkg");
        Directory.CreateDirectory(Path.Combine(failSignDir, "installers"));
        await File.WriteAllBytesAsync(Path.Combine(failSignDir, "installers", "app.exe"), exeBytes);
        await File.WriteAllBytesAsync(
            Path.Combine(failSignDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));
        OfflinePackageSigningResult failSignRes = await svc.SignPreparedPackageAsync(failSignDir, "non-existent-key-id");
        Assert.False(failSignRes.IsSuccess);
        Directory.Delete(failSignDir, recursive: true);
        Assert.False(Directory.Exists(failSignDir));

        // 3. VerifyPackageAsync with WindowsVerifiedPackageFileSystem rejects hardlinked ZIP archive & directory-occupied file.
        string backingZip = Path.Combine(_tempRoot, "backing-pkg.zip");
        string hardlinkZip = Path.Combine(_tempRoot, "hardlink-pkg.zip");
        ZipFile.CreateFromDirectory(signDir, backingZip);
        await RunMklinkAsync("/H", hardlinkZip, backingZip);

        OfflinePackageVerificationResult zipHardlinkRes = await svc.VerifyPackageAsync(hardlinkZip);
        Assert.Equal(PackageVerificationStatus.Corrupted, zipHardlinkRes.OverallStatus);
        Assert.Contains(zipHardlinkRes.Diagnostics, d => d.Code == "ReparsePointRejected");

        // Replace expected file path with a directory -> must fail closed as Corrupted/Failed, never Incomplete/Missing.
        File.Delete(fullExe);
        Directory.CreateDirectory(fullExe);
        OfflinePackageVerificationResult dirOccupiedRes = await svc.VerifyPackageAsync(signDir);
        Assert.Equal(PackageVerificationStatus.Corrupted, dirOccupiedRes.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, dirOccupiedRes.IntegrityStatus);
        Assert.Contains(dirOccupiedRes.Diagnostics, d => d.Code is "ReparsePointRejected" or "FileReadFailed");

        // 4. Handle inspection rejects mismatches, and publication validates leaf names.
        using (SafeFileHandle mismatchHandle = File.OpenHandle(sampleExe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            InstallerAuthenticodeInspectResult mismatchRes = await auth.InspectFileHandleAsync(
                mismatchHandle,
                Path.Combine(_tempRoot, "mismatch-name.exe"));
            Assert.Equal(InstallerAuthenticodeStatus.NotEvaluated, mismatchRes.Status);
        }

        Assert.True(vfs.TryPinDirectory(signDir, out IDisposable? leafPin, out canonicalDir, out _, out _));
        using (leafPin!)
        {
            Assert.False(vfs.TryWriteNewFileAtomically(leafPin!, canonicalDir, "package.sig:stream",
                "{}"u8, out _, out bool adsUnsafe, out _, out _));
            Assert.True(adsUnsafe);
            Assert.False(vfs.TryWriteNewFileAtomically(leafPin!, canonicalDir, "CON",
                "{}"u8, out _, out bool dosUnsafe, out _, out _));
            Assert.True(dosUnsafe);
        }
    }

    [Fact]
    public async Task SignPreparedPackageAsync_FinalVerificationCancellationRemovesOwnedSignatureAndAllowsRetry()
    {
        string package = await CreateSignableFixtureAsync();
        string signaturePath = Path.Combine(package, OfflinePackageSignatureSchema.SignatureFileName);
        using var rsa = RSA.Create(2048);
        var key = InMemoryRsaSigningKey.CreateFromRsa(rsa, "Cancellation fixture");
        using var cancellation = new CancellationTokenSource();
        var policy = new CallbackPolicyProvider(token =>
        {
            if (token == cancellation.Token)
            {
                Assert.Contains(signaturePath, Directory.GetFiles(package));
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
        });
        var service = new OfflinePackageVerificationService(
            policy, new WindowsPackageSigner([key]), verifiedFileSystem: new WindowsVerifiedPackageFileSystem());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SignPreparedPackageAsync(package, key.Identity.KeyId, cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(File.Exists(signaturePath));
        Assert.Empty(Directory.EnumerateFiles(package, "*.tmp"));

        OfflinePackageSigningResult retry = await service.SignPreparedPackageAsync(package, key.Identity.KeyId);
        Assert.True(retry.IsSuccess, string.Join(", ", retry.Diagnostics.Select(d => d.Code + " " + d.Message)));
        Assert.True(File.Exists(signaturePath));
    }

    [Fact]
    public async Task SignPreparedPackageAsync_VerificationAndIdentityFailurePreserveDifferentSignature()
    {
        string package = await CreateSignableFixtureAsync();
        string signaturePath = Path.Combine(package, OfflinePackageSignatureSchema.SignatureFileName);
        using var rsa = RSA.Create(2048);
        var key = InMemoryRsaSigningKey.CreateFromRsa(rsa, "Identity fixture");
        var fileSystem = new SignatureFixtureFileSystem(substitutePublishedName: true);
        var service = new OfflinePackageVerificationService(
            new CallbackPolicyProvider(_ => { }), new WindowsPackageSigner([key]), verifiedFileSystem: fileSystem);

        OfflinePackageSigningResult result = await service.SignPreparedPackageAsync(package, key.Identity.KeyId);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == "PostSignVerificationFailed");
        Assert.Contains(result.Diagnostics, d => d.Code == "MalformedSignatureEnvelope");
        Assert.Contains(result.Diagnostics, d => d.Code == "SignatureOwnershipUnverified" && d.ErrorCode == 13);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SignatureRollbackFailed");
        Assert.Equal(SignatureFixtureFileSystem.UnrelatedSignature, await File.ReadAllTextAsync(signaturePath));
        Assert.False(File.Exists(Path.Combine(package, SignatureFixtureFileSystem.OwnedName)));
        Assert.Empty(Directory.EnumerateFiles(package, "*.tmp"));
    }

    [Fact]
    public async Task SignPreparedPackageAsync_CancellationReportsUnconfirmedRollback()
    {
        string package = await CreateSignableFixtureAsync();
        string signaturePath = Path.Combine(package, OfflinePackageSignatureSchema.SignatureFileName);
        using var rsa = RSA.Create(2048);
        var key = InMemoryRsaSigningKey.CreateFromRsa(rsa, "Cleanup fixture");
        using var cancellation = new CancellationTokenSource();
        var policy = new CallbackPolicyProvider(token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        });
        var service = new OfflinePackageVerificationService(
            policy, new WindowsPackageSigner([key]), verifiedFileSystem: new SignatureFixtureFileSystem(refuseRollback: true));

        OfflinePackageSigningResult result = await service.SignPreparedPackageAsync(package, key.Identity.KeyId, cancellation.Token);

        Assert.False(result.IsSuccess);
        Assert.Null(result.SignatureFilePath);
        Assert.Contains(result.Diagnostics, d => d.Code == "SigningCanceled");
        Assert.Contains(result.Diagnostics, d => d.Code == "SignatureRollbackFailed" && d.ErrorCode == 5);
        Assert.True(File.Exists(signaturePath));
    }

    [Fact]
    public async Task SignPreparedPackageAsync_UnexpectedVerificationFailureReportsUnconfirmedRollback()
    {
        string package = await CreateSignableFixtureAsync();
        using var rsa = RSA.Create(2048);
        var key = InMemoryRsaSigningKey.CreateFromRsa(rsa, "Unexpected verification failure fixture");
        var policy = new CallbackPolicyProvider(_ => throw new InvalidOperationException("Fixture verification fault."));
        var service = new OfflinePackageVerificationService(
            policy, new WindowsPackageSigner([key]), verifiedFileSystem: new SignatureFixtureFileSystem(refuseRollback: true));

        OfflinePackageSigningResult result = await service.SignPreparedPackageAsync(package, key.Identity.KeyId);

        Assert.False(result.IsSuccess);
        Assert.Null(result.SignatureFilePath);
        Assert.Contains(result.Diagnostics, d => d.Code == "PostSignVerificationFailed" &&
            d.Message.Contains("Fixture verification fault.", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == "SignatureRollbackFailed" && d.ErrorCode == 5);
        Assert.True(File.Exists(Path.Combine(package, OfflinePackageSignatureSchema.SignatureFileName)));
    }

    private async Task<string> CreateSignableFixtureAsync()
    {
        const string payloadName = "payload.bin";
        byte[] payload = "inert signature fixture"u8.ToArray();
        string hash = Convert.ToHexStringLower(SHA256.HashData(payload));
        var manifest = new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            DateTimeOffset.UtcNow,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.26100.0", "x64"),
            BundledRuntime: null,
            Packages:
            [
                new OfflinePackageManifestEntry(
                    "Vendor.Fixture", "Fixture", null, new PackageSourceIdentity("winget", "winget", "src"),
                    "1.0", "x64", "x64", "msi", InstallationScope.Machine, null, null,
                    [new OfflinePackageFileRecord(payloadName, payloadName, payload.Length, hash, hash, ChecksumVerificationStatus.UpstreamHashVerified, "WinGet")],
                    [], ChecksumVerificationStatus.UpstreamHashVerified, OfflineReadinessStatus.CandidateNotProvenOfflineReady, [],
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            ]);

        string package = Directory.CreateDirectory(Path.Combine(_tempRoot, "signing")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(package, payloadName), payload);
        await File.WriteAllBytesAsync(Path.Combine(package, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));
        return package;
    }

    private sealed class CallbackPolicyProvider(Action<CancellationToken> onLoad) : ITrustedSignerPolicyProvider
    {
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default)
        {
            onLoad(cancellationToken);
            return Task.FromResult(new TrustedSignerPolicyLoadResult(true, "fixture policy", [], []));
        }
    }

    private sealed class SignatureFixtureFileSystem(bool substitutePublishedName = false, bool refuseRollback = false) : IVerifiedPackageFileSystem
    {
        public const string OwnedName = "owned-signature.sig";
        public const string UnrelatedSignature = "different fixture file";
        private readonly WindowsVerifiedPackageFileSystem _native = new();

        public bool TryPinDirectory(string path, out IDisposable? pin, out string canonicalPath, out bool isUnsafe, out int error) =>
            _native.TryPinDirectory(path, out pin, out canonicalPath, out isUnsafe, out error);

        public bool TryOpenVerifiedFileForRead(
            string path, string root, string parent, out SafeFileHandle? file, out long length, out bool isUnsafe, out int error) =>
            _native.TryOpenVerifiedFileForRead(path, root, parent, out file, out length, out isUnsafe, out error);

        public bool TryWriteNewFileAtomically(
            IDisposable pin, string directory, string name, ReadOnlySpan<byte> bytes, out SafeFileHandle? file,
            out bool isUnsafe, out int error, out int cleanupError)
        {
            if (!substitutePublishedName)
                return _native.TryWriteNewFileAtomically(pin, directory, name, bytes, out file, out isUnsafe, out error, out cleanupError);

            File.WriteAllText(Path.Combine(directory, name), UnrelatedSignature);
            return _native.TryWriteNewFileAtomically(pin, directory, OwnedName, "{}"u8, out file, out isUnsafe, out error, out cleanupError);
        }

        public bool TryVerifyPublishedFile(IDisposable pin, string name, SafeFileHandle file, out int error) =>
            _native.TryVerifyPublishedFile(pin, name, file, out error);

        public bool TryDeleteOwnedFile(SafeFileHandle file, out int error)
        {
            if (!refuseRollback)
                return _native.TryDeleteOwnedFile(file, out error);

            error = 5;
            return false;
        }
    }

    private async Task RunMklinkAsync(string flag, string linkPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            WorkingDirectory = _tempRoot,
            ArgumentList = { "/c", "mklink", flag, linkPath, targetPath },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await proc.WaitForExitAsync(waitCts.Token);
        await Task.WhenAll(stdoutTask, stderrTask);
        string stderr = await stderrTask;
        Assert.True(proc.ExitCode == 0, $"mklink {flag} failed ({proc.ExitCode}): {stderr}");
    }
}
