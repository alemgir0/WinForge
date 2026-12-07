using System.IO;
using System.Security.Cryptography;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class SecureOfflinePackageStagingServiceTests
{
    [Fact]
    public async Task FreshSourceAndProtectedCopyAreVerified_WithoutGrantingExecution()
    {
        using var fixture = new Fixture();
        await fixture.SignAsync();
        var result = await fixture.Service.StageAsync(fixture.Source);
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
        Assert.False(result.Assessment.IsDeploymentAuthorized);
        Assert.Equal(2, fixture.PolicyChecks);
        Assert.Equal(1, fixture.StageCalls);
        var deployment = await new OfflineDeploymentSecurityPreflight(fixture.Verifier, fixture).AnalyzeAsync(result.Lease!.DirectoryPath);
        Assert.True(deployment.AreTrustPrerequisitesSatisfied);
        Assert.False(deployment.IsDeploymentAuthorized); // Milestone 040 gate remains unchanged.
        await result.Lease.DisposeAsync();
        Assert.Equal(1, fixture.CleanupCalls);
    }

    [Theory]
    [InlineData("UnprivilegedTrustPolicyMutation")]
    [InlineData("TrustPolicyReparsePointRejected")]
    public async Task PolicyBoundaryFailure_StopsBeforeCopyAndNeverRepairs(string diagnostic)
    {
        using var fixture = new Fixture { SecurityFailure = diagnostic };
        await fixture.SignAsync();
        var result = await fixture.Service.StageAsync(fixture.Source);
        Assert.Equal(SecureStagingStatus.UnsafeAcl, result.Assessment.Status);
        Assert.Contains(result.Assessment.Diagnostics, d => d.Code == diagnostic);
        Assert.Equal(0, fixture.StageCalls);
        Assert.Null(result.Lease);
    }

    [Theory]
    [InlineData("unsigned")]
    [InlineData("untrusted")]
    [InlineData("invalid-policy")]
    [InlineData("invalid-signature")]
    [InlineData("corrupted")]
    public async Task UntrustedUsbOrInvalidContent_NeverReachesStaging(string failure)
    {
        using var fixture = new Fixture();
        if (failure != "unsigned") await fixture.SignAsync();
        if (failure == "untrusted") fixture.KeyTrusted = false;
        if (failure == "invalid-policy") fixture.PolicyValid = false;
        if (failure == "invalid-signature") await File.AppendAllTextAsync(Path.Combine(fixture.Source, "package.json"), " ");
        if (failure == "corrupted") await File.WriteAllTextAsync(Path.Combine(fixture.Source, "payload.bin"), "changed");
        var result = await fixture.Service.StageAsync(fixture.Source);
        Assert.Equal(SecureStagingStatus.ValidationFailed, result.Assessment.Status);
        Assert.Equal(0, fixture.StageCalls);
        Assert.False(result.Assessment.IsDeploymentAuthorized);
    }

    [Theory]
    [InlineData("payload")]
    [InlineData("manifest")]
    [InlineData("policy")]
    public async Task AfterCopyTrustOrContentChange_IsRejectedAndCleaned(string change)
    {
        using var fixture = new Fixture();
        await fixture.SignAsync();
        fixture.AfterCopy = () =>
        {
            if (change == "payload") File.WriteAllText(Path.Combine(fixture.Destination, "payload.bin"), "tampered");
            if (change == "manifest") File.AppendAllText(Path.Combine(fixture.Destination, "package.json"), " ");
            if (change == "policy") fixture.KeyTrusted = false;
        };
        var result = await fixture.Service.StageAsync(fixture.Source);
        Assert.Equal(SecureStagingStatus.ValidationFailed, result.Assessment.Status);
        Assert.Equal(1, fixture.CleanupCalls);
        Assert.Null(result.Lease);
        Assert.False(result.Assessment.IsDeploymentAuthorized);
    }

    [Fact]
    public async Task CancellationAfterCopy_ReleasesLease()
    {
        using var fixture = new Fixture();
        using var cts = new CancellationTokenSource();
        await fixture.SignAsync();
        fixture.AfterCopy = cts.Cancel;
        var result = await fixture.Service.StageAsync(fixture.Source, cts.Token);
        Assert.Equal(SecureStagingStatus.Cancelled, result.Assessment.Status);
        Assert.Equal(1, fixture.CleanupCalls);
        Assert.Null(result.Lease);
    }

    [Fact]
    public async Task ZipExtractionIsExplicitlyUnsupported()
    {
        using var fixture = new Fixture();
        var result = await fixture.Service.StageAsync(Path.Combine(fixture.Source, "package.zip"));
        Assert.Equal(SecureStagingStatus.UnsupportedSecurityBoundary, result.Assessment.Status);
        Assert.Equal(0, fixture.StageCalls);
    }

    // This filesystem provider is intentionally fake. Actual Windows ACL enforcement is tested
    // separately under the dedicated opt-in; these cases exercise the signed-package orchestration.
    private sealed class Fixture : IDisposable, ITrustedSignerPolicyProvider, IOfflinePackageSigner,
        ITrustedSignerPolicySecurityInspector, ISecureDeploymentStagingProvider
    {
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_040A_module_{Guid.NewGuid():N}");
        private readonly TrustedSignerEntry _key;
        public string Source => Path.Combine(_tempRoot, "source");
        public string Destination => Path.Combine(_tempRoot, "copy");
        public bool KeyTrusted = true, PolicyValid = true;
        public string? SecurityFailure;
        public Action? AfterCopy;
        public int PolicyChecks, StageCalls, CleanupCalls;
        public OfflinePackageVerificationService Verifier { get; }
        public SecureOfflinePackageStagingService Service => new(Verifier, this, this);
        public Fixture()
        {
            byte[] spki = _rsa.ExportSubjectPublicKeyInfo();
            _key = new(Convert.ToHexStringLower(SHA256.HashData(spki)), Convert.ToBase64String(spki), "Test-only ephemeral signer");
            Verifier = new(this, this, verifiedFileSystem: new FixtureVerifiedPackageFileSystem());
            Directory.CreateDirectory(Source);
            byte[] bytes = "inert fixture only"u8.ToArray();
            File.WriteAllBytes(Path.Combine(Source, "payload.bin"), bytes);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            var entry = new OfflinePackageManifestEntry("7zip.7zip", "Fixture", null,
                new("Microsoft.Winget.Source_8wekyb3d8bbwe", "winget", "Microsoft.PreIndexed.Package"), "1.0", "x64", "x64",
                "msi", InstallationScope.Machine, null, "10.0.19045.0",
                [new("payload.bin", "payload.bin", bytes.Length, hash, hash, ChecksumVerificationStatus.UpstreamHashVerified, "WinGetManifestSha256")],
                [], ChecksumVerificationStatus.UpstreamHashVerified, OfflineReadinessStatus.CandidateNotProvenOfflineReady, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            var manifest = new OfflineDeploymentPackageManifest(OfflineDeploymentPackageSchema.SchemaType, 1, DateTimeOffset.UtcNow,
                new("WinForge", 1), PackageTrustStatus.UnsignedManifestNotTrusted, OfflineDeploymentPackageSchema.TrustNotice,
                new("Windows", "10.0.19045.0", "x64"), null, [entry]);
            File.WriteAllBytes(Path.Combine(Source, "package.json"), OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));
        }
        public async Task SignAsync() => Assert.True((await Verifier.SignPreparedPackageAsync(Source, _key.KeyId)).IsSuccess);
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new TrustedSignerPolicyLoadResult(PolicyValid, "in-memory test policy", KeyTrusted ? [_key] : [], []));
        }
        public Task<IReadOnlyList<SigningKeyIdentity>> GetAvailableSigningIdentitiesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SigningKeyIdentity>>([]);
        public Task<OfflinePackageSignatureEnvelope> SignManifestBytesAsync(ReadOnlyMemory<byte> bytes, string selectedKeyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OfflinePackageSignatureEnvelope(OfflinePackageSignatureSchema.SchemaType, 1,
                OfflinePackageSignatureSchema.AlgorithmRsaPssSha256, _key.KeyId, Convert.ToHexString(SHA256.HashData(bytes.Span)),
                DateTimeOffset.UtcNow, Convert.ToBase64String(_rsa.SignData(bytes.Span, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)),
                new(PublicKeySpkiBase64: _key.PublicKeySpkiBase64)));
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PolicyChecks++;
            return Task.FromResult(new TrustedSignerPolicySecurityResult(SecurityFailure is null,
                SecurityFailure is null ? [] : [new(SecurityFailure, "Fake policy security failure.")]));
        }
        public Task<SecureStagingResult> StageAsync(SecureStagingRequest request, CancellationToken cancellationToken = default)
        {
            StageCalls++;
            Directory.CreateDirectory(Destination);
            foreach (var file in request.Files) File.Copy(Path.Combine(request.SourceDirectory, file.RelativePath), Path.Combine(Destination, file.RelativePath));
            AfterCopy?.Invoke();
            return Task.FromResult(new SecureStagingResult(new(SecureStagingStatus.SecureStagingAvailable, []), new FakeLease(this)));
        }
        private sealed class FakeLease(Fixture fixture) : ISecureDeploymentStagingLease
        {
            public string DirectoryPath => fixture.Destination;
            public IReadOnlyList<StagedFileIdentity> Files => [];
            public Task<SecureStagingAssessment> RevalidateAsync(CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(new SecureStagingAssessment(SecureStagingStatus.SecureStagingAvailable, []));
            }
            public Task<SecureStagingAssessment> CleanupAsync()
            {
                fixture.CleanupCalls++;
                return Task.FromResult(new SecureStagingAssessment(SecureStagingStatus.CleanedUp, []));
            }
            public async ValueTask DisposeAsync() => await CleanupAsync();
        }
        public void Dispose()
        {
            _rsa.Dispose();
            // Only this exact GUID-named test directory is created/deleted by the fixture.
            Directory.Delete(_tempRoot, true);
        }
    }
}
