using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WinForge.Platform.Windows.Apps;

namespace WinForge.Platform.Windows.Tests.Security;

internal sealed record TestTokenGroup(string Sid, uint Attributes);
internal sealed record TestTokenContext(string UserSid, bool Elevated, int ElevationType, int IntegrityRid,
    bool AppContainer, IReadOnlyList<TestTokenGroup> RelevantGroups, int TokenType = 1, int? ImpersonationLevel = null);
internal sealed record NativeAccessResult(bool Succeeded, int Error, string Step, bool SideEffect = false,
    StagingObjectIdentity? CreatedIdentity = null, bool AccessGranted = false);
internal sealed record SecurityOpenParameters(uint DesiredAccess, uint ShareMode = 7,
    uint CreationDisposition = 3, uint FlagsAndAttributes = 0x02200000);
internal sealed record NativeSecurityStage(string Stage, string Api, string Path, TestTokenContext Actor,
    long? ReturnValue = null, int? Error = null, SecurityOpenParameters? Open = null, uint? SecurityInformation = null);
internal sealed record SecurityAceObservation(int Index, string Type, string Flags, bool Inherited,
    bool InheritOnly, string? Sid, string? Qualifier, string? AccessMask, string Binary);
internal sealed record SecurityDescriptorObservation(string Path, StagingObjectIdentity Identity,
    string? OwnerSid, string? GroupSid, string Dacl, string ControlFlags, bool Protected, bool DaclPresent,
    bool NullDacl, IReadOnlyList<SecurityAceObservation> Aces);
internal sealed record DaclAbArmResult(string Arm, uint DesiredAccess, bool OpenSucceeded, int OpenWin32Error,
    uint? SetSecurityInfoDword, bool HandleDisposedCleanly, SecurityDescriptorObservation Before,
    SecurityDescriptorObservation? After, bool DaclChanged, bool MatchesRequestedDacl, bool IdentityAndOwnerPreserved);
internal sealed record LinkedTokenDiagnosticResult(TestTokenContext Runner, int SessionId, bool QuerySucceeded,
    int Win32Error, bool ReturnedNonZeroHandle, bool HandleDisposedCleanly, TestTokenContext? LinkedContext,
    string? ValidationFailure, string Diagnosis);

// Test-only interop. No credentials, logon, account creation, elevation or process launch APIs.
internal static class StagingSecurityTestNative
{
    internal const string AdminSid = "S-1-5-32-544";
    internal static TestTokenContext CurrentContext()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return Context(identity.AccessToken);
    }
    internal static TestTokenContext Context(SafeAccessTokenHandle token)
    {
        string user = ReadToken(token, 1, p => new SecurityIdentifier(Marshal.ReadIntPtr(p)).Value);
        int integrity = ReadToken(token, 25, p => int.Parse(new SecurityIdentifier(Marshal.ReadIntPtr(p)).Value.Split('-')[^1]));
        var groups = ReadToken(token, 2, p =>
        {
            int count = Marshal.ReadInt32(p);
            if (count is < 0 or > 4096) throw new InvalidDataException("Invalid token group count.");
            int offset = Marshal.OffsetOf<TokenGroupsFirst>(nameof(TokenGroupsFirst.First)).ToInt32();
            var result = new List<TestTokenGroup>();
            for (int index = 0; index < count; index++)
            {
                var group = Marshal.PtrToStructure<SidAndAttributes>(p + offset + index * Marshal.SizeOf<SidAndAttributes>());
                string sid = new SecurityIdentifier(group.Sid).Value;
                if (sid is AdminSid or "S-1-5-32-545" or "S-1-5-11" or "S-1-1-0") result.Add(new(sid, group.Attributes));
            }
            return result;
        });
        int type = ReadToken(token, 8, Marshal.ReadInt32);
        return new(user, ReadToken(token, 20, Marshal.ReadInt32) != 0,
            ReadToken(token, 18, Marshal.ReadInt32), integrity, ReadToken(token, 29, Marshal.ReadInt32) != 0, groups,
            type, type == 2 ? ReadToken(token, 9, Marshal.ReadInt32) : null);
    }
    internal static string? ValidateSeparateContext(TestTokenContext runner, TestTokenContext actor, string expectedSid)
    {
        if (actor.UserSid != expectedSid || actor.UserSid == runner.UserSid) return "Separate token SID does not match the independently configured distinct account.";
        if (!actor.UserSid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || actor.Elevated || actor.AppContainer || actor.IntegrityRid != 0x2000 ||
            actor.RelevantGroups.Any(g => g.Sid == AdminSid)) return "Actor must be a distinct, non-administrative medium-integrity Windows account (not a filtered administrator).";
        return null;
    }
    internal static string? ValidateLinkedContext(TestTokenContext runner, TestTokenContext actor)
    {
        if (!runner.Elevated || runner.ElevationType != 2 || actor.UserSid != runner.UserSid || actor.Elevated ||
            actor.ElevationType != 3 || actor.IntegrityRid != 0x2000 || actor.AppContainer ||
            !actor.RelevantGroups.Any(g => g.Sid == AdminSid && (g.Attributes & 0x10) != 0 && (g.Attributes & 4) == 0))
            return "A genuine same-user limited UAC linked token with deny-only Administrators SID is required.";
        return null;
    }
    internal static SafeAccessTokenHandle SeparateToken(int processId, string expectedSid)
    {
        using var process = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION.
        if (process.IsInvalid) throw Error();
        if (!OpenProcessToken(process, 0x000A, out var primary)) { var error = Error(); primary.Dispose(); throw error; }
        using (primary)
        {
            string? failure = ValidateSeparateContext(CurrentContext(), Context(primary), expectedSid);
            if (failure is not null) throw new InvalidOperationException(failure);
            return DuplicateForImpersonation(primary);
        }
    }
    internal static SafeAccessTokenHandle LinkedToken()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        using var linked = ReadToken(identity.AccessToken, 19, p => new SafeAccessTokenHandle(Marshal.ReadIntPtr(p)));
        string? failure = ValidateLinkedContext(Context(identity.AccessToken), Context(linked));
        if (failure is not null) throw new InvalidOperationException(failure);
        return DuplicateForImpersonation(linked);
    }
    internal static int SessionId(SafeAccessTokenHandle token) => ReadToken(token, 12, Marshal.ReadInt32);
    internal static LinkedTokenDiagnosticResult DiagnoseLinkedTokenQuery()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        var runner = Context(identity.AccessToken);
        int sessionId = SessionId(identity.AccessToken);
        IntPtr buffer = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            if (!GetTokenInformation(identity.AccessToken, 19, buffer, IntPtr.Size, out _))
            {
                int win32 = Marshal.GetLastWin32Error();
                string failureDiagnosis = DiagnoseLinkedTokenState(runner, sessionId, false, win32, null, null);
                return new(runner, sessionId, false, win32, false, true, null, null, failureDiagnosis);
            }

            IntPtr rawHandle = Marshal.ReadIntPtr(buffer);
            bool nonZero = rawHandle != IntPtr.Zero;
            if (!nonZero)
            {
                const string zeroFailure = "TokenLinkedToken returned IntPtr.Zero.";
                string zeroDiagnosis = DiagnoseLinkedTokenState(runner, sessionId, false, 0, null, zeroFailure);
                return new(runner, sessionId, false, 0, false, true, null, zeroFailure, zeroDiagnosis);
            }

            TestTokenContext? linkedContext = null;
            string? validationFailure = null;
            int effectiveError = 0;
            bool querySucceeded = true;
            bool duplicatedDisposedCleanly = true;
            var linked = new SafeAccessTokenHandle(rawHandle);
            try
            {
                if (linked.IsInvalid)
                {
                    querySucceeded = false;
                    validationFailure = "TokenLinkedToken returned an invalid handle.";
                }
                else
                {
                    linkedContext = Context(linked);
                    validationFailure = ValidateLinkedContext(runner, linkedContext);
                    if (validationFailure is null)
                    {
                        var duplicated = DuplicateForImpersonation(linked);
                        try
                        {
                            // Confirm the linked token can actually be duplicated at SecurityImpersonation level.
                            var impContext = Context(duplicated);
                            if (impContext.TokenType != 2 || impContext.ImpersonationLevel != 2)
                                validationFailure = "Duplicated linked token did not yield SecurityImpersonation level.";
                        }
                        finally
                        {
                            duplicated.Dispose();
                            duplicatedDisposedCleanly = duplicated.IsClosed;
                        }
                    }
                }
            }
            catch (Win32Exception ex)
            {
                querySucceeded = false;
                effectiveError = ex.NativeErrorCode;
                validationFailure = $"Linked token inspection or impersonation duplication failed with Win32 {ex.NativeErrorCode}.";
            }
            finally
            {
                linked.Dispose();
            }

            string diagnosis = DiagnoseLinkedTokenState(runner, sessionId, querySucceeded, effectiveError, linkedContext, validationFailure);
            return new(runner, sessionId, querySucceeded, effectiveError, true, linked.IsClosed && duplicatedDisposedCleanly,
                linkedContext, validationFailure, diagnosis);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
    internal static string DiagnoseLinkedTokenState(TestTokenContext runner, int sessionId, bool querySucceeded,
        int win32Error, TestTokenContext? linked, string? validationFailure)
    {
        if (!querySucceeded)
        {
            if (win32Error == 1312 && runner.ElevationType == 1)
                return $"TokenLinkedToken returned Win32 1312 (ERROR_NO_SUCH_LOGON_SESSION) with TokenElevationTypeDefault (1) in session {sessionId}: current logon has no split UAC linked token (for example built-in Administrator with FilterAdministratorToken=0 or UAC disabled). Use a genuine split-token local administrator account; never substitute a synthetic restricted token.";
            if (win32Error == 1312)
                return $"TokenLinkedToken returned Win32 1312 (ERROR_NO_SUCH_LOGON_SESSION) with ElevationType={runner.ElevationType} in session {sessionId}: no linked logon session available for this token.";
            return $"TokenLinkedToken query failed with Win32 {win32Error} (ElevationType={runner.ElevationType}, SessionId={sessionId}).";
        }
        if (validationFailure is not null || linked is null)
            return $"TokenLinkedToken returned a handle, but validation rejected it: {validationFailure ?? "Missing linked token context."}";
        return "Genuine split UAC linked token acquired and validated (owner handle closed cleanly).";
    }
    internal static string EvaluateDaclAbExperiment(DaclAbArmResult armA, DaclAbArmResult armB)
    {
        if (armA.DesiredAccess != 0x00040000u || armB.DesiredAccess != 0x00060000u ||
            armA.Before.OwnerSid != armB.Before.OwnerSid || armA.Before.GroupSid != armB.Before.GroupSid ||
            armA.Before.Protected != armB.Before.Protected || armA.Before.Dacl != armB.Before.Dacl)
            return "InvalidExperimentSetup";

        if (!IsArmConsistent(armA) || !IsArmConsistent(armB))
            return "InconsistentObservation";

        if (armA.OpenSucceeded && armA.SetSecurityInfoDword == 5 && armB.OpenSucceeded && armB.SetSecurityInfoDword == 0)
            return "SupportsReadControlHypothesis";
        if (armA.OpenSucceeded && armA.SetSecurityInfoDword == 0 && armB.OpenSucceeded && armB.SetSecurityInfoDword == 0)
            return "RefutesReadControlHypothesis_BothSucceeded";
        if ((!armA.OpenSucceeded && armA.OpenWin32Error == 5 || armA.SetSecurityInfoDword == 5) &&
            (!armB.OpenSucceeded && armB.OpenWin32Error == 5 || armB.SetSecurityInfoDword == 5))
            return "RefutesReadControlHypothesis_BothDenied";
        return "Inconclusive_UnexpectedError";
    }
    private static bool IsArmConsistent(DaclAbArmResult arm)
    {
        if (!arm.HandleDisposedCleanly || !arm.IdentityAndOwnerPreserved || arm.After is null)
            return false;
        if (!arm.OpenSucceeded)
            return arm.SetSecurityInfoDword is null && !arm.DaclChanged;
        if (arm.SetSecurityInfoDword is null)
            return false;
        return arm.SetSecurityInfoDword == 0
            ? arm.DaclChanged && arm.MatchesRequestedDacl
            : !arm.DaclChanged;
    }
    private static SafeAccessTokenHandle DuplicateForImpersonation(SafeAccessTokenHandle token)
    {
        if (!DuplicateTokenEx(token, 0x000E, IntPtr.Zero, 2, 2, out var duplicate))
        { var error = Error(); duplicate.Dispose(); throw error; }
        return duplicate;
    }
    private static T ReadToken<T>(SafeAccessTokenHandle token, int kind, Func<IntPtr, T> read)
    {
        GetTokenInformation(token, kind, IntPtr.Zero, 0, out int needed);
        if (needed is <= 0 or > 1024 * 1024) throw Error();
        IntPtr buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(token, kind, buffer, needed, out _)) throw Error();
            return read(buffer);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static string WritableSddl(string actorSid) =>
        $"O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;{new SecurityIdentifier(actorSid).Value})";

    internal static StagingObjectIdentity CreateDirectoryWithAcl(string path, string sddl)
    {
        StagingSecurityVmEnvironment.RequireFixturePath(path);
        WithDescriptor(sddl, p =>
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = p };
            if (!CreateDirectoryW(path, ref attributes)) throw Error();
            return 0;
        });
        return IdentityAt(path);
    }
    internal static StagingObjectIdentity IdentityAt(string path)
    {
        using var handle = OpenObject(path, 0x20080);
        return Identity(handle);
    }
    internal static void DeleteExact(string path, ISet<StagingObjectIdentity> createdIdentities)
    {
        StagingSecurityVmEnvironment.RequireFixturePath(path);
        using var handle = CreateFileW(path, 0x30080, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 2 or 3) return;
            throw new Win32Exception(error);
        }
        if (!createdIdentities.Contains(Identity(handle))) throw new InvalidOperationException("Refusing cleanup of an unrecorded object.");
        IntPtr disposition = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(disposition, 1);
            if (!SetFileInformationByHandle(handle, 4, disposition, 1)) throw Error();
        }
        finally { Marshal.FreeHGlobal(disposition); }
    }
    private static StagingObjectIdentity Identity(SafeFileHandle handle)
    {
        IntPtr buffer = Marshal.AllocHGlobal(24);
        try
        {
            if (!GetFileInformationByHandleEx(handle, 18, buffer, 24)) throw Error();
            var id = Marshal.PtrToStructure<FileIdInfo>(buffer);
            return new(id.Volume, $"{id.Low:X16}{id.High:X16}");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    private static SafeFileHandle OpenObject(string path, uint access)
    {
        var handle = CreateFileW(path, access, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) { var error = Error(); handle.Dispose(); throw error; }
        return handle;
    }

    // These three probes only open and close handles. WRITE_DAC being granted is itself evidence,
    // independently of whether a later SetSecurityInfo succeeds. Never substitute the combined open
    // for the original WRITE_DAC-only mutation handle.
    internal static void ProbeSecurityAccess(string path, Action<NativeSecurityStage> trace)
    {
        StagingSecurityVmEnvironment.RequireFixturePath(path);
        foreach (uint access in new uint[] { 0x20000, 0x40000, 0x60000 })
        {
            var parameters = new SecurityOpenParameters(access);
            TraceSecurity(trace, "AccessOnly.Begin", "CreateFileW", path, open: parameters);
            using (var handle = CreateFileW(path, access, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            {
                int error = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
                TraceSecurity(trace, "AccessOnly.End", "CreateFileW", path, handle.IsInvalid ? 0 : 1, error, parameters);
            }
            TraceSecurity(trace, "AccessOnly.HandleDisposed", "SafeFileHandle.Dispose", path, open: parameters);
        }
    }

    internal static SecurityDescriptorObservation ReadSecurity(string path, Action<NativeSecurityStage> trace)
    {
        StagingSecurityVmEnvironment.RequireFixturePath(path);
        var parameters = new SecurityOpenParameters(0x20000); // READ_CONTROL; no data access/pinning.
        TraceSecurity(trace, "Read.Begin", "CreateFileW", path, open: parameters);
        using var handle = CreateFileW(path, parameters.DesiredAccess, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        int openError = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        TraceSecurity(trace, "Read.End", "CreateFileW", path, handle.IsInvalid ? 0 : 1, openError, parameters);
        if (handle.IsInvalid) throw new Win32Exception(openError);
        TraceSecurity(trace, "Read.Begin", "GetSecurityInfo", path, information: 7);
        uint error = GetSecurityInfo(handle, 1, 7, out _, out _, out _, out _, out var descriptor);
        try
        {
            TraceSecurity(trace, "Read.End", "GetSecurityInfo", path, error, (int)error, information: 7);
            if (error != 0) throw new Win32Exception((int)error);
            byte[] bytes = new byte[checked((int)GetSecurityDescriptorLength(descriptor))];
            Marshal.Copy(descriptor, bytes, 0, bytes.Length);
            var security = new RawSecurityDescriptor(bytes, 0);
            var aces = new List<SecurityAceObservation>();
            if (security.DiscretionaryAcl is { } acl)
                for (int index = 0; index < acl.Count; index++)
                {
                    var ace = acl[index];
                    byte[] binary = new byte[ace.BinaryLength];
                    ace.GetBinaryForm(binary, 0);
                    aces.Add(new(index, ace.AceType.ToString(), ace.AceFlags.ToString(), ace.IsInherited,
                        (ace.AceFlags & AceFlags.InheritOnly) != 0, (ace as KnownAce)?.SecurityIdentifier.Value,
                        (ace as QualifiedAce)?.AceQualifier.ToString(),
                        ace is KnownAce known ? $"0x{known.AccessMask:X8}" : null, Convert.ToBase64String(binary)));
                }
            return new(path, Identity(handle), security.Owner?.Value, security.Group?.Value,
                security.GetSddlForm(AccessControlSections.Access), security.ControlFlags.ToString(),
                (security.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0,
                (security.ControlFlags & ControlFlags.DiscretionaryAclPresent) != 0,
                security.DiscretionaryAcl is null, aces);
        }
        finally { if (descriptor != IntPtr.Zero) LocalFree(descriptor); }
    }

    internal static bool MatchesRequestedExplicitDacl(SecurityDescriptorObservation observation, string actorSid)
    {
        var requested = new RawSecurityDescriptor(WritableSddl(actorSid)).DiscretionaryAcl!;
        var binaryAces = requested.Cast<GenericAce>().Select(ace =>
        {
            byte[] bytes = new byte[ace.BinaryLength];
            ace.GetBinaryForm(bytes, 0);
            return Convert.ToBase64String(bytes);
        });
        return observation.DaclPresent && !observation.NullDacl &&
            observation.Aces.Where(a => !a.Inherited).Select(a => a.Binary).SequenceEqual(binaryAces);
    }

    private static void TraceSecurity(Action<NativeSecurityStage>? trace, string stage, string api, string path,
        long? result = null, int? error = null, SecurityOpenParameters? open = null, uint? information = null)
    {
        if (trace is not null) trace(new(stage, api, path, CurrentContext(), result, error, open, information));
    }

    internal static NativeAccessResult Attempt(string operation, string file, string directory, string alternate,
        string actorSid, string junctionTarget, Action<NativeSecurityStage>? trace = null)
    {
        foreach (string path in new[] { file, directory, alternate, junctionTarget })
            StagingSecurityVmEnvironment.RequireFixturePath(path);
        switch (operation)
        {
            case "OpenWrite": return OpenAttempt(file, 0x40000000, false, false);
            case "Overwrite": return OpenAttempt(file, 0x40000000, true, false);
            case "Append": return OpenAttempt(file, 4, true, false);
            case "Truncate": return OpenAttempt(file, 0x40000000, false, true);
            case "Delete": return BoolResult(DeleteFileW(file), "DeleteFileW");
            case "Rename": return BoolResult(MoveFileExW(file, alternate, 0), "MoveFileExW");
            case "Replace": return BoolResult(MoveFileExW(alternate, file, 1), "MoveFileExW(REPLACE_EXISTING)");
            case "DeleteParent": return BoolResult(RemoveDirectoryW(directory), "RemoveDirectoryW");
            case "RenameParent": return BoolResult(MoveFileExW(directory, alternate, 0), "MoveFileExW(directory)");
            case "OpenDeleteParent":
                // Access-only probe: no disposition/rename, and no conflicting share mode of our own.
                using (var handle = CreateFileW(directory, 0x10000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
                    return HandleResult(handle, "CreateFileW(directory, DELETE, SHARE_RWD)", false);
            case "CreateFile":
                using (var created = CreateFileW(alternate, 0x40000000, 7, IntPtr.Zero, 1, 0x00200000, IntPtr.Zero))
                    return HandleResult(created, "CreateFileW(CREATE_NEW)", true);
            case "ChangeDacl": return SetSecurity(file, 0x40000, 4, WritableSddl(actorSid), trace);
            case "ChangeOwner": return SetSecurity(file, 0x80000, 1, $"O:{new SecurityIdentifier(actorSid).Value}", trace);
            case "Hardlink": return BoolResult(CreateHardLinkW(alternate, file, IntPtr.Zero), "CreateHardLinkW");
            case "Junction": return Junction(alternate, junctionTarget);
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }
    internal static NativeAccessResult SetDaclWithAccessMask(string path, uint desiredAccess, string sddl,
        Action<NativeSecurityStage>? trace)
    {
        if (desiredAccess is not (0x00040000u or 0x00060000u))
            throw new ArgumentOutOfRangeException(nameof(desiredAccess), "Only WRITE_DAC (0x00040000) or READ_CONTROL | WRITE_DAC (0x00060000) are valid A/B masks.");
        StagingSecurityVmEnvironment.RequireFixturePath(path);
        return SetSecurity(path, desiredAccess, 4, sddl, trace);
    }
    private static NativeAccessResult SetSecurity(string path, uint access, uint information, string sddl,
        Action<NativeSecurityStage>? trace)
    {
        var parameters = new SecurityOpenParameters(access);
        TraceSecurity(trace, "Mutation.Begin", "CreateFileW", path, open: parameters);
        var handle = CreateFileW(path, access, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        try
        {
            int openError = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
            TraceSecurity(trace, "Mutation.End", "CreateFileW", path, handle.IsInvalid ? 0 : 1, openError, parameters);
            if (handle.IsInvalid) return new(false, openError, "CreateFileW(security access)");
            return WithDescriptor(sddl, p =>
            {
                IntPtr owner = IntPtr.Zero, dacl = IntPtr.Zero;
                if (information == 1)
                {
                    TraceSecurity(trace, "Descriptor.Begin", "GetSecurityDescriptorOwner", path);
                    bool read = GetSecurityDescriptorOwner(p, out owner, out _);
                    int readError = read ? 0 : Marshal.GetLastWin32Error();
                    TraceSecurity(trace, "Descriptor.End", "GetSecurityDescriptorOwner", path, read ? 1 : 0, readError);
                    if (!read || owner == IntPtr.Zero) throw new InvalidDataException("Missing fixture owner SID.");
                }
                if (information == 4)
                {
                    TraceSecurity(trace, "Descriptor.Begin", "GetSecurityDescriptorDacl", path);
                    bool read = GetSecurityDescriptorDacl(p, out bool present, out dacl, out _);
                    int readError = read ? 0 : Marshal.GetLastWin32Error();
                    TraceSecurity(trace, "Descriptor.End", "GetSecurityDescriptorDacl", path, read ? 1 : 0, readError);
                    if (!read || !present || dacl == IntPtr.Zero)
                        throw new InvalidDataException("A null/missing fixture DACL must never be applied.");
                }
                TraceSecurity(trace, "Mutation.Begin", "SetSecurityInfo", path, information: information);
                uint error = SetSecurityInfo(handle, 1, information, owner, IntPtr.Zero, dacl, IntPtr.Zero);
                // SetSecurityInfo returns the error directly; GetLastWin32Error is not its result.
                TraceSecurity(trace, "Mutation.End", "SetSecurityInfo", path, error, (int)error, information: information);
                return new NativeAccessResult(error == 0, (int)error, "SetSecurityInfo", error == 0, AccessGranted: true);
            });
        }
        finally
        {
            handle.Dispose();
            TraceSecurity(trace, "Mutation.HandleDisposed", "SafeFileHandle.Dispose", path, handle.IsClosed ? 1 : 0, 0, open: parameters);
        }
    }
    private static NativeAccessResult OpenAttempt(string path, uint access, bool write, bool truncate)
    {
        using var handle = CreateFileW(path, access, 7, IntPtr.Zero, truncate ? 5u : 3u, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) return new(false, Marshal.GetLastWin32Error(), "CreateFileW");
        if (!write) return new(true, 0, truncate ? "CreateFileW(TRUNCATE_EXISTING)" : "CreateFileW(write access)", truncate);
        byte[] bytes = "adversarial inert write"u8.ToArray();
        bool success = WriteFile(handle, bytes, bytes.Length, out int written, IntPtr.Zero);
        return new(success && written == bytes.Length, success ? 0 : Marshal.GetLastWin32Error(), "WriteFile", true);
    }
    private static NativeAccessResult Junction(string link, string target)
    {
        // Junction creation needs no fabricated token or symbolic-link privilege. A successful first
        // directory creation is already an unauthorized side effect even if FSCTL later fails.
        if (!CreateDirectoryWNoAttributes(link, IntPtr.Zero)) return new(false, Marshal.GetLastWin32Error(), "CreateDirectoryW(junction)");
        using var handle = CreateFileW(link, 0x40000100, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) return new(false, Marshal.GetLastWin32Error(), "CreateFileW(junction)", true);
        var identity = Identity(handle);
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + target.TrimEnd('\\'));
        byte[] print = Encoding.Unicode.GetBytes(target.TrimEnd('\\'));
        byte[] data = new byte[16 + substitute.Length + 2 + print.Length + 2];
        BitConverter.GetBytes(0xA0000003u).CopyTo(data, 0);
        BitConverter.GetBytes(checked((ushort)(data.Length - 8))).CopyTo(data, 4);
        BitConverter.GetBytes((ushort)substitute.Length).CopyTo(data, 10);
        BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(data, 12);
        BitConverter.GetBytes((ushort)print.Length).CopyTo(data, 14);
        substitute.CopyTo(data, 16); print.CopyTo(data, 16 + substitute.Length + 2);
        bool result = DeviceIoControl(handle, 0x000900A4, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
        return new(result, result ? 0 : Marshal.GetLastWin32Error(), "FSCTL_SET_REPARSE_POINT", true, identity);
    }
    private static NativeAccessResult HandleResult(SafeFileHandle handle, string step, bool sideEffect) =>
        handle.IsInvalid ? new(false, Marshal.GetLastWin32Error(), step) : new(true, 0, step, sideEffect, Identity(handle));
    private static NativeAccessResult BoolResult(bool success, string step) => new(success, success ? 0 : Marshal.GetLastWin32Error(), step, success);
    private static T WithDescriptor<T>(string sddl, Func<IntPtr, T> action)
    {
        var descriptor = new RawSecurityDescriptor(sddl);
        byte[] bytes = new byte[descriptor.BinaryLength]; descriptor.GetBinaryForm(bytes, 0);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { return action(pin.AddrOfPinnedObject()); }
        finally { pin.Free(); }
    }
    private static Win32Exception Error() => new(Marshal.GetLastWin32Error());
    [StructLayout(LayoutKind.Sequential)] private struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenGroupsFirst { public uint Count; public SidAndAttributes First; }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct FileIdInfo { public ulong Volume, Low, High; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, IntPtr attributes, int impersonationLevel, int type, out SafeAccessTokenHandle duplicate);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr buffer, int size, out int needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr attributes, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryWNoAttributes(string path, IntPtr attributes);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, IntPtr buffer, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, IntPtr buffer, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFileW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string existing, string target, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr attributes);
    [DllImport("advapi32.dll")]
    private static extern uint SetSecurityInfo(SafeFileHandle handle, int type, uint information, IntPtr owner,
        IntPtr group, IntPtr dacl, IntPtr sacl);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int type, uint information, out IntPtr owner,
        out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorOwner(IntPtr descriptor, out IntPtr owner, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorDacl(IntPtr descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present,
        out IntPtr dacl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle handle, byte[] bytes, int count, out int written, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
