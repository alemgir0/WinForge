using System.ComponentModel;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Directory packages only; requires an independently provisioned, protected local NTFS root.
/// Never repairs ACLs, provisions trust, elevates, or executes. Retains a lease, not launch authority.
/// </summary>
public sealed class WindowsSecureDeploymentStagingProvider : ISecureDeploymentStagingProvider
{
    private readonly string _root;
    private readonly ISecureStagingFileSystem _fileSystem;
    public WindowsSecureDeploymentStagingProvider(string? stagingRoot = null)
        : this(stagingRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WinForge.Staging"), new WindowsSecureStagingFileSystem()) { }

    internal WindowsSecureDeploymentStagingProvider(string root, ISecureStagingFileSystem fileSystem)
    {
        _root = NormalizeAbsolute(root);
        _fileSystem = fileSystem;
    }

    public Task<SecureStagingResult> StageAsync(SecureStagingRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => StageCoreAsync(request, cancellationToken), CancellationToken.None);

    private async Task<SecureStagingResult> StageCoreAsync(SecureStagingRequest request, CancellationToken ct)
    {
        var lease = new Lease(_fileSystem);
        try
        {
            ct.ThrowIfCancellationRequested();
            string source = NormalizeAbsolute(request.SourceDirectory);
            var files = ValidateFiles(request.Files); // Snapshot mutable caller lists before any filesystem mutation.
            if (ContainsPath(source, _root) || ContainsPath(_root, source))
                throw Fail(SecureStagingStatus.UnsafeStagingRoot, "OverlappingStagingSource", "Source and staging root must be separate.");
            if (!_fileSystem.IsLocalFixedNtfs(_root))
                throw Fail(SecureStagingStatus.UnsafeFilesystem, "LocalNtfsRequired", "Protected staging requires a local fixed NTFS volume.");

            foreach (string path in Ancestors(_root))
            {
                ct.ThrowIfCancellationRequested();
                var handle = _fileSystem.Open(path, true);
                lease.AddGuard(handle, false, requireProtected: path.Equals(_root, StringComparison.OrdinalIgnoreCase));
            }

            // USB ACLs are not trusted. Source handles reject reparse points; only copied expected
            // bytes enter the protected area. A source race can cause rejection, not authorization.
            using var sourceGuards = new ObjectList();
            foreach (string path in Ancestors(source))
            {
                var handle = _fileSystem.Open(path, true);
                sourceGuards.Add(handle);
                CheckObject(handle.Inspect(), true);
            }
            CheckTree(_fileSystem, source, files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), ct);

            string deployment = Path.Combine(_root, $"deployment_{Guid.NewGuid():N}");
            lease.DirectoryPath = deployment;
            lease.AddGuard(_fileSystem.CreateDirectory(deployment), true, true);
            var createdDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { deployment };
            foreach (var file in files.Values)
            {
                ct.ThrowIfCancellationRequested();
                string destination = Path.Combine(deployment, file.RelativePath.Replace('/', '\\'));
                foreach (string directory in Ancestors(Path.GetDirectoryName(destination)!))
                {
                    if (!ContainsPath(deployment, directory) || !createdDirectories.Add(directory)) continue;
                    lease.AddGuard(_fileSystem.CreateDirectory(directory), true, true);
                }

                string sourceFile = Path.Combine(source, file.RelativePath.Replace('/', '\\'));
                // Hold the immediate source parents as well; final path is independently checked by native opens.
                using var parents = new ObjectList();
                foreach (string parent in Ancestors(Path.GetDirectoryName(sourceFile)!).Where(p => ContainsPath(source, p)))
                {
                    var handle = _fileSystem.Open(parent, true);
                    parents.Add(handle);
                    CheckObject(handle.Inspect(), true);
                }
                using var input = _fileSystem.Open(sourceFile, false);
                CheckObject(input.Inspect(), false);
                StagingObjectIdentity writtenId;
                using (var output = _fileSystem.CreateFile(destination))
                {
                    // Record ownership immediately, including partial-copy failures.
                    writtenId = lease.AddCreatedFile(output);
                    byte[] buffer = new byte[81920];
                    long copied = 0;
                    int read;
                    while ((read = await input.Content.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                    {
                        copied = checked(copied + read);
                        if (copied > file.Length)
                            throw Fail(SecureStagingStatus.HashMismatch, "CopiedLengthMismatch", "Source exceeds the verified length.");
                        await output.Content.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    output.Flush();
                    if (copied != file.Length)
                        throw Fail(SecureStagingStatus.HashMismatch, "CopiedLengthMismatch", "Copied length differs from the verified length.");
                }
                // The write-handle/read-pin transition is protected by the creation-time DACL.
                var pin = _fileSystem.Open(destination, false);
                lease.AddFilePin(pin, writtenId, file);
                await lease.CheckFileAsync(pin, writtenId, file, ct).ConfigureAwait(false);
            }
            var assessment = await lease.RevalidateAsync(ct).ConfigureAwait(false);
            if (assessment.Status != SecureStagingStatus.SecureStagingAvailable)
                throw Fail(assessment.Status, assessment.Diagnostics[0].Code, assessment.Diagnostics[0].Message);
            return new(assessment, lease);
        }
        catch (Exception ex) when (IsBoundaryFailure(ex))
        {
            var cleanup = await lease.CleanupAsync().ConfigureAwait(false);
            var failure = Assess(ex);
            return new(new(failure.Status, failure.Diagnostics.Concat(cleanup.Diagnostics).ToArray()), null);
        }
    }

    private static void CheckTree(ISecureStagingFileSystem fileSystem, string root, HashSet<string> expected, CancellationToken ct)
    {
        var remaining = new HashSet<string>(expected, StringComparer.OrdinalIgnoreCase);
        var queue = new Stack<string>();
        queue.Push(root);
        int count = 0;
        while (queue.TryPop(out string? directory))
        {
            ct.ThrowIfCancellationRequested();
            foreach (string child in fileSystem.EnumerateChildren(directory))
            {
                if (++count > 2048 || !ContainsPath(root, child) || !Path.GetDirectoryName(child)!.Equals(directory, StringComparison.OrdinalIgnoreCase))
                    throw Fail(SecureStagingStatus.ValidationFailed, "UnexpectedStagingEntry", "Unexpected or excessive directory entries.");
                // Try directory metadata through the same handle API; native Open permits both object types.
                using var handle = fileSystem.Open(child, true);
                var snapshot = handle.Inspect();
                bool isDirectory = (snapshot.Attributes & FileAttributes.Directory) != 0;
                CheckObject(snapshot, isDirectory);
                if (isDirectory)
                {
                    string relative = Path.GetRelativePath(root, child).Replace('\\', '/') + '/';
                    if (!expected.Any(p => p.StartsWith(relative, StringComparison.OrdinalIgnoreCase)))
                        throw Fail(SecureStagingStatus.ValidationFailed, "UnexpectedStagingEntry", "Unexpected staging directory.");
                    queue.Push(child);
                }
                else if (!remaining.Remove(Path.GetRelativePath(root, child).Replace('\\', '/')))
                    throw Fail(SecureStagingStatus.ValidationFailed, "UnexpectedStagingEntry", "Only manifest-allowlisted files may be staged.");
            }
        }
        if (remaining.Count != 0)
            throw Fail(SecureStagingStatus.ValidationFailed, "MissingStagingFile", "An allowlisted file is missing.");
    }

    internal static void CheckObject(StagingObjectSnapshot snapshot, bool directory)
    {
        if ((snapshot.Attributes & FileAttributes.ReparsePoint) != 0)
            throw Fail(SecureStagingStatus.ReparsePointDetected, "StagingReparsePoint", "Reparse points are not permitted.");
        if (snapshot.DeletePending || ((snapshot.Attributes & FileAttributes.Directory) != 0) != directory)
            throw Fail(SecureStagingStatus.ValidationFailed, "StagingObjectType", "Unexpected object type or pending deletion.");
        if (!directory && snapshot.LinkCount != 1)
            throw Fail(SecureStagingStatus.UnsupportedSecurityBoundary, "HardlinkAliasRejected", "Payloads must have exactly one link.");
    }

    internal static void CheckSecurity(StagingObjectSnapshot snapshot, bool protectedDacl, bool ancestor)
    {
        var issue = WindowsTrustedSignerPolicySecurityInspector.ValidateDescriptor(snapshot.Security, !ancestor);
        if (issue is not null)
            throw Fail(issue.Code == "UnexpectedTrustPolicyOwner" ? SecureStagingStatus.UnsafeOwnership :
                ancestor ? SecureStagingStatus.UntrustedWritableAncestor : SecureStagingStatus.UnsafeAcl,
                issue.Code, issue.Message);
        if (protectedDacl && (snapshot.Security.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0)
            throw Fail(SecureStagingStatus.UnsafeAcl, "ProtectedStagingDaclRequired", "Staging objects must have protected DACLs.");
        if (snapshot.Security.Owner?.Value == "S-1-5-32-544" &&
            !snapshot.Security.DiscretionaryAcl!.Cast<GenericAce>().OfType<CommonAce>().Any(ace =>
                ace.SecurityIdentifier.Value == "S-1-3-4" && ace.AceQualifier == AceQualifier.AccessAllowed &&
                !ace.IsCallback && (ace.AceFlags & AceFlags.InheritOnly) == 0 &&
                (ace.AccessMask & (int)FileSystemRights.ReadPermissions) != 0))
            throw Fail(SecureStagingStatus.UnsafeAcl, "StagingOwnerRightsRestrictionRequired",
                "Administrators-owned staging paths require an explicit non-mutating OWNER RIGHTS restriction.");
    }

    private static Dictionary<string, SecureStagingFile> ValidateFiles(IReadOnlyList<SecureStagingFile> files)
    {
        if (files.Count is 0 or > 512) throw Fail(SecureStagingStatus.ValidationFailed, "StagingFileCount", "Invalid file count.");
        var result = new Dictionary<string, SecureStagingFile>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in files)
        {
            string path = file.RelativePath.Replace('\\', '/');
            var segments = path.Split('/');
            if (path.Length > 180 || segments.Any(s => string.IsNullOrWhiteSpace(s) || s is "." or ".." ||
                s.EndsWith('.') || s.EndsWith(' ') || s.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) ||
                IsDeviceName(s)))
                throw Fail(SecureStagingStatus.ValidationFailed, "UnsafeStagingRelativePath", "Unsafe payload path.");
            if (file.Length is < 0 or > 4_294_967_295L || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw Fail(SecureStagingStatus.ValidationFailed, "InvalidStagingFileMetadata", "Invalid expected length or SHA-256.");
            total = checked(total + file.Length);
            if (total > 16L * 1024 * 1024 * 1024 || !result.TryAdd(path, file with { RelativePath = path }))
                throw Fail(SecureStagingStatus.ValidationFailed, "DuplicateOrExcessiveStagingFile", "Duplicate paths or excessive payload size.");
        }
        if (result.Keys.Any(p => result.Keys.Any(other => other.StartsWith(p + '/', StringComparison.OrdinalIgnoreCase))))
            throw Fail(SecureStagingStatus.ValidationFailed, "ConflictingStagingPaths", "A payload path conflicts with a directory path.");
        return result;
    }

    private static bool IsDeviceName(string segment)
    {
        string stem = segment.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]));
    }
    internal static string NormalizeAbsolute(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 240 || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path[2..].Contains(':') || path.Contains('/') ||
            path[3..].Split('\\').Any(s => s is "." or ".." || s.EndsWith(' ') || s.EndsWith('.')))
            throw Fail(SecureStagingStatus.UnsupportedSecurityBoundary, "UnsupportedStagingPath", "A canonical local drive path is required.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    private static bool ContainsPath(string root, string path) => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + '\\', StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<string> Ancestors(string path)
    {
        var stack = new Stack<string>();
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current)) stack.Push(current);
        return stack;
    }
    private static StagingBoundaryException Fail(SecureStagingStatus status, string code, string message) => new(status, code, message);
    private static bool IsBoundaryFailure(Exception ex) => ex is IOException or Win32Exception or UnauthorizedAccessException or
        System.Security.SecurityException or ArgumentException or NotSupportedException or OperationCanceledException or OverflowException;
    private static SecureStagingAssessment Assess(Exception ex) => ex is StagingBoundaryException boundary
        ? new(boundary.Status, [new(boundary.Code, boundary.Message)])
        : new(ex is OperationCanceledException ? SecureStagingStatus.Cancelled : SecureStagingStatus.Indeterminate,
            [new("StagingOperationFailed", "Staging could not be established; no execution is permitted.",
                ErrorCode: ex is Win32Exception native ? native.NativeErrorCode : ex.HResult)]);

    private sealed class ObjectList : List<IStagingObject>, IDisposable
    {
        public void Dispose() { foreach (var item in this.AsEnumerable().Reverse()) item.Dispose(); }
    }

    private sealed class Lease(ISecureStagingFileSystem fs) : ISecureDeploymentStagingLease
    {
        private sealed record Guard(IStagingObject Handle, StagingObjectIdentity Identity, bool Owned, bool Protected);
        private readonly List<Guard> _guards = [];
        private readonly List<(string Path, StagingObjectIdentity Identity, bool Directory)> _owned = [];
        private readonly List<(IStagingObject Handle, StagingObjectIdentity Identity, SecureStagingFile File)> _pins = [];
        private readonly SemaphoreSlim _mutex = new(1);
        private bool _closed;
        private bool _invalid;
        public string DirectoryPath { get; set; } = "";
        public IReadOnlyList<StagedFileIdentity> Files => Array.AsReadOnly(_pins.Select(p =>
            new StagedFileIdentity(p.File.RelativePath, p.Identity.Volume, p.Identity.FileId, p.File.Length, p.File.Sha256)).ToArray());
        internal void AddGuard(IStagingObject handle, bool owned, bool requireProtected)
        {
            // Retain before validation so every handle is released on rejection.
            StagingObjectSnapshot snapshot;
            try { snapshot = handle.Inspect(); }
            catch { handle.Dispose(); throw; }
            _guards.Add(new(handle, snapshot.Identity, owned, requireProtected));
            if (owned) _owned.Add((handle.Path, snapshot.Identity, true));
            CheckObject(snapshot, true);
            CheckSecurity(snapshot, requireProtected, !requireProtected);
        }
        internal StagingObjectIdentity AddCreatedFile(IStagingObject handle)
        {
            var snapshot = handle.Inspect();
            _owned.Add((handle.Path, snapshot.Identity, false));
            CheckObject(snapshot, false);
            CheckSecurity(snapshot, true, false);
            return snapshot.Identity;
        }
        internal void AddFilePin(IStagingObject handle, StagingObjectIdentity id, SecureStagingFile file) => _pins.Add((handle, id, file));
        internal async Task CheckFileAsync(IStagingObject handle, StagingObjectIdentity id, SecureStagingFile file, CancellationToken ct)
        {
            var snapshot = handle.Inspect();
            CheckObject(snapshot, false);
            CheckSecurity(snapshot, true, false);
            if (snapshot.Identity != id)
                throw Fail(SecureStagingStatus.FileIdentityMismatch, "StagedFileIdentityMismatch", "Staged file identity changed.");
            handle.Content.Position = 0;
            string actual = Convert.ToHexString(await HashBoundedAsync(handle.Content, file.Length, ct).ConfigureAwait(false));
            if (snapshot.Length != file.Length || !actual.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw Fail(SecureStagingStatus.HashMismatch, "StagedFileHashMismatch", "Staged bytes differ from the verified package.");
        }
        private static async Task<byte[]> HashBoundedAsync(Stream stream, long length, CancellationToken ct)
        {
            // Hash incrementally without retaining installer bytes in memory.
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
            {
                readTotal += read;
                if (readTotal > length) throw Fail(SecureStagingStatus.HashMismatch, "StagedFileLengthMismatch", "Staged file grew.");
                hash.AppendData(buffer, 0, read);
            }
            if (readTotal != length) throw Fail(SecureStagingStatus.HashMismatch, "StagedFileLengthMismatch", "Staged file length changed.");
            return hash.GetHashAndReset();
        }
        public Task<SecureStagingAssessment> RevalidateAsync(CancellationToken cancellationToken = default) =>
            Task.Run(() => RevalidateCoreAsync(cancellationToken), CancellationToken.None);
        private async Task<SecureStagingAssessment> RevalidateCoreAsync(CancellationToken cancellationToken)
        {
            await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_closed || _invalid) return new(SecureStagingStatus.ValidationFailed, [new("StagingLeaseUnavailable", "Staging lease is closed or invalidated.")]);
                foreach (var guard in _guards)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var held = guard.Handle.Inspect();
                    CheckObject(held, true);
                    CheckSecurity(held, guard.Protected, !guard.Protected);
                    using var reopened = fs.Open(guard.Handle.Path, true);
                    var current = reopened.Inspect();
                    CheckObject(current, true);
                    if (held.Identity != guard.Identity || current.Identity != guard.Identity)
                        throw Fail(SecureStagingStatus.FileIdentityMismatch, "StagingDirectoryIdentityMismatch", "A directory path no longer names the held object.");
                }
                foreach (var pin in _pins)
                {
                    await CheckFileAsync(pin.Handle, pin.Identity, pin.File, cancellationToken).ConfigureAwait(false);
                    using var reopened = fs.Open(pin.Handle.Path, false);
                    await CheckFileAsync(reopened, pin.Identity, pin.File, cancellationToken).ConfigureAwait(false);
                }
                CheckTree(fs, DirectoryPath,
                    _pins.Select(p => p.File.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase), cancellationToken);
                return new(SecureStagingStatus.SecureStagingAvailable, []);
            }
            catch (Exception ex) when (IsBoundaryFailure(ex)) { _invalid = true; return Assess(ex); }
            finally { _mutex.Release(); }
        }
        public Task<SecureStagingAssessment> CleanupAsync() => Task.Run(CleanupCoreAsync);
        private async Task<SecureStagingAssessment> CleanupCoreAsync()
        {
            await _mutex.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_closed) return new(SecureStagingStatus.ValidationFailed, [new("StagingLeaseClosed", "Staging was already released.")]);
                _closed = true;
                foreach (var pin in _pins) pin.Handle.Dispose();
                foreach (var guard in _guards.Where(g => g.Owned).Reverse()) guard.Handle.Dispose();
                var errors = new List<OfflineInventoryDiagnostic>();
                foreach (var owned in _owned.AsEnumerable().Reverse())
                {
                    try { fs.DeleteOwned(owned.Path, owned.Identity, owned.Directory); }
                    catch (Exception ex) when (IsBoundaryFailure(ex))
                    { errors.Add(new("OwnedStagingCleanupFailed", "An owned object could not be safely removed; no recursive deletion was attempted.", ErrorCode: ex.HResult)); }
                }
                foreach (var guard in _guards.Where(g => !g.Owned).Reverse()) guard.Handle.Dispose();
                return new(errors.Count == 0 ? SecureStagingStatus.CleanedUp : SecureStagingStatus.Indeterminate, errors);
            }
            finally { _mutex.Release(); }
        }
        public async ValueTask DisposeAsync() => await CleanupAsync().ConfigureAwait(false);
    }
}
