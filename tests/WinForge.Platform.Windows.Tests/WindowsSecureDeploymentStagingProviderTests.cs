using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using WinForge.Core.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsSecureDeploymentStagingProviderTests
{
    private const string Root = @"C:\Protected\staging";
    private const string Source = @"E:\USB";
    private const string Relative = @"installers\app.bin";
    private static readonly byte[] Bytes = "inert bytes, never an installer"u8.ToArray();
    private static SecureStagingRequest Request => new(Source,
        [new(Relative, Bytes.Length, Convert.ToHexString(SHA256.HashData(Bytes)))]);
    private static WindowsSecureDeploymentStagingProvider Provider(FakeFs fs) => new(Root, fs);

    [Fact]
    public async Task SecureModel_AcceptsCopiesRecordsIdentityAndCleansExactlyOwnedResources()
    {
        var fs = new FakeFs();
        var result = await Provider(fs).StageAsync(Request);
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
        Assert.False(result.Assessment.IsDeploymentAuthorized);
        var lease = Assert.IsAssignableFrom<ISecureDeploymentStagingLease>(result.Lease);
        Assert.Single(lease.Files);
        Assert.Equal(Request.Files[0].Sha256, lease.Files[0].Sha256);
        Assert.Equal(SecureStagingStatus.SecureStagingAvailable, (await lease.RevalidateAsync()).Status);
        Assert.Equal(SecureStagingStatus.CleanedUp, (await lease.CleanupAsync()).Status);
        Assert.All(fs.Deleted, path => Assert.StartsWith(lease.DirectoryPath, path));
        Assert.True(fs.Nodes.ContainsKey(Root));
        Assert.True(fs.Nodes.ContainsKey(Path.Combine(Source, Relative)));
        Assert.Equal(0, fs.OpenHandles);
        Assert.Equal(SecureStagingStatus.ValidationFailed, (await lease.RevalidateAsync()).Status);
    }

    [Theory]
    [InlineData("ancestor", "O:SYG:SYD:P(A;;FW;;;BU)", SecureStagingStatus.UntrustedWritableAncestor)]
    [InlineData("root", "O:SYG:SYD:P(A;;FW;;;BU)", SecureStagingStatus.UnsafeAcl)]
    [InlineData("root", "O:BUG:SYD:P(A;;FA;;;BA)", SecureStagingStatus.UnsafeOwnership)]
    [InlineData("root", "O:SYG:SYD:P(A;ID;FW;;;BU)", SecureStagingStatus.UnsafeAcl)]
    [InlineData("ancestor", "O:SYG:SYD:P(A;;0x40;;;BU)", SecureStagingStatus.UntrustedWritableAncestor)]
    [InlineData("root", "O:SYG:SYD:(A;;FA;;;BA)", SecureStagingStatus.UnsafeAcl)]
    [InlineData("root", "O:SYG:SYD:NO_ACCESS_CONTROL", SecureStagingStatus.UnsafeAcl)]
    [InlineData("root", "O:BAG:BAD:P(A;;FA;;;BA)(A;;FA;;;SY)", SecureStagingStatus.UnsafeAcl)]
    [InlineData("root", "O:BAG:BAD:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;0x40000;;;OW)", SecureStagingStatus.UnsafeAcl)]
    public async Task UnsafeSecurityModel_RejectsBeforeCreatingAnything(string target, string sddl, SecureStagingStatus expected)
    {
        var fs = new FakeFs();
        fs.Nodes[target == "root" ? Root : @"C:\Protected"].Security = new(sddl);
        var result = await Provider(fs).StageAsync(Request);
        Assert.Equal(expected, result.Assessment.Status);
        Assert.Null(result.Lease);
        Assert.Empty(fs.Created);
        Assert.Equal(0, fs.OpenHandles);
    }

    [Fact]
    public async Task MalformedSecurityRead_IsIndeterminateAndReleasesGuards()
    {
        var fs = new FakeFs { ThrowInspectionAt = Root };
        var result = await Provider(fs).StageAsync(Request);
        Assert.Equal(SecureStagingStatus.Indeterminate, result.Assessment.Status);
        Assert.Empty(fs.Created);
        Assert.Equal(0, fs.OpenHandles);
    }

    [Theory]
    [InlineData(@"C:\Protected\staging")]
    [InlineData(@"E:\USB\installers")]
    [InlineData(@"E:\USB\installers\app.bin")]
    public async Task ReparseModel_RejectsRootJunctionAndPayloadSymlink(string path)
    {
        var fs = new FakeFs();
        fs.Nodes[path].Attributes |= FileAttributes.ReparsePoint;
        var result = await Provider(fs).StageAsync(Request);
        Assert.Equal(SecureStagingStatus.ReparsePointDetected, result.Assessment.Status);
        Assert.Empty(fs.Created);
    }

    [Fact]
    public async Task SourceHardlinkAlias_IsRejected()
    {
        var fs = new FakeFs();
        fs.Nodes[Path.Combine(Source, Relative)].Links = 2;
        Assert.Equal(SecureStagingStatus.UnsupportedSecurityBoundary, (await Provider(fs).StageAsync(Request)).Assessment.Status);
        Assert.Empty(fs.Created);
    }

    [Theory]
    [InlineData("../payload.bin")]
    [InlineData("/payload.bin")]
    [InlineData("C:/payload.bin")]
    [InlineData("payload.bin:stream")]
    [InlineData("foo/../payload.bin")]
    [InlineData("foo//payload.bin")]
    [InlineData("foo./payload.bin")]
    [InlineData("CON.exe")]
    [InlineData("COM¹.bin")]
    [InlineData("NUL")]
    public async Task UnsafeRelativePath_IsRejectedWithoutMutation(string relative)
    {
        var fs = new FakeFs();
        var request = Request with { Files = [Request.Files[0] with { RelativePath = relative }] };
        Assert.Equal(SecureStagingStatus.ValidationFailed, (await Provider(fs).StageAsync(request)).Assessment.Status);
        Assert.Empty(fs.Created);
    }

    [Theory]
    [InlineData("INSTALLERS/APP.BIN")]
    [InlineData("installers\\app.bin")]
    [InlineData("installers")]
    public async Task CaseDuplicateOrFileDirectoryCollision_IsRejected(string second)
    {
        var fs = new FakeFs();
        var request = Request with { Files = [Request.Files[0], Request.Files[0] with { RelativePath = second }] };
        Assert.Equal(SecureStagingStatus.ValidationFailed, (await Provider(fs).StageAsync(request)).Assessment.Status);
        Assert.Empty(fs.Created);
    }

    [Fact]
    public async Task UnexpectedSourceFile_IsRejectedBeforeDestinationCreation()
    {
        var fs = new FakeFs();
        fs.Add(Path.Combine(Source, "unmanifested.dll"), false);
        Assert.Equal(SecureStagingStatus.ValidationFailed, (await Provider(fs).StageAsync(Request)).Assessment.Status);
        Assert.Empty(fs.Created);
    }

    [Fact]
    public async Task ManifestExpectedHashMismatch_CleansPartialCopy()
    {
        var fs = new FakeFs();
        var request = Request with { Files = [Request.Files[0] with { Sha256 = new string('0', 64) }] };
        Assert.Equal(SecureStagingStatus.HashMismatch, (await Provider(fs).StageAsync(request)).Assessment.Status);
        Assert.Equal(fs.Created.Order(), fs.Deleted.Order());
        Assert.Equal(0, fs.OpenHandles);
    }

    [Theory]
    [InlineData("mutation", SecureStagingStatus.HashMismatch)]
    [InlineData("replacement", SecureStagingStatus.FileIdentityMismatch)]
    [InlineData("volume", SecureStagingStatus.FileIdentityMismatch)]
    [InlineData("hardlink", SecureStagingStatus.UnsupportedSecurityBoundary)]
    [InlineData("reparse", SecureStagingStatus.ReparsePointDetected)]
    [InlineData("directory", SecureStagingStatus.FileIdentityMismatch)]
    [InlineData("acl", SecureStagingStatus.UnsafeAcl)]
    public async Task RevalidationDetectsModeledAttacksAndPermanentlyInvalidatesLease(string attack, SecureStagingStatus expected)
    {
        var fs = new FakeFs();
        var staged = await Provider(fs).StageAsync(Request);
        var lease = staged.Lease!;
        string path = Path.Combine(lease.DirectoryPath, Relative);
        var node = fs.Nodes[path];
        if (attack == "mutation") node.Bytes[0] ^= 0xff;
        if (attack == "replacement") fs.Add(path, false, Bytes);
        if (attack == "volume") node.Identity = node.Identity with { Volume = 99 };
        if (attack == "hardlink") node.Links = 2;
        if (attack == "reparse") node.Attributes |= FileAttributes.ReparsePoint;
        if (attack == "directory") fs.Nodes[lease.DirectoryPath].Identity = new(1, "substituted-directory");
        if (attack == "acl") node.Security = new("O:SYG:SYD:P(A;;FW;;;BU)");
        var assessment = await lease.RevalidateAsync();
        Assert.Equal(expected, assessment.Status);
        Assert.False(assessment.IsDeploymentAuthorized);
        Assert.Equal(SecureStagingStatus.ValidationFailed, (await lease.RevalidateAsync()).Status);
        await lease.CleanupAsync();
        if (attack == "replacement") Assert.True(fs.Nodes.ContainsKey(path)); // Never delete a substitute object.
    }

    [Fact]
    public async Task UnexpectedStagedFile_CleanupPreservesUnknownContentAndRoot()
    {
        var fs = new FakeFs();
        var result = await Provider(fs).StageAsync(Request);
        string unknown = Path.Combine(result.Lease!.DirectoryPath, "unowned.dll");
        fs.Add(unknown, false);
        Assert.Equal(SecureStagingStatus.ValidationFailed, (await result.Lease.RevalidateAsync()).Status);
        Assert.Equal(SecureStagingStatus.Indeterminate, (await result.Lease.CleanupAsync()).Status);
        Assert.True(fs.Nodes.ContainsKey(unknown));
        Assert.DoesNotContain(unknown, fs.Deleted);
        Assert.True(fs.Nodes.ContainsKey(Root));
    }

    [Fact]
    public async Task NonNtfs_IsRejected()
    {
        var fs = new FakeFs { Ntfs = false };
        Assert.Equal(SecureStagingStatus.UnsafeFilesystem, (await Provider(fs).StageAsync(Request)).Assessment.Status);
        Assert.Empty(fs.Created);
    }

    [Fact]
    public async Task CancellationDuringCopy_CleansOnlyOwnedObjects()
    {
        using var cts = new CancellationTokenSource();
        var fs = new FakeFs { OnCreateFile = cts.Cancel };
        Assert.Equal(SecureStagingStatus.Cancelled, (await Provider(fs).StageAsync(Request, cts.Token)).Assessment.Status);
        Assert.Equal(fs.Created.Order(), fs.Deleted.Order());
        Assert.Equal(0, fs.OpenHandles);
    }

    [Fact]
    public async Task SourceLengthGrowth_IsRejectedWithPartialCleanup()
    {
        var fs = new FakeFs();
        var request = Request with { Files = [Request.Files[0] with { Length = 1 }] };
        Assert.Equal(SecureStagingStatus.HashMismatch, (await Provider(fs).StageAsync(request)).Assessment.Status);
        Assert.Equal(fs.Created.Order(), fs.Deleted.Order());
    }

    [Theory]
    [InlineData("directory-junction", SecureStagingStatus.ReparsePointDetected)]
    [InlineData("inherited-write", SecureStagingStatus.UnsafeAcl)]
    public async Task UnsafeNewDirectory_IsRejectedBeforePayloadCopy(string condition, SecureStagingStatus expected)
    {
        var fs = new FakeFs();
        fs.OnCreateDirectory = node =>
        {
            if (condition == "directory-junction") node.Attributes |= FileAttributes.ReparsePoint;
            else node.Security = new("O:BAG:BAD:P(A;ID;FW;;;BU)");
        };
        Assert.Equal(expected, (await Provider(fs).StageAsync(Request)).Assessment.Status);
        Assert.DoesNotContain(fs.Created, path => path.EndsWith("app.bin"));
        Assert.Equal(0, fs.OpenHandles);
    }

    [Fact]
    public async Task ExclusiveCreationFailure_NeverReusesOrRepairsExistingObject()
    {
        var fs = new FakeFs { FailExclusiveCreate = true };
        var result = await Provider(fs).StageAsync(Request);
        Assert.NotEqual(SecureStagingStatus.SecureStagingAvailable, result.Assessment.Status);
        Assert.Empty(fs.Created);
        Assert.Empty(fs.Deleted);
        Assert.Equal(0, fs.OpenHandles);
    }

    [Fact]
    public async Task CancelledBeforeStart_DoesNotTouchFilesystem()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var fs = new FakeFs();
        Assert.Equal(SecureStagingStatus.Cancelled, (await Provider(fs).StageAsync(Request, cts.Token)).Assessment.Status);
        Assert.Empty(fs.Created);
        Assert.Equal(0, fs.OpenHandles);
    }

    private sealed class Node(bool directory, byte[]? bytes = null)
    {
        public byte[] Bytes = bytes?.ToArray() ?? [];
        public StagingObjectIdentity Identity = new(1, Guid.NewGuid().ToString("N"));
        public uint Links = 1;
        public FileAttributes Attributes = directory ? FileAttributes.Directory : FileAttributes.Normal;
        public RawSecurityDescriptor Security = new(WindowsSecureStagingFileSystem.CreationSddl);
    }
    private sealed class FakeFs : ISecureStagingFileSystem
    {
        public readonly Dictionary<string, Node> Nodes = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Created = [], Deleted = [];
        public bool Ntfs = true;
        public int OpenHandles;
        public string? ThrowInspectionAt;
        public Action? OnCreateFile;
        public Action<Node>? OnCreateDirectory;
        public bool FailExclusiveCreate;
        public FakeFs()
        {
            foreach (string directory in new[] { @"C:\", @"C:\Protected", Root, @"E:\", Source, Path.Combine(Source, "installers") }) Add(directory, true);
            Add(Path.Combine(Source, Relative), false, Bytes);
        }
        public void Add(string path, bool directory, byte[]? bytes = null) => Nodes[path] = new(directory, bytes);
        public bool IsLocalFixedNtfs(string path) => Ntfs;
        public IStagingObject Open(string path, bool directory) => new Handle(this, path, Nodes.TryGetValue(path, out var node) ? node : throw new FileNotFoundException(), false);
        public IStagingObject CreateDirectory(string path)
        {
            var handle = Create(path, true);
            OnCreateDirectory?.Invoke(Nodes[path]);
            return handle;
        }
        public IStagingObject CreateFile(string path) { var handle = Create(path, false); OnCreateFile?.Invoke(); return handle; }
        private IStagingObject Create(string path, bool directory)
        {
            if (FailExclusiveCreate || Nodes.ContainsKey(path)) throw new IOException("Exclusive creation collision.");
            Add(path, directory);
            Created.Add(path);
            return new Handle(this, path, Nodes[path], !directory);
        }
        public IReadOnlyList<string> EnumerateChildren(string directory) => Nodes.Keys.Where(p =>
            string.Equals(Path.GetDirectoryName(p), directory, StringComparison.OrdinalIgnoreCase)).ToArray();
        public void DeleteOwned(string path, StagingObjectIdentity identity, bool directory)
        {
            if (Nodes[path].Identity != identity || EnumerateChildren(path).Count != 0) throw new IOException("Not owned or not empty.");
            Nodes.Remove(path);
            Deleted.Add(path);
        }
        private sealed class Handle : IStagingObject
        {
            private readonly FakeFs _fs;
            private readonly Node _node;
            private readonly bool _write;
            private readonly MemoryStream _stream;
            private bool _disposed;
            public string Path { get; }
            public Stream Content => _stream;
            public Handle(FakeFs fs, string path, Node node, bool write)
            {
                _fs = fs; Path = path; _node = node; _write = write;
                _stream = new MemoryStream();
                if (!write) { _stream.Write(node.Bytes); _stream.Position = 0; }
                fs.OpenHandles++;
            }
            public StagingObjectSnapshot Inspect()
            {
                if (_fs.ThrowInspectionAt == Path) throw new ArgumentException("Malformed security descriptor.");
                return new(_node.Identity, _node.Bytes.Length, _node.Links, _node.Attributes, false, _node.Security);
            }
            public void Flush() { if (_write) _node.Bytes = _stream.ToArray(); }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true; Flush(); _stream.Dispose(); _fs.OpenHandles--;
            }
        }
    }
}
