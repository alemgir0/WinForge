using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Security;

namespace WinForge.Platform.Windows.SystemHealth;

internal static class WindowsSystemHealthNative
{
    internal const uint SC_MANAGER_CONNECT = 0x0001;
    internal const uint SERVICE_QUERY_STATUS = 0x0004;
    internal const int SC_STATUS_PROCESS_INFO = 0;

    internal const uint SERVICE_STOPPED = 0x00000001;
    internal const uint SERVICE_START_PENDING = 0x00000002;
    internal const uint SERVICE_STOP_PENDING = 0x00000003;
    internal const uint SERVICE_RUNNING = 0x00000004;
    internal const uint SERVICE_CONTINUE_PENDING = 0x00000005;
    internal const uint SERVICE_PAUSE_PENDING = 0x00000006;
    internal const uint SERVICE_PAUSED = 0x00000007;

    internal const uint FILE_LIST_DIRECTORY = 0x00000001;
    internal const uint FILE_READ_DATA = 0x00000001;
    internal const uint FILE_WRITE_DATA = 0x00000002;
    internal const uint FILE_APPEND_DATA = 0x00000004;
    internal const uint FILE_READ_ATTRIBUTES = 0x00000080;
    internal const uint FILE_WRITE_ATTRIBUTES = 0x00000100;
    internal const uint SYNCHRONIZE = 0x00100000;
    internal const uint READ_CONTROL = 0x00020000;
    internal const uint DELETE = 0x00010000;
    internal const uint FILE_SHARE_READ = 0x00000001;
    internal const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    internal const uint CREATE_NEW = 1;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    internal const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;

    private const int FileBasicInfo = 0;
    private const int FileStandardInfo = 1;
    private const int FileDispositionInfo = 4;
    private const int FileAttributeTagInfo = 9;
    private const int FileIdInfo = 18;
    private const int FileRenameInformation = 10; // NT FILE_INFORMATION_CLASS
    private const uint FileOpen = 1;
    private const uint FileCreate = 2;
    private const uint FileOpenIf = 3;
    private const uint FileDirectoryFile = 0x00000001;
    private const uint FileSynchronousIoNonalert = 0x00000020;
    private const uint FileNonDirectoryFile = 0x00000040;
    private const uint ObjCaseInsensitive = 0x00000040;
    private const uint ObjDontReparse = 0x00001000;
    private const uint FileTraverse = 0x00000020;
    private const uint DirectoryGuardAccess = FILE_LIST_DIRECTORY | READ_CONTROL | FILE_READ_ATTRIBUTES;
    private static readonly char[] InvalidFileNameCharacters = Path.GetInvalidFileNameChars();

    private static readonly long MaxValidFileTimeUtc = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc).ToFileTimeUtc();

    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_BASIC_INFO
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FILE_RENAME_INFORMATION
    {
        public uint ReplaceIfExistsAndFlags;
        public nint RootDirectory;
        public uint FileNameLength;
        public char FirstChar;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct OBJECT_ATTRIBUTES
    {
        public uint Length;
        public nint RootDirectory;
        public UNICODE_STRING* ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_STATUS_BLOCK
    {
        public nint StatusOrPointer;
        public nuint Information;
    }

    internal sealed class SafeServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeServiceHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    internal static unsafe bool TryOpenPinnedDirectory(
        string path,
        out SafeFileHandle? handle,
        out string canonicalPath,
        out bool isReparseOrInvalid,
        out int win32Error,
        bool forRelativeAccess = false)
    {
        handle = null;
        canonicalPath = string.Empty;
        isReparseOrInvalid = false;
        win32Error = 0;

        string expectedPath;
        try
        {
            expectedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            isReparseOrInvalid = true;
            return false;
        }

        if (string.IsNullOrWhiteSpace(expectedPath) || expectedPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            isReparseOrInvalid = true;
            return false;
        }

        if (!TryVerifyAncestorsNotReparsePoints(expectedPath, out isReparseOrInvalid, out win32Error))
            return false;

        SafeFileHandle candidate = CreateFileW(
            expectedPath,
            DirectoryGuardAccess | (forRelativeAccess ? FileTraverse : 0),
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            nint.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            nint.Zero);

        if (candidate.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            candidate.Dispose();
            return false;
        }

        try
        {
            FILE_ATTRIBUTE_TAG_INFO tagInfo;
            if (!GetFileInformationByHandleEx(candidate, FileAttributeTagInfo, &tagInfo, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO)))
            {
                win32Error = Marshal.GetLastWin32Error();
                candidate.Dispose();
                return false;
            }

            if ((tagInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
                (tagInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                isReparseOrInvalid = true;
                candidate.Dispose();
                return false;
            }

            if (!TryGetCanonicalPath(candidate, out canonicalPath, out win32Error))
            {
                if (win32Error == 0)
                    isReparseOrInvalid = true;
                candidate.Dispose();
                return false;
            }

            string normalizedCanonical = Path.TrimEndingDirectorySeparator(canonicalPath);
            string expectedLongPath = Path.TrimEndingDirectorySeparator(TryResolveLongPath(expectedPath));
            if (!string.Equals(normalizedCanonical, expectedLongPath, StringComparison.OrdinalIgnoreCase))
            {
                isReparseOrInvalid = true;
                canonicalPath = string.Empty;
                candidate.Dispose();
                return false;
            }

            canonicalPath = normalizedCanonical;
            handle = candidate;
            return true;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    internal static unsafe bool TryOpenVerifiedFile(
        string path,
        string canonicalRootPrefix,
        string canonicalParentPrefix,
        bool forDelete,
        out SafeFileHandle? handle,
        out DateTime lastWriteTimeUtc,
        out long fileLength,
        out bool isReparseOrUnsafe,
        out int win32Error)
    {
        uint access = READ_CONTROL | FILE_READ_ATTRIBUTES;
        if (forDelete)
            access |= DELETE;

        return TryOpenVerifiedFileCore(
            path,
            canonicalRootPrefix,
            canonicalParentPrefix,
            access,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            out handle,
            out lastWriteTimeUtc,
            out fileLength,
            out isReparseOrUnsafe,
            out win32Error);
    }

    internal static unsafe bool TryOpenVerifiedFileForRead(
        string path,
        string canonicalRootPrefix,
        string canonicalParentPrefix,
        out SafeFileHandle? handle,
        out DateTime lastWriteTimeUtc,
        out long fileLength,
        out bool isReparseOrUnsafe,
        out int win32Error)
    {
        return TryOpenVerifiedFileCore(
            path,
            canonicalRootPrefix,
            canonicalParentPrefix,
            FILE_READ_DATA | READ_CONTROL | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
            FILE_SHARE_READ,
            out handle,
            out lastWriteTimeUtc,
            out fileLength,
            out isReparseOrUnsafe,
            out win32Error);
    }

    private static unsafe bool TryOpenVerifiedFileCore(
        string path,
        string canonicalRootPrefix,
        string canonicalParentPrefix,
        uint access,
        uint shareMode,
        out SafeFileHandle? handle,
        out DateTime lastWriteTimeUtc,
        out long fileLength,
        out bool isReparseOrUnsafe,
        out int win32Error)
    {
        handle = null;
        lastWriteTimeUtc = DateTime.MinValue;
        fileLength = 0;
        isReparseOrUnsafe = false;
        win32Error = 0;

        SafeFileHandle candidate = CreateFileW(
            path,
            access,
            shareMode,
            nint.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT,
            nint.Zero);

        if (candidate.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            candidate.Dispose();
            return false;
        }

        try
        {
            FILE_ATTRIBUTE_TAG_INFO tagInfo;
            if (!GetFileInformationByHandleEx(candidate, FileAttributeTagInfo, &tagInfo, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO)))
            {
                win32Error = Marshal.GetLastWin32Error();
                candidate.Dispose();
                return false;
            }

            if ((tagInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
                (tagInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            {
                isReparseOrUnsafe = true;
                candidate.Dispose();
                return false;
            }

            FILE_STANDARD_INFO standardInfo;
            if (!GetFileInformationByHandleEx(candidate, FileStandardInfo, &standardInfo, (uint)sizeof(FILE_STANDARD_INFO)))
            {
                win32Error = Marshal.GetLastWin32Error();
                candidate.Dispose();
                return false;
            }

            if (standardInfo.Directory != 0 || standardInfo.DeletePending != 0 || standardInfo.NumberOfLinks != 1)
            {
                isReparseOrUnsafe = true;
                candidate.Dispose();
                return false;
            }

            if (!TryGetCanonicalPath(candidate, out string canonicalFilePath, out win32Error))
            {
                if (win32Error == 0)
                    isReparseOrUnsafe = true;
                candidate.Dispose();
                return false;
            }

            if (!canonicalFilePath.StartsWith(canonicalRootPrefix, StringComparison.OrdinalIgnoreCase) ||
                !canonicalFilePath.StartsWith(canonicalParentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                isReparseOrUnsafe = true;
                candidate.Dispose();
                return false;
            }

            FILE_BASIC_INFO basicInfo;
            if (!GetFileInformationByHandleEx(candidate, FileBasicInfo, &basicInfo, (uint)sizeof(FILE_BASIC_INFO)))
            {
                win32Error = Marshal.GetLastWin32Error();
                candidate.Dispose();
                return false;
            }

            if (basicInfo.LastWriteTime <= 0 || basicInfo.LastWriteTime > MaxValidFileTimeUtc)
            {
                isReparseOrUnsafe = true;
                candidate.Dispose();
                return false;
            }

            lastWriteTimeUtc = DateTime.FromFileTimeUtc(basicInfo.LastWriteTime);
            fileLength = standardInfo.EndOfFile;
            handle = candidate;
            return true;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    internal static unsafe bool TryMarkHandleForDelete(SafeFileHandle handle, out int win32Error)
    {
        byte disposition = 1; // FILE_DISPOSITION_INFO.DeleteFile is a 1-byte BOOLEAN.
        if (SetFileInformationByHandle(handle, FileDispositionInfo, &disposition, 1))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    internal static bool IsValidSinglePathSegment(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.Length <= ushort.MaxValue / sizeof(char) &&
        !name.EndsWith(' ') &&
        !name.EndsWith('.') &&
        name.IndexOfAny(InvalidFileNameCharacters) < 0 &&
        !name.Any(char.IsControl) &&
        LocalPathSecurityGuard.TryValidateLocalPath(@"C:\" + name, "File name", out _, out _);

    internal static unsafe bool TryVerifyDirectoryHandle(
        SafeFileHandle directory,
        string expectedCanonicalPath,
        out bool isUnsafe,
        out int win32Error)
    {
        isUnsafe = false;
        win32Error = 0;
        if (directory.IsClosed || directory.IsInvalid)
        {
            win32Error = 6; // ERROR_INVALID_HANDLE
            return false;
        }

        FILE_ATTRIBUTE_TAG_INFO tagInfo;
        if (!GetFileInformationByHandleEx(directory, FileAttributeTagInfo, &tagInfo, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO)))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        if ((tagInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
            (tagInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            isUnsafe = true;
            return false;
        }

        if (!TryGetCanonicalPath(directory, out string actualPath, out win32Error))
        {
            isUnsafe = win32Error == 0;
            return false;
        }

        isUnsafe = !string.Equals(
            Path.TrimEndingDirectorySeparator(actualPath),
            Path.TrimEndingDirectorySeparator(expectedCanonicalPath),
            StringComparison.OrdinalIgnoreCase);
        return !isUnsafe;
    }

    internal static bool TryOpenOrCreateRelativeDirectory(
        SafeFileHandle parent,
        string name,
        string expectedCanonicalPath,
        out SafeFileHandle? directory,
        out bool isUnsafe,
        out int win32Error)
    {
        directory = null;
        isUnsafe = false;
        if (!TryOpenRelativeHandle(
                parent, name, DirectoryGuardAccess | FileTraverse, FILE_SHARE_READ | FILE_SHARE_WRITE,
                FileOpenIf, FileDirectoryFile, out SafeFileHandle? candidate, out win32Error))
        {
            return false;
        }

        try
        {
            if (!TryVerifyDirectoryHandle(candidate!, expectedCanonicalPath, out isUnsafe, out win32Error))
                return false;

            directory = candidate;
            return true;
        }
        finally
        {
            if (directory is null)
                candidate!.Dispose();
        }
    }

    internal static bool TryCreateUniqueFileHandle(
        SafeFileHandle directory,
        string name,
        out SafeFileHandle? file,
        out bool isUnsafe,
        out int win32Error,
        out int cleanupError)
    {
        file = null;
        isUnsafe = false;
        cleanupError = 0;
        if (!TryOpenRelativeHandle(
                directory, name, FILE_READ_DATA | FILE_WRITE_DATA | FILE_READ_ATTRIBUTES | DELETE, 0,
                FileCreate, FileNonDirectoryFile, out SafeFileHandle? candidate, out win32Error))
        {
            return false;
        }

        try
        {
            if (!TryVerifyRegularFileHandle(candidate!, out isUnsafe, out win32Error))
                return false;

            file = candidate;
            return true;
        }
        finally
        {
            if (file is null)
            {
                using (candidate)
                    TryMarkHandleForDelete(candidate!, out cleanupError);
            }
        }
    }

    internal static bool TryCheckRelativeExportTarget(
        SafeFileHandle directory,
        string name,
        out bool exists,
        out bool isUnsafe,
        out int win32Error)
    {
        exists = false;
        isUnsafe = false;
        if (!TryOpenRelativeHandle(
                directory, name, FILE_READ_ATTRIBUTES | READ_CONTROL, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                FileOpen, 0, out SafeFileHandle? target, out win32Error))
        {
            return win32Error is 2 or 3; // ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
        }

        exists = true;
        using (target)
            return TryVerifyRegularFileHandle(target!, out isUnsafe, out win32Error);
    }

    internal static unsafe bool TryVerifyRelativeFileIdentity(
        SafeFileHandle directory,
        string name,
        SafeFileHandle ownedFile,
        out int win32Error)
    {
        if (!TryOpenRelativeHandle(
                directory, name, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                FileOpen, 0, out SafeFileHandle? candidate, out win32Error))
        {
            return false;
        }

        using (candidate)
        {
            if (!TryVerifyRegularFileHandle(candidate!, out bool candidateUnsafe, out win32Error))
            {
                if (candidateUnsafe)
                    win32Error = 13; // ERROR_INVALID_DATA
                return false;
            }

            FILE_ID_INFO expected;
            FILE_ID_INFO actual;
            if (!GetFileInformationByHandleEx(ownedFile, FileIdInfo, &expected, (uint)sizeof(FILE_ID_INFO)) ||
                !GetFileInformationByHandleEx(candidate!, FileIdInfo, &actual, (uint)sizeof(FILE_ID_INFO)))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            bool matches = expected.VolumeSerialNumber == actual.VolumeSerialNumber &&
                expected.FileIdLow == actual.FileIdLow &&
                expected.FileIdHigh == actual.FileIdHigh;
            win32Error = matches ? 0 : 13; // ERROR_INVALID_DATA
            return matches;
        }
    }

    private static unsafe bool TryVerifyRegularFileHandle(
        SafeFileHandle file,
        out bool isUnsafe,
        out int win32Error)
    {
        isUnsafe = false;
        win32Error = 0;
        FILE_ATTRIBUTE_TAG_INFO tagInfo;
        FILE_STANDARD_INFO standardInfo;
        if (!GetFileInformationByHandleEx(file, FileAttributeTagInfo, &tagInfo, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO)) ||
            !GetFileInformationByHandleEx(file, FileStandardInfo, &standardInfo, (uint)sizeof(FILE_STANDARD_INFO)))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        isUnsafe = (tagInfo.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0 ||
            standardInfo.Directory != 0 || standardInfo.DeletePending != 0 || standardInfo.NumberOfLinks != 1;
        return !isUnsafe;
    }

    private static unsafe bool TryOpenRelativeHandle(
        SafeFileHandle directory,
        string name,
        uint access,
        uint share,
        uint disposition,
        uint options,
        out SafeFileHandle? handle,
        out int win32Error)
    {
        handle = null;
        win32Error = 87; // ERROR_INVALID_PARAMETER
        if (!IsValidSinglePathSegment(name) || directory.IsInvalid || directory.IsClosed)
            return false;

        bool addRef = false;
        try
        {
            directory.DangerousAddRef(ref addRef);
            fixed (char* chars = name)
            {
                ushort byteLength = checked((ushort)(name.Length * sizeof(char)));
                var objectName = new UNICODE_STRING { Length = byteLength, MaximumLength = byteLength, Buffer = chars };
                var attributes = new OBJECT_ATTRIBUTES
                {
                    Length = (uint)sizeof(OBJECT_ATTRIBUTES),
                    RootDirectory = directory.DangerousGetHandle(),
                    ObjectName = &objectName,
                    Attributes = ObjCaseInsensitive | ObjDontReparse
                };

                int status = NtCreateFile(out nint rawHandle, access | SYNCHRONIZE, &attributes, out _,
                    nint.Zero, 0, share, disposition, options | FileSynchronousIoNonalert | FILE_FLAG_OPEN_REPARSE_POINT, nint.Zero, 0);
                if (status != 0)
                {
                    win32Error = (int)RtlNtStatusToDosError(status);
                    return false;
                }

                handle = new SafeFileHandle(rawHandle, ownsHandle: true);
                win32Error = 0;
                return true;
            }
        }
        finally
        {
            if (addRef)
                directory.DangerousRelease();
        }
    }

    internal static unsafe bool TryRenameHandle(
        SafeFileHandle file,
        SafeFileHandle directory,
        string name,
        out int win32Error)
    {
        win32Error = 87; // ERROR_INVALID_PARAMETER
        if (!IsValidSinglePathSegment(name) || directory.IsInvalid || directory.IsClosed)
            return false;

        FILE_RENAME_INFORMATION layout = default;
        int nameOffset = (int)((byte*)&layout.FirstChar - (byte*)&layout);
        int byteLength = checked(name.Length * sizeof(char));
        byte[] buffer = new byte[Math.Max(sizeof(FILE_RENAME_INFORMATION), nameOffset + byteLength)];

        bool addRef = false;
        try
        {
            directory.DangerousAddRef(ref addRef);
            fixed (byte* bytes = buffer)
            {
                var info = (FILE_RENAME_INFORMATION*)bytes;
                info->RootDirectory = directory.DangerousGetHandle();
                info->FileNameLength = (uint)byteLength;
                // The zeroed ReplaceIfExists field makes publication create-new.
                name.AsSpan().CopyTo(new Span<char>(&info->FirstChar, name.Length));

                int status = NtSetInformationFile(file, out _, bytes, (uint)buffer.Length, FileRenameInformation);
                win32Error = status == 0 ? 0 : (int)RtlNtStatusToDosError(status);
                return status == 0;
            }
        }
        finally
        {
            if (addRef)
                directory.DangerousRelease();
        }
    }

    internal static bool TryGetCanonicalPath(SafeFileHandle handle, out string canonicalPath, out int win32Error)
    {
        canonicalPath = string.Empty;
        win32Error = 0;

        char[] buffer = new char[4096];
        uint size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (size == 0)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        if (size >= buffer.Length)
        {
            buffer = new char[size + 1];
            size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (size == 0 || size >= buffer.Length)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
        }

        string finalPath = new(buffer, 0, (int)size);
        if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            !finalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return false;
        }

        canonicalPath = finalPath[4..];
        return canonicalPath.Length > 0;
    }

    private static unsafe bool TryVerifyAncestorsNotReparsePoints(
        string expectedPath,
        out bool isReparseOrInvalid,
        out int win32Error)
    {
        isReparseOrInvalid = false;
        win32Error = 0;

        string? root = Path.GetPathRoot(expectedPath);
        if (string.IsNullOrEmpty(root))
        {
            isReparseOrInvalid = true;
            return false;
        }

        var ancestors = new Stack<string>();
        for (string? parent = Path.GetDirectoryName(expectedPath);
             !string.IsNullOrEmpty(parent);
             parent = Path.GetDirectoryName(parent))
        {
            ancestors.Push(parent);
            if (string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
                break;
        }

        while (ancestors.Count > 0)
        {
            string ancestor = ancestors.Pop();
            using SafeFileHandle ancestorHandle = CreateFileW(
                ancestor,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                nint.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                nint.Zero);

            if (ancestorHandle.IsInvalid)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            FILE_ATTRIBUTE_TAG_INFO tagInfo;
            if (!GetFileInformationByHandleEx(ancestorHandle, FileAttributeTagInfo, &tagInfo, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO)))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            if ((tagInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ||
                (tagInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                isReparseOrInvalid = true;
                return false;
            }
        }

        return true;
    }

    internal static bool TryReadSecurityDescriptor(
        SafeFileHandle handle,
        out RawSecurityDescriptor? descriptor,
        out int win32Error)
    {
        descriptor = null;
        win32Error = 0;

        const int SeFileObject = 1;
        const uint OwnerAndDaclSecurityInfo = 0x5; // OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION
        uint result = GetSecurityInfo(handle, SeFileObject, OwnerAndDaclSecurityInfo, out _, out _, out _, out _, out nint pDescriptor);
        if (result != 0)
        {
            win32Error = unchecked((int)result);
            return false;
        }

        try
        {
            uint size = GetSecurityDescriptorLength(pDescriptor);
            if (size is 0 or > 65536)
            {
                win32Error = 1338; // ERROR_INVALID_SECURITY_DESCR
                return false;
            }

            byte[] bytes = new byte[size];
            Marshal.Copy(pDescriptor, bytes, 0, bytes.Length);
            descriptor = new RawSecurityDescriptor(bytes, 0);
            return true;
        }
        finally
        {
            LocalFree(pDescriptor);
        }
    }

    internal static string TryResolveLongPath(string path)
    {
        char[] buffer = new char[4096];
        uint size = GetLongPathNameW(path, buffer, (uint)buffer.Length);
        if (size == 0)
            return path;

        if (size >= buffer.Length)
        {
            buffer = new char[size + 1];
            size = GetLongPathNameW(path, buffer, (uint)buffer.Length);
            if (size == 0 || size >= buffer.Length)
                return path;
        }

        return new string(buffer, 0, (int)size);
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern unsafe int NtCreateFile(
        out nint fileHandle,
        uint desiredAccess,
        OBJECT_ATTRIBUTES* objectAttributes,
        out IO_STATUS_BLOCK ioStatusBlock,
        nint allocationSize,
        uint fileAttributes,
        uint shareAccess,
        uint createDisposition,
        uint createOptions,
        nint eaBuffer,
        uint eaLength);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern unsafe int NtSetInformationFile(
        SafeFileHandle fileHandle,
        out IO_STATUS_BLOCK ioStatusBlock,
        void* fileInformation,
        uint length,
        int fileInformationClass);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetLongPathNameW(
        string lpszShortPath,
        [Out] char[] lpszLongPath,
        uint cchBuffer);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int FileInformationClass,
        void* lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int FileInformationClass,
        void* lpFileInformation,
        uint dwBufferSize);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern SafeServiceHandle OpenSCManagerW(
        string? lpMachineName,
        string? lpDatabaseName,
        uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern SafeServiceHandle OpenServiceW(
        SafeServiceHandle hSCManager,
        string lpServiceName,
        uint dwDesiredAccess);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryServiceStatusEx(
        SafeServiceHandle hService,
        int infoLevel,
        out SERVICE_STATUS_PROCESS lpBuffer,
        int cbBufSize,
        out int pcbBytesNeeded);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint hSCObject);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(
        SafeFileHandle handle,
        int objectType,
        uint securityInfo,
        out nint owner,
        out nint group,
        out nint dacl,
        out nint sacl,
        out nint securityDescriptor);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityDescriptorLength(nint pSecurityDescriptor);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint hMem);
}
