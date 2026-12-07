using System.IO;
using System.Security.AccessControl;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsTrustedSignerPolicySecurityTests(ITestOutputHelper output)
{
    [WindowsIntegrationFact]
    [Trait("Category", "ReadOnlyDeploymentSecurity")]
    public async Task LocalPolicyAudit_AlwaysStopsBeforeExecution()
    {
        var provider = new WindowsTrustedSignerPolicyProvider();
        var preflight = new OfflineDeploymentSecurityPreflight(new OfflinePackageVerificationService(provider), provider);
        var result = await preflight.AnalyzeAsync(Path.Combine(Path.GetTempPath(), $"WinForge_M040_missing_{Guid.NewGuid():N}"));
        output.WriteLine($"Local policy ACL snapshot passed: {result.PolicySecurity.PassedReadOnlyChecks}");
        foreach (var diagnostic in result.Diagnostics)
            output.WriteLine($"[{diagnostic.Code}] {diagnostic.Message}");
        Assert.False(result.IsDeploymentAuthorized);
        Assert.Contains(result.Diagnostics, d => d.Code == "SecureExecutionBoundaryUnavailable");
    }

    [Theory]
    [InlineData("SY")]
    [InlineData("BA")]
    [InlineData("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")]
    public void AdministrativeOwnerWithReadOnlyUsers_PassesSnapshot(string owner)
    {
        var descriptor = new RawSecurityDescriptor($"O:{owner}G:SYD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;BU)");
        Assert.Null(WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true));
    }

    [Theory]
    [InlineData("BU")]
    [InlineData("AU")]
    [InlineData("S-1-5-21-1-2-3-1001")]
    public void UnexpectedOwner_RejectsEvenWithoutUserWrites(string owner)
    {
        var descriptor = new RawSecurityDescriptor($"O:{owner}G:SYD:(A;;FA;;;SY)");
        Assert.Equal("UnexpectedTrustPolicyOwner", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true)?.Code);
    }

    [Theory]
    [InlineData("WD")]
    [InlineData("BU")]
    [InlineData("AU")]
    [InlineData("S-1-5-21-1-2-3-1001")]
    [InlineData("CO")]
    public void UnknownOrOrdinaryTrusteeWithWrite_IsRejected(string trustee)
    {
        var descriptor = new RawSecurityDescriptor($"O:SYG:SYD:(A;;FA;;;SY)(A;;FW;;;{trustee})");
        Assert.Equal("UnprivilegedTrustPolicyMutation", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true)?.Code);
    }

    [Theory]
    [InlineData(0x2)] // write data/create file
    [InlineData(0x4)] // append/create directory
    [InlineData(0x10)] // write extended attributes
    [InlineData(0x40)] // delete child
    [InlineData(0x100)] // write attributes/reparse configuration
    [InlineData(0x10000)] // delete
    [InlineData(0x40000)] // write DACL
    [InlineData(0x80000)] // take ownership
    [InlineData(0x40000000)] // generic write
    [InlineData(0x10000000)] // generic all
    public void EveryMutationRight_IsRejectedOnPolicyAndImmediateParent(int mask)
    {
        var descriptor = new RawSecurityDescriptor($"O:SYG:SYD:(A;;0x{mask:X};;;BU)");
        Assert.Equal("UnprivilegedTrustPolicyMutation", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true)?.Code);
    }

    [Theory]
    [InlineData(0x40)]
    [InlineData(0x100)]
    [InlineData(0x10000)]
    [InlineData(0x40000)]
    [InlineData(0x80000)]
    public void AncestorReplacementOrRedirection_IsRejected(int mask)
    {
        var descriptor = new RawSecurityDescriptor($"O:SYG:SYD:(A;;0x{mask:X};;;BU)");
        Assert.Equal("UnprivilegedTrustPolicyMutation", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, false)?.Code);
    }

    [Fact]
    public void AncestorUnrelatedChildCreation_AloneDoesNotRejectExistingProtectedChild()
    {
        var descriptor = new RawSecurityDescriptor("O:SYG:SYD:(A;;0x6;;;BU)");
        Assert.Null(WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, false));
        Assert.NotNull(WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true));
    }

    [Fact]
    public void InheritOnlyGrant_DoesNotApplyToCurrentObject()
    {
        var descriptor = new RawSecurityDescriptor("O:SYG:SYD:(A;OICIIO;GA;;;CO)(A;;FR;;;BU)");
        Assert.Null(WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true));
    }

    [Fact]
    public void DenyDoesNotConcealUnsafeAllow()
    {
        var descriptor = new RawSecurityDescriptor("O:SYG:SYD:(D;;FW;;;BU)(A;;FW;;;BU)");
        Assert.Equal("UnprivilegedTrustPolicyMutation", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true)?.Code);
    }

    [Fact]
    public void NullDacl_IsRejected()
    {
        var descriptor = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent,
            new System.Security.Principal.SecurityIdentifier("S-1-5-18"), null, null, null);
        Assert.Equal("NullTrustPolicyDacl", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true)?.Code);
    }

    [Fact]
    public void CallbackAce_IsRejected()
    {
        var descriptor = new RawSecurityDescriptor("O:SYG:SYD:");
        descriptor.DiscretionaryAcl!.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.Read, new System.Security.Principal.SecurityIdentifier("S-1-5-32-545"), true, []));
        Assert.Equal("UnsupportedTrustPolicyAce", WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(descriptor, true)?.Code);
    }

    [Theory]
    [InlineData(@"\\server\share\trusted-signers.json")]
    [InlineData(@"\\?\C:\trust\trusted-signers.json")]
    [InlineData(@"C:\trust\trusted-signers.json:payload")]
    public async Task NonLocalOrAlternateStreamPolicy_IsRejectedWithoutReadingContent(string path)
    {
        var provider = new WindowsTrustedSignerPolicyProvider(path);
        var result = await provider.InspectPolicySecurityAsync();
        Assert.False(result.PassedReadOnlyChecks);
        Assert.Contains(result.Diagnostics, d => d.Code == "UnsupportedTrustPolicyLocation");
    }

    [Fact]
    public async Task MissingPolicy_FailsClosedWithoutProvisioning()
    {
        string path = Path.Combine(Path.GetTempPath(), $"WinForge_M040_missing_{Guid.NewGuid():N}", "trusted-signers.json");
        var provider = new WindowsTrustedSignerPolicyProvider(path);
        var result = await provider.InspectPolicySecurityAsync();
        Assert.False(result.PassedReadOnlyChecks);
        Assert.NotEmpty(result.Diagnostics);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public async Task SecurityInspection_HonorsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var provider = new WindowsTrustedSignerPolicyProvider();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.InspectPolicySecurityAsync(cts.Token));
    }

    [Fact]
    public void StrictPolicyDescriptor_RequiresProtectedDaclAndOwnerRightsForAdministrators()
    {
        var unprotected = new RawSecurityDescriptor("O:SYG:SYD:(A;;FA;;;SY)(A;;FA;;;BA)");
        Assert.Equal(
            "ProtectedTrustPolicyDaclRequired",
            WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(unprotected, true, requireProtectedDaclAndOwnerRights: true)?.Code);

        var missingOwnerRights = new RawSecurityDescriptor("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)");
        Assert.Equal(
            "TrustPolicyOwnerRightsRestrictionRequired",
            WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(missingOwnerRights, true, requireProtectedDaclAndOwnerRights: true)?.Code);

        var strictValid = new RawSecurityDescriptor("O:BAG:BAD:P(A;;RC;;;OW)(A;;FA;;;SY)(A;;FA;;;BA)");
        Assert.Null(WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(strictValid, true, requireProtectedDaclAndOwnerRights: true));
    }
}
