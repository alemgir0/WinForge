using System.IO;
using System.Security.AccessControl;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

// Internal seam for adversarial deterministic tests. Fakes do not prove Windows enforcement.
internal interface ISecureStagingFileSystem
{
    bool IsLocalFixedNtfs(string path);
    IStagingObject Open(string path, bool directory);
    IStagingObject CreateDirectory(string path);
    IStagingObject CreateFile(string path);
    IReadOnlyList<string> EnumerateChildren(string directory);
    void DeleteOwned(string path, StagingObjectIdentity identity, bool directory);
}

internal interface IStagingObject : IDisposable
{
    string Path { get; }
    Stream Content { get; }
    StagingObjectSnapshot Inspect();
    void Flush();
}

internal sealed record StagingObjectIdentity(ulong Volume, string FileId);
internal sealed record StagingObjectSnapshot(StagingObjectIdentity Identity, long Length, uint LinkCount,
    FileAttributes Attributes, bool DeletePending, RawSecurityDescriptor Security);

internal sealed class StagingBoundaryException(SecureStagingStatus status, string code, string message) : IOException(message)
{
    public SecureStagingStatus Status { get; } = status;
    public string Code { get; } = code;
}
