using System.Text.Json;
using WinForge.Platform.Windows.Tests.Security;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

// Prerequisite/classification decisions plus an explicitly read-only token observation.
// None of these cases is Windows adversarial access-enforcement evidence.
public sealed class StagingSecurityHarnessDecisionTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "ReadOnlySecurityContext")]
    public void ReadOnlyRunnerTokenObservation_DoesNotAttemptAnyAccessAttack()
    {
        var context = StagingSecurityTestNative.CurrentContext();
        Assert.StartsWith("S-1-", context.UserSid);
        Assert.True(context.IntegrityRid > 0);
        Assert.True(context.TokenType is 1 or 2);
        output.WriteLine(JsonSerializer.Serialize(new { Schema = "WinForge.ReadOnlyRunnerContext.v1",
            WindowsVersion = Environment.OSVersion.Version.ToString(), Token = context,
            AdversarialOperationsAttempted = 0, VmAssertionValidated = false, DeploymentExecution = "Disabled" }));
    }
    private const string RunnerSid = "S-1-5-21-1-2-3-1001";
    private const string OtherSid = "S-1-5-21-1-2-3-1002";
    private static TestTokenContext Runner => new(RunnerSid, true, 2, 0x3000, false,
        [new(StagingSecurityTestNative.AdminSid, 4)]);
    private static TestTokenContext Standard => new(OtherSid, false, 1, 0x2000, false, []);
    private static TestTokenContext Linked => new(RunnerSid, false, 3, 0x2000, false,
        [new(StagingSecurityTestNative.AdminSid, 0x10)]);

    [Theory]
    [InlineData(false, "1", "1", @"C:\WinForgeSecurityLab", "Windows")]
    [InlineData(true, null, "1", @"C:\WinForgeSecurityLab", "WINFORGE_RUN_STAGING_SECURITY_TESTS")]
    [InlineData(true, "1", null, @"C:\WinForgeSecurityLab", "disposable-test-VM")]
    [InlineData(true, "1", "0", @"C:\WinForgeSecurityLab", "disposable-test-VM")]
    [InlineData(true, "1", "1", null, "fixture root")]
    public void MissingPrerequisiteDoesNotBecomePermission(bool windows, string? optIn, string? assertion, string? path, string expected)
    {
        Assert.Contains(expected, StagingSecurityVmEnvironment.BasicSkipReason(windows, optIn, assertion, path));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Program Files\WinForge.Staging")]
    [InlineData(@"C:\ProgramData\WinForge")]
    [InlineData(@"C:\WinForgeSecurityLab\..\Windows")]
    [InlineData(@"\\server\WinForgeSecurityLab")]
    [InlineData(@"\\?\C:\WinForgeSecurityLab")]
    [InlineData(@"C:\WinForgeSecurityLab:stream")]
    [InlineData(@"relative\WinForgeSecurityLab")]
    public void ProductionOrRedirectableFixtureRootsAreRejected(string path) =>
        Assert.NotNull(StagingSecurityVmEnvironment.BasicSkipReason(true, "1", "1", path));

    [Fact]
    public void AssertionAndShapeAloneDoNotAttestVmOrRunNativeChecks()
    {
        Assert.Null(StagingSecurityVmEnvironment.BasicSkipReason(true, "1", "1", @"D:\WinForgeSecurityLab"));
        // GuardLab still requires actual NTFS, secure ancestors/root/marker/scratch. No OS proof here.
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schemaType\":7,\"schemaVersion\":1,\"disposableVm\":true,\"fixtureId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"schemaType\":\"WinForge.DisposableSecurityFixture\",\"schemaVersion\":\"1\",\"disposableVm\":true,\"fixtureId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"schemaType\":\"WinForge.DisposableSecurityFixture\",\"schemaVersion\":1,\"disposableVm\":false,\"fixtureId\":\"33333333-3333-3333-3333-333333333333\"}")]
    public void MissingOrMalformedMarkerAssertionsAreRejected(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(StagingSecurityVmEnvironment.ValidMarker(document.RootElement));
    }

    [Fact]
    public void ValidMarkerIsOperatorAssertionOnly()
    {
        using var document = JsonDocument.Parse("""
            {"schemaType":"WinForge.DisposableSecurityFixture","schemaVersion":1,"disposableVm":true,"fixtureId":"33333333-3333-3333-3333-333333333333"}
            """);
        Assert.True(StagingSecurityVmEnvironment.ValidMarker(document.RootElement));
    }

    [Fact]
    public void DistinctStandardUserClassificationAcceptsOnlyActualMatchingContextValues() =>
        Assert.Null(StagingSecurityTestNative.ValidateSeparateContext(Runner, Standard, OtherSid));

    [Theory]
    [InlineData("same-user")]
    [InlineData("wrong-sid")]
    [InlineData("elevated")]
    [InlineData("filtered-admin")]
    [InlineData("high-integrity")]
    [InlineData("app-container")]
    public void SeparateAccountCannotSilentlyUseWrongToken(string failure)
    {
        var actor = failure switch
        {
            "same-user" => Standard with { UserSid = RunnerSid },
            "wrong-sid" => Standard with { UserSid = "S-1-5-21-1-2-3-9999" },
            "elevated" => Standard with { Elevated = true },
            "filtered-admin" => Standard with { RelevantGroups = [new(StagingSecurityTestNative.AdminSid, 0x10)] },
            "high-integrity" => Standard with { IntegrityRid = 0x3000 },
            _ => Standard with { AppContainer = true }
        };
        Assert.NotNull(StagingSecurityTestNative.ValidateSeparateContext(Runner, actor, OtherSid));
    }

    [Fact]
    public void GenuineLinkedClassificationIsDistinctFromSeparateUser() =>
        Assert.Null(StagingSecurityTestNative.ValidateLinkedContext(Runner, Linked));

    [Theory]
    [InlineData("different-user")]
    [InlineData("synthetic-restricted")]
    [InlineData("enabled-admin")]
    [InlineData("elevated")]
    [InlineData("missing-admin-group")]
    public void ArtificialOrMismatchedFilteredContextsAreNotAccepted(string failure)
    {
        var actor = failure switch
        {
            "different-user" => Linked with { UserSid = OtherSid },
            "synthetic-restricted" => Linked with { ElevationType = 1 },
            "enabled-admin" => Linked with { RelevantGroups = [new(StagingSecurityTestNative.AdminSid, 4)] },
            "elevated" => Linked with { Elevated = true },
            _ => Linked with { RelevantGroups = [] }
        };
        Assert.NotNull(StagingSecurityTestNative.ValidateLinkedContext(Runner, actor));
    }

    [Theory]
    [InlineData(5, "AdversarialAccessTestsPassed")]
    [InlineData(2, "NotExecuted")]
    [InlineData(3, "NotExecuted")]
    [InlineData(32, "NotExecuted")]
    [InlineData(1314, "NotExecuted")]
    public void OnlyActualAccessDeniedCountsAfterPositiveControl(int error, string expected) =>
        Assert.Equal(expected, StagingAccessEvidence.Classify(true, new(false, error, "NativeApi"), true));

    [Fact]
    public void MissingAttemptOrPositiveControlCannotProveProtection()
    {
        Assert.Equal("NotExecuted", StagingAccessEvidence.Classify(false, new(false, 5, "NativeApi"), true));
        Assert.Equal("NotExecuted", StagingAccessEvidence.Classify(true, null, true));
    }

    [Fact]
    public void SideEffectsSuccessOrChangedStateBlockAcceptance()
    {
        Assert.Equal("SecurityBoundaryBlocked", StagingAccessEvidence.Classify(true, new(true, 0, "NativeApi"), true));
        Assert.Equal("SecurityBoundaryBlocked", StagingAccessEvidence.Classify(true, new(false, 5, "NativeApi", true), true));
        Assert.Equal("SecurityBoundaryBlocked", StagingAccessEvidence.Classify(true, new(false, 5, "NativeApi", AccessGranted: true), true));
        Assert.Equal("SecurityBoundaryBlocked", StagingAccessEvidence.Classify(true, new(false, 5, "NativeApi"), false));
    }
}
