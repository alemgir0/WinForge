using System.IO;
using System.Security.AccessControl;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinForge.Platform.Windows.Apps;

namespace WinForge.Platform.Windows.Tests.Security;

internal static class StagingSecurityVmEnvironment
{
    internal const string VmAssertion = "WINFORGE_DISPOSABLE_TEST_VM";
    internal const string FixtureVariable = "WINFORGE_STAGING_VM_FIXTURE_ROOT";
    internal const string StandardPid = "WINFORGE_STAGING_STANDARD_USER_PID";
    internal const string StandardSid = "WINFORGE_STAGING_STANDARD_USER_SID";
    internal const string MarkerName = "disposable-security-fixture.json";
    internal static string LabRoot => CanonicalLabRoot(Environment.GetEnvironmentVariable(FixtureVariable) ?? "");
    internal static string ScratchParent => Path.Combine(LabRoot, "scratch");

    internal static string? BasicSkipReason(bool windows, string? optIn, string? assertion, string? path)
    {
        if (!windows) return "NotExecuted: Windows is required.";
        if (optIn != "1") return "NotExecuted: WINFORGE_RUN_STAGING_SECURITY_TESTS=1 is required; no adversarial operation was attempted.";
        if (assertion != "1") return "NotExecuted: an explicit disposable-test-VM assertion is missing; opt-in alone cannot authorize testing on a development machine.";
        try { _ = CanonicalLabRoot(path ?? ""); }
        catch (ArgumentException) { return "NotExecuted: fixture root must be an explicit local drive-root child named WinForgeSecurityLab."; }
        return null;
    }
    internal static string CanonicalLabRoot(string path)
    {
        if (path.Length != 22 || !char.IsAsciiLetter(path[0]) || path[1..] != @":\WinForgeSecurityLab")
            throw new ArgumentException("A dedicated <drive>:\\WinForgeSecurityLab fixture is required.");
        return Path.GetFullPath(path);
    }
    internal static void RequireFixturePath(string path)
    {
        string? reason = BasicSkipReason(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable(StagingSecurityFactAttribute.OptIn),
            Environment.GetEnvironmentVariable(VmAssertion), Environment.GetEnvironmentVariable(FixtureVariable));
        if (reason is not null) throw new InvalidOperationException(reason);
        string root = LabRoot + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || path.IndexOf(':', 2) >= 0 ||
            path.Split(['\\', '/'], StringSplitOptions.None).Any(s => s is "." or ".."))
            throw new InvalidOperationException("Refusing a mutation outside the dedicated fixture or against its root.");
    }

    internal static string? SkipReason(bool administrator, bool separate = false, bool linked = false)
    {
        string? basic = BasicSkipReason(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable(StagingSecurityFactAttribute.OptIn),
            Environment.GetEnvironmentVariable(VmAssertion), Environment.GetEnvironmentVariable(FixtureVariable));
        if (basic is not null) return basic;
        string phase = "runner-token";
        try
        {
            var runner = StagingSecurityTestNative.CurrentContext();
            if (administrator && (!runner.Elevated || runner.IntegrityRid < 0x3000))
                return "NotExecuted: an already elevated high-integrity VM test process is required; no auto-elevation.";
            phase = "isolated-root/marker/scratch";
            using var guard = GuardLab();
            if (separate)
            {
                phase = "independent-standard-user-token";
                if (!int.TryParse(Environment.GetEnvironmentVariable(StandardPid), out int pid) || pid <= 0 ||
                    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(StandardSid)))
                    return "NotExecuted: independently provisioned standard-user process PID and expected distinct user SID are required; no account/password will be created or requested.";
                using var token = GetSeparateToken();
            }
            if (linked)
            {
                phase = "genuine-UAC-linked-token";
                var diag = StagingSecurityTestNative.DiagnoseLinkedTokenQuery();
                if (!diag.QuerySucceeded || diag.ValidationFailure is not null)
                    return $"NotExecuted: genuine-UAC-linked-token unavailable (ElevationType={diag.Runner.ElevationType}, SessionId={diag.SessionId}, Win32={diag.Win32Error}). {diag.Diagnosis} No test mutation was attempted.";
            }
            return null;
        }
        catch (FixturePrerequisiteException ex) { return "NotExecuted: " + ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException or JsonException)
        {
            // Do not leak usernames, process paths or arbitrary exception text from prerequisite discovery.
            int error = ex is System.ComponentModel.Win32Exception native ? native.NativeErrorCode : ex.HResult;
            return $"NotExecuted: {phase} prerequisites could not be established ({ex.GetType().Name}, error {error}). No test mutation was attempted.";
        }
    }
    internal static SafeAccessTokenHandle GetSeparateToken() => StagingSecurityTestNative.SeparateToken(
        int.Parse(Environment.GetEnvironmentVariable(StandardPid)!), Environment.GetEnvironmentVariable(StandardSid)!);

    internal static IDisposable GuardLab()
    {
        // Rechecked at execution, not just discovery. These handles remain alive through fixture cleanup.
        string? basic = BasicSkipReason(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable(StagingSecurityFactAttribute.OptIn),
            Environment.GetEnvironmentVariable(VmAssertion), Environment.GetEnvironmentVariable(FixtureVariable));
        if (basic is not null) throw new InvalidOperationException(basic);
        var handles = new HandleSet();
        try
        {
            var fs = new WindowsSecureStagingFileSystem();
            if (!fs.IsLocalFixedNtfs(LabRoot)) throw new FixturePrerequisiteException("Local fixed NTFS is required for the isolated VM fixture.");
            if (!Directory.Exists(LabRoot)) throw new FixturePrerequisiteException("The independently provisioned WinForgeSecurityLab root is missing or inaccessible.");
            string drive = Path.GetPathRoot(LabRoot)!;
            foreach (string path in new[] { drive, LabRoot })
            {
                var item = fs.Open(path, true); handles.Add(item);
                var state = item.Inspect();
                WindowsSecureDeploymentStagingProvider.CheckObject(state, true);
                WindowsSecureDeploymentStagingProvider.CheckSecurity(state, path == LabRoot, path != LabRoot);
            }
            string markerPath = Path.Combine(LabRoot, MarkerName);
            if (!File.Exists(markerPath)) throw new FixturePrerequisiteException("The protected disposable-security-fixture.json operator assertion is missing or inaccessible.");
            var marker = fs.Open(markerPath, false); handles.Add(marker);
            var markerState = marker.Inspect();
            WindowsSecureDeploymentStagingProvider.CheckObject(markerState, false);
            WindowsSecureDeploymentStagingProvider.CheckSecurity(markerState, true, false);
            if (markerState.Length > 4096) throw new FixturePrerequisiteException("The protected fixture marker exceeds 4096 bytes.");
            using var json = JsonDocument.Parse(marker.Content, new JsonDocumentOptions { MaxDepth = 4 });
            if (!ValidMarker(json.RootElement)) throw new FixturePrerequisiteException("The disposable fixture marker schema/assertions are invalid.");
            // Scratch parent is protected too. Only individual positive-control objects get actor writes.
            if (!Directory.Exists(ScratchParent)) throw new FixturePrerequisiteException("The protected scratch child directory is missing or inaccessible.");
            var scratch = fs.Open(ScratchParent, true); handles.Add(scratch);
            var scratchState = scratch.Inspect();
            WindowsSecureDeploymentStagingProvider.CheckObject(scratchState, true);
            WindowsSecureDeploymentStagingProvider.CheckSecurity(scratchState, true, false);
            return handles;
        }
        catch { handles.Dispose(); throw; }
    }
    internal static bool ValidMarker(JsonElement root) => root.ValueKind == JsonValueKind.Object &&
        root.EnumerateObject().Count() == 4 && root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == 4 &&
        root.TryGetProperty("schemaType", out var schema) && schema.ValueKind == JsonValueKind.String && schema.GetString() == "WinForge.DisposableSecurityFixture" &&
        root.TryGetProperty("schemaVersion", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int number) && number == 1 &&
        root.TryGetProperty("disposableVm", out var disposable) && disposable.ValueKind == JsonValueKind.True &&
        root.TryGetProperty("fixtureId", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var guid) && guid != Guid.Empty;

    private sealed class HandleSet : List<IStagingObject>, IDisposable
    {
        public void Dispose() { foreach (var item in this.AsEnumerable().Reverse()) item.Dispose(); }
    }
    private sealed class FixturePrerequisiteException(string reason) : IOException(reason);
}
