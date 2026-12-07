using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class OfflinePackageVerificationServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    public OfflinePackageVerificationServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_M039_Tests_{Guid.NewGuid():N}");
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
            // Best-effort cleanup of isolated test directory.
        }
    }

    [Fact]
    public async Task VerifyPackageAsync_ValidTrustedSignedDirectoryPackage_ReturnsTrustedAndIntact()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);
        var authenticode = new FakeAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown);

        string pkgDir = CreateValidDirectoryFixture("ValidSignedPkg", out byte[] installerBytes);
        var service = new OfflinePackageVerificationService(policy, signer, authenticode, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        Assert.True(signResult.IsSuccess);
        Assert.NotNull(signResult.SignatureFilePath);
        Assert.True(File.Exists(signResult.SignatureFilePath));

        var verifyResult = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.TrustedAndIntact, verifyResult.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidTrusted, verifyResult.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, verifyResult.IntegrityStatus);
        Assert.Equal(ChecksumVerificationStatus.UpstreamHashVerified, verifyResult.UpstreamProvenanceSummary);
        Assert.Equal(SignerCertificateValidityStatus.Valid, verifyResult.CertificateValidityStatus);
        Assert.Equal(OfflineRevocationStatus.RevocationUnknownOffline, verifyResult.RevocationStatus);
        Assert.Equal(signer.Identity.KeyId, verifyResult.SignerKeyId);
        Assert.Equal("WinForge Release Signer", verifyResult.SignerDisplayName);
        Assert.Equal(1, verifyResult.InstallerCount);
        Assert.Equal(0, verifyResult.DependencyCount);
        Assert.False(verifyResult.IsDeploymentAuthorized);
        Assert.NotNull(verifyResult.Receipt);
        Assert.False(verifyResult.Receipt.IsDeploymentAuthorized);
        Assert.Equal(signer.Identity.KeyId, verifyResult.Receipt.VerifiedSignerKeyId);
        Assert.Single(verifyResult.FileResults);
        Assert.Equal(installerBytes.Length, verifyResult.FileResults[0].ActualSizeBytes);
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "SignatureValid");
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "TrustedSigner");
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "RevocationUnknownOffline");
    }

    [Fact]
    public async Task VerifyPackageAsync_ValidSignatureWithUntrustedKey_ReturnsUntrustedSigner()
    {
        using var untrustedRsa = RSA.Create(2048);
        using var trustedRsa = RSA.Create(2048);
        var untrustedSigner = new FakeEphemeralPackageSigner(untrustedRsa, "Unknown External Signer", FixedNow);
        var trustedSigner = new FakeEphemeralPackageSigner(trustedRsa, "Trusted Internal Signer", FixedNow);

        var policy = new FakeTrustedSignerPolicyProvider([trustedSigner.ToTrustedSignerEntry()]);
        string pkgDir = CreateValidDirectoryFixture("UntrustedKeyPkg", out _);
        var service = new OfflinePackageVerificationService(policy, untrustedSigner, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, untrustedSigner.Identity.KeyId);
        Assert.True(signResult.IsSuccess);

        var verifyResult = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.UntrustedSigner, verifyResult.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidUntrusted, verifyResult.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, verifyResult.IntegrityStatus);
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "UntrustedSigner");
        Assert.False(verifyResult.IsDeploymentAuthorized);
        Assert.NotNull(verifyResult.Receipt);
        Assert.Null(verifyResult.Receipt.VerifiedSignerKeyId);
    }

    [Fact]
    public async Task VerifyPackageAsync_MissingSignature_ReturnsIntegrityOnlyAndNeverTrustedAndIntact()
    {
        using var trustedRsa = RSA.Create(2048);
        var trustedSigner = new FakeEphemeralPackageSigner(trustedRsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([trustedSigner.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("UnsignedPkg", out _);
        var service = new OfflinePackageVerificationService(policy, utcNowProvider: () => FixedNow);

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.IntegrityOnly, result.OverallStatus);
        Assert.NotEqual(PackageVerificationStatus.TrustedAndIntact, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Missing, result.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, result.IntegrityStatus);
        Assert.Equal(PackageTrustStatus.UnsignedManifestNotTrusted, result.ManifestTrustStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "MissingManifestSignature");
        Assert.False(result.IsDeploymentAuthorized);
    }

    [Fact]
    public async Task VerifyPackageAsync_TamperedPackageJsonBytes_ReturnsInvalidSignature()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("TamperedManifestPkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);

        // Append a single trailing space to package.json (semantically identical JSON, different exact UTF-8 bytes).
        string manifestPath = Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName);
        string originalJson = await File.ReadAllTextAsync(manifestPath);
        await File.WriteAllTextAsync(manifestPath, originalJson + " ");

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.InvalidSignature, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Invalid, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "SignatureInvalid");
        Assert.Null(result.Receipt);
    }

    [Fact]
    public async Task VerifyPackageAsync_TamperedPackageSig_ReturnsInvalidSignature()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("TamperedSigPkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        Assert.NotNull(signResult.Envelope);

        byte[] sigBytes = Convert.FromBase64String(signResult.Envelope.SignatureBase64);
        sigBytes[0] ^= 0xFF;
        var tamperedEnvelope = signResult.Envelope with { SignatureBase64 = Convert.ToBase64String(sigBytes) };
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName),
            OfflinePackageVerificationService.SerializeSignatureEnvelopeToUtf8Bytes(tamperedEnvelope));

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.InvalidSignature, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Invalid, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "SignatureInvalid");
    }

    [Fact]
    public async Task VerifyPackageAsync_UnsupportedSignatureAlgorithm_ReturnsUnsupported()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("UnsupportedAlgPkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        var badAlgEnvelope = signResult.Envelope! with { Algorithm = "RSA-PKCS1-SHA1" };
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName),
            OfflinePackageVerificationService.SerializeSignatureEnvelopeToUtf8Bytes(badAlgEnvelope));

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Unsupported, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Unsupported, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "UnsupportedSignatureAlgorithm");
    }

    [Fact]
    public async Task VerifyPackageAsync_UnsupportedSignatureSchemaVersion_ReturnsUnsupported()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("UnsupportedSchemaVerPkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        var futureEnvelope = signResult.Envelope! with { SchemaVersion = 99 };
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName),
            OfflinePackageVerificationService.SerializeSignatureEnvelopeToUtf8Bytes(futureEnvelope));

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Unsupported, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Unsupported, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "UnsupportedSignatureSchemaVersion");
    }

    [Fact]
    public async Task VerifyPackageAsync_IncorrectSignerKeyId_ReturnsInvalidSignature()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("MismatchedKeyIdPkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        var wrongKeyIdEnvelope = signResult.Envelope! with { KeyId = new string('a', 64) };
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName),
            OfflinePackageVerificationService.SerializeSignatureEnvelopeToUtf8Bytes(wrongKeyIdEnvelope));

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.InvalidSignature, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Invalid, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "SignerKeyIdMismatch");
    }

    [Fact]
    public async Task VerifyPackageAsync_EmptyTrustedSignerPolicy_FailsClosedWithUntrustedSigner()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Self-Asserted Signer", FixedNow);
        var emptyPolicy = new FakeTrustedSignerPolicyProvider([]);

        string pkgDir = CreateValidDirectoryFixture("EmptyPolicyPkg", out _);
        var service = new OfflinePackageVerificationService(emptyPolicy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.UntrustedSigner, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidUntrusted, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "EmptyTrustedSignerPolicy");
        Assert.Contains(result.Diagnostics, d => d.Code == "UntrustedSigner");
    }

    [Fact]
    public async Task VerifyPackageAsync_WeakRsaKeyBelow2048Bits_RejectedAsUnsupported()
    {
        using var weakRsa = RSA.Create(1024);
        byte[] spki = weakRsa.ExportSubjectPublicKeyInfo();
        string keyId = Convert.ToHexStringLower(SHA256.HashData(spki));
        string spkiBase64 = Convert.ToBase64String(spki);

        string pkgDir = CreateValidDirectoryFixture("WeakKeyPkg", out _);
        byte[] manifestBytes = await File.ReadAllBytesAsync(Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName));
        string manifestHash = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));
        byte[] sig = weakRsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        var envelope = new OfflinePackageSignatureEnvelope(
            OfflinePackageSignatureSchema.SchemaType,
            OfflinePackageSignatureSchema.CurrentVersion,
            OfflinePackageSignatureSchema.AlgorithmRsaPssSha256,
            keyId,
            manifestHash,
            FixedNow,
            Convert.ToBase64String(sig),
            new OfflinePackageSignerMetadata("Weak Signer", PublicKeySpkiBase64: spkiBase64));

        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName),
            OfflinePackageVerificationService.SerializeSignatureEnvelopeToUtf8Bytes(envelope));

        var policy = new FakeTrustedSignerPolicyProvider([], [new("InvalidTrustedSignerPolicyEntry", "Weak RSA key rejected in policy.", "trustedSigners[0]")]);
        var service = new OfflinePackageVerificationService(policy, utcNowProvider: () => FixedNow);

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Unsupported, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Unsupported, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "WeakSigningKeyRejected");
    }

    [Fact]
    public async Task SignPreparedPackageAsync_NeverEmbedsPrivateKeyMaterialAndNeverAutoEnrollsTrust()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Isolated Signer", FixedNow);
        var emptyPolicy = new FakeTrustedSignerPolicyProvider([]);

        string pkgDir = CreateValidDirectoryFixture("NoPrivateKeyLeakPkg", out _);
        var service = new OfflinePackageVerificationService(emptyPolicy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        var signResult = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        Assert.True(signResult.IsSuccess);

        string sigText = await File.ReadAllTextAsync(Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName));
        string manifestText = await File.ReadAllTextAsync(Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName));

        RSAParameters privateParams = rsa.ExportParameters(includePrivateParameters: true);
        string privateDBase64 = Convert.ToBase64String(privateParams.D!);
        string privatePBase64 = Convert.ToBase64String(privateParams.P!);

        Assert.DoesNotContain(privateDBase64, sigText, StringComparison.Ordinal);
        Assert.DoesNotContain(privatePBase64, sigText, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", sigText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(privateDBase64, manifestText, StringComparison.Ordinal);

        // Because emptyPolicy was never mutated by signing, post-sign verification reports ValidUntrusted / UntrustedSigner.
        Assert.NotNull(signResult.PostSignVerification);
        Assert.Equal(ManifestSignatureStatus.ValidUntrusted, signResult.PostSignVerification.SignatureStatus);
        Assert.Equal(PackageVerificationStatus.UntrustedSigner, signResult.PostSignVerification.OverallStatus);
    }

    [Fact]
    public async Task VerifyPackageAsync_ModifiedInstallerBytes_ReturnsCorrupted()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("ModifiedInstallerPkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);

        string installerPath = Path.Combine(pkgDir, "installers", "7zip.7zip", "26.05", "x64", "7z2605-x64.exe");
        byte[] bytes = await File.ReadAllBytesAsync(installerPath);
        bytes[0] ^= 0xFF; // Same file size, modified content
        await File.WriteAllBytesAsync(installerPath, bytes);

        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidTrusted, result.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "FileHashMismatch");
        Assert.Null(result.Receipt);
    }

    [Fact]
    public async Task VerifyPackageAsync_MissingInstallerFile_ReturnsIncomplete()
    {
        string pkgDir = CreateValidDirectoryFixture("MissingInstallerPkg", out _);
        string installerPath = Path.Combine(pkgDir, "installers", "7zip.7zip", "26.05", "x64", "7z2605-x64.exe");
        File.Delete(installerPath);

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Incomplete, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Incomplete, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "MissingInstallerFile");
    }

    [Fact]
    public async Task VerifyPackageAsync_WrongFileSize_ReturnsCorrupted()
    {
        string pkgDir = CreateValidDirectoryFixture("WrongSizePkg", out byte[] originalBytes);
        string installerPath = Path.Combine(pkgDir, "installers", "7zip.7zip", "26.05", "x64", "7z2605-x64.exe");
        await File.WriteAllBytesAsync(installerPath, [.. originalBytes, 0x00, 0x01]);

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "FileSizeMismatch");
    }

    [Fact]
    public async Task VerifyPackageAsync_DuplicateManifestEntries_ReturnsCorrupted()
    {
        string pkgDir = CreateValidDirectoryFixture("DuplicateManifestPkg", out byte[] installerBytes);
        string sha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));

        var fileRec = new OfflinePackageFileRecord(
            "installers/7zip.7zip/26.05/x64/7z2605-x64.exe",
            "7z2605-x64.exe",
            installerBytes.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        var manifest = CreateSampleManifest([fileRec, fileRec], []);
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "DuplicateManifestEntry");
    }

    [Fact]
    public async Task VerifyPackageAsync_CaseInsensitiveManifestPathCollision_ReturnsCorrupted()
    {
        string pkgDir = CreateValidDirectoryFixture("CaseCollisionPkg", out byte[] installerBytes);
        string sha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));

        var fileRec1 = new OfflinePackageFileRecord(
            "installers/7zip.7zip/26.05/x64/7z2605-x64.exe",
            "7z2605-x64.exe",
            installerBytes.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");
        var fileRec2 = new OfflinePackageFileRecord(
            "INSTALLERS/7ZIP.7ZIP/26.05/X64/7Z2605-X64.EXE",
            "7Z2605-X64.EXE",
            installerBytes.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        var manifest = CreateSampleManifest([fileRec1, fileRec2], []);
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "CaseInsensitivePathCollision");
    }

    [Fact]
    public async Task VerifyPackageAsync_UnmanifestedExecutableInDirectory_ReturnsCorrupted()
    {
        string pkgDir = CreateValidDirectoryFixture("UnmanifestedExePkg", out _);
        string rogueExe = Path.Combine(pkgDir, "installers", "rogue_payload.exe");
        await File.WriteAllBytesAsync(rogueExe, "MZ-unmanifested"u8.ToArray());

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "UnmanifestedExecutableRejected");
    }

    [Theory]
    [InlineData("../outside.exe", "PathTraversalRejected")]
    [InlineData("installers/../../outside.exe", "PathTraversalRejected")]
    [InlineData("C:\\Windows\\System32\\cmd.exe", "AbsolutePathRejected")]
    [InlineData("/etc/passwd", "AbsolutePathRejected")]
    [InlineData("installers/7z.exe:hidden.exe", "AlternateDataStreamRejected")]
    [InlineData("installers/CON.exe", "UnsafeRelativePath")]
    [InlineData("installers/7z.exe ", "UnsafeRelativePath")]
    [InlineData("installers/7z.exe\n", "UnsafeRelativePath")]
    public async Task VerifyPackageAsync_UnsafeManifestPaths_RejectedAsCorrupted(string unsafePath, string expectedErrorCode)
    {
        string pkgDir = CreateValidDirectoryFixture($"UnsafePath_{Guid.NewGuid():N}", out byte[] installerBytes);
        string sha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));

        var badFileRec = new OfflinePackageFileRecord(
            unsafePath,
            "7z2605-x64.exe",
            installerBytes.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        var manifest = CreateSampleManifest([badFileRec], []);
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == expectedErrorCode);
    }

    [Fact]
    public async Task VerifyPackageAsync_ValidTrustedZipPackage_ReturnsTrustedAndIntact()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted ZIP Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("ZipSourcePkg", out _);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);

        string zipPath = Path.Combine(_tempRoot, "TrustedPackage.zip");
        ZipFile.CreateFromDirectory(pkgDir, zipPath);

        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.TrustedAndIntact, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidTrusted, result.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, result.IntegrityStatus);
        Assert.False(result.IsDeploymentAuthorized);
    }

    [Fact]
    public async Task VerifyPackageAsync_ZipSlipTraversalEntry_RejectedAsCorrupted()
    {
        string zipPath = Path.Combine(_tempRoot, "ZipSlip.zip");
        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../../evil.exe");
            await using var s = entry.Open();
            await s.WriteAsync("MZ"u8.ToArray());
        }

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "ZipSlipRejected");
    }

    [Fact]
    public async Task VerifyPackageAsync_ZipDuplicateNormalizedPaths_RejectedAsCorrupted()
    {
        string zipPath = Path.Combine(_tempRoot, "ZipDuplicate.zip");
        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e1 = archive.CreateEntry("installers/app.exe");
            await using (var s1 = e1.Open())
                await s1.WriteAsync("MZ1"u8.ToArray());

            var e2 = archive.CreateEntry("INSTALLERS/APP.EXE");
            await using (var s2 = e2.Open())
                await s2.WriteAsync("MZ2"u8.ToArray());
        }

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "DuplicateZipEntryPath");
    }

    [Fact]
    public async Task VerifyPackageAsync_DirectoryJunctionReparsePointEscape_RejectedAsCorrupted()
    {
        string pkgDir = CreateValidDirectoryFixture("JunctionEscapePkg", out _);
        string targetOutsideDir = Path.Combine(_tempRoot, "OutsideTargetDir");
        Directory.CreateDirectory(targetOutsideDir);

        string junctionPath = Path.Combine(pkgDir, "installers", "junction_escape");
        string stdout;
        string stderr;
        using (var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            ArgumentList = { "/c", "mklink", "/J", junctionPath, targetOutsideDir },
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        }))
        {
            Assert.NotNull(proc);
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            Assert.True(proc.WaitForExit(5000), "Fixture setup failed: mklink /J did not exit within 5000 ms.");
            stdout = await stdoutTask;
            stderr = await stderrTask;
            Assert.True(
                proc.ExitCode == 0,
                $"Fixture setup failed: mklink /J exited with code {proc.ExitCode}. If running inside a restricted sandbox, NTFS junction creation may be blocked by the sandbox boundary. stdout='{stdout.Trim()}', stderr='{stderr.Trim()}'");
        }

        var dirInfo = new DirectoryInfo(junctionPath);
        dirInfo.Refresh();
        Assert.True(dirInfo.Exists, $"Fixture setup failed: expected junction directory '{junctionPath}' does not exist after mklink /J.");
        Assert.True((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0);

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "ReparsePointRejected");
    }

    [Fact]
    public async Task VerifyPackageAsync_ZipSymlinkReparseAttribute_RejectedAsCorrupted()
    {
        string zipPath = Path.Combine(_tempRoot, "ZipSymlink.zip");
        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("installers/symlink.exe");
            entry.ExternalAttributes = 0x400; // FILE_ATTRIBUTE_REPARSE_POINT
            await using var s = entry.Open();
            await s.WriteAsync("MZ"u8.ToArray());
        }

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "ReparsePointRejected");
    }

    [Fact]
    public async Task VerifyPackageAsync_ZipDecompressionLimitsAndBombRatio_RejectedAsCorrupted()
    {
        string pkgDir = CreateValidDirectoryFixture("ZipLimitSource", out _);
        string zipPath = Path.Combine(_tempRoot, "ZipLimit.zip");
        ZipFile.CreateFromDirectory(pkgDir, zipPath);

        var strictLimits = new OfflinePackageVerificationLimits
        {
            MaxSingleFileSizeBytes = 10 // Tiny limit so installer exceeds per-file limit
        };

        var service = new OfflinePackageVerificationService(
            new FakeTrustedSignerPolicyProvider([]),
            limits: strictLimits,
            utcNowProvider: () => FixedNow);

        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "ZipEntryExceedsMaxFileSize");
    }

    [Fact]
    public async Task VerifyPackageAsync_ZipCompressionRatioExceeded_RejectedAsCorrupted()
    {
        string zipPath = Path.Combine(_tempRoot, "ZipBombRatio.zip");
        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("installers/zeros.bin", CompressionLevel.SmallestSize);
            await using var s = entry.Open();
            // Write 256 KB of zeroes (compresses to a few hundred bytes, > 100:1 ratio)
            await s.WriteAsync(new byte[256 * 1024]);
        }

        var ratioLimits = new OfflinePackageVerificationLimits
        {
            CompressionRatioCheckThresholdBytes = 1024,
            MaxZipCompressionRatio = 50.0
        };

        var service = new OfflinePackageVerificationService(
            new FakeTrustedSignerPolicyProvider([]),
            limits: ratioLimits,
            utcNowProvider: () => FixedNow);

        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "ZipCompressionRatioExceeded");
    }

    [Fact]
    public async Task VerifyPackageAsync_ExcessiveZipEntryCount_RejectedAsCorrupted()
    {
        string zipPath = Path.Combine(_tempRoot, "TooManyEntries.zip");
        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            for (int i = 0; i < 6; i++)
            {
                var entry = archive.CreateEntry($"installers/file{i}.bin");
                await using var s = entry.Open();
                await s.WriteAsync(new byte[] { 0x01 });
            }
        }

        var limits = new OfflinePackageVerificationLimits { MaxZipEntryCount = 5 };
        var service = new OfflinePackageVerificationService(
            new FakeTrustedSignerPolicyProvider([]),
            limits: limits,
            utcNowProvider: () => FixedNow);

        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "ExcessiveZipEntryCount");
    }

    [Fact]
    public async Task VerifyPackageAsync_CorruptedZipArchive_RejectedAsCorrupted()
    {
        string zipPath = Path.Combine(_tempRoot, "Corrupted.zip");
        await File.WriteAllBytesAsync(zipPath, "NOT_A_VALID_ZIP_HEADER_BYTES"u8.ToArray());

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(zipPath);

        Assert.Equal(PackageVerificationStatus.Corrupted, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Failed, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "CorruptedZipArchive");
    }

    [Fact]
    public async Task VerifyPackageAsync_MissingBundledDependencyFile_ReturnsIncomplete()
    {
        string pkgDir = CreateValidDirectoryFixture("MissingDepPkg", out byte[] installerBytes);
        string sha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));

        var fileRec = new OfflinePackageFileRecord(
            "installers/7zip.7zip/26.05/x64/7z2605-x64.exe",
            "7z2605-x64.exe",
            installerBytes.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        var missingDep = new PackageDependencyRecord(
            PackageDependencyKind.Package,
            "Microsoft.VCRedist.2015+.x64",
            "14.0",
            IsIncludedInPackage: true,
            RelativeFilePath: "dependencies/Microsoft.VCRedist/vc_redist.x64.exe",
            Sha256: sha,
            FileSizeBytes: installerBytes.Length);

        var manifest = CreateSampleManifest([fileRec], [missingDep]);
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Incomplete, result.OverallStatus);
        Assert.Equal(FileIntegrityStatus.Incomplete, result.IntegrityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "MissingDependencyFile");
    }

    [Fact]
    public async Task VerifyPackageAsync_UnknownUpstreamProvenanceAndUnsignedInstaller_PreservedIndependently()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);
        var authenticode = new FakeAuthenticodeInspector(InstallerAuthenticodeStatus.UnsignedExecutable);

        string pkgDir = CreateValidDirectoryFixture("UnknownProvenancePkg", out byte[] installerBytes);
        string sha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));

        var fileRec = new OfflinePackageFileRecord(
            "installers/7zip.7zip/26.05/x64/7z2605-x64.exe",
            "7z2605-x64.exe",
            installerBytes.Length,
            sha,
            UpstreamExpectedSha256: null,
            ChecksumVerificationStatus.HashRecordedOnly,
            "LocalFileSha256Only");

        var manifest = CreateSampleManifest([fileRec], [], ChecksumVerificationStatus.HashRecordedOnly);
        await File.WriteAllBytesAsync(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));

        var service = new OfflinePackageVerificationService(policy, signer, authenticode, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);

        var result = await service.VerifyPackageAsync(pkgDir);

        // Package signer is trusted and files are intact, while upstream provenance is HashRecordedOnly and installer is UnsignedExecutable.
        Assert.Equal(PackageVerificationStatus.TrustedAndIntact, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidTrusted, result.SignatureStatus);
        Assert.Equal(FileIntegrityStatus.Verified, result.IntegrityStatus);
        Assert.Equal(ChecksumVerificationStatus.HashRecordedOnly, result.UpstreamProvenanceSummary);
        Assert.Single(result.FileResults);
        Assert.Equal(InstallerAuthenticodeStatus.UnsignedExecutable, result.FileResults[0].AuthenticodeResult.Status);
    }

    [Fact]
    public async Task VerifyPackageAsync_ExpiredSignerCertificate_FailsClosedWithInvalidSignature()
    {
        using var rsa = RSA.Create(2048);
        DateTimeOffset expiredBefore = FixedNow.AddDays(-30);
        DateTimeOffset expiredAfter = FixedNow.AddDays(-1);
        var signer = new FakeEphemeralPackageSigner(rsa, "Expired Signer", FixedNow, expiredBefore, expiredAfter);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);

        string pkgDir = CreateValidDirectoryFixture("ExpiredCertPkg", out _);
        // Sign using a clock when the certificate was still valid
        var signingService = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow.AddDays(-10), verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        var signResult = await signingService.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        Assert.True(signResult.IsSuccess);

        // Verify at FixedNow (after expiration)
        var verifyService = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        var result = await verifyService.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.InvalidSignature, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.Invalid, result.SignatureStatus);
        Assert.Equal(SignerCertificateValidityStatus.Expired, result.CertificateValidityStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "CertificateExpired");
    }

    [Fact]
    public async Task VerifyPackageAsync_WhenCanceled_ThrowsOperationCanceledException()
    {
        string pkgDir = CreateValidDirectoryFixture("CancelPkg", out _);
        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.VerifyPackageAsync(pkgDir, cts.Token));
    }

    [Fact]
    public async Task VerifyPackageAsync_IsStrictlyReadOnly_DoesNotMutateOrCreateFiles()
    {
        string pkgDir = CreateValidDirectoryFixture("ReadOnlyCheckPkg", out _);
        string[] filesBefore = Directory.GetFiles(pkgDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var hashesBefore = filesBefore.ToDictionary(
            p => p,
            p => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p))),
            StringComparer.OrdinalIgnoreCase);

        var service = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]), utcNowProvider: () => FixedNow);
        var result = await service.VerifyPackageAsync(pkgDir);
        Assert.Equal(FileIntegrityStatus.Verified, result.IntegrityStatus);

        string[] filesAfter = Directory.GetFiles(pkgDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(filesBefore, filesAfter);
        foreach (string file in filesAfter)
        {
            string hashAfter = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
            Assert.Equal(hashesBefore[file], hashAfter);
        }
    }

    [Fact]
    public async Task SignPreparedPackageAsync_RefusesToOverwriteExistingSignatureOrSignCorruptedPackage()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Trusted Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);
        var service = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        string pkgDir = CreateValidDirectoryFixture("OverwriteGuardPkg", out _);
        var firstSign = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        Assert.True(firstSign.IsSuccess);
        Assert.Empty(Directory.GetFiles(pkgDir, "*.tmp"));

        // Second sign attempt must refuse to overwrite existing package.sig
        var secondSign = await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        Assert.False(secondSign.IsSuccess);
        Assert.Contains(secondSign.Diagnostics, d => d.Code == "SignatureFileAlreadyExists");

        // Corrupted package must be refused before signing
        string corruptedDir = CreateValidDirectoryFixture("CorruptedSignGuardPkg", out _);
        string installerPath = Path.Combine(corruptedDir, "installers", "7zip.7zip", "26.05", "x64", "7z2605-x64.exe");
        await File.WriteAllBytesAsync(installerPath, "tampered"u8.ToArray());

        var corruptedSign = await service.SignPreparedPackageAsync(corruptedDir, signer.Identity.KeyId);
        Assert.False(corruptedSign.IsSuccess);
        Assert.Contains(corruptedSign.Diagnostics, d => d.Code == "CannotSignUnverifiedPackage");
        Assert.False(File.Exists(Path.Combine(corruptedDir, OfflinePackageSignatureSchema.SignatureFileName)));
    }

    [Fact]
    public async Task InvalidPolicyWithOtherwiseValidMatchingKey_NeverTrustsPartialEntries()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Test Signer", FixedNow);
        var invalidPolicy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()],
            [new("InvalidTrustedSignerPolicyEntry", "Another policy entry is invalid.")]);
        string path = CreateValidDirectoryFixture("InvalidPartialPolicy", out _);
        var verifier = new OfflinePackageVerificationService(invalidPolicy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        Assert.True((await verifier.SignPreparedPackageAsync(path, signer.Identity.KeyId)).IsSuccess);
        var result = await verifier.VerifyPackageAsync(path);
        Assert.Equal(PackageVerificationStatus.UntrustedSigner, result.OverallStatus);
        Assert.Equal(ManifestSignatureStatus.ValidUntrusted, result.SignatureStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "InvalidTrustedSignerPolicy");
        Assert.False(result.IsDeploymentAuthorized);
    }

    [Fact]
    public async Task DeploymentSecurityPreflight_TrustedPackagePassesOnlyTrustPrerequisites_NeverAuthorizes()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Test Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);
        string path = CreateValidDirectoryFixture("PreflightTrusted", out _);
        var verifier = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        await verifier.SignPreparedPackageAsync(path, signer.Identity.KeyId);
        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new FakePolicySecurityInspector(true));
        var result = await preflight.AnalyzeAsync(path);
        Assert.True(result.AreTrustPrerequisitesSatisfied);
        Assert.False(result.IsDeploymentAuthorized);
        Assert.Contains(result.Diagnostics, d => d.Code == "SecureExecutionBoundaryUnavailable");
        Assert.Equal(OfflineRevocationStatus.RevocationUnknownOffline, result.PackageVerification!.RevocationStatus);
    }

    [Fact]
    public async Task DeploymentSecurityPreflight_UnsafePolicyStopsBeforePackageRead()
    {
        var verifier = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]));
        var preflight = new OfflineDeploymentSecurityPreflight(verifier, new FakePolicySecurityInspector(false));
        var result = await preflight.AnalyzeAsync("not-a-package");
        Assert.Null(result.PackageVerification);
        Assert.False(result.AreTrustPrerequisitesSatisfied);
        Assert.False(result.IsDeploymentAuthorized);
        Assert.Contains(result.Diagnostics, d => d.Code == "UnprivilegedTrustPolicyMutation");
    }

    [Fact]
    public async Task VerifyPackageAsync_UntrustedSignerOmittingSpkiMetadata_FailsAsInvalidWithMissingSignerPublicKey()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Test Signer", FixedNow);
        var emptyPolicy = new FakeTrustedSignerPolicyProvider([]);
        string pkgDir = CreateValidDirectoryFixture("MissingSpkiUntrustedPkg", out _);
        var service = new OfflinePackageVerificationService(emptyPolicy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());

        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);
        string sigPath = Path.Combine(pkgDir, OfflinePackageSignatureSchema.SignatureFileName);
        byte[] manifestBytes = await File.ReadAllBytesAsync(Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName));
        string manifestSha = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));

        var strippedEnvelope = new OfflinePackageSignatureEnvelope(
            OfflinePackageSignatureSchema.SchemaType,
            OfflinePackageSignatureSchema.CurrentVersion,
            OfflinePackageSignatureSchema.AlgorithmRsaPssSha256,
            signer.Identity.KeyId,
            manifestSha,
            FixedNow,
            Convert.ToBase64String(new byte[256]),
            SignerMetadata: null);
        await File.WriteAllBytesAsync(sigPath, OfflinePackageVerificationService.SerializeSignatureEnvelopeToUtf8Bytes(strippedEnvelope));

        var result = await service.VerifyPackageAsync(pkgDir);
        Assert.Equal(ManifestSignatureStatus.Invalid, result.SignatureStatus);
        Assert.Equal(PackageVerificationStatus.InvalidSignature, result.OverallStatus);
        Assert.Contains(result.Diagnostics, d => d.Code == "MissingSignerPublicKey");
    }

    [Theory]
    [InlineData("unsigned")]
    [InlineData("untrusted")]
    [InlineData("invalid-signature")]
    [InlineData("hash-mismatch")]
    [InlineData("missing-installer")]
    [InlineData("unsupported-schema")]
    public async Task DeploymentSecurityPreflight_FailedTrustOrIntegrityBlocks(string failure)
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Test Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider(failure == "untrusted" ? [] : [signer.ToTrustedSignerEntry()]);
        string path = CreateValidDirectoryFixture("PreflightFailure", out _);
        var verifier = new OfflinePackageVerificationService(policy, signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        if (failure != "unsigned")
            await verifier.SignPreparedPackageAsync(path, signer.Identity.KeyId);
        string installer = Path.Combine(path, "installers/7zip.7zip/26.05/x64/7z2605-x64.exe");
        if (failure == "hash-mismatch")
            await File.WriteAllTextAsync(installer, "substituted bytes");
        if (failure == "missing-installer")
            File.Delete(installer);
        if (failure is "invalid-signature" or "unsupported-schema")
        {
            string manifestPath = Path.Combine(path, "package.json");
            string json = await File.ReadAllTextAsync(manifestPath);
            await File.WriteAllTextAsync(manifestPath, failure == "invalid-signature" ? json + " " :
                json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 999", StringComparison.Ordinal));
        }
        var result = await new OfflineDeploymentSecurityPreflight(verifier, new FakePolicySecurityInspector(true)).AnalyzeAsync(path);
        Assert.False(result.AreTrustPrerequisitesSatisfied);
        Assert.False(result.IsDeploymentAuthorized);
        Assert.Contains(result.Diagnostics, d => d.Code == "DeploymentTrustPrerequisitesFailed");
    }

    [Fact]
    public async Task DeploymentSecurityPreflight_RechecksBytesAndPolicyOnEveryAnalysis()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "Test Signer", FixedNow);
        var verifier = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]),
            signer, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        string path = CreateValidDirectoryFixture("PreflightFresh", out _);
        await verifier.SignPreparedPackageAsync(path, signer.Identity.KeyId);
        var security = new FakePolicySecurityInspector(true);
        var preflight = new OfflineDeploymentSecurityPreflight(verifier, security);
        Assert.True((await preflight.AnalyzeAsync(path)).AreTrustPrerequisitesSatisfied);
        string installerPath = Path.Combine(path, "installers/7zip.7zip/26.05/x64/7z2605-x64.exe");
        byte[] substituted = await File.ReadAllBytesAsync(installerPath);
        substituted[^1] ^= 0xff; // Same length, different bytes after an earlier successful verification.
        await File.WriteAllBytesAsync(installerPath, substituted);
        var changed = await preflight.AnalyzeAsync(path);
        Assert.False(changed.AreTrustPrerequisitesSatisfied);
        Assert.Equal(2, security.CallCount);
        Assert.False(changed.IsDeploymentAuthorized);
    }

    [Fact]
    public async Task DeploymentSecurityPreflight_CancellationStopsBeforeAssessment()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var security = new FakePolicySecurityInspector(true);
        var verifier = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OfflineDeploymentSecurityPreflight(verifier, security).AnalyzeAsync("unused", cts.Token));
        Assert.Equal(0, security.CallCount);
    }

    [Fact]
    public async Task VerifyPackageAsync_ManifestFileNameWithTrailingWhitespace_IsRejectedFailClosed()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);
        var authenticode = new FakeAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown);

        string pkgDir = CreateValidDirectoryFixture("WhitespaceFileNamePkg", out _);
        string manifestPath = Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName);
        string rawManifest = await File.ReadAllTextAsync(manifestPath);
        string tamperedManifest = rawManifest.Replace("\"fileName\": \"7z2605-x64.exe\"", "\"fileName\": \"7z2605-x64.exe \"");
        Assert.NotEqual(rawManifest, tamperedManifest);
        await File.WriteAllTextAsync(manifestPath, tamperedManifest);

        var service = new OfflinePackageVerificationService(policy, signer, authenticode, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);

        var verifyResult = await service.VerifyPackageAsync(pkgDir);

        Assert.Equal(PackageVerificationStatus.Corrupted, verifyResult.OverallStatus);
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "MismatchedManifestFileName");
        Assert.False(verifyResult.IsDeploymentAuthorized);
    }

    [Fact]
    public async Task VerifyPackageAsync_MalformedContainerTypes_FailValidation()
    {
        using var rsa = RSA.Create(2048);
        var signer = new FakeEphemeralPackageSigner(rsa, "WinForge Release Signer", FixedNow);
        var policy = new FakeTrustedSignerPolicyProvider([signer.ToTrustedSignerEntry()]);
        var authenticode = new FakeAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown);

        string pkgDir = CreateValidDirectoryFixture("BadContainersPkg", out _);
        string manifestPath = Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName);
        string rawManifest = await File.ReadAllTextAsync(manifestPath);

        string tampered = rawManifest.Replace("\"bundledRuntime\": null", "\"bundledRuntime\": \"not-an-object\"");
        Assert.NotEqual(rawManifest, tampered);
        Assert.Contains("\"bundledRuntime\": \"not-an-object\"", tampered);
        await File.WriteAllTextAsync(manifestPath, tampered);

        var service = new OfflinePackageVerificationService(policy, signer, authenticode, utcNowProvider: () => FixedNow, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
        await service.SignPreparedPackageAsync(pkgDir, signer.Identity.KeyId);

        var verifyResult = await service.VerifyPackageAsync(pkgDir);
        Assert.NotEqual(PackageVerificationStatus.TrustedAndIntact, verifyResult.OverallStatus);
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "MalformedManifestField");

        // Also test non-boolean "isBlocking": "true" in package limitations fails validation closed.
        string badBlockingPkgDir = CreateValidDirectoryFixture("BadIsBlockingPkg", out _);
        string badBlockingManifestPath = Path.Combine(badBlockingPkgDir, OfflineDeploymentPackageSchema.ManifestFileName);
        string badBlockingRaw = await File.ReadAllTextAsync(badBlockingManifestPath);
        string badBlockingTampered = badBlockingRaw.Replace("\"isBlocking\": false", "\"isBlocking\": \"true\"");
        if (badBlockingTampered == badBlockingRaw)
            badBlockingTampered = badBlockingRaw.Replace("\"isBlocking\": true", "\"isBlocking\": \"true\"");
        Assert.NotEqual(badBlockingRaw, badBlockingTampered);
        await File.WriteAllTextAsync(badBlockingManifestPath, badBlockingTampered);

        await service.SignPreparedPackageAsync(badBlockingPkgDir, signer.Identity.KeyId);
        var badBlockingResult = await service.VerifyPackageAsync(badBlockingPkgDir);
        Assert.NotEqual(PackageVerificationStatus.TrustedAndIntact, badBlockingResult.OverallStatus);
        Assert.Contains(badBlockingResult.Diagnostics, d => d.Code == "InvalidPackageLimitation");
    }

    [Theory]
    [InlineData(@"\\attacker\share\pkg")]
    [InlineData(@"\\?\C:\pkg")]
    [InlineData(@"C:\temp\pkg:stream")]
    public async Task VerifyAndSign_UncDeviceOrAlternateDataStreamPaths_RejectedFailClosedWithoutIo(string unsafePath)
    {
        var verifier = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]));
        var verifyResult = await verifier.VerifyPackageAsync(unsafePath);
        Assert.NotEqual(PackageVerificationStatus.TrustedAndIntact, verifyResult.OverallStatus);
        Assert.Contains(verifyResult.Diagnostics, d => d.Code == "InvalidPackagePath");

        var signResult = await verifier.SignPreparedPackageAsync(unsafePath, "key-1");
        Assert.False(signResult.IsSuccess);
        Assert.Contains(signResult.Diagnostics, d => d.Code == "InvalidPackagePath");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyPackageAsync_MalformedUnicodeUsesManifestAndSignatureDiagnostics(bool invalidPropertyName)
    {
        byte[] malformed = invalidPropertyName
            ? [.. "{\""u8, 0xc3, .. "\":0}"u8]
            : """{"schemaType":"\uD800"}"""u8.ToArray();
        var verifier = new OfflinePackageVerificationService(new FakeTrustedSignerPolicyProvider([]));
        string invalidManifest = CreateValidDirectoryFixture("InvalidUnicodeManifest", out _);
        await File.WriteAllBytesAsync(Path.Combine(invalidManifest, OfflineDeploymentPackageSchema.ManifestFileName), malformed);

        OfflinePackageVerificationResult manifestResult = await verifier.VerifyPackageAsync(invalidManifest);

        Assert.Equal(PackageVerificationStatus.Corrupted, manifestResult.OverallStatus);
        Assert.Contains(manifestResult.Diagnostics, d => d.Code == "MalformedManifestJson");

        string invalidSignature = CreateValidDirectoryFixture("InvalidUnicodeSignature", out _);
        await File.WriteAllBytesAsync(Path.Combine(invalidSignature, OfflinePackageSignatureSchema.SignatureFileName), malformed);

        OfflinePackageVerificationResult signatureResult = await verifier.VerifyPackageAsync(invalidSignature);

        Assert.Equal(ManifestSignatureStatus.Invalid, signatureResult.SignatureStatus);
        Assert.Contains(signatureResult.Diagnostics, d => d.Code == "MalformedSignatureEnvelope");
    }

    private sealed class FakePolicySecurityInspector(bool passes) : ITrustedSignerPolicySecurityInspector
    {
        public int CallCount { get; private set; }
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult(new TrustedSignerPolicySecurityResult(passes, passes ? [] :
                [new("UnprivilegedTrustPolicyMutation", "Unsafe fake policy ACL.")]));
        }
    }

    private string CreateValidDirectoryFixture(string folderName, out byte[] installerBytes)
    {
        string pkgDir = Path.Combine(_tempRoot, folderName);
        string installerRelPath = "installers/7zip.7zip/26.05/x64/7z2605-x64.exe";
        string installerFullPath = Path.Combine(pkgDir, installerRelPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(installerFullPath)!);

        installerBytes = Encoding.UTF8.GetBytes($"MZ-FAKE-7ZIP-INSTALLER-{folderName}-PAYLOAD");
        File.WriteAllBytes(installerFullPath, installerBytes);

        string sha = Convert.ToHexStringLower(SHA256.HashData(installerBytes));
        var fileRecord = new OfflinePackageFileRecord(
            installerRelPath,
            "7z2605-x64.exe",
            installerBytes.Length,
            sha,
            sha,
            ChecksumVerificationStatus.UpstreamHashVerified,
            "WinGetManifestSha256");

        OfflineDeploymentPackageManifest manifest = CreateSampleManifest([fileRecord], []);
        byte[] manifestBytes = OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest);
        File.WriteAllBytes(Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName), manifestBytes);
        return pkgDir;
    }

    private static OfflineDeploymentPackageManifest CreateSampleManifest(
        IReadOnlyList<OfflinePackageFileRecord> files,
        IReadOnlyList<PackageDependencyRecord> dependencies,
        ChecksumVerificationStatus pkgChecksumStatus = ChecksumVerificationStatus.UpstreamHashVerified)
    {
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
            Files: files,
            Dependencies: dependencies,
            ChecksumVerificationStatus: pkgChecksumStatus,
            ReadinessStatus: OfflineReadinessStatus.CandidateNotProvenOfflineReady,
            Limitations:
            [
                new PackageLimitation(
                    PackageLimitationKind.OfflineInstallNotProven,
                    "Downloading an installer does not by itself prove complete offline installability on the target PC.")
            ],
            CatalogResolvedAtUtc: FixedNow,
            DownloadedAtUtc: FixedNow);

        return new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            FixedNow,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.19045.0", "x64"),
            BundledRuntime: null,
            Packages: [entry]);
    }

    private sealed class FakeTrustedSignerPolicyProvider(
        IReadOnlyList<TrustedSignerEntry> signers,
        IReadOnlyList<OfflineInventoryDiagnostic>? diagnostics = null) : ITrustedSignerPolicyProvider
    {
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new TrustedSignerPolicyLoadResult(
                IsValid: (diagnostics?.Count ?? 0) == 0,
                SourceDescription: "InMemoryTestPolicy",
                TrustedSigners: signers,
                Diagnostics: diagnostics ?? []));
        }
    }

    private sealed class FakeEphemeralPackageSigner : IOfflinePackageSigner
    {
        private readonly RSA _rsa;
        private readonly DateTimeOffset _signedAtUtc;

        public FakeEphemeralPackageSigner(
            RSA rsa,
            string displayName,
            DateTimeOffset signedAtUtc,
            DateTimeOffset? notBeforeUtc = null,
            DateTimeOffset? notAfterUtc = null)
        {
            _rsa = rsa;
            _signedAtUtc = signedAtUtc;
            byte[] spki = rsa.ExportSubjectPublicKeyInfo();
            string keyId = Convert.ToHexStringLower(SHA256.HashData(spki));
            Identity = new SigningKeyIdentity(
                keyId,
                displayName,
                Convert.ToBase64String(spki),
                CertificateThumbprint: null,
                NotBeforeUtc: notBeforeUtc ?? signedAtUtc.AddDays(-1),
                NotAfterUtc: notAfterUtc ?? signedAtUtc.AddDays(365));
        }

        public SigningKeyIdentity Identity { get; }

        public TrustedSignerEntry ToTrustedSignerEntry() =>
            new(
                Identity.KeyId,
                Identity.PublicKeySpkiBase64,
                Identity.DisplayName,
                Identity.NotBeforeUtc,
                Identity.NotAfterUtc,
                Identity.CertificateThumbprint);

        public Task<IReadOnlyList<SigningKeyIdentity>> GetAvailableSigningIdentitiesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SigningKeyIdentity>>([Identity]);

        public Task<OfflinePackageSignatureEnvelope> SignManifestBytesAsync(
            ReadOnlyMemory<byte> exactManifestUtf8Bytes,
            string selectedKeyId,
            CancellationToken cancellationToken = default)
        {
            if (!string.Equals(selectedKeyId, Identity.KeyId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unknown signing key.");

            string manifestHash = Convert.ToHexStringLower(SHA256.HashData(exactManifestUtf8Bytes.Span));
            byte[] sig = _rsa.SignData(exactManifestUtf8Bytes.Span, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

            return Task.FromResult(new OfflinePackageSignatureEnvelope(
                OfflinePackageSignatureSchema.SchemaType,
                OfflinePackageSignatureSchema.CurrentVersion,
                OfflinePackageSignatureSchema.AlgorithmRsaPssSha256,
                Identity.KeyId,
                manifestHash,
                _signedAtUtc,
                Convert.ToBase64String(sig),
                new OfflinePackageSignerMetadata(
                    Identity.DisplayName,
                    Identity.CertificateThumbprint,
                    Identity.NotBeforeUtc,
                    Identity.NotAfterUtc,
                    Identity.PublicKeySpkiBase64)));
        }
    }

    private sealed class FakeAuthenticodeInspector(InstallerAuthenticodeStatus status) : IInstallerAuthenticodeInspector
    {
        public Task<InstallerAuthenticodeInspectResult> InspectFileHandleAsync(
            Microsoft.Win32.SafeHandles.SafeFileHandle fileHandle, string fullFilePath, CancellationToken cancellationToken = default) =>
            InspectFileAsync(fullFilePath, cancellationToken);

        public Task<InstallerAuthenticodeInspectResult> InspectFileAsync(string fullFilePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InstallerAuthenticodeInspectResult(
                status,
                PublisherDisplayName: status == InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown ? "Igor Pavlov" : null,
                RevocationStatus: OfflineRevocationStatus.RevocationUnknownOffline));
    }

    [Fact]
    public async Task VerifyAsync_RejectsDuplicateJsonKeys_MalformedSignerDates_ConinDosName_AndZipHierarchyConflict()
    {
        // 1. Duplicate JSON property in signature envelope fails closed.
        string dupSigJson = """{"schemaType":"WinForge.OfflinePackageSignature","schemaType":"WinForge.OfflinePackageSignature","schemaVersion":1,"algorithm":"RSA-PSS-SHA256","keyId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","manifestSha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","signedAtUtc":"2026-12-01T00:00:00Z","signatureBase64":"AAAA"}""";
        Assert.False(OfflinePackageVerificationService.TryParseSignatureEnvelope(
            Encoding.UTF8.GetBytes(dupSigJson),
            32,
            out _,
            out _,
            out OfflineInventoryDiagnostic? dupSigDiag));
        Assert.Equal("MalformedSignatureEnvelope", dupSigDiag?.Code);

        // 2. Malformed non-null signerMetadata.notBeforeUtc fails closed.
        string badDateSigJson = """{"schemaType":"WinForge.OfflinePackageSignature","schemaVersion":1,"algorithm":"RSA-PSS-SHA256","keyId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","manifestSha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","signedAtUtc":"2026-12-01T00:00:00Z","signatureBase64":"AAAA","signerMetadata":{"notBeforeUtc":"not-a-date"}}""";
        Assert.False(OfflinePackageVerificationService.TryParseSignatureEnvelope(
            Encoding.UTF8.GetBytes(badDateSigJson),
            32,
            out _,
            out _,
            out OfflineInventoryDiagnostic? badDateDiag));
        Assert.Equal("MalformedSignatureEnvelope", badDateDiag?.Code);

        // 3. Duplicate JSON property in package.json fails closed.
        string dupManifestDir = CreateValidDirectoryFixture("dup-manifest-json", out _);
        string manifestPath = Path.Combine(dupManifestDir, OfflineDeploymentPackageSchema.ManifestFileName);
        await File.WriteAllTextAsync(manifestPath, """{"schemaType":"WinForge.OfflineDeploymentPackage","schemaType":"WinForge.OfflineDeploymentPackage"}""");

        var svc = new OfflinePackageVerificationService(
            new FakeTrustedSignerPolicyProvider([]),
            authenticodeInspector: new FakeAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown));

        OfflinePackageVerificationResult dupManifestRes = await svc.VerifyPackageAsync(dupManifestDir);
        Assert.Equal(PackageVerificationStatus.Corrupted, dupManifestRes.OverallStatus);
        Assert.Contains(dupManifestRes.Diagnostics, d => d.Code == "MalformedManifestJson");

        // 4. Reserved CONIN$ segment in ZIP archive is rejected.
        string coninZipPath = Path.Combine(_tempRoot, "conin-reserved.zip");
        using (var archive = ZipFile.Open(coninZipPath, ZipArchiveMode.Create))
        {
            var e1 = archive.CreateEntry("package.json");
            using (var sw = new StreamWriter(e1.Open()))
                sw.Write("{}");
            var bad = archive.CreateEntry("installers/CONIN$.exe");
            using (var sw = new StreamWriter(bad.Open()))
                sw.Write("payload");
        }

        OfflinePackageVerificationResult coninZipRes = await svc.VerifyPackageAsync(coninZipPath);
        Assert.Equal(PackageVerificationStatus.Corrupted, coninZipRes.OverallStatus);
        Assert.Contains(coninZipRes.Diagnostics, d => d.Code == "UnsafeRelativePath");

        // 5. Conflicting ZIP hierarchy ('foo' file alongside 'foo/bar') is rejected.
        string zipPath = Path.Combine(_tempRoot, "hierarchy-conflict.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e1 = archive.CreateEntry("package.json");
            using (var sw = new StreamWriter(e1.Open()))
                sw.Write("{}");
            var f = archive.CreateEntry("foo");
            using (var sw = new StreamWriter(f.Open()))
                sw.Write("file");
            var nested = archive.CreateEntry("foo/bar");
            using (var sw = new StreamWriter(nested.Open()))
                sw.Write("nested");
        }

        OfflinePackageVerificationResult conflictZipRes = await svc.VerifyPackageAsync(zipPath);
        Assert.Equal(PackageVerificationStatus.Corrupted, conflictZipRes.OverallStatus);
        Assert.Contains(conflictZipRes.Diagnostics, d => d.Code == "CorruptedZipArchive");
    }
}
