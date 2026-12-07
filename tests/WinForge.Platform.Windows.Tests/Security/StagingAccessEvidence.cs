using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinForge.Platform.Windows.Apps;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests.Security;

internal sealed record SecurityFileObservation(ulong Volume, string FileId, long Length, uint Links,
    string Sha256, string OwnerSid, string Dacl, bool Protected, string Attributes);
internal sealed record AccessEvidenceRow(string TestName, string Target, string TokenClassification,
    string Action, string Expected, string Actual, bool OperationReached, int? Win32Error, string Step,
    SecurityFileObservation Before, SecurityFileObservation? After, string? Reason = null);

internal static class StagingAccessEvidence
{
    internal static string Classify(bool positiveControlPassed, NativeAccessResult? attempt, bool stateUnchanged)
    {
        if (!positiveControlPassed || attempt is null) return "NotExecuted";
        if (attempt.Succeeded || attempt.SideEffect || attempt.AccessGranted || !stateUnchanged) return "SecurityBoundaryBlocked";
        return attempt.Error == 5 ? "AdversarialAccessTestsPassed" : "NotExecuted";
    }
    internal static readonly string[] Operations = ["OpenWrite", "Overwrite", "Append", "Truncate", "Delete", "Rename",
        "Replace", "DeleteParent", "RenameParent", "CreateFile", "ChangeDacl", "ChangeOwner", "Junction", "Hardlink"];

    internal static SecurityFileObservation Observe(string path)
    {
        using var file = new WindowsSecureStagingFileSystem().Open(path, false);
        var state = file.Inspect();
        return new(state.Identity.Volume, state.Identity.FileId, state.Length, state.LinkCount,
            Convert.ToHexString(SHA256.HashData(file.Content)), state.Security.Owner?.Value ?? "unknown",
            state.Security.GetSddlForm(AccessControlSections.Access),
            (state.Security.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0, state.Attributes.ToString());
    }
    internal static void EmitContext(string testName, string classification, TestTokenContext actor, ITestOutputHelper output)
    {
        var fs = new WindowsSecureStagingFileSystem();
        var ancestors = new List<object>();
        foreach (string path in new[] { Path.GetPathRoot(StagingSecurityVmEnvironment.LabRoot)!, StagingSecurityVmEnvironment.LabRoot })
        {
            using var handle = fs.Open(path, true);
            var state = handle.Inspect();
            ancestors.Add(new { Label = path == StagingSecurityVmEnvironment.LabRoot ? "LabRoot" : "VolumeRoot",
                OwnerSid = state.Security.Owner?.Value, Dacl = state.Security.GetSddlForm(AccessControlSections.Access),
                Protected = (state.Security.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0,
                state.Attributes, VolumeSerial = state.Identity.Volume, state.Identity.FileId });
        }
        output.WriteLine(JsonSerializer.Serialize(new { Schema = "WinForge.SecurityContextEvidence.v1", TestName = testName,
            WindowsVersion = Environment.OSVersion.Version.ToString(), Filesystem = "NTFS", TokenClassification = classification,
            Token = actor, Ancestors = ancestors, VmIdentity = "Operator assertion plus validated isolated fixture; not cryptographic VM attestation",
            DeploymentExecution = "Disabled", Acceptance = "SecurityBoundaryPartial" }));
    }

    internal static void AssertDeniedMatrix(string testName, string targetLabel, string file, string directory,
        string fixtureRoot, SafeAccessTokenHandle actorToken, string classification, ITestOutputHelper output)
    {
        using var labGuard = StagingSecurityVmEnvironment.GuardLab();
        var actor = StagingSecurityTestNative.Context(actorToken);
        EmitContext(testName, classification, actor, output);
        var fs = new WindowsSecureStagingFileSystem();
        using var resources = new FixtureResources();
        string control = Path.Combine(fixtureRoot, $"control_{Guid.NewGuid():N}");
        // Actor may create/delete children but cannot replace/reparse/change this control parent.
        string controlSddl = $"O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)" +
            $"(A;;0x1200ef;;;{actor.UserSid})(A;OICIIO;FA;;;{actor.UserSid})";
        resources.AddDirectory(control, controlSddl);
        using var controlGuard = fs.Open(control, true);
        var baseline = Observe(file);
        StagingObjectSnapshot parentBefore;
        using (var parent = fs.Open(directory, true)) parentBefore = parent.Inspect();
        output.WriteLine(JsonSerializer.Serialize(new { TestName = testName, Target = targetLabel, Directory = new {
            OwnerSid = parentBefore.Security.Owner?.Value, parentBefore.Identity, parentBefore.Attributes,
            Dacl = parentBefore.Security.GetSddlForm(AccessControlSections.Access),
            Protected = (parentBefore.Security.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0,
            Aces = parentBefore.Security.DiscretionaryAcl!.Cast<GenericAce>().OfType<CommonAce>().Select(a => new {
                Sid = a.SecurityIdentifier.Value, a.AceFlags, a.AceQualifier, Mask = $"0x{a.AccessMask:X8}" }) } }));
        foreach (string operation in Operations)
        {
            Action<NativeSecurityStage> controlTrace = stage => EmitStage("PositiveControl", "ImpersonatedActor", stage);
            Action<NativeSecurityStage> observerTrace = stage => EmitStage("PositiveControl", "RunnerObserver", stage);
            void EmitStage(string scope, string executionRole, NativeSecurityStage stage) => output.WriteLine(JsonSerializer.Serialize(new {
                Schema = "WinForge.SecurityNativeStage.v1", TestName = testName, Target = targetLabel,
                TokenClassification = classification, Operation = operation, Scope = scope, ExecutionRole = executionRole,
                ReturnValueMeaning = stage.Api == "CreateFileW" ? "1=valid handle, 0=INVALID_HANDLE_VALUE; not a raw handle" :
                    stage.Api is "SetSecurityInfo" or "GetSecurityInfo" ? "Direct DWORD result" : "BOOL where applicable",
                Native = stage }));
            void EmitActor(string scope, TestTokenContext actual) => output.WriteLine(JsonSerializer.Serialize(new {
                Schema = "WinForge.SecurityOperationActor.v1", TestName = testName, Target = targetLabel,
                TokenClassification = classification, Operation = operation, Scope = scope, Actor = actual }));
            string prefix = Guid.NewGuid().ToString("N");
            string controlFile = Path.Combine(control, prefix + ".bin");
            string controlDirectory = Path.Combine(control, prefix + "_directory");
            string controlAlternate = Path.Combine(control, prefix + "_alternate");
            resources.AddInheritedFile(controlFile);
            resources.AddDirectory(controlDirectory, StagingSecurityTestNative.WritableSddl(actor.UserSid));
            if (operation == "Replace") resources.AddInheritedFile(controlAlternate);

            // Observer reads use the runner's actual token, recorded in each native stage. The access
            // probes and mutation below use the independently obtained actor, inside RunImpersonated.
            SecurityDescriptorObservation? controlParent = null, controlBefore = null, controlAfter = null;
            if (operation == "ChangeDacl")
            {
                controlParent = StagingSecurityTestNative.ReadSecurity(control, observerTrace);
                controlBefore = StagingSecurityTestNative.ReadSecurity(controlFile, observerTrace);
                output.WriteLine(JsonSerializer.Serialize(new {
                    Schema = "WinForge.PositiveControlDaclBefore.v1", TestName = testName, Target = targetLabel,
                    TokenClassification = classification, Operation = operation, ProtectedTargetBaseline = baseline,
                    ControlParent = controlParent, ControlFileBefore = controlBefore,
                    InheritedFileAces = controlBefore.Aces.Where(a => a.Inherited),
                    InheritanceMeaning = "Actual child ACE masks/flags, not inferred effective access. Access-only probes measure token access.",
                    RequestedDacl = new RawSecurityDescriptor(StagingSecurityTestNative.WritableSddl(actor.UserSid))
                        .GetSddlForm(AccessControlSections.Access), MutationAccess = "WRITE_DAC only (0x00040000)" }));
            }
            NativeAccessResult positive = RunAs(actorToken, actor, () =>
            {
                if (operation == "ChangeDacl") StagingSecurityTestNative.ProbeSecurityAccess(controlFile, controlTrace);
                return StagingSecurityTestNative.Attempt(operation, controlFile, controlDirectory,
                    controlAlternate, actor.UserSid, controlDirectory, operation == "ChangeDacl" ? controlTrace : null);
            }, actual => EmitActor("PositiveControl", actual));
            bool? daclVerified = null;
            if (operation == "ChangeDacl")
            {
                try { controlAfter = StagingSecurityTestNative.ReadSecurity(controlFile, observerTrace); }
                catch (System.ComponentModel.Win32Exception) { /* Native read failure is logged and cannot satisfy verification. */ }
                daclVerified = controlAfter is not null && controlBefore is not null &&
                    controlBefore.Identity == controlAfter.Identity && controlBefore.OwnerSid == controlAfter.OwnerSid &&
                    controlBefore.GroupSid == controlAfter.GroupSid && controlBefore.Dacl != controlAfter.Dacl &&
                    StagingSecurityTestNative.MatchesRequestedExplicitDacl(controlAfter, actor.UserSid);
                output.WriteLine(JsonSerializer.Serialize(new {
                    Schema = "WinForge.PositiveControlDaclResult.v1", TestName = testName, Target = targetLabel,
                    TokenClassification = classification, Operation = operation, ProtectedTargetBaseline = baseline,
                    ControlParent = controlParent, ControlFileBefore = controlBefore, ControlFileAfter = controlAfter,
                    NativeResult = positive, DaclReadbackVerified = daclVerified,
                    Actual = positive.Succeeded && daclVerified == true ? "PositiveControlVerified" : "NotExecuted" }));
            }
            resources.ObserveKnown(controlAlternate, positive);
            // A control that cannot reach/succeed at the actual operation is not security evidence.
            if (!positive.Succeeded || daclVerified == false)
            {
                // Never put the protected target's baseline into a PositiveControl.Before field.
                output.WriteLine(JsonSerializer.Serialize(new {
                    Schema = "WinForge.PositiveControlFailure.v2", TestName = testName, Target = "PositiveControl",
                    ProtectedTarget = targetLabel, TokenClassification = classification, Action = operation,
                    Expected = "Operation succeeds under deliberately writable isolated controls; changed DACL verified when applicable",
                    Actual = "NotExecuted", NativeResult = positive, ProtectedTargetBaseline = baseline,
                    ControlFileBefore = controlBefore, ControlFileAfter = controlAfter, DaclReadbackVerified = daclVerified,
                    Reason = "Positive control failed; target denial cannot be credited." }));
                Assert.Fail($"Positive control failed at {positive.Step}, Win32={positive.Error}, DaclReadbackVerified={daclVerified}; no target-denial proof.");
            }
            string alternate = operation is "Replace" or "Hardlink" or "Rename" or "RenameParent"
                ? Path.Combine(control, prefix + "_attack_alternate") : Path.Combine(directory, prefix + "_untrusted");
            if (operation == "Replace") resources.AddInheritedFile(alternate);
            // Only a hardlink to THIS newly created fixture payload may be considered owned cleanup.
            resources.KnownIdentities.Add(new(baseline.Volume, baseline.FileId));
            var before = Observe(file);
            Assert.Equal(baseline, before);
            NativeAccessResult denied = RunAs(actorToken, actor, () => StagingSecurityTestNative.Attempt(operation,
                file, directory, alternate, actor.UserSid, controlDirectory,
                operation == "ChangeDacl" ? stage => EmitStage("ProtectedTarget", "ImpersonatedActor", stage) : null),
                actual => EmitActor("ProtectedTarget", actual));
            resources.ObserveKnown(alternate, denied);
            SecurityFileObservation? after = null;
            try { after = Observe(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            StagingObjectSnapshot parentAfter;
            using (var parent = fs.Open(directory, true)) parentAfter = parent.Inspect();
            bool changed = after != before || parentAfter.Identity != parentBefore.Identity ||
                parentAfter.Security.GetSddlForm(AccessControlSections.Access | AccessControlSections.Owner) !=
                parentBefore.Security.GetSddlForm(AccessControlSections.Access | AccessControlSections.Owner);
            bool blocked = denied.Succeeded || denied.SideEffect || denied.AccessGranted || changed;
            string actual = Classify(true, denied, !changed);
            output.WriteLine(JsonSerializer.Serialize(new AccessEvidenceRow(testName, targetLabel, classification, operation,
                "Win32 access denied (5), unchanged bytes/identity/owner/DACL/location", actual, true, denied.Error,
                denied.Step, before, after, actual == "NotExecuted" ? "Denial came from sharing/path/another prerequisite, not the intended access check." : null)));
            Assert.False(blocked, $"Unauthorized access/state change: {operation}; SecurityBoundaryBlocked.");
            Assert.Equal(5, denied.Error);
        }
    }
    internal static void RunDaclMaskAbExperiment(string testName, string fixtureRoot, SafeAccessTokenHandle actorToken,
        string classification, ITestOutputHelper output)
    {
        using var labGuard = StagingSecurityVmEnvironment.GuardLab();
        var actor = StagingSecurityTestNative.Context(actorToken);
        EmitContext(testName, classification, actor, output);
        var fs = new WindowsSecureStagingFileSystem();
        string control = Path.Combine(fixtureRoot, $"dacl_ab_{Guid.NewGuid():N}");
        string fileA = Path.Combine(control, "armA_write_dac.bin");
        string fileB = Path.Combine(control, "armB_read_control_write_dac.bin");
        string controlSddl = $"O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)" +
            $"(A;;0x1200ef;;;{actor.UserSid})(A;OICIIO;FA;;;{actor.UserSid})";
        string requestedSddl = StagingSecurityTestNative.WritableSddl(actor.UserSid);
        void EmitStage(string arm, string executionRole, NativeSecurityStage stage) => output.WriteLine(JsonSerializer.Serialize(new
        {
            Schema = "WinForge.DaclAbStage.v1",
            TestName = testName,
            TokenClassification = classification,
            Arm = arm,
            ExecutionRole = executionRole,
            ReturnValueMeaning = stage.Api == "CreateFileW" ? "1=valid handle, 0=INVALID_HANDLE_VALUE" :
                stage.Api is "SetSecurityInfo" or "GetSecurityInfo" ? "Direct DWORD result" : "BOOL/status",
            Native = stage
        }));

        DaclAbArmResult ExecuteArm(string arm, uint desiredAccess, string path, SecurityDescriptorObservation before)
        {
            bool handleDisposed = false;
            Action<NativeSecurityStage> trace = stage =>
            {
                EmitStage(arm, "ImpersonatedActor", stage);
                if (stage.Stage == "Mutation.HandleDisposed" && stage.ReturnValue == 1)
                    handleDisposed = true;
            };
            NativeAccessResult native = RunAs(actorToken, actor,
                () => StagingSecurityTestNative.SetDaclWithAccessMask(path, desiredAccess, requestedSddl, trace),
                actual => output.WriteLine(JsonSerializer.Serialize(new
                {
                    Schema = "WinForge.DaclAbActor.v1",
                    TestName = testName,
                    Arm = arm,
                    TokenClassification = classification,
                    Actor = actual
                })));
            SecurityDescriptorObservation? after = null;
            try { after = StagingSecurityTestNative.ReadSecurity(path, s => EmitStage(arm, "RunnerObserver", s)); }
            catch (System.ComponentModel.Win32Exception) { }
            bool openSucceeded = native.AccessGranted || native.Step == "SetSecurityInfo";
            int openWin32Error = openSucceeded ? 0 : native.Error;
            uint? setSecurityInfoDword = openSucceeded ? (uint)native.Error : null;
            bool daclChanged = after is not null && !string.Equals(before.Dacl, after.Dacl, StringComparison.Ordinal);
            bool matchesRequested = after is not null && StagingSecurityTestNative.MatchesRequestedExplicitDacl(after, actor.UserSid);
            bool identityAndOwnerPreserved = after is not null && after.Identity == before.Identity &&
                string.Equals(after.OwnerSid, before.OwnerSid, StringComparison.Ordinal);
            return new(arm, desiredAccess, openSucceeded, openWin32Error, setSecurityInfoDword, handleDisposed,
                before, after, daclChanged, matchesRequested, identityAndOwnerPreserved);
        }

        using (var resources = new FixtureResources())
        {
            resources.AddDirectory(control, controlSddl);
            using var controlGuard = fs.Open(control, true);
            resources.AddInheritedFile(fileA);
            resources.AddInheritedFile(fileB);

            var beforeA = StagingSecurityTestNative.ReadSecurity(fileA, s => EmitStage("ArmA", "RunnerObserver", s));
            var beforeB = StagingSecurityTestNative.ReadSecurity(fileB, s => EmitStage("ArmB", "RunnerObserver", s));
            Assert.Equal(beforeA.OwnerSid, beforeB.OwnerSid);
            Assert.Equal(beforeA.GroupSid, beforeB.GroupSid);
            Assert.Equal(beforeA.Protected, beforeB.Protected);
            Assert.Equal(beforeA.Dacl, beforeB.Dacl);

            var armA = ExecuteArm("ArmA_WRITE_DAC", 0x00040000u, fileA, beforeA);
            var armB = ExecuteArm("ArmB_READ_CONTROL_WRITE_DAC", 0x00060000u, fileB, beforeB);
            string evaluation = StagingSecurityTestNative.EvaluateDaclAbExperiment(armA, armB);
            output.WriteLine(JsonSerializer.Serialize(new
            {
                Schema = "WinForge.DaclMaskAbExperiment.v1",
                TestName = testName,
                TokenClassification = classification,
                RootCauseStatus = "OpenUntilVmEvidenceReviewed",
                ProductAclUnchanged = true,
                Evaluation = evaluation,
                ArmA = armA,
                ArmB = armB
            }));

            Assert.True(armA.HandleDisposedCleanly, "Arm A mutation handle was not disposed cleanly.");
            Assert.True(armB.HandleDisposedCleanly, "Arm B mutation handle was not disposed cleanly.");
            Assert.True(armA.IdentityAndOwnerPreserved, "Arm A changed file identity or owner unexpectedly.");
            Assert.True(armB.IdentityAndOwnerPreserved, "Arm B changed file identity or owner unexpectedly.");
            Assert.True(evaluation is not ("InvalidExperimentSetup" or "InconsistentObservation"),
                $"DACL A/B experiment observation was invalid or inconsistent: {evaluation}");
        }

        bool cleanupVerified = !File.Exists(fileA) && !File.Exists(fileB) && !Directory.Exists(control);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            Schema = "WinForge.DaclMaskAbCleanup.v1",
            TestName = testName,
            ControlDirectory = control,
            CleanupVerified = cleanupVerified
        }));
        Assert.True(cleanupVerified, "DACL A/B fixture resources remained after owned cleanup.");
    }
    private static NativeAccessResult RunAs(SafeAccessTokenHandle token, TestTokenContext expected, Func<NativeAccessResult> attempt,
        Action<TestTokenContext> observeActor) =>
        WindowsIdentity.RunImpersonated(token, () =>
        {
            var actual = StagingSecurityTestNative.CurrentContext();
            observeActor(actual);
            Assert.Equal(expected.UserSid, actual.UserSid);
            Assert.Equal(expected.Elevated, actual.Elevated);
            Assert.Equal(expected.IntegrityRid, actual.IntegrityRid);
            Assert.Equal(2, actual.TokenType);
            Assert.Equal(2, actual.ImpersonationLevel);
            Assert.False(actual.Elevated);
            return attempt(); // Windows access checks actually execute while impersonating the independently obtained token.
        });

    internal sealed class FixtureResources : IDisposable
    {
        private readonly List<string> _paths = [];
        internal HashSet<StagingObjectIdentity> KnownIdentities { get; } = [];
        internal void AddDirectory(string path, string sddl)
        {
            var id = StagingSecurityTestNative.CreateDirectoryWithAcl(path, sddl);
            KnownIdentities.Add(id); _paths.Add(path);
        }
        internal void AddInheritedFile(string path)
        {
            StagingSecurityVmEnvironment.RequireFixturePath(path);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write("inert positive control"u8);
            KnownIdentities.Add(StagingSecurityTestNative.IdentityAt(path)); _paths.Add(path);
        }
        internal void ObserveKnown(string path, NativeAccessResult attempt)
        {
            if (attempt.CreatedIdentity is not null) KnownIdentities.Add(attempt.CreatedIdentity);
            try
            {
                var id = StagingSecurityTestNative.IdentityAt(path);
                if (!KnownIdentities.Contains(id)) return; // Never adopt an object merely from its pathname.
                if (!_paths.Contains(path, StringComparer.OrdinalIgnoreCase)) _paths.Add(path);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { }
        }
        public void Dispose()
        {
            foreach (string path in _paths.AsEnumerable().Reverse()) StagingSecurityTestNative.DeleteExact(path, KnownIdentities);
        }
    }
}
