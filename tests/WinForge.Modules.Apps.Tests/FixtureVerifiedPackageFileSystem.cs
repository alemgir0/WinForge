using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps.Tests;

// Models verified I/O for disposable module fixtures. Native sharing and rollback are tested by Platform.Windows.Tests.
internal sealed class FixtureVerifiedPackageFileSystem : IVerifiedPackageFileSystem
{
    private sealed record DirectoryPin(string Path) : IDisposable
    {
        public void Dispose() { }
    }

    public bool TryPinDirectory(
        string directoryPath,
        out IDisposable? pinHandle,
        out string canonicalDirectoryPath,
        out bool isReparseOrUnsafe,
        out int errorCode)
    {
        canonicalDirectoryPath = Path.GetFullPath(directoryPath);
        isReparseOrUnsafe = false;
        errorCode = Directory.Exists(canonicalDirectoryPath) ? 0 : 3;
        pinHandle = errorCode == 0 ? new DirectoryPin(canonicalDirectoryPath) : null;
        return pinHandle is not null;
    }

    public bool TryOpenVerifiedFileForRead(
        string filePath,
        string canonicalRootPrefix,
        string canonicalParentPrefix,
        out SafeFileHandle? fileHandle,
        out long fileLength,
        out bool isReparseOrUnsafe,
        out int errorCode)
    {
        fileHandle = null;
        fileLength = 0;
        isReparseOrUnsafe = false;
        errorCode = 0;

        try
        {
            FileAttributes attributes = File.GetAttributes(filePath);
            isReparseOrUnsafe = (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0;
            if (isReparseOrUnsafe)
                return false;

            fileHandle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            fileLength = RandomAccess.GetLength(fileHandle);
            return true;
        }
        catch (IOException ex)
        {
            fileHandle?.Dispose();
            fileHandle = null;
            errorCode = ex.HResult & 0xffff;
            return false;
        }
    }

    public bool TryWriteNewFileAtomically(
        IDisposable directoryPin,
        string canonicalDirectoryPath,
        string targetFileName,
        ReadOnlySpan<byte> bytes,
        out SafeFileHandle? publishedFile,
        out bool isUnsafe,
        out int errorCode,
        out int cleanupErrorCode)
    {
        Assert.Equal(canonicalDirectoryPath, Assert.IsType<DirectoryPin>(directoryPin).Path);
        publishedFile = File.OpenHandle(Path.Combine(canonicalDirectoryPath, targetFileName),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        RandomAccess.Write(publishedFile, bytes, 0);
        isUnsafe = false;
        errorCode = 0;
        cleanupErrorCode = 0;
        return true;
    }

    public bool TryVerifyPublishedFile(
        IDisposable directoryPin,
        string targetFileName,
        SafeFileHandle publishedFile,
        out int errorCode)
    {
        Assert.IsType<DirectoryPin>(directoryPin);
        Assert.False(publishedFile.IsClosed);
        errorCode = 0;
        return true;
    }

    public bool TryDeleteOwnedFile(SafeFileHandle publishedFile, out int errorCode) =>
        throw new NotSupportedException("Rollback is covered by the Windows adapter tests.");
}
