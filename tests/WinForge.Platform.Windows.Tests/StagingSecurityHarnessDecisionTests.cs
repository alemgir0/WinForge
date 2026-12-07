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

    private static SecurityDescriptorObservation SampleObservation(string dacl, string path = @"C:\WinForgeSecurityLab\sample.bin") =>
        new(path, new(1234, "0001000000000001"), "S-1-5-32-544", "S-1-5-32-544", dacl, "DiscretionaryAclProtected",
            true, true, false, []);

    [Fact]
    public void DaclAbExperiment_SupportsReadControlHypothesis_WhenArmAIs5AndArmBSucceedsWithVerifiedDiff()
    {
        var preA = SampleObservation("D:P(A;ID;FA;;;SY)", @"C:\WinForgeSecurityLab\a.bin");
        var preB = SampleObservation("D:P(A;ID;FA;;;SY)", @"C:\WinForgeSecurityLab\b.bin");
        var postB = SampleObservation("D:P(A;;FA;;;S-1-5-21-1-2-3-1002)", @"C:\WinForgeSecurityLab\b.bin");
        var armA = new DaclAbArmResult("ArmA", 0x00040000u, true, 0, 5u, true, preA, preA, false, false, true);
        var armB = new DaclAbArmResult("ArmB", 0x00060000u, true, 0, 0u, true, preB, postB, true, true, true);

        Assert.Equal("SupportsReadControlHypothesis", StagingSecurityTestNative.EvaluateDaclAbExperiment(armA, armB));
    }

    [Fact]
    public void DaclAbExperiment_RefutesHypothesis_WhenBothSucceedOrBothDenied()
    {
        var preA = SampleObservation("D:P(A;ID;FA;;;SY)");
        var preB = SampleObservation("D:P(A;ID;FA;;;SY)");
        var post = SampleObservation("D:P(A;;FA;;;S-1-5-21-1-2-3-1002)");

        var bothOkA = new DaclAbArmResult("ArmA", 0x00040000u, true, 0, 0u, true, preA, post, true, true, true);
        var bothOkB = new DaclAbArmResult("ArmB", 0x00060000u, true, 0, 0u, true, preB, post, true, true, true);
        Assert.Equal("RefutesReadControlHypothesis_BothSucceeded", StagingSecurityTestNative.EvaluateDaclAbExperiment(bothOkA, bothOkB));

        var bothDeniedA = new DaclAbArmResult("ArmA", 0x00040000u, true, 0, 5u, true, preA, preA, false, false, true);
        var bothDeniedB = new DaclAbArmResult("ArmB", 0x00060000u, false, 5, null, true, preB, preB, false, false, true);
        Assert.Equal("RefutesReadControlHypothesis_BothDenied", StagingSecurityTestNative.EvaluateDaclAbExperiment(bothDeniedA, bothDeniedB));
    }

    [Fact]
    public void DaclAbExperiment_RejectsInconsistentObservationAndInvalidSetup()
    {
        var preA = SampleObservation("D:P(A;ID;FA;;;SY)");
        var preB = SampleObservation("D:P(A;ID;FA;;;SY)");
        var post = SampleObservation("D:P(A;;FA;;;S-1-5-21-1-2-3-1002)");

        var noDiffOnZeroA = new DaclAbArmResult("ArmA", 0x00040000u, true, 0, 0u, true, preA, preA, false, false, true);
        var okB = new DaclAbArmResult("ArmB", 0x00060000u, true, 0, 0u, true, preB, post, true, true, true);
        Assert.Equal("InconsistentObservation", StagingSecurityTestNative.EvaluateDaclAbExperiment(noDiffOnZeroA, okB));

        var diffOnErrorA = new DaclAbArmResult("ArmA", 0x00040000u, true, 0, 5u, true, preA, post, true, true, true);
        Assert.Equal("InconsistentObservation", StagingSecurityTestNative.EvaluateDaclAbExperiment(diffOnErrorA, okB));

        var wrongMaskA = new DaclAbArmResult("ArmA", 0x00060000u, true, 0, 5u, true, preA, preA, false, false, true);
        Assert.Equal("InvalidExperimentSetup", StagingSecurityTestNative.EvaluateDaclAbExperiment(wrongMaskA, okB));

        var mismatchedPreB = SampleObservation("D:P(A;ID;RC;;;OW)");
        var mismatchedB = new DaclAbArmResult("ArmB", 0x00060000u, true, 0, 0u, true, mismatchedPreB, post, true, true, true);
        var validA = new DaclAbArmResult("ArmA", 0x00040000u, true, 0, 5u, true, preA, preA, false, false, true);
        Assert.Equal("InvalidExperimentSetup", StagingSecurityTestNative.EvaluateDaclAbExperiment(validA, mismatchedB));
    }

    [Fact]
    public void DiagnoseLinkedTokenState_Explains1312DefaultElevationValidAndRejectedTokens()
    {
        var defaultAdmin = new TestTokenContext(RunnerSid, true, 1, 0x3000, false, [new(StagingSecurityTestNative.AdminSid, 4)]);
        string err1312 = StagingSecurityTestNative.DiagnoseLinkedTokenState(defaultAdmin, 2, false, 1312, null, null);
        Assert.Contains("1312", err1312);
        Assert.Contains("TokenElevationTypeDefault", err1312);
        Assert.Contains("session 2", err1312);

        string valid = StagingSecurityTestNative.DiagnoseLinkedTokenState(Runner, 1, true, 0, Linked, null);
        Assert.Contains("Genuine split UAC linked token", valid);

        string rejected = StagingSecurityTestNative.DiagnoseLinkedTokenState(Runner, 1, true, 0, Standard, "rejected");
        Assert.Contains("validation rejected it: rejected", rejected);
    }
}
