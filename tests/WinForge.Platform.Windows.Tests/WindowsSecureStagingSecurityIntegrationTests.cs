using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;
using WinForge.Platform.Windows.Apps;
using WinForge.Platform.Windows.Tests.Security;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class StagingSecurityFactAttribute : FactAttribute
{
    public const string OptIn = "WINFORGE_RUN_STAGING_SECURITY_TESTS";
    public StagingSecurityFactAttribute(bool requiresAdministrator = true, bool requiresSeparateUser = false, bool requiresLinkedToken = false)
    {
        Skip = StagingSecurityVmEnvironment.SkipReason(requiresAdministrator, requiresSeparateUser, requiresLinkedToken);
    }
}

public sealed class WindowsSecureStagingSecurityIntegrationTests(ITestOutputHelper output)
{
    [StagingSecurityFact(false)]
    [Trait("Category", "StagingSecurity")]
    public void RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames()
    {
        using var lab = StagingSecurityVmEnvironment.GuardLab();
        string directory = Path.Combine(StagingSecurityVmEnvironment.ScratchParent, $"WinForge_040A_handles_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "inert.bin");
        File.WriteAllBytes(file, "inert test payload"u8.ToArray());
        try
        {
            var fs = new WindowsSecureStagingFileSystem();
            using var pin = fs.Open(file, false);
            var initial = pin.Inspect();
            using var reopened = fs.Open(file, false);
            Assert.Equal(initial.Identity, reopened.Inspect().Identity);
            Assert.Equal(1u, initial.LinkCount);
            AssertSharingViolation(() => File.WriteAllText(file, "substitute"));
            AssertSharingViolation(() => File.Delete(file));
            AssertSharingViolation(() => File.Move(file, Path.Combine(directory, "renamed.bin")));
            Assert.Equal(initial.Identity, pin.Inspect().Identity);
        }
        finally { File.Delete(file); Directory.Delete(directory); }
    }

    [StagingSecurityFact(false)]
    [Trait("Category", "StagingSecurity")]
    public void RealHardlinkAlias_IsDetectedThroughHandleMetadata()
    {
        using var lab = StagingSecurityVmEnvironment.GuardLab();
        string directory = Path.Combine(StagingSecurityVmEnvironment.ScratchParent, $"WinForge_040A_hardlink_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "inert.bin"), alias = Path.Combine(directory, "alias.bin");
        File.WriteAllBytes(file, "inert test payload"u8.ToArray());
        try
        {
            if (!CreateHardLinkW(alias, file, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var fs = new WindowsSecureStagingFileSystem();
            using var first = fs.Open(file, false);
            using var second = fs.Open(alias, false);
            var snapshot = first.Inspect();
            Assert.Equal(snapshot.Identity, second.Inspect().Identity);
            Assert.Equal(2u, snapshot.LinkCount);
            var failure = Assert.Throws<StagingBoundaryException>(() => WindowsSecureDeploymentStagingProvider.CheckObject(snapshot, false));
            Assert.Equal("HardlinkAliasRejected", failure.Code);
        }
        finally { File.Delete(alias); File.Delete(file); Directory.Delete(directory); }
    }

    [StagingSecurityFact(false)]
    [Trait("Category", "StagingSecurity")]
    public async Task RealUserWritableTemporaryRoot_IsRejectedWithoutRepair()
    {
        using var lab = StagingSecurityVmEnvironment.GuardLab();
        string directory = Path.Combine(StagingSecurityVmEnvironment.ScratchParent, $"WinForge_040A_unsafe_{Guid.NewGuid():N}");
        string sid = StagingSecurityTestNative.CurrentContext().UserSid;
        var identity = StagingSecurityTestNative.CreateDirectoryWithAcl(directory, StagingSecurityTestNative.WritableSddl(sid));
        try
        {
            byte[] before = new DirectoryInfo(directory).GetAccessControl().GetSecurityDescriptorBinaryForm();
            var result = await new WindowsSecureDeploymentStagingProvider(directory).StageAsync(
                new(@"C:\not-a-source", [new("inert.bin", 1, new string('0', 64))]));
            Assert.NotEqual(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
            Assert.Null(result.Lease);
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
            Assert.Equal(before, new DirectoryInfo(directory).GetAccessControl().GetSecurityDescriptorBinaryForm());
        }
        finally { StagingSecurityTestNative.DeleteExact(directory, new HashSet<StagingObjectIdentity> { identity }); }
    }

    [StagingSecurityFact]
    [Trait("Category", "StagingSecurity")]
    public void RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose()
    {
        using var lab = StagingSecurityVmEnvironment.GuardLab();
        var fs = new WindowsSecureStagingFileSystem();
        string sid = StagingSecurityTestNative.CurrentContext().UserSid;
        StagingAccessEvidence.EmitContext(nameof(RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose),
            "ElevatedAdministratorWritableSharingControl", StagingSecurityTestNative.CurrentContext(), output);
        foreach (string mode in new[] { "MetadataOnly", "ProductionGuard", "ListWithDeleteSharing" })
        foreach (bool pinChild in new[] { false, true })
        {
            using var resources = new StagingAccessEvidence.FixtureResources();
            string root = Path.Combine(StagingSecurityVmEnvironment.ScratchParent, $"WinForge_040A_sharing_{Guid.NewGuid():N}");
            resources.AddDirectory(root, StagingSecurityTestNative.WritableSddl(sid));
            using var rootGuard = fs.Open(root, true);
            string directory = Path.Combine(root, "directory"), alternate = Path.Combine(root, "renamed");
            resources.AddDirectory(directory, StagingSecurityTestNative.WritableSddl(sid));
            string file = Path.Combine(directory, "inert.bin");
            resources.AddInheritedFile(file);
            var before = StagingAccessEvidence.Observe(file);
            var directoryBefore = ObserveDirectory(directory);

            NativeAccessResult Attempt(string operation, bool reverse = false)
            {
                var result = StagingSecurityTestNative.Attempt(operation, file, reverse ? alternate : directory,
                    reverse ? directory : alternate, sid, root);
                // Record relocated OWNED identities before asserting, including unexpected successful attacks.
                resources.ObserveKnown(alternate, result);
                resources.ObserveKnown(Path.Combine(alternate, "inert.bin"), result);
                output.WriteLine(JsonSerializer.Serialize(new { TestName = nameof(RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose),
                    Mode = mode, PinChild = pinChild, Operation = operation, Reverse = reverse, Result = result }));
                return result;
            }
            void AssertState()
            {
                Assert.Equal(before, StagingAccessEvidence.Observe(file));
                Assert.Equal(directoryBefore, ObserveDirectory(directory));
                Assert.False(Directory.Exists(alternate));
            }
            void AssertPositiveControls()
            {
                AssertNativeSuccess(Attempt("OpenDeleteParent"));
                AssertNativeSuccess(Attempt("RenameParent"));
                Assert.Equal(before, StagingAccessEvidence.Observe(Path.Combine(alternate, "inert.bin")));
                Assert.Equal(directoryBefore, ObserveDirectory(alternate));
                AssertNativeSuccess(Attempt("RenameParent", reverse: true));
                AssertState();
            }

            AssertPositiveControls(); // Same API, token, paths and ACLs before holding anything.
            using (var guard = mode == "ProductionGuard" ? fs.Open(directory, true) :
                OpenDirectoryControl(directory, mode == "MetadataOnly" ? 0x20080u : 0x20081u,
                    mode == "ListWithDeleteSharing" ? 7u : 3u))
            using (var child = pinChild ? fs.Open(file, false) : null)
            {
                var deleteOpen = Attempt("OpenDeleteParent");
                var rename = Attempt("RenameParent");
                if (mode == "ProductionGuard")
                {
                    AssertNativeFailure(deleteOpen, 32);
                    AssertNativeFailure(rename, 32);
                }
                else
                {
                    AssertNativeSuccess(deleteOpen); // Metadata-only guard is NOT a delete-sharing reservation.
                    if (pinChild) AssertNativeFailure(rename, 5); // Open child can mask the missing parent guard.
                    else
                    {
                        AssertNativeSuccess(rename);
                        AssertNativeSuccess(Attempt("RenameParent", reverse: true));
                    }
                }
                AssertState();
            }
            AssertPositiveControls(); // Closing handles restores DELETE access and rename, without ACL repair.
            output.WriteLine(JsonSerializer.Serialize(new { TestName = nameof(RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose),
                Mode = mode, PinChild = pinChild, Before = before, After = StagingAccessEvidence.Observe(file),
                DirectoryBefore = directoryBefore, DirectoryAfter = ObserveDirectory(directory), Result = "WindowsIntegrationPassed" }));
        }
    }

    [StagingSecurityFact]
    [Trait("Category", "StagingSecurity")]
    public async Task RealProtectedCreationCopyRevalidationAndOwnedCleanup()
    {
        await using var fixture = new ProtectedFixture(output);
        var result = await fixture.StageAsync();
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
        await using var lease = result.Lease!;
        Assert.Single(lease.Files);
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, (await lease.RevalidateAsync()).Status);
        Assert.False(result.Assessment.IsDeploymentAuthorized);
        var file = Path.Combine(lease.DirectoryPath, "inert.bin");
        var before = StagingAccessEvidence.Observe(file);
        var directoryBefore = ObserveDirectory(lease.DirectoryPath);
        using (var opened = fixture.Fs.Open(file, false))
        {
            var state = opened.Inspect();
            WindowsSecureDeploymentStagingProvider.CheckSecurity(state, true, false);
            Assert.Equal(new RawSecurityDescriptor(WindowsSecureStagingFileSystem.CreationSddl).GetSddlForm(AccessControlSections.Owner | AccessControlSections.Access),
                state.Security.GetSddlForm(AccessControlSections.Owner | AccessControlSections.Access));
        }
        // A direct DELETE open isolates share accounting from MoveFileExW's directory/child checks.
        foreach (string operation in new[] { "OpenDeleteParent", "RenameParent" })
        {
            var attempt = StagingSecurityTestNative.Attempt(operation, file, lease.DirectoryPath,
                Path.Combine(fixture.Root, "held-directory-rename"), StagingSecurityTestNative.CurrentContext().UserSid, fixture.Root);
            output.WriteLine(JsonSerializer.Serialize(new { TestName = nameof(RealProtectedCreationCopyRevalidationAndOwnedCleanup),
                Operation = operation, ExpectedWin32Error = 32, Result = attempt }));
            AssertNativeFailure(attempt, 32); // Error 5 is never accepted as sharing proof.
            Assert.Equal(before, StagingAccessEvidence.Observe(file));
            Assert.Equal(directoryBefore, ObserveDirectory(lease.DirectoryPath));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "held-directory-rename")));
        }
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, (await lease.RevalidateAsync()).Status);
        using var inherited = new StagingAccessEvidence.FixtureResources();
        string inheritedPath = Path.Combine(fixture.Root, "inherited-child.bin");
        inherited.AddInheritedFile(inheritedPath);
        using (var child = fixture.Fs.Open(inheritedPath, false))
        {
            var state = child.Inspect();
            Assert.Contains(state.Security.DiscretionaryAcl!.Cast<GenericAce>(), a => (a.AceFlags & AceFlags.Inherited) != 0);
            output.WriteLine(JsonSerializer.Serialize(new { TestName = "ChildInheritanceProbe", OwnerSid = state.Security.Owner?.Value,
                Dacl = state.Security.GetSddlForm(AccessControlSections.Access), Result = "WindowsIntegrationPassed" }));
        }
        output.WriteLine(JsonSerializer.Serialize(new { TestName = nameof(RealProtectedCreationCopyRevalidationAndOwnedCleanup),
            Result = "WindowsIntegrationPassed", Before = before, After = StagingAccessEvidence.Observe(file),
            Creation = "Descriptor supplied to CreateDirectoryW/CREATE_NEW; first handle snapshot checked, not a sampling proof of every instant" }));
        Assert.Equal(before, StagingAccessEvidence.Observe(file));
        Assert.Equal(SecureStagingStatus.CleanedUp, (await lease.CleanupAsync()).Status);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(lease.DirectoryPath));
    }

    [StagingSecurityFact(requiresLinkedToken: true)]
    [Trait("Category", "StagingSecurity")]
    public async Task RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories()
    {
        await using var fixture = new ProtectedFixture(output);
        var result = await fixture.StageAsync();
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
        string stagedDirectory = result.Lease!.DirectoryPath;
        string payload = Path.Combine(stagedDirectory, "inert.bin");
        // Use extra protected objects outside the lease, with no open pins, to distinguish
        // DACL enforcement from sharing violations. These are entirely new inert test objects.
        string aclDirectory = Path.Combine(fixture.Root, "acl-probe-dir");
        string aclFile = Path.Combine(aclDirectory, "acl-probe.bin");
        StagingObjectIdentity aclId;
        StagingObjectIdentity aclDirectoryId;
        using (var probe = fixture.Fs.CreateDirectory(aclDirectory)) aclDirectoryId = probe.Inspect().Identity;
        using (var probe = fixture.Fs.CreateFile(aclFile)) { probe.Content.WriteByte(1); probe.Flush(); aclId = probe.Inspect().Identity; }
        try
        {
            using var token = StagingSecurityTestNative.LinkedToken();
            StagingAccessEvidence.AssertDeniedMatrix(nameof(RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories),
                "StagedPayload", payload, stagedDirectory, fixture.Root, token, "SameUserGenuineUacLinkedToken", output);
            StagingAccessEvidence.AssertDeniedMatrix(nameof(RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories),
                "UnpinnedAclPeer", aclFile, aclDirectory, fixture.Root, token, "SameUserGenuineUacLinkedToken", output);
            WindowsIdentity.RunImpersonated(token, () =>
            {
                using var identity = WindowsIdentity.GetCurrent();
                Assert.False(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(aclFile, "changed"));
                Assert.Throws<UnauthorizedAccessException>(() => File.Delete(aclFile));
                Assert.Throws<UnauthorizedAccessException>(() => File.Move(aclFile, aclFile + ".renamed"));
                AssertAccessDeniedOpen(aclFile, 0x40000); // WRITE_DAC: owner rights must not reopen the boundary.
                AssertAccessDeniedOpen(aclFile, 0x80000); // WRITE_OWNER.
                Assert.Throws<UnauthorizedAccessException>(() => Directory.Move(aclDirectory, aclDirectory + ".replaced"));
                Assert.Throws<UnauthorizedAccessException>(() => Directory.Delete(aclDirectory));
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(aclDirectory, "untrusted.dll"), "changed"));
            });
        }
        finally
        {
            fixture.Fs.DeleteOwned(aclFile, aclId, false);
            fixture.Fs.DeleteOwned(aclDirectory, aclDirectoryId, true);
        }
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, (await result.Lease.RevalidateAsync()).Status);
        await result.Lease.DisposeAsync();
        Assert.False(File.Exists(payload));
    }

    [StagingSecurityFact]
    [Trait("Category", "StagingSecurity")]
    public async Task RealSymlinkedStagingRoot_IsRejected()
    {
        await using var fixture = new ProtectedFixture(output);
        string link = Path.Combine(fixture.Root, "redirect");
        Directory.CreateSymbolicLink(link, fixture.Root);
        try
        {
            var result = await new WindowsSecureDeploymentStagingProvider(link).StageAsync(fixture.Request);
            Assert.NotEqual(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
            Assert.Null(result.Lease);
        }
        finally { Directory.Delete(link); }
    }

    [StagingSecurityFact(requiresSeparateUser: true)]
    [Trait("Category", "StagingSecurity")]
    public async Task SeparateStandardUserAccountAdversarialFixture_NotProvisioned()
    {
        // Historical test name retained; it is now executable when an independent account's token exists.
        await using var fixture = new ProtectedFixture(output);
        using var token = StagingSecurityVmEnvironment.GetSeparateToken();
        var staged = await fixture.StageAsync();
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, staged.Assessment.Status);
        string file = Path.Combine(staged.Lease!.DirectoryPath, "inert.bin");
        StagingAccessEvidence.AssertDeniedMatrix(nameof(SeparateStandardUserAccountAdversarialFixture_NotProvisioned),
            "StagedPayload", file, staged.Lease.DirectoryPath, fixture.Root, token, "IndependentStandardUser", output);
        await AssertUnpinnedPeerAsync(fixture, token, "IndependentStandardUser");
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, (await staged.Lease.RevalidateAsync()).Status);
    }

    private Task AssertUnpinnedPeerAsync(ProtectedFixture fixture, SafeAccessTokenHandle token, string classification)
    {
        string peer = Path.Combine(fixture.Root, $"peer_{Guid.NewGuid():N}");
        using var resources = new StagingAccessEvidence.FixtureResources();
        resources.AddDirectory(peer, WindowsSecureStagingFileSystem.CreationSddl);
        string file = Path.Combine(peer, "inert.bin");
        using (var created = fixture.Fs.CreateFile(file)) { created.Content.WriteByte(1); created.Flush(); }
        resources.KnownIdentities.Add(StagingSecurityTestNative.IdentityAt(file));
        // Registry tracks this exact protected file without applying an untrusted ACL.
        resources.ObserveKnown(file, new(true, 0, "FixtureCreation"));
        StagingAccessEvidence.AssertDeniedMatrix("IndependentUnpinnedPeer", "UnpinnedAclPeer", file, peer,
            fixture.Root, token, classification, output);
        return Task.CompletedTask;
    }

    [StagingSecurityFact(requiresSeparateUser: true)]
    [Trait("Category", "StagingSecurity")]
    public async Task IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect()
    {
        using var token = StagingSecurityVmEnvironment.GetSeparateToken();
        await VerifyPolicyProtectionAsync(token, "IndependentStandardUser");
    }

    [StagingSecurityFact(requiresLinkedToken: true)]
    [Trait("Category", "StagingSecurity")]
    public async Task IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights()
    {
        using var token = StagingSecurityTestNative.LinkedToken();
        await VerifyPolicyProtectionAsync(token, "SameUserGenuineUacLinkedToken");
    }

    private async Task VerifyPolicyProtectionAsync(SafeAccessTokenHandle token, string classification)
    {
        await using var fixture = new ProtectedFixture(output);
        using var resources = new StagingAccessEvidence.FixtureResources();
        string trust = Path.Combine(fixture.Root, "test-only-trust");
        resources.AddDirectory(trust, WindowsSecureStagingFileSystem.CreationSddl);
        string path = Path.Combine(trust, "trusted-signers.json");
        using var rsa = RSA.Create(2048);
        byte[] spki = rsa.ExportSubjectPublicKeyInfo();
        string keyId = Convert.ToHexStringLower(SHA256.HashData(spki));
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new { schemaType = OfflinePackageSignatureSchema.TrustedSignerPolicySchemaType,
            schemaVersion = 1, trustedSigners = new[] { new { keyId, publicKeySpkiBase64 = Convert.ToBase64String(spki), displayName = "Isolated ephemeral fixture key" } } });
        using (var created = fixture.Fs.CreateFile(path)) { created.Content.Write(json); created.Flush(); }
        resources.KnownIdentities.Add(StagingSecurityTestNative.IdentityAt(path));
        resources.ObserveKnown(path, new(true, 0, "IsolatedPolicyCreation"));
        Assert.NotEqual(WindowsTrustedSignerPolicyProvider.GetDefaultPolicyFilePath(), path);
        var provider = new WindowsTrustedSignerPolicyProvider(path);
        Assert.True((await provider.InspectPolicySecurityAsync()).PassedReadOnlyChecks);
        var before = await provider.LoadPolicyAsync();
        Assert.True(before.IsValid);
        Assert.Equal(keyId, Assert.Single(before.TrustedSigners).KeyId);
        StagingAccessEvidence.AssertDeniedMatrix("IsolatedTrustedSignerPolicy", "UnpinnedTestOnlyPolicy", path, trust,
            fixture.Root, token, classification, output);
        var after = await provider.LoadPolicyAsync();
        Assert.True(after.IsValid);
        Assert.Equal(keyId, Assert.Single(after.TrustedSigners).KeyId);
        Assert.True((await provider.InspectPolicySecurityAsync()).PassedReadOnlyChecks);
    }

    [StagingSecurityFact(requiresSeparateUser: true)]
    [Trait("Category", "StagingSecurityDiagnostic")]
    public void DiagnosticDaclPositiveControl_MaskAB_IndependentStandardUser()
    {
        using var token = StagingSecurityVmEnvironment.GetSeparateToken();
        StagingAccessEvidence.RunDaclMaskAbExperiment(
            nameof(DiagnosticDaclPositiveControl_MaskAB_IndependentStandardUser),
            StagingSecurityVmEnvironment.ScratchParent,
            token,
            "IndependentStandardUser",
            output);
    }

    [StagingSecurityFact(requiresAdministrator: true)]
    [Trait("Category", "StagingSecurityDiagnostic")]
    public void DiagnosticLinkedTokenQuery_CurrentSessionContext()
    {
        using var lab = StagingSecurityVmEnvironment.GuardLab();
        var result = StagingSecurityTestNative.DiagnoseLinkedTokenQuery();
        output.WriteLine(JsonSerializer.Serialize(new
        {
            Schema = "WinForge.LinkedTokenDiagnostic.v1",
            TestName = nameof(DiagnosticLinkedTokenQuery_CurrentSessionContext),
            WindowsVersion = Environment.OSVersion.Version.ToString(),
            DeploymentExecution = "Disabled",
            Diagnostic = result
        }));

        Assert.True(result.HandleDisposedCleanly, "Linked token handle was not disposed cleanly.");
        if (result.QuerySucceeded && result.ValidationFailure is null)
        {
            Assert.Equal(0, result.Win32Error);
            Assert.True(result.ReturnedNonZeroHandle);
            Assert.NotNull(result.LinkedContext);
        }
        else
        {
            Assert.True(result.Win32Error != 0 || result.ValidationFailure is not null);
        }
    }

    private sealed record DirectoryObservation(StagingObjectIdentity Identity, uint Links, FileAttributes Attributes,
        bool DeletePending, string Security);
    private static DirectoryObservation ObserveDirectory(string path)
    {
        using var item = new WindowsSecureStagingFileSystem().Open(path, true);
        var state = item.Inspect();
        return new(state.Identity, state.LinkCount, state.Attributes, state.DeletePending,
            state.Security.GetSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access));
    }
    private static IDisposable OpenDirectoryControl(string path, uint access, uint share)
    {
        var handle = CreateFileW(path, access, share, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) { var error = new Win32Exception(Marshal.GetLastWin32Error()); handle.Dispose(); throw error; }
        return handle;
    }
    private static void AssertNativeSuccess(NativeAccessResult result)
    {
        Assert.True(result.Succeeded, $"{result.Step}: Win32={result.Error}");
        Assert.Equal(0, result.Error);
    }
    private static void AssertNativeFailure(NativeAccessResult result, int error)
    {
        Assert.False(result.Succeeded);
        Assert.False(result.SideEffect);
        Assert.False(result.AccessGranted);
        Assert.Equal(error, result.Error);
    }
    private static void AssertSharingViolation(Action action)
    {
        var failure = Assert.Throws<IOException>(action);
        Assert.Equal(32, failure.HResult & 0xffff);
    }
    private static void AssertAccessDeniedOpen(string path, uint access)
    {
        using var handle = CreateFileW(path, access, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        int error = Marshal.GetLastWin32Error();
        Assert.True(handle.IsInvalid);
        Assert.Equal(5, error);
    }
    private sealed class ProtectedFixture : IAsyncDisposable
    {
        public readonly WindowsSecureStagingFileSystem Fs = new();
        public string Root { get; } = Path.Combine(StagingSecurityVmEnvironment.LabRoot, $"WinForge_040A_Test_{Guid.NewGuid():N}");
        private readonly string _source = Path.Combine(StagingSecurityVmEnvironment.ScratchParent, $"WinForge_040A_source_{Guid.NewGuid():N}");
        private readonly StagingObjectIdentity _rootIdentity;
        private readonly StagingObjectIdentity _sourceIdentity;
        private readonly StagingObjectIdentity _sourceFileIdentity;
        private readonly List<ISecureDeploymentStagingLease> _leases = [];
        public SecureStagingRequest Request { get; }
        private readonly IDisposable _labGuard;
        private readonly ITestOutputHelper _output;
        public ProtectedFixture(ITestOutputHelper output)
        {
            _output = output;
            _labGuard = StagingSecurityVmEnvironment.GuardLab();
            var initialOwned = new List<(string Path, StagingObjectIdentity Id)>();
            try
            {
                StagingAccessEvidence.EmitContext("ProtectedFixture", "ElevatedAdministrator", StagingSecurityTestNative.CurrentContext(), output);
                // Exclusive native creation with the restrictive descriptor; no inherited-permissive source tree.
                using (var created = Fs.CreateDirectory(Root)) _rootIdentity = created.Inspect().Identity;
                initialOwned.Add((Root, _rootIdentity));
                using (var source = Fs.CreateDirectory(_source)) _sourceIdentity = source.Inspect().Identity;
                initialOwned.Add((_source, _sourceIdentity));
                byte[] bytes = "inert bytes only, never execute"u8.ToArray();
                string sourceFile = Path.Combine(_source, "inert.bin");
                using (var file = Fs.CreateFile(sourceFile))
                {
                    _sourceFileIdentity = file.Inspect().Identity;
                    initialOwned.Add((sourceFile, _sourceFileIdentity));
                    file.Content.Write(bytes); file.Flush();
                }
                Request = new(_source, [new("inert.bin", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)))]);
            }
            catch
            {
                var identities = initialOwned.Select(p => p.Id).ToHashSet();
                foreach (var item in initialOwned.AsEnumerable().Reverse())
                {
                    try { StagingSecurityTestNative.DeleteExact(item.Path, identities); }
                    catch (Exception failure) when (failure is IOException or Win32Exception or InvalidOperationException)
                    { output.WriteLine(JsonSerializer.Serialize(new { Result = "InitializationCleanupNotCompleted", Error = failure.HResult })); }
                }
                _labGuard.Dispose();
                throw;
            }
        }
        public async Task<SecureStagingResult> StageAsync()
        {
            var result = await new WindowsSecureDeploymentStagingProvider(Root).StageAsync(Request);
            if (result.Lease is not null) _leases.Add(result.Lease);
            return result;
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach (var lease in _leases)
                {
                    var cleanup = await lease.CleanupAsync();
                    _output.WriteLine(JsonSerializer.Serialize(new { TestName = "OwnedLeaseCleanup", cleanup.Status,
                        Diagnostics = cleanup.Diagnostics.Select(d => d.Code), DeploymentExecution = "Disabled" }));
                }
                Fs.DeleteOwned(Root, _rootIdentity, true);
                Fs.DeleteOwned(Path.Combine(_source, "inert.bin"), _sourceFileIdentity, false);
                Fs.DeleteOwned(_source, _sourceIdentity, true);
                _output.WriteLine(JsonSerializer.Serialize(new { TestName = "OwnedFixtureCleanup", Result = "WindowsIntegrationPassed",
                    ProtectedRootRemoved = !Directory.Exists(Root), SourceRootRemoved = !Directory.Exists(_source) }));
            }
            finally { _labGuard.Dispose(); }
        }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr attributes,
        uint creation, uint flags, IntPtr template);
}
