using System.IO;
using System.Security;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;
using WinForge.Core.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Windows native handle-pinned filesystem adapter for offline package verification and signature placement.
/// Enforces reparse-point rejection, GetFinalPathNameByHandleW containment, and single-link (no hardlink) guarantees.
/// </summary>
public sealed class WindowsVerifiedPackageFileSystem : IVerifiedPackageFileSystem
{
    public bool TryPinDirectory(
        string directoryPath,
        out IDisposable? pinHandle,
        out string canonicalDirectoryPath,
        out bool isReparseOrUnsafe,
        out int errorCode)
    {
        bool ok = WindowsSystemHealthNative.TryOpenPinnedDirectory(
            directoryPath,
            out SafeFileHandle? nativeHandle,
            out canonicalDirectoryPath,
            out isReparseOrUnsafe,
            out errorCode,
            forRelativeAccess: true);
        pinHandle = nativeHandle;
        return ok;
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
        return WindowsSystemHealthNative.TryOpenVerifiedFileForRead(
            filePath,
            canonicalRootPrefix,
            canonicalParentPrefix,
            out fileHandle,
            out _,
            out fileLength,
            out isReparseOrUnsafe,
            out errorCode);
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
        publishedFile = null;
        isUnsafe = false;
        errorCode = 0;
        cleanupErrorCode = 0;
        if (directoryPin is not SafeFileHandle directory ||
            !WindowsSystemHealthNative.IsValidSinglePathSegment(targetFileName) ||
            LocalPathSecurityGuard.IsProtectedSystemDirectory(canonicalDirectoryPath))
        {
            isUnsafe = true;
            return false;
        }

        if (!WindowsSystemHealthNative.TryVerifyDirectoryHandle(directory, canonicalDirectoryPath, out isUnsafe, out errorCode))
            return false;

        string tempName = $"{targetFileName}.{Guid.NewGuid():N}.tmp";
        if (!WindowsSystemHealthNative.TryCreateUniqueFileHandle(
                directory, tempName, out SafeFileHandle? tempHandle, out isUnsafe, out errorCode, out cleanupErrorCode))
        {
            return false;
        }

        SafeFileHandle ownedTemp = tempHandle!;
        try
        {
            RandomAccess.Write(ownedTemp, bytes, 0);
            RandomAccess.FlushToDisk(ownedTemp);

            if (!WindowsSystemHealthNative.TryRenameHandle(ownedTemp, directory, targetFileName, out errorCode))
                return false;

            publishedFile = ownedTemp;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            errorCode = ex.HResult;
            return false;
        }
        finally
        {
            if (publishedFile is null)
            {
                using (ownedTemp)
                    WindowsSystemHealthNative.TryMarkHandleForDelete(ownedTemp, out cleanupErrorCode);
            }
        }
    }

    public bool TryVerifyPublishedFile(
        IDisposable directoryPin,
        string targetFileName,
        SafeFileHandle publishedFile,
        out int errorCode)
    {
        if (directoryPin is not SafeFileHandle directory || publishedFile.IsClosed || publishedFile.IsInvalid)
        {
            errorCode = 6; // ERROR_INVALID_HANDLE
            return false;
        }

        return WindowsSystemHealthNative.TryVerifyRelativeFileIdentity(directory, targetFileName, publishedFile, out errorCode);
    }

    public bool TryDeleteOwnedFile(SafeFileHandle publishedFile, out int errorCode)
    {
        if (publishedFile.IsClosed || publishedFile.IsInvalid)
        {
            errorCode = 6; // ERROR_INVALID_HANDLE
            return false;
        }

        return WindowsSystemHealthNative.TryMarkHandleForDelete(publishedFile, out errorCode);
    }
}
