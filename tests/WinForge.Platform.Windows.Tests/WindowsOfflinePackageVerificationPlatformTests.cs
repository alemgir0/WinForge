using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
        Assert.Single(result.TrustedSigners);
        Assert.Equal(validKeyId, result.TrustedSigners[0].KeyId);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.All(result.Diagnostics, d => Assert.Equal("InvalidTrustedSignerPolicyEntry", d.Code));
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
        var verificationService = new OfflinePackageVerificationService(policyProvider, signer, authenticodeInspector);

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
}
