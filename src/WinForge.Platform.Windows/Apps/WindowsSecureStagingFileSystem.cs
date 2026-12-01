using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

internal sealed class WindowsSecureStagingFileSystem : ISecureStagingFileSystem
{
    // Owner is the administrative GROUP, never the elevated user's individual SID. OWNER RIGHTS
    // explicitly suppresses implicit owner WRITE_DAC, independent of filtered-group owner semantics.
    internal const string CreationSddl = "O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
    private const uint ReadControl = 0x00020000, ReadAttributes = 0x80, ListDirectory = 1, Delete = 0x10000;
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint ShareRead = 1, ShareWrite = 2;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    public bool IsLocalFixedNtfs(string path) => new DriveInfo(Path.GetPathRoot(path)!) is
        { DriveType: DriveType.Fixed, DriveFormat: "NTFS" };

    public IStagingObject Open(string path, bool directory)
    {
        // FILE_LIST_DIRECTORY participates in share-access accounting; metadata-only access does
        // not reserve delete sharing. Omit FILE_SHARE_DELETE to prohibit directory rename/deletion.
        // ACLs prohibit unprivileged attribute changes; sharing flags alone do not protect attributes.
        var handle = OpenNative(path, directory ? ListDirectory | ReadControl | ReadAttributes : GenericRead | ReadControl,
            directory ? ShareRead | ShareWrite : ShareRead, 3, IntPtr.Zero);
        return Wrap(path, handle, directory ? null : FileAccess.Read);
    }

    public unsafe IStagingObject CreateDirectory(string path)
    {
        byte[] descriptor = CreationDescriptor();
        fixed (byte* descriptorPtr = descriptor)
        {
            var attributes = new SecurityAttributes { Length = (uint)Marshal.SizeOf<SecurityAttributes>(), Descriptor = (IntPtr)descriptorPtr };
            if (!CreateDirectoryW(path, ref attributes)) throw LastError(); // Includes ERROR_ALREADY_EXISTS; never reuse/repair.
        }
        return Open(path, true);
    }

    public unsafe IStagingObject CreateFile(string path)
    {
        byte[] descriptor = CreationDescriptor();
        fixed (byte* descriptorPtr = descriptor)
        {
            var attributes = new SecurityAttributes { Length = (uint)Marshal.SizeOf<SecurityAttributes>(), Descriptor = (IntPtr)descriptorPtr };
            var handle = CreateFileW(path, GenericRead | GenericWrite | ReadControl, 0, (IntPtr)(&attributes),
                1, OpenReparsePoint, IntPtr.Zero); // CREATE_NEW, never overwrite; non-inheritable handle.
            if (handle.IsInvalid) { var error = LastError(); handle.Dispose(); throw error; }
            return Wrap(path, handle, FileAccess.ReadWrite);
        }
    }

    public IReadOnlyList<string> EnumerateChildren(string directory) => Directory.EnumerateFileSystemEntries(directory).Take(2049).ToArray();

    public void DeleteOwned(string path, StagingObjectIdentity identity, bool directory)
    {
        // Reopen with DELETE only after lease pins are closed, verify the EXACT opened object,
        // then mark THAT handle for deletion. No recursive/path-based delete or ACL repair.
        using var item = (NativeObject)Wrap(path,
            OpenNative(path, Delete | ReadControl | ReadAttributes, ShareRead | ShareWrite, 3, IntPtr.Zero), null);
        var snapshot = item.Inspect();
        WindowsSecureDeploymentStagingProvider.CheckObject(snapshot, directory);
        WindowsSecureDeploymentStagingProvider.CheckSecurity(snapshot, true, false);
        if (snapshot.Identity != identity)
            throw new StagingBoundaryException(SecureStagingStatus.FileIdentityMismatch, "CleanupIdentityMismatch", "Cleanup object identity changed.");
        byte disposition = 1; // FILE_DISPOSITION_INFO contains a BOOLEAN, not a Win32 BOOL.
        unsafe
        {
            if (!SetFileInformationByHandle(item.Handle, 4, &disposition, 1)) throw LastError();
        }
    }

    private static byte[] CreationDescriptor()
    {
        var descriptor = new RawSecurityDescriptor(CreationSddl);
        byte[] bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static SafeFileHandle OpenNative(string path, uint access, uint share, uint disposition, IntPtr security)
    {
        var handle = CreateFileW(path, access, share, security, disposition, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) { var error = LastError(); handle.Dispose(); throw error; }
        return handle;
    }

    private static IStagingObject Wrap(string path, SafeFileHandle handle, FileAccess? content)
    {
        try
        {
            var buffer = new StringBuilder(32768);
            uint size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (size == 0) throw LastError();
            string finalPath = buffer.ToString();
            if (size >= buffer.Capacity || !finalPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                !finalPath[4..].Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new StagingBoundaryException(SecureStagingStatus.FileIdentityMismatch, "StagingFinalPathMismatch", "Opened object resolves outside the exact expected path.");
            return new NativeObject(path, handle, content);
        }
        catch { handle.Dispose(); throw; }
    }

    private sealed class NativeObject : IStagingObject
    {
        private readonly FileStream? _stream;
        public string Path { get; }
        internal SafeFileHandle Handle { get; }
        public Stream Content => _stream ?? throw new InvalidOperationException("Metadata-only handle.");
        internal NativeObject(string path, SafeFileHandle handle, FileAccess? access)
        {
            Path = path;
            Handle = handle;
            if (access.HasValue) _stream = new FileStream(handle, access.Value, 81920, isAsync: false);
        }
        public void Flush() => _stream?.Flush(flushToDisk: true);
        public StagingObjectSnapshot Inspect()
        {
            var id = Query<FileIdInfo>(Handle, 18);
            var standard = Query<FileStandardInfo>(Handle, 1);
            var attributes = Query<FileAttributeTagInfo>(Handle, 9);
            uint error = GetSecurityInfo(Handle, 1, 0x5, out _, out _, out _, out _, out IntPtr descriptor);
            if (error != 0) throw new Win32Exception((int)error);
            try
            {
                uint size = GetSecurityDescriptorLength(descriptor);
                if (size is 0 or > 65536) throw new IOException("Invalid security descriptor size.");
                byte[] bytes = new byte[size];
                Marshal.Copy(descriptor, bytes, 0, bytes.Length);
                return new(new(id.VolumeSerial, $"{id.IdLow:X16}{id.IdHigh:X16}"), standard.EndOfFile,
                    standard.NumberOfLinks, (FileAttributes)attributes.Attributes, standard.DeletePending != 0,
                    new RawSecurityDescriptor(bytes, 0));
            }
            finally { LocalFree(descriptor); }
        }
        public void Dispose() { _stream?.Dispose(); Handle.Dispose(); }
    }

    private static unsafe T Query<T>(SafeFileHandle handle, int kind) where T : unmanaged
    {
        T value;
        if (!GetFileInformationByHandleEx(handle, kind, &value, (uint)sizeof(T))) throw LastError();
        return value;
    }
    private static Win32Exception LastError() => new(Marshal.GetLastWin32Error());
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public uint Length; public IntPtr Descriptor; public int InheritHandle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo { public ulong VolumeSerial; public ulong IdLow; public ulong IdHigh; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize; public long EndOfFile; public uint NumberOfLinks; public byte DeletePending; public byte Directory;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo { public uint Attributes; public uint ReparseTag; }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr attributes, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, void* info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SetFileInformationByHandle(SafeFileHandle handle, int kind, void* info, uint size);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int objectType, uint securityInfo,
        out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
