#Requires -Version 5.1
<#
.SYNOPSIS
    WinForge v2 G6 Permanent UI Acceptance Harness — Core Engine (Slice A Foundation).

.DESCRIPTION
    Provides the core execution engine, build/tool provenance verification (H01),
    privacy-minimized evidence pipeline (H02), modal state machine (H03), live/mock
    isolation seam (H04), process identity & supplemental child monitoring (H05),
    Logs source/time-range guards (H06), WINFORGE_* fail-closed environment gate (H07),
    and DPI/scroll/resize geometry contracts (H08).

.NOTES
    SECURITY BOUNDARY NOTICE (SA08):
    PowerShell module private scope (unexported functions and $script: state) is an
    API isolation and accidental-misuse prevention mechanism ONLY — it is NOT an
    operating-system security boundary. Any code running in the same PowerShell
    process can invoke private functions via `& $module { ... }`. True OS-level
    security boundaries come from non-elevated Medium-integrity execution, Win32
    token/process checks, NTFS reparse checks, SHA-256 verification, and fail-closed
    live operator entry points.

    RUNTIME COMPATIBILITY:
    Official execution runtime is PowerShell 7 (.NET 10). Embedded C# uses C# 5
    syntax and PowerShell avoids PS7-only operators so AST and supplemental sandbox
    self-tests also run cleanly on Windows PowerShell 5.1 (.NET Framework 4.8).
    Live process execution enforces ProcessStartInfo.ArgumentList (throwing
    PlatformNotSupportedException if unavailable).
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Load compression assemblies needed on .NET Framework 4.8 and .NET 10
try { Add-Type -AssemblyName System.IO.Compression -ErrorAction Stop } catch { }
try { Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction Stop } catch { }

# ============================================================================
# Module-Private Tripwire Counters & Immutable Slice A Capability Baseline
# ============================================================================
$script:LiveTransportConstructedCount = 0
$script:LiveWinAppProcessStartCount = 0
$script:LiveWinForgeProcessStartCount = 0

$script:SliceACliCapabilityProfile = [ordered]@{
    CliVersion                         = '0.8.0'
    InvokeActionFlagStatus             = 'HELP_CONFIRMED_CURRENT_RUNTIME_UNVERIFIED'
    InvokeActionSemanticsVerified      = $false
    SelectVerbStatus                   = 'UNSUPPORTED'
    ResizeVerbStatus                   = 'UNSUPPORTED'
    ScreenshotSurfaceIsolationStatus   = 'CURRENT_RUNTIME_UNVERIFIED_BLOCKED'
    ScreenshotSurfaceIsolationVerified = $false
    YieldVerbStatus                    = 'HELP_CONFIRMED_CURRENT_RUNTIME_UNVERIFIED'
    YieldRuntimeVerified               = $false
    ComboBoxSelectionStatus            = 'BLOCKED'
    ComboBoxSelectionVerified          = $false
    ModalDialogCliVerified             = $false
}

# Global prohibited-control denylist (case-insensitive exact match)
$script:GlobalProhibitedAutomationIds = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($prohibitedId in @(
    # Navigation / Logs SA02 & H06
    'Nav_Logs',
    'Dashboard_Open_Logs',
    'Logs_ClearFiltersButton',
    'Logs_ExportJsonButton',
    'Logs_ExportCsvButton',
    'Security (Admin)',
    # Apps mutating / network / destructive
    'Apps_Deployment_ExecuteButton',
    'Apps_Deployment_DryRunButton',
    'Apps_PackageBuilder_BuildButton',
    'Apps_PackageBuilder_SignButton',
    'Apps_PackageBuilder_AnalyzeButton',
    'Apps_PackageBuilder_VerifyButton',
    'Apps_Catalog_CheckUpdatesButton',
    'Apps_ExportButton',
    'Apps_PackageBuilder_RetryFailedButton',
    'Apps_PackageBuilder_LoadKeysButton',
    'Apps_PackageBuilder_RefreshSigningKeysButton',
    # Printers mutating
    'Printers_AddNetworkPrinterButton',
    'Printers_AddPortButton',
    'Printers_RemovePortButton',
    'Printers_AddPrinterButton',
    'PrinterDetails_PrintDiagnosticButton',
    'Printers_SetDefaultButton',
    'Printers_RemoveButton',
    'Printers_UndoButton',
    'PrinterDetails_CaptureNextPrintJobButton',
    'PrinterDetails_ApplyA4FixButton',
    'PrinterDetails_RollbackA4FixButton',
    # Network mutating / subprocess
    'Network_RunDiagnosticsButton',
    'Network_PlanDnsButton',
    'Network_ApplyDnsButton',
    'Network_RollbackDnsButton',
    # System mutating / subprocess
    'System_PlanCleanupButton',
    'System_ExecuteCleanupButton',
    'System_RunSfcVerifyButton',
    'System_RunDismCheckButton',
    # Windows mutating
    'Windows_PresetDeveloperButton',
    'Windows_PresetPrivacyButton',
    'Windows_PresetAdministrationButton',
    'Windows_PresetPerformanceButton',
    'Windows_PlanButton',
    'Windows_ApplyButton',
    'Windows_RollbackButton'
)) {
    [void]$script:GlobalProhibitedAutomationIds.Add($prohibitedId)
}

# Allowed navigation routes (SA02: Nav_Logs is deliberately omitted and explicitly blocked)
$script:AllowedNavigationRoutes = @{
    'Nav_Dashboard' = @{ Module = 'Dashboard'; HeaderId = 'Dashboard_HeaderTitle'; RefreshButtonId = 'Dashboard_RefreshButton' }
    'Nav_Printers'  = @{ Module = 'Printers';  HeaderId = 'Printers_HeaderTitle';  RefreshButtonId = 'Printers_RefreshButton' }
    'Nav_Apps'      = @{ Module = 'Apps';      HeaderId = 'Apps_HeaderTitle';      RefreshButtonId = 'Apps_RefreshButton' }
    'Nav_Network'   = @{ Module = 'Network';   HeaderId = 'Network_HeaderTitle';   RefreshButtonId = 'Network_RefreshButton' }
    'Nav_System'    = @{ Module = 'System';    HeaderId = 'System_HeaderTitle';    RefreshButtonId = 'System_RefreshButton' }
    'Nav_Windows'   = @{ Module = 'Windows';   HeaderId = 'Windows_HeaderTitle';   RefreshButtonId = 'Windows_RefreshButton' }
}

# Required first-party build closure anchors (H01 / SA01)
$script:RequiredClosureAnchors = @(
    'WinForge.exe',
    'WinForge.dll',
    'WinForge.deps.json',
    'WinForge.runtimeconfig.json',
    'WinForge.Core.dll',
    'WinForge.Platform.Windows.dll',
    'WinForge.Modules.Apps.dll',
    'WinForge.Modules.Logs.dll',
    'WinForge.Modules.Network.dll',
    'WinForge.Modules.Printers.dll',
    'WinForge.Modules.SystemHealth.dll',
    'WinForge.Modules.Windows.dll'
)

$script:ExpectedBuildInputFiles = @(
    'global.json',
    'Directory.Build.props',
    'NuGet.Config',
    'WinForge.slnx',
    'src/WinForge.App/WinForge.App.csproj'
)

# ============================================================================
# Embedded C# 5 Native & Bounded Process Helpers (Guarded for -Force Re-Import)
# ============================================================================
if (-not ('WinForge.UIAcceptance.NativeSecurity' -as [type])) {
    $nativeCSharpSource = @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace WinForge.UIAcceptance
{
    public sealed class FileMetadataInfo
    {
        public bool Exists { get; set; }
        public int Win32Error { get; set; }
        public uint FileAttributes { get; set; }
        public uint ReparseTag { get; set; }
        public bool IsReparsePoint { get; set; }
        public bool IsDirectory { get; set; }
        public uint NumberOfLinks { get; set; }
        public bool DeletePending { get; set; }
        public long EndOfFile { get; set; }
        public string FinalPath { get; set; }
    }

    public sealed class AppExecLinkInfo
    {
        public bool IsAppExecLink { get; set; }
        public uint Version { get; set; }
        public string PackageFamilyName { get; set; }
        public string AppUserModelId { get; set; }
        public string TargetExePath { get; set; }
        public int Win32Error { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class ProcessTokenInfo
    {
        public bool Success { get; set; }
        public int Win32Error { get; set; }
        public string ErrorMessage { get; set; }
        public string UserSid { get; set; }
        public uint SessionId { get; set; }
        public int ElevationType { get; set; }
        public bool IsElevated { get; set; }
        public uint IntegrityRid { get; set; }
        public bool IsAppContainer { get; set; }
        public string ImagePath { get; set; }
        public DateTime StartTimeUtc { get; set; }
    }

    public static class NativeSecurity
    {
        private const uint FILE_READ_ATTRIBUTES = 0x00000080;
        private const uint FILE_SHARE_ALL = 0x00000007;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
        private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
        private const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
        private const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
        public const uint IO_REPARSE_TAG_APPEXECLINK = 0x8000001B;
        private const uint VOLUME_NAME_DOS = 0x0;
        private const uint PACKAGE_FILTER_HEAD = 0x00000010;
        private const int ERROR_INSUFFICIENT_BUFFER = 122;
        private const uint TOKEN_QUERY = 0x0008;

        private const int FileStandardInfoClass = 1;
        private const int FileAttributeTagInfoClass = 9;

        private const int TokenUserClass = 1;
        private const int TokenSessionIdClass = 12;
        private const int TokenElevationTypeClass = 18;
        private const int TokenElevationClass = 20;
        private const int TokenIntegrityLevelClass = 25;
        private const int TokenIsAppContainerClass = 29;

        [StructLayout(LayoutKind.Sequential)]
        private struct FILE_STANDARD_INFO
        {
            public long AllocationSize;
            public long EndOfFile;
            public uint NumberOfLinks;
            [MarshalAs(UnmanagedType.U1)]
            public bool DeletePending;
            [MarshalAs(UnmanagedType.U1)]
            public bool Directory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILE_ATTRIBUTE_TAG_INFO
        {
            public uint FileAttributes;
            public uint ReparseTag;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SID_AND_ATTRIBUTES
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_USER
        {
            public SID_AND_ATTRIBUTES User;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_MANDATORY_LABEL
        {
            public SID_AND_ATTRIBUTES Label;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(
            SafeFileHandle hFile,
            int FileInformationClass,
            IntPtr lpFileInformation,
            uint dwBufferSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            byte[] lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int FindPackagesByPackageFamily(
            string packageFamilyName,
            uint packageFilters,
            ref uint count,
            IntPtr[] packageFullNames,
            ref uint bufferLength,
            IntPtr buffer,
            uint[] packageProperties);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagePathByFullName(
            string packageFullName,
            ref uint pathLength,
            StringBuilder path);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(
            IntPtr ProcessHandle,
            uint DesiredAccess,
            out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(
            IntPtr TokenHandle,
            int TokenInformationClass,
            IntPtr TokenInformation,
            uint TokenInformationLength,
            out uint ReturnLength);

        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertSidToStringSidW(IntPtr Sid, out IntPtr StringSid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(
            IntPtr hProcess,
            uint dwFlags,
            StringBuilder lpExeName,
            ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(
            IntPtr hProcess,
            out FILETIME lpCreationTime,
            out FILETIME lpExitTime,
            out FILETIME lpKernelTime,
            out FILETIME lpUserTime);

        public static FileMetadataInfo GetFileMetadata(string path)
        {
            FileMetadataInfo info = new FileMetadataInfo();
            if (string.IsNullOrEmpty(path))
            {
                info.Win32Error = 87;
                return info;
            }

            uint rawAttrs = GetFileAttributesW(path);
            if (rawAttrs == INVALID_FILE_ATTRIBUTES)
            {
                info.Win32Error = Marshal.GetLastWin32Error();
                info.Exists = false;
                return info;
            }

            info.FileAttributes = rawAttrs;
            info.IsReparsePoint = (rawAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
            info.IsDirectory = (rawAttrs & FILE_ATTRIBUTE_DIRECTORY) != 0;

            SafeFileHandle handle = CreateFileW(
                path,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle == null || handle.IsInvalid)
            {
                info.Win32Error = Marshal.GetLastWin32Error();
                info.Exists = false;
                return info;
            }

            using (handle)
            {
                info.Exists = true;

                int attrSize = Marshal.SizeOf(typeof(FILE_ATTRIBUTE_TAG_INFO));
                IntPtr attrPtr = Marshal.AllocHGlobal(attrSize);
                try
                {
                    if (GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, attrPtr, (uint)attrSize))
                    {
                        FILE_ATTRIBUTE_TAG_INFO tagInfo = (FILE_ATTRIBUTE_TAG_INFO)Marshal.PtrToStructure(attrPtr, typeof(FILE_ATTRIBUTE_TAG_INFO));
                        info.FileAttributes = tagInfo.FileAttributes;
                        info.ReparseTag = tagInfo.ReparseTag;
                        info.IsReparsePoint = (tagInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                        info.IsDirectory = (tagInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
                    }
                    else
                    {
                        info.Win32Error = Marshal.GetLastWin32Error();
                        info.FileAttributes = rawAttrs;
                        info.IsReparsePoint = (rawAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                        info.IsDirectory = (rawAttrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(attrPtr);
                }

                int stdSize = Marshal.SizeOf(typeof(FILE_STANDARD_INFO));
                IntPtr stdPtr = Marshal.AllocHGlobal(stdSize);
                try
                {
                    if (GetFileInformationByHandleEx(handle, FileStandardInfoClass, stdPtr, (uint)stdSize))
                    {
                        FILE_STANDARD_INFO stdInfo = (FILE_STANDARD_INFO)Marshal.PtrToStructure(stdPtr, typeof(FILE_STANDARD_INFO));
                        info.NumberOfLinks = stdInfo.NumberOfLinks;
                        info.DeletePending = stdInfo.DeletePending;
                        info.EndOfFile = stdInfo.EndOfFile;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(stdPtr);
                }

                StringBuilder finalBuf = new StringBuilder(1024);
                uint len = GetFinalPathNameByHandleW(handle, finalBuf, (uint)finalBuf.Capacity, VOLUME_NAME_DOS);
                if (len >= finalBuf.Capacity)
                {
                    finalBuf = new StringBuilder((int)len + 2);
                    len = GetFinalPathNameByHandleW(handle, finalBuf, (uint)finalBuf.Capacity, VOLUME_NAME_DOS);
                }
                if (len > 0 && len < finalBuf.Capacity)
                {
                    info.FinalPath = finalBuf.ToString();
                }
            }

            return info;
        }

        public static AppExecLinkInfo ReadAppExecLink(string path)
        {
            AppExecLinkInfo result = new AppExecLinkInfo();
            if (string.IsNullOrEmpty(path))
            {
                result.ErrorMessage = "Path is null or empty.";
                return result;
            }

            SafeFileHandle handle = CreateFileW(
                path,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle == null || handle.IsInvalid)
            {
                result.Win32Error = Marshal.GetLastWin32Error();
                result.ErrorMessage = "CreateFileW failed with Win32 error " + result.Win32Error;
                return result;
            }

            using (handle)
            {
                byte[] buffer = new byte[16384];
                uint bytesReturned = 0;
                bool ok = DeviceIoControl(
                    handle,
                    FSCTL_GET_REPARSE_POINT,
                    IntPtr.Zero,
                    0,
                    buffer,
                    (uint)buffer.Length,
                    out bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.Win32Error = Marshal.GetLastWin32Error();
                    result.ErrorMessage = "FSCTL_GET_REPARSE_POINT failed with Win32 error " + result.Win32Error;
                    return result;
                }

                if (bytesReturned < 12)
                {
                    result.ErrorMessage = "Reparse buffer too small.";
                    return result;
                }

                uint tag = BitConverter.ToUInt32(buffer, 0);
                if (tag != IO_REPARSE_TAG_APPEXECLINK)
                {
                    result.IsAppExecLink = false;
                    result.ErrorMessage = "Reparse tag is not IO_REPARSE_TAG_APPEXECLINK.";
                    return result;
                }

                ushort dataLen = BitConverter.ToUInt16(buffer, 4);
                int maxOffset = (int)Math.Min((long)bytesReturned, 8L + dataLen);
                if (maxOffset < 12)
                {
                    result.ErrorMessage = "Invalid AppExecLink payload length.";
                    return result;
                }

                uint version = BitConverter.ToUInt32(buffer, 8);
                result.IsAppExecLink = true;
                result.Version = version;

                if (version != 3)
                {
                    result.ErrorMessage = "Unsupported AppExecLink version: " + version;
                    return result;
                }

                List<string> strings = new List<string>();
                int pos = 12;
                while (pos + 1 < maxOffset && strings.Count < 4)
                {
                    int start = pos;
                    while (pos + 1 < maxOffset)
                    {
                        if (buffer[pos] == 0 && buffer[pos + 1] == 0)
                        {
                            break;
                        }
                        pos += 2;
                    }
                    int byteCount = pos - start;
                    strings.Add(Encoding.Unicode.GetString(buffer, start, byteCount));
                    pos += 2; // skip NUL terminator
                }

                if (strings.Count >= 3)
                {
                    result.PackageFamilyName = strings[0];
                    result.AppUserModelId = strings[1];
                    result.TargetExePath = strings[2];
                }
                else
                {
                    result.ErrorMessage = "Incomplete AppExecLink v3 string table.";
                }
            }

            return result;
        }

        public static string[] GetInstalledPackagePathsByFamily(string packageFamilyName)
        {
            if (string.IsNullOrEmpty(packageFamilyName))
            {
                return new string[0];
            }

            uint count = 0;
            uint bufferLength = 0;
            int rc = FindPackagesByPackageFamily(
                packageFamilyName,
                PACKAGE_FILTER_HEAD,
                ref count,
                null,
                ref bufferLength,
                IntPtr.Zero,
                null);

            if (rc != ERROR_INSUFFICIENT_BUFFER || count == 0 || bufferLength == 0)
            {
                return new string[0];
            }

            IntPtr[] fullNamePtrs = new IntPtr[count];
            List<string> fullNames = new List<string>();
            IntPtr bufferPtr = Marshal.AllocHGlobal(checked((int)bufferLength * sizeof(char)));
            try
            {
                rc = FindPackagesByPackageFamily(
                    packageFamilyName,
                    PACKAGE_FILTER_HEAD,
                    ref count,
                    fullNamePtrs,
                    ref bufferLength,
                    bufferPtr,
                    null);

                if (rc != 0 || count == 0)
                {
                    return new string[0];
                }

                for (int i = 0; i < count; i++)
                {
                    if (fullNamePtrs[i] == IntPtr.Zero)
                    {
                        continue;
                    }
                    string fullName = Marshal.PtrToStringUni(fullNamePtrs[i]);
                    if (!string.IsNullOrEmpty(fullName))
                    {
                        fullNames.Add(fullName);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(bufferPtr);
            }

            List<string> paths = new List<string>();
            for (int i = 0; i < fullNames.Count; i++)
            {
                uint pathLen = 0;
                int prc = GetPackagePathByFullName(fullNames[i], ref pathLen, null);
                if (prc == ERROR_INSUFFICIENT_BUFFER && pathLen > 0)
                {
                    StringBuilder sb = new StringBuilder((int)pathLen);
                    prc = GetPackagePathByFullName(fullNames[i], ref pathLen, sb);
                    if (prc == 0 && sb.Length > 0)
                    {
                        paths.Add(sb.ToString());
                    }
                }
            }

            return paths.ToArray();
        }

        public static ProcessTokenInfo InspectCurrentProcess()
        {
            return InspectProcessHandle(GetCurrentProcess());
        }

        public static ProcessTokenInfo InspectProcessHandle(IntPtr processHandle)
        {
            ProcessTokenInfo info = new ProcessTokenInfo();
            if (processHandle == IntPtr.Zero)
            {
                info.ErrorMessage = "Invalid process handle.";
                return info;
            }

            IntPtr tokenHandle = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(processHandle, TOKEN_QUERY, out tokenHandle))
                {
                    info.Win32Error = Marshal.GetLastWin32Error();
                    info.ErrorMessage = "OpenProcessToken failed with Win32 error " + info.Win32Error;
                    return info;
                }

                // TokenUser
                IntPtr buf = QueryTokenInfoBuffer(tokenHandle, TokenUserClass);
                try
                {
                    TOKEN_USER tu = (TOKEN_USER)Marshal.PtrToStructure(buf, typeof(TOKEN_USER));
                    IntPtr sidStrPtr = IntPtr.Zero;
                    if (ConvertSidToStringSidW(tu.User.Sid, out sidStrPtr))
                    {
                        try
                        {
                            info.UserSid = Marshal.PtrToStringUni(sidStrPtr);
                        }
                        finally
                        {
                            LocalFree(sidStrPtr);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // TokenSessionId
                buf = QueryTokenInfoBuffer(tokenHandle, TokenSessionIdClass);
                try
                {
                    info.SessionId = (uint)Marshal.ReadInt32(buf);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // TokenElevationType
                buf = QueryTokenInfoBuffer(tokenHandle, TokenElevationTypeClass);
                try
                {
                    info.ElevationType = Marshal.ReadInt32(buf);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // TokenElevation
                buf = QueryTokenInfoBuffer(tokenHandle, TokenElevationClass);
                try
                {
                    info.IsElevated = Marshal.ReadInt32(buf) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // TokenIntegrityLevel
                buf = QueryTokenInfoBuffer(tokenHandle, TokenIntegrityLevelClass);
                try
                {
                    TOKEN_MANDATORY_LABEL tml = (TOKEN_MANDATORY_LABEL)Marshal.PtrToStructure(buf, typeof(TOKEN_MANDATORY_LABEL));
                    IntPtr countPtr = GetSidSubAuthorityCount(tml.Label.Sid);
                    byte subCount = Marshal.ReadByte(countPtr);
                    if (subCount > 0)
                    {
                        IntPtr ridPtr = GetSidSubAuthority(tml.Label.Sid, (uint)(subCount - 1));
                        info.IntegrityRid = (uint)Marshal.ReadInt32(ridPtr);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // TokenIsAppContainer
                buf = QueryTokenInfoBuffer(tokenHandle, TokenIsAppContainerClass);
                try
                {
                    info.IsAppContainer = Marshal.ReadInt32(buf) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // ImagePath (required)
                StringBuilder imgSb = new StringBuilder(1024);
                uint imgLen = (uint)imgSb.Capacity;
                if (!QueryFullProcessImageNameW(processHandle, 0, imgSb, ref imgLen) || imgLen == 0)
                {
                    info.Win32Error = Marshal.GetLastWin32Error();
                    info.ErrorMessage = "QueryFullProcessImageNameW failed with Win32 error " + info.Win32Error;
                    info.Success = false;
                    return info;
                }
                info.ImagePath = imgSb.ToString();

                // StartTimeUtc (required)
                FILETIME createFt, exitFt, kernelFt, userFt;
                if (!GetProcessTimes(processHandle, out createFt, out exitFt, out kernelFt, out userFt))
                {
                    info.Win32Error = Marshal.GetLastWin32Error();
                    info.ErrorMessage = "GetProcessTimes failed with Win32 error " + info.Win32Error;
                    info.Success = false;
                    return info;
                }
                long ft64 = (((long)createFt.dwHighDateTime) << 32) | createFt.dwLowDateTime;
                info.StartTimeUtc = DateTime.FromFileTimeUtc(ft64);

                info.Success = true;
                return info;
            }
            catch (Win32Exception ex)
            {
                info.Win32Error = ex.NativeErrorCode;
                info.ErrorMessage = ex.Message;
                return info;
            }
            finally
            {
                if (tokenHandle != IntPtr.Zero)
                {
                    CloseHandle(tokenHandle);
                }
            }
        }

        private static IntPtr QueryTokenInfoBuffer(IntPtr tokenHandle, int infoClass)
        {
            uint len = 0;
            GetTokenInformation(tokenHandle, infoClass, IntPtr.Zero, 0, out len);
            if (len == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            IntPtr ptr = Marshal.AllocHGlobal((int)len);
            if (!GetTokenInformation(tokenHandle, infoClass, ptr, len, out len))
            {
                int err = Marshal.GetLastWin32Error();
                Marshal.FreeHGlobal(ptr);
                throw new Win32Exception(err);
            }
            return ptr;
        }
    }

    public sealed class RectSnapshot
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
    }

    public sealed class WindowGeometrySnapshot
    {
        public IntPtr Hwnd { get; set; }
        public bool IsValidWindow { get; set; }
        public bool IsVisible { get; set; }
        public bool IsEnabled { get; set; }
        public bool IsIconic { get; set; }
        public bool IsZoomed { get; set; }
        public string WindowState { get; set; }
        public uint ProcessId { get; set; }
        public IntPtr OwnerHwnd { get; set; }
        public string ClassName { get; set; }
        public string WindowText { get; set; }
        public RectSnapshot WindowRect { get; set; }
        public bool HasDwmRect { get; set; }
        public RectSnapshot DwmExtendedFrameRect { get; set; }
        public RectSnapshot ClientRectScreen { get; set; }
        public uint WindowDpi { get; set; }
        public string TargetWindowAwareness { get; set; }
        public string AcquisitionThreadAwareness { get; set; }
    }

    public static class NativeWindow
    {
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const uint GW_OWNER = 4;
        private const int SW_RESTORE = 9;
        private const int SW_MAXIMIZE = 3;
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, [MarshalAs(UnmanagedType.Bool)] bool bRepaint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDpiAwarenessContext();

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private static string AwarenessCodeToString(int code)
        {
            if (code == 0) return "Unaware";
            if (code == 1) return "SystemAware";
            if (code == 2) return "PerMonitorAware";
            return "Unknown";
        }

        private static RectSnapshot ToSnapshot(RECT r)
        {
            RectSnapshot s = new RectSnapshot();
            s.Left = r.Left;
            s.Top = r.Top;
            s.Right = r.Right;
            s.Bottom = r.Bottom;
            return s;
        }

        public static string GetClassNameSafe(IntPtr hWnd)
        {
            StringBuilder sb = new StringBuilder(256);
            int len = GetClassNameW(hWnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : string.Empty;
        }

        public static string GetWindowTextSafe(IntPtr hWnd)
        {
            int len = GetWindowTextLengthW(hWnd);
            if (len <= 0)
            {
                return string.Empty;
            }
            StringBuilder sb = new StringBuilder(len + 2);
            int copied = GetWindowTextW(hWnd, sb, sb.Capacity);
            return copied > 0 ? sb.ToString() : string.Empty;
        }

        public static WindowGeometrySnapshot GetWindowSnapshot(IntPtr hWnd)
        {
            WindowGeometrySnapshot snap = new WindowGeometrySnapshot();
            snap.Hwnd = hWnd;
            snap.TargetWindowAwareness = "Unknown";
            snap.AcquisitionThreadAwareness = "Unknown";
            snap.WindowState = "Unknown";

            if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            {
                snap.IsValidWindow = false;
                return snap;
            }

            IntPtr prevContext = IntPtr.Zero;
            bool switchedContext = false;
            try
            {
                prevContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                switchedContext = prevContext != IntPtr.Zero;

                IntPtr curCtx = GetThreadDpiAwarenessContext();
                snap.AcquisitionThreadAwareness = AwarenessCodeToString(GetAwarenessFromDpiAwarenessContext(curCtx));

                IntPtr winCtx = GetWindowDpiAwarenessContext(hWnd);
                snap.TargetWindowAwareness = AwarenessCodeToString(GetAwarenessFromDpiAwarenessContext(winCtx));

                snap.IsValidWindow = true;
                snap.IsVisible = IsWindowVisible(hWnd);
                snap.IsEnabled = IsWindowEnabled(hWnd);
                snap.IsIconic = IsIconic(hWnd);
                snap.IsZoomed = IsZoomed(hWnd);
                snap.WindowState = snap.IsIconic ? "Minimized" : (snap.IsZoomed ? "Maximized" : "Normal");

                uint pid = 0;
                GetWindowThreadProcessId(hWnd, out pid);
                snap.ProcessId = pid;
                snap.OwnerHwnd = GetWindow(hWnd, GW_OWNER);
                snap.ClassName = GetClassNameSafe(hWnd);
                snap.WindowText = GetWindowTextSafe(hWnd);
                snap.WindowDpi = GetDpiForWindow(hWnd);

                RECT winRect;
                if (GetWindowRect(hWnd, out winRect))
                {
                    snap.WindowRect = ToSnapshot(winRect);
                }

                RECT dwmRect;
                int hr = DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out dwmRect, Marshal.SizeOf(typeof(RECT)));
                if (hr == 0)
                {
                    snap.HasDwmRect = true;
                    snap.DwmExtendedFrameRect = ToSnapshot(dwmRect);
                }

                RECT clientRect;
                if (GetClientRect(hWnd, out clientRect))
                {
                    POINT topLeft = new POINT { X = clientRect.Left, Y = clientRect.Top };
                    POINT bottomRight = new POINT { X = clientRect.Right, Y = clientRect.Bottom };
                    if (ClientToScreen(hWnd, ref topLeft) && ClientToScreen(hWnd, ref bottomRight))
                    {
                        RectSnapshot cs = new RectSnapshot();
                        cs.Left = topLeft.X;
                        cs.Top = topLeft.Y;
                        cs.Right = bottomRight.X;
                        cs.Bottom = bottomRight.Y;
                        snap.ClientRectScreen = cs;
                    }
                }
            }
            finally
            {
                if (switchedContext)
                {
                    SetThreadDpiAwarenessContext(prevContext);
                }
            }

            return snap;
        }

        public static bool SetWindowBoundsPmV2(IntPtr hWnd, int x, int y, int width, int height, bool maximize)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            {
                return false;
            }

            IntPtr prevContext = IntPtr.Zero;
            bool switchedContext = false;
            try
            {
                prevContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                switchedContext = prevContext != IntPtr.Zero;

                if (maximize)
                {
                    return ShowWindow(hWnd, SW_MAXIMIZE);
                }

                if (IsZoomed(hWnd) || IsIconic(hWnd))
                {
                    ShowWindow(hWnd, SW_RESTORE);
                }

                return MoveWindow(hWnd, x, y, width, height, true);
            }
            finally
            {
                if (switchedContext)
                {
                    SetThreadDpiAwarenessContext(prevContext);
                }
            }
        }

        public static WindowGeometrySnapshot[] EnumerateOwnedOrProcessWindows(uint targetPid, IntPtr ownerHwnd)
        {
            List<WindowGeometrySnapshot> results = new List<WindowGeometrySnapshot>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid = 0;
                GetWindowThreadProcessId(hWnd, out pid);
                IntPtr owner = GetWindow(hWnd, GW_OWNER);
                if (pid == targetPid || (ownerHwnd != IntPtr.Zero && owner == ownerHwnd))
                {
                    if (IsWindowVisible(hWnd) || GetClassNameSafe(hWnd) == "#32770")
                    {
                        results.Add(GetWindowSnapshot(hWnd));
                    }
                }
                return true;
            }, IntPtr.Zero);
            return results.ToArray();
        }

        public static IntPtr WaitForMainWindow(Process proc, string expectedTitle, int timeoutMs)
        {
            if (proc == null)
            {
                return IntPtr.Zero;
            }
            uint targetPid = (uint)proc.Id;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (proc.HasExited)
                {
                    return IntPtr.Zero;
                }
                IntPtr found = IntPtr.Zero;
                EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (!IsWindowVisible(hWnd))
                    {
                        return true;
                    }
                    if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero)
                    {
                        return true;
                    }
                    uint pid = 0;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid != targetPid)
                    {
                        return true;
                    }
                    string title = GetWindowTextSafe(hWnd);
                    if (string.Equals(title, expectedTitle, StringComparison.Ordinal))
                    {
                        found = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                if (found != IntPtr.Zero)
                {
                    return found;
                }
                if (proc.WaitForExit(50))
                {
                    return IntPtr.Zero;
                }
            }
            return IntPtr.Zero;
        }

        public static void WaitPollIntervalMs(int milliseconds)
        {
            if (milliseconds <= 0) return;
            using (ManualResetEventSlim ev = new ManualResetEventSlim(false))
            {
                ev.Wait(milliseconds);
            }
        }
    }

    public sealed class BoundedProcessResult
    {
        public byte[] StdoutBytes { get; set; }
        public byte[] StderrBytes { get; set; }
        public string StdoutText { get; set; }
        public string StderrText { get; set; }
        public long TotalStdoutBytes { get; set; }
        public long TotalStderrBytes { get; set; }
        public long TotalAggregateBytes { get; set; }
        public bool StdoutExceeded { get; set; }
        public bool StderrExceeded { get; set; }
        public bool AggregateExceeded { get; set; }
        public bool TimedOut { get; set; }
        public bool DrainCompleted { get; set; }
        public int ExitCode { get; set; }
        public long DurationMs { get; set; }
        public string FailureReason { get; set; }
    }

    public static class BoundedProcessRunner
    {
        public const int DefaultMaxStdoutBytes = 512 * 1024;
        public const int DefaultMaxStderrBytes = 512 * 1024;
        public const int DefaultMaxAggregateBytes = 768 * 1024;
        private const int ChunkSize = 8192;
        private const int PostExitDrainGraceMs = 3000;

        private sealed class DrainState : IDisposable
        {
            public readonly object SyncRoot = new object();
            public readonly MemoryStream StdoutBuffer = new MemoryStream();
            public readonly MemoryStream StderrBuffer = new MemoryStream();
            public long TotalStdoutBytes;
            public long TotalStderrBytes;
            public bool StdoutExceeded;
            public bool StderrExceeded;
            public bool AggregateExceeded;

            public void Dispose()
            {
                try { StdoutBuffer.Dispose(); } catch { }
                try { StderrBuffer.Dispose(); } catch { }
            }
        }

        private static async Task DrainSingleStreamAsync(
            Stream stream,
            bool isStdout,
            int maxStreamBytes,
            int maxAggregateBytes,
            DrainState state,
            CancellationToken token)
        {
            if (stream == null)
            {
                return;
            }

            byte[] chunk = new byte[ChunkSize];
            while (true)
            {
                int bytesRead = 0;
                try
                {
                    bytesRead = await stream.ReadAsync(chunk, 0, chunk.Length, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }

                if (bytesRead <= 0)
                {
                    break;
                }

                lock (state.SyncRoot)
                {
                    if (isStdout)
                    {
                        state.TotalStdoutBytes += bytesRead;
                        if (state.TotalStdoutBytes > maxStreamBytes)
                        {
                            state.StdoutExceeded = true;
                        }
                    }
                    else
                    {
                        state.TotalStderrBytes += bytesRead;
                        if (state.TotalStderrBytes > maxStreamBytes)
                        {
                            state.StderrExceeded = true;
                        }
                    }

                    long agg = state.TotalStdoutBytes + state.TotalStderrBytes;
                    if (agg > maxAggregateBytes)
                    {
                        state.AggregateExceeded = true;
                    }

                    if (!state.AggregateExceeded)
                    {
                        if (isStdout && !state.StdoutExceeded)
                        {
                            state.StdoutBuffer.Write(chunk, 0, bytesRead);
                        }
                        else if (!isStdout && !state.StderrExceeded)
                        {
                            state.StderrBuffer.Write(chunk, 0, bytesRead);
                        }
                    }
                }
            }
        }

        public static BoundedProcessResult DrainStreamsBounded(
            Stream stdoutStream,
            Stream stderrStream,
            int maxStdoutBytes,
            int maxStderrBytes,
            int maxAggregateBytes,
            int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            BoundedProcessResult result = new BoundedProcessResult();
            result.ExitCode = 0;

            DrainState state = new DrainState();
            bool drainDone = false;
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Task stdoutTask = Task.Run(delegate
                    {
                        return DrainSingleStreamAsync(stdoutStream, true, maxStdoutBytes, maxAggregateBytes, state, cts.Token);
                    });
                    Task stderrTask = Task.Run(delegate
                    {
                        return DrainSingleStreamAsync(stderrStream, false, maxStderrBytes, maxAggregateBytes, state, cts.Token);
                    });

                    Task allDrain = Task.WhenAll(stdoutTask, stderrTask);
                    bool finished = false;
                    try
                    {
                        finished = allDrain.Wait(timeoutMs > 0 ? timeoutMs : Timeout.Infinite);
                    }
                    catch (AggregateException)
                    {
                        finished = false;
                    }

                    if (!finished)
                    {
                        result.TimedOut = true;
                        cts.Cancel();
                        try
                        {
                            allDrain.Wait(Math.Min(500, PostExitDrainGraceMs));
                        }
                        catch (AggregateException)
                        {
                        }
                    }

                    drainDone = allDrain.IsCompleted;
                    result.DrainCompleted = finished;
                }

                sw.Stop();
                PopulateResultFromState(result, state, sw.ElapsedMilliseconds);
            }
            finally
            {
                if (drainDone)
                {
                    state.Dispose();
                }
            }

            return result;
        }

        public static BoundedProcessResult RunProcessBounded(
            string fileName,
            string[] arguments,
            string workingDirectory,
            IDictionary<string, string> envOverrides,
            int timeoutMs,
            int maxStdoutBytes,
            int maxStderrBytes,
            int maxAggregateBytes)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                throw new ArgumentException("Executable path must not be empty.", "fileName");
            }

            PropertyInfo argListProp = typeof(ProcessStartInfo).GetProperty("ArgumentList");
            if (argListProp == null)
            {
                throw new PlatformNotSupportedException("ProcessStartInfo.ArgumentList is unconditionally required and is unavailable on this .NET runtime.");
            }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (!string.IsNullOrEmpty(workingDirectory))
            {
                psi.WorkingDirectory = workingDirectory;
            }

            IList<string> argList = (IList<string>)argListProp.GetValue(psi, null);
            if (arguments != null)
            {
                for (int i = 0; i < arguments.Length; i++)
                {
                    argList.Add(arguments[i] ?? string.Empty);
                }
            }

            if (envOverrides != null)
            {
                foreach (KeyValuePair<string, string> kv in envOverrides)
                {
                    if (kv.Value == null)
                    {
                        psi.EnvironmentVariables.Remove(kv.Key);
                    }
                    else
                    {
                        psi.EnvironmentVariables[kv.Key] = kv.Value;
                    }
                }
            }

            Stopwatch sw = Stopwatch.StartNew();
            BoundedProcessResult result = new BoundedProcessResult();
            result.ExitCode = -1;

            DrainState state = new DrainState();
            bool drainDone = false;
            try
            {
                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    proc.Start();
                    try
                    {
                        proc.StandardInput.Close();
                    }
                    catch
                    {
                    }

                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        Task stdoutTask = Task.Run(delegate
                        {
                            return DrainSingleStreamAsync(proc.StandardOutput.BaseStream, true, maxStdoutBytes, maxAggregateBytes, state, cts.Token);
                        });
                        Task stderrTask = Task.Run(delegate
                        {
                            return DrainSingleStreamAsync(proc.StandardError.BaseStream, false, maxStderrBytes, maxAggregateBytes, state, cts.Token);
                        });

                        int effectiveTimeout = timeoutMs > 0 ? timeoutMs : 30000;
                        bool exited = proc.WaitForExit(effectiveTimeout);
                        if (!exited)
                        {
                            result.TimedOut = true;
                            result.FailureReason = "PROCESS_TIMEOUT";
                            try { proc.Kill(); } catch { }
                            proc.WaitForExit(PostExitDrainGraceMs);
                        }
                        else
                        {
                            result.ExitCode = proc.ExitCode;
                        }

                        Task allDrain = Task.WhenAll(stdoutTask, stderrTask);
                        bool drained = false;
                        try
                        {
                            drained = allDrain.Wait(PostExitDrainGraceMs);
                        }
                        catch (AggregateException)
                        {
                            drained = false;
                        }

                        if (!drained)
                        {
                            cts.Cancel();
                            try
                            {
                                allDrain.Wait(500);
                            }
                            catch (AggregateException)
                            {
                            }
                        }
                        drainDone = allDrain.IsCompleted;
                        result.DrainCompleted = drained;
                    }
                }

                sw.Stop();
                PopulateResultFromState(result, state, sw.ElapsedMilliseconds);
            }
            finally
            {
                if (drainDone)
                {
                    state.Dispose();
                }
            }

            return result;
        }

        private static void PopulateResultFromState(BoundedProcessResult result, DrainState state, long elapsedMs)
        {
            lock (state.SyncRoot)
            {
                result.StdoutBytes = state.StdoutBuffer.ToArray();
                result.StderrBytes = state.StderrBuffer.ToArray();
                result.StdoutText = Encoding.UTF8.GetString(result.StdoutBytes);
                result.StderrText = Encoding.UTF8.GetString(result.StderrBytes);
                result.TotalStdoutBytes = state.TotalStdoutBytes;
                result.TotalStderrBytes = state.TotalStderrBytes;
                result.TotalAggregateBytes = state.TotalStdoutBytes + state.TotalStderrBytes;
                result.StdoutExceeded = state.StdoutExceeded;
                result.StderrExceeded = state.StderrExceeded;
                result.AggregateExceeded = state.AggregateExceeded;
            }

            result.DurationMs = elapsedMs;
            if (string.IsNullOrEmpty(result.FailureReason))
            {
                if (result.StdoutExceeded) result.FailureReason = "STDOUT_CAP_EXCEEDED";
                else if (result.StderrExceeded) result.FailureReason = "STDERR_CAP_EXCEEDED";
                else if (result.AggregateExceeded) result.FailureReason = "AGGREGATE_CAP_EXCEEDED";
                else if (result.TimedOut) result.FailureReason = "PROCESS_TIMEOUT";
            }
        }
    }
}
'@

    Add-Type -TypeDefinition $nativeCSharpSource -ErrorAction Stop
}

# ============================================================================
# StrictMode-Safe Object & Crypto Helpers (Unexported)
# ============================================================================
function Get-SafeProp {
    param(
        [object]$Object,
        [string]$Name,
        [object]$Default = $null
    )
    if ($null -eq $Object) { return $Default }
    if ($Object -is [System.Collections.IDictionary]) {
        if ($Object.Contains($Name)) { return $Object[$Name] }
        return $Default
    }
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -ne $prop) { return $prop.Value }
    return $Default
}

function Test-HasProp {
    param(
        [object]$Object,
        [string]$Name
    )
    if ($null -eq $Object) { return $false }
    if ($Object -is [System.Collections.IDictionary]) {
        return $Object.Contains($Name)
    }
    return ($null -ne $Object.PSObject.Properties[$Name])
}

function Get-FileSha256Hex {
    param([Parameter(Mandatory)][string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = $null
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
        $hashBytes = $sha.ComputeHash($stream)
        return ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToUpperInvariant()
    }
    finally {
        if ($null -ne $stream) { $stream.Dispose() }
        $sha.Dispose()
    }
}

function Get-StreamSha256Hex {
    param([Parameter(Mandatory)][System.IO.Stream]$Stream)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($Stream)
        return ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToUpperInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Get-BytesSha256Hex {
    param([Parameter(Mandatory)][byte[]]$Bytes)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($Bytes)
        return ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToUpperInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Get-RepoRootPath {
    return [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
}

function Write-Utf8NoBomAtomic {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content,
        [scriptblock]$WriteBytesHook = $null
    )
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $bytes = $utf8.GetBytes($Content)
    Write-BytesAtomic -Path $Path -Bytes $bytes -WriteBytesHook $WriteBytesHook
}

function Write-BytesAtomic {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][byte[]]$Bytes,
        [scriptblock]$WriteBytesHook = $null
    )
    $dir = [System.IO.Path]::GetDirectoryName($Path)
    if (-not [string]::IsNullOrEmpty($dir) -and -not [System.IO.Directory]::Exists($dir)) {
        [void][System.IO.Directory]::CreateDirectory($dir)
    }
    $tmpPath = "$Path.tmp"
    try {
        if ($null -ne $WriteBytesHook) {
            & $WriteBytesHook $tmpPath $Bytes
        }
        else {
            [System.IO.File]::WriteAllBytes($tmpPath, $Bytes)
        }
        if ([System.IO.File]::Exists($Path)) {
            [System.IO.File]::Delete($Path)
        }
        [System.IO.File]::Move($tmpPath, $Path)
    }
    catch {
        if ([System.IO.File]::Exists($tmpPath)) {
            try { [System.IO.File]::Delete($tmpPath) } catch { }
        }
        throw
    }
}

# ============================================================================
# Path Safety, Reparse Rejection & Directory Closure (H01 / SA01 / SA06)
# ============================================================================
function Test-SafeCanonicalPath {
    param(
        [AllowEmptyString()][string]$Path,
        [switch]$RequireExisting,
        [switch]$AllowLeafReparsePoint,
        [switch]$ExpectDirectory,
        [switch]$ExpectFile,
        [switch]$AllowProtectedWindowsAppsRoot
    )

    $result = [ordered]@{
        IsSafe        = $false
        CanonicalPath = $null
        ReasonCode    = $null
        Message       = $null
    }

    if ([string]::IsNullOrWhiteSpace($Path)) {
        $result.ReasonCode = 'PATH_EMPTY'
        $result.Message = 'Path must not be empty or whitespace.'
        return [PSCustomObject]$result
    }

    # Reject control characters
    for ($i = 0; $i -lt $Path.Length; $i++) {
        if ([int]$Path[$i] -lt 32) {
            $result.ReasonCode = 'PATH_CONTROL_CHAR'
            $result.Message = 'Path contains control characters.'
            return [PSCustomObject]$result
        }
    }

    # Reject UNC and Win32 device namespaces
    if ($Path.StartsWith('\\') -or $Path.StartsWith('//')) {
        $result.ReasonCode = 'PATH_UNC_OR_DEVICE_PROHIBITED'
        $result.Message = 'UNC and Win32 device paths are prohibited.'
        return [PSCustomObject]$result
    }

    # Reject Alternate Data Streams (colon anywhere after drive letter index 1)
    $firstColon = $Path.IndexOf(':')
    if ($firstColon -ge 0) {
        if ($firstColon -ne 1 -or ($Path.Length -gt 2 -and $Path.IndexOf(':', 2) -ge 0)) {
            $result.ReasonCode = 'PATH_ADS_PROHIBITED'
            $result.Message = 'Alternate Data Streams or invalid drive syntax are prohibited.'
            return [PSCustomObject]$result
        }
    }

    # Check raw segments for '..' and trailing dots/spaces
    $rawSegments = $Path -split '[\\/]'
    for ($i = 0; $i -lt $rawSegments.Length; $i++) {
        $seg = $rawSegments[$i]
        if ([string]::IsNullOrEmpty($seg)) { continue }
        if ($seg -eq '..' -or $seg -eq '.') {
            $result.ReasonCode = 'PATH_TRAVERSAL_PROHIBITED'
            $result.Message = 'Relative traversal segments are prohibited.'
            return [PSCustomObject]$result
        }
        if ($i -gt 0 -and ($seg.EndsWith('.') -or $seg.EndsWith(' '))) {
            $result.ReasonCode = 'PATH_TRAILING_DOT_OR_SPACE'
            $result.Message = 'Path segment ends with trailing dot or space.'
            return [PSCustomObject]$result
        }
    }

    $fullPath = $null
    try {
        $fullPath = [System.IO.Path]::GetFullPath($Path)
    }
    catch {
        $result.ReasonCode = 'PATH_INVALID'
        $result.Message = 'Path cannot be canonicalized.'
        return [PSCustomObject]$result
    }

    if ($fullPath.StartsWith('\\')) {
        $result.ReasonCode = 'PATH_UNC_OR_DEVICE_PROHIBITED'
        $result.Message = 'Canonicalized UNC/device path prohibited.'
        return [PSCustomObject]$result
    }

    $root = [System.IO.Path]::GetPathRoot($fullPath)
    if ([string]::IsNullOrEmpty($root) -or $root.Length -lt 3 -or $root[1] -ne ':') {
        $result.ReasonCode = 'PATH_NO_DRIVE_ROOT'
        $result.Message = 'Path must resolve to a local drive root.'
        return [PSCustomObject]$result
    }

    # Walk every ancestor from drive root down to leaf checking reparse points
    $trimmed = $fullPath.TrimEnd('\', '/')
    $parts = New-Object 'System.Collections.Generic.List[string]'
    $cursor = $trimmed
    while (-not [string]::IsNullOrEmpty($cursor) -and -not [string]::Equals($cursor, $root.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
        $parts.Add($cursor)
        $parent = [System.IO.Path]::GetDirectoryName($cursor)
        if ([string]::IsNullOrEmpty($parent) -or [string]::Equals($parent, $cursor, [System.StringComparison]::OrdinalIgnoreCase)) {
            break
        }
        $cursor = $parent
    }
    $parts.Reverse()

    if ($parts.Count -eq 0 -and $ExpectFile) {
        $result.ReasonCode = 'PATH_DRIVE_ROOT_NOT_FILE'
        $result.Message = 'Drive root cannot satisfy ExpectFile.'
        return [PSCustomObject]$result
    }

    $protectedWinAppsDir = $null
    if ($AllowProtectedWindowsAppsRoot) {
        $progFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
        if (-not [string]::IsNullOrWhiteSpace($progFiles)) {
            $protectedWinAppsDir = [System.IO.Path]::GetFullPath((Join-Path $progFiles 'WindowsApps')).TrimEnd('\', '/')
        }
    }

    for ($idx = 0; $idx -lt $parts.Count; $idx++) {
        $candidate = $parts[$idx]
        $isLeaf = ($idx -eq ($parts.Count - 1))
        $meta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($candidate)
        if ($meta.Exists) {
            if ($meta.DeletePending) {
                $result.ReasonCode = 'PATH_DELETE_PENDING'
                $result.Message = 'Path or ancestor has DeletePending set.'
                return [PSCustomObject]$result
            }
            if ($meta.IsReparsePoint) {
                if (-not ($isLeaf -and $AllowLeafReparsePoint)) {
                    $result.ReasonCode = 'PATH_REPARSE_POINT_PROHIBITED'
                    $result.Message = 'Reparse point detected on path or ancestor.'
                    return [PSCustomObject]$result
                }
            }
            if (-not ($isLeaf -and $AllowLeafReparsePoint) -and -not [string]::IsNullOrEmpty($meta.FinalPath)) {
                $normFinal = $meta.FinalPath
                if ($normFinal.StartsWith('\\?\', [System.StringComparison]::Ordinal)) {
                    $normFinal = $normFinal.Substring(4)
                }
                $normFinal = $normFinal.TrimEnd('\', '/')
                $normCand = $candidate.TrimEnd('\', '/')
                if (-not [string]::Equals($normFinal, $normCand, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $result.ReasonCode = 'PATH_FINAL_TARGET_MISMATCH'
                    $result.Message = 'Resolved final path does not match canonical path (possible subst/mount redirect).'
                    return [PSCustomObject]$result
                }
            }
            if ($isLeaf) {
                if ($ExpectDirectory -and -not $meta.IsDirectory) {
                    $result.ReasonCode = 'PATH_NOT_DIRECTORY'
                    $result.Message = 'Expected directory but found file.'
                    return [PSCustomObject]$result
                }
                if ($ExpectFile -and $meta.IsDirectory) {
                    $result.ReasonCode = 'PATH_NOT_FILE'
                    $result.Message = 'Expected file but found directory.'
                    return [PSCustomObject]$result
                }
            }
        }
        else {
            # Narrow exception ONLY for exact %ProgramFiles%\WindowsApps directory when CreateFileW returns ERROR_ACCESS_DENIED (5)
            # while GetFileAttributesW succeeded showing a non-reparse directory
            $isAllowedProtectedRoot = $AllowProtectedWindowsAppsRoot -and
                (-not $isLeaf) -and
                (-not [string]::IsNullOrEmpty($protectedWinAppsDir)) -and
                [string]::Equals($candidate.TrimEnd('\', '/'), $protectedWinAppsDir, [System.StringComparison]::OrdinalIgnoreCase) -and
                ($meta.Win32Error -eq 5) -and
                ($meta.FileAttributes -ne 0) -and
                $meta.IsDirectory -and
                (-not $meta.IsReparsePoint)

            if ($isAllowedProtectedRoot) {
                continue
            }

            if ($meta.Win32Error -notin @(0, 2, 3, 123)) {
                $result.ReasonCode = 'PATH_METADATA_UNREADABLE'
                $result.Message = "Path or ancestor metadata unreadable (Win32 error $($meta.Win32Error))."
                return [PSCustomObject]$result
            }
            if ($RequireExisting) {
                $result.ReasonCode = 'PATH_NOT_FOUND'
                $result.Message = 'Required path or ancestor does not exist.'
                return [PSCustomObject]$result
            }
        }
    }

    $result.IsSafe = $true
    $result.CanonicalPath = $fullPath
    $result.ReasonCode = 'OK'
    return [PSCustomObject]$result
}

function Test-PathIsUnderRoot {
    param(
        [Parameter(Mandatory)][string]$CandidatePath,
        [Parameter(Mandatory)][string]$RootPath
    )
    $normCandidate = [System.IO.Path]::GetFullPath($CandidatePath).TrimEnd('\', '/')
    $normRoot = [System.IO.Path]::GetFullPath($RootPath).TrimEnd('\', '/')
    if ([string]::Equals($normCandidate, $normRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    $prefix = $normRoot + '\'
    return $normCandidate.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-SafeDirectoryClosure {
    param(
        [Parameter(Mandatory)][string]$RootPath,
        [int]$MaxEntries = 4096,
        [switch]$IncludeHashes
    )

    $rootCheck = Test-SafeCanonicalPath -Path $RootPath -RequireExisting -ExpectDirectory
    if (-not $rootCheck.IsSafe) {
        return [PSCustomObject]@{
            Success    = $false
            ReasonCode = $rootCheck.ReasonCode
            Message    = $rootCheck.Message
            Files      = @()
        }
    }

    $canonicalRoot = $rootCheck.CanonicalPath.TrimEnd('\', '/')
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $queue.Enqueue($canonicalRoot)
    $entries = New-Object 'System.Collections.Generic.List[object]'
    $visitedCount = 0

    while ($queue.Count -gt 0) {
        $currentDir = $queue.Dequeue()
        $dirMeta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($currentDir)
        if (-not $dirMeta.Exists -or $dirMeta.IsReparsePoint -or $dirMeta.DeletePending -or -not $dirMeta.IsDirectory) {
            return [PSCustomObject]@{
                Success    = $false
                ReasonCode = 'CLOSURE_UNSAFE_DIRECTORY'
                Message    = 'Unsafe, missing, or reparse directory encountered during closure walk.'
                Files      = @()
            }
        }

        $subDirs = [System.IO.Directory]::GetDirectories($currentDir, '*', [System.IO.SearchOption]::TopDirectoryOnly)
        foreach ($sd in $subDirs) {
            $visitedCount++
            if ($visitedCount -gt $MaxEntries) {
                return [PSCustomObject]@{
                    Success    = $false
                    ReasonCode = 'CLOSURE_ENTRY_LIMIT_EXCEEDED'
                    Message    = "Directory closure exceeded $MaxEntries entries."
                    Files      = @()
                }
            }
            $sdMeta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($sd)
            if (-not $sdMeta.Exists -or $sdMeta.IsReparsePoint -or $sdMeta.DeletePending) {
                return [PSCustomObject]@{
                    Success    = $false
                    ReasonCode = 'CLOSURE_REPARSE_OR_DELETE_PENDING'
                    Message    = 'Reparse point or DeletePending subdirectory rejected in closure.'
                    Files      = @()
                }
            }
            $queue.Enqueue($sd)
        }

        $files = [System.IO.Directory]::GetFiles($currentDir, '*', [System.IO.SearchOption]::TopDirectoryOnly)
        foreach ($f in $files) {
            $visitedCount++
            if ($visitedCount -gt $MaxEntries) {
                return [PSCustomObject]@{
                    Success    = $false
                    ReasonCode = 'CLOSURE_ENTRY_LIMIT_EXCEEDED'
                    Message    = "Directory closure exceeded $MaxEntries entries."
                    Files      = @()
                }
            }
            $fMeta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($f)
            if (-not $fMeta.Exists -or $fMeta.IsReparsePoint -or $fMeta.DeletePending) {
                return [PSCustomObject]@{
                    Success    = $false
                    ReasonCode = 'CLOSURE_REPARSE_OR_DELETE_PENDING'
                    Message    = 'Reparse point or DeletePending file rejected in closure.'
                    Files      = @()
                }
            }
            if ($fMeta.NumberOfLinks -ne 1) {
                return [PSCustomObject]@{
                    Success    = $false
                    ReasonCode = 'CLOSURE_HARDLINK_PROHIBITED'
                    Message    = "File with NumberOfLinks=$($fMeta.NumberOfLinks) rejected in closure."
                    Files      = @()
                }
            }

            $rel = $f.Substring($canonicalRoot.Length).TrimStart('\', '/').Replace('\', '/')
            $hashVal = $null
            if ($IncludeHashes) {
                $hashVal = Get-FileSha256Hex -Path $f
            }
            $entries.Add([ordered]@{
                relativePath = $rel
                byteLength   = [long]$fMeta.EndOfFile
                sha256       = $hashVal
            })
        }
    }

    $sorted = @($entries.ToArray() | Sort-Object { $_.relativePath })
    return [PSCustomObject]@{
        Success    = $true
        ReasonCode = 'OK'
        Message    = 'OK'
        Files      = $sorted
    }
}

# ============================================================================
# Privacy Sanitization & CSV Formula Neutralization (H02 / SA05)
# Exact parity with src/WinForge.Core/Logs/LogSensitiveDataRedactor.cs
# ============================================================================
$script:RedactorTimeout = [TimeSpan]::FromMilliseconds(250)
$script:RedactorOptions = [System.Text.RegularExpressions.RegexOptions]::Compiled -bor [System.Text.RegularExpressions.RegexOptions]::IgnoreCase -bor [System.Text.RegularExpressions.RegexOptions]::CultureInvariant
$script:RedactorCaseSensitiveOptions = [System.Text.RegularExpressions.RegexOptions]::Compiled -bor [System.Text.RegularExpressions.RegexOptions]::CultureInvariant

$script:SecretRegexes = @(
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_PRIVATE_KEY]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('"(password|passwd|pwd|secret|(?:access|refresh|id|auth|bearer)[_-]?token|token|api[_-]?key|access[_-]?key|client[_-]?secret|private[_-]?key|authorization|cookie)"\s*:\s*"(?:\\.|[^"\\\r\n])*"', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '"$1": "[REDACTED]"' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('(?<!")\b(authorization|cookie)\s*:\s*[^\r\n]+', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '$1=[REDACTED]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\bBearer\s+[A-Za-z0-9\-._~+/]+=*', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = 'Bearer [REDACTED]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]+\b', $script:RedactorCaseSensitiveOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_JWT]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\b(Password|Pwd|AccountKey|SharedAccessKey|SasToken|SecretKey)\s*=\s*[^;\r\n]+', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '$1=[REDACTED]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('(?:"|''|\b)(password|passwd|pwd|secret|(?:access|refresh|id|auth|bearer)[_-]?token|token|api[_-]?key|access[_-]?key|client[_-]?secret|private[_-]?key|authorization|cookie)(?:"|''|\b)\s*[:=]\s*("(?:\\.|[^"\\\r\n])*"|''[^''\r\n]*''|[^\s;,\r\n]+)', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '$1=[REDACTED]' }
)

$script:UserAndExtendedPiiRegexes = @(
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\bS-1-(?:5-21|12-1)-[0-9]+(?:-[0-9]+)+\b', $script:RedactorCaseSensitiveOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_SID]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('([A-Za-z]):(\\\\|[\\/])Users\2(?:[^\\/\"''\r\n<>|?*]+(?=[\\/])|[^\s\\/\"''\r\n<>|?*]+)', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '$1:$2Users$2[REDACTED]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b', $script:RedactorCaseSensitiveOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_EMAIL]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('"(username|user)"\s*:\s*"(?:\\.|[^"\\\r\n])*"', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '"$1": "[REDACTED_USER]"' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('(?:"|''|\b)(username|user)(?:"|''|\b)\s*[:=]\s*("(?:\\.|[^"\\\r\n])*"|''[^''\r\n]*''|[^\s;,\r\n]+)', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '$1=[REDACTED_USER]' },
    # Extended H02 harness patterns: UNC (excluding JSON-escaped drive prefixes like C:\\), MAC, IPv6 (full, compressed, link-local, loopback), IPv4
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('(?<![A-Za-z]:)\\\\[A-Za-z0-9._-]+\\[^\s"''<>|]+', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_UNC]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b', $script:RedactorCaseSensitiveOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_MAC]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('(?<![0-9A-Fa-f:])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,7}:|(?:[0-9A-Fa-f]{1,4}:){1,6}:[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,5}(?::[0-9A-Fa-f]{1,4}){1,2}|(?:[0-9A-Fa-f]{1,4}:){1,4}(?::[0-9A-Fa-f]{1,4}){1,3}|(?:[0-9A-Fa-f]{1,4}:){1,3}(?::[0-9A-Fa-f]{1,4}){1,4}|(?:[0-9A-Fa-f]{1,4}:){1,2}(?::[0-9A-Fa-f]{1,4}){1,5}|[0-9A-Fa-f]{1,4}:(?::[0-9A-Fa-f]{1,4}){1,6}|fe80:(?::[0-9A-Fa-f]{0,4}){0,4}%?[0-9A-Za-z]{0,16}|::1)(?![0-9A-Fa-f:])', $script:RedactorOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_IPV6]' },
    @{ Regex = (New-Object System.Text.RegularExpressions.Regex('\b(?:(?:25[0-5]|2[0-4][0-9]|1?[0-9]{1,2})\.){3}(?:25[0-5]|2[0-4][0-9]|1?[0-9]{1,2})\b', $script:RedactorCaseSensitiveOptions, $script:RedactorTimeout)); Replacement = '[REDACTED_IPV4]' }
)

# Exact redaction placeholders accepted by Test-EvidenceTextForLeaks. Field names are matched case-insensitively and
# culture-invariantly (the redactor keeps the original field-name casing, e.g. "UserName"); the placeholder itself
# must match exactly (case-sensitive), so partial or re-cased masks are still reported as leaks.
$script:LeakPlaceholderOptions = [System.Text.RegularExpressions.RegexOptions]::CultureInvariant
$script:LeakSecretPlaceholderRegex = New-Object System.Text.RegularExpressions.Regex('^("[A-Za-z0-9_-]+"\s*:\s*"\[REDACTED\]"|[A-Za-z0-9_-]+\s*[:=]\s*\[REDACTED\]|Bearer\s+\[REDACTED\])$', $script:LeakPlaceholderOptions, $script:RedactorTimeout)
$script:LeakPiiPlaceholderRegex = New-Object System.Text.RegularExpressions.Regex('^([A-Za-z]:(\\\\|[\\/])Users(\\\\|[\\/])\[REDACTED\]|"(?i:username|user)"\s*:\s*"\[REDACTED_USER\]"|(?i:username|user)\s*[:=]\s*\[REDACTED_USER\])$', $script:LeakPlaceholderOptions, $script:RedactorTimeout)

function ConvertTo-SanitizedEvidenceText {
    param(
        [AllowEmptyString()][AllowNull()][string]$InputText,
        [string]$MachineNameOverride = $null,
        [string]$DnsHostNameOverride = $null
    )

    if ([string]::IsNullOrEmpty($InputText)) {
        return ''
    }

    $current = $InputText
    try {
        foreach ($entry in $script:SecretRegexes) {
            $current = $entry.Regex.Replace($current, $entry.Replacement)
        }
        foreach ($entry in $script:UserAndExtendedPiiRegexes) {
            $current = $entry.Regex.Replace($current, $entry.Replacement)
        }

        $machineName = if (-not [string]::IsNullOrWhiteSpace($MachineNameOverride)) { $MachineNameOverride } else { [Environment]::MachineName }
        if (-not [string]::IsNullOrWhiteSpace($machineName) -and $machineName.Length -ge 2) {
            $escapedMachine = [System.Text.RegularExpressions.Regex]::Escape($machineName)
            $mRegex = New-Object System.Text.RegularExpressions.Regex("(?<![A-Za-z0-9_-])$escapedMachine(?![A-Za-z0-9_-])", $script:RedactorOptions, $script:RedactorTimeout)
            $current = $mRegex.Replace($current, '[REDACTED_HOST]')
        }

        $dnsHost = if (-not [string]::IsNullOrWhiteSpace($DnsHostNameOverride)) { $DnsHostNameOverride } else {
            try { [System.Net.Dns]::GetHostName() } catch { $null }
        }
        if (-not [string]::IsNullOrWhiteSpace($dnsHost) -and -not [string]::Equals($dnsHost, $machineName, [System.StringComparison]::OrdinalIgnoreCase) -and $dnsHost.Length -ge 2) {
            $escapedDns = [System.Text.RegularExpressions.Regex]::Escape($dnsHost)
            $dRegex = New-Object System.Text.RegularExpressions.Regex("(?<![A-Za-z0-9_-])$escapedDns(?![A-Za-z0-9_-])", $script:RedactorOptions, $script:RedactorTimeout)
            $current = $dRegex.Replace($current, '[REDACTED_HOST]')
        }
    }
    catch [System.Text.RegularExpressions.RegexMatchTimeoutException] {
        return '[REDACTED_ON_TIMEOUT]'
    }

    return $current
}

function Format-BoundedSanitizedMessage {
    param(
        [AllowEmptyString()][AllowNull()][string]$Text,
        [int]$MaxLength = 256
    )
    $clean = ConvertTo-SanitizedEvidenceText -InputText $Text
    if ($clean.Length -le $MaxLength) {
        return $clean
    }

    $cut = [Math]::Max(0, $MaxLength - 3)
    if ($cut -gt 0) {
        $lastOpen = $clean.LastIndexOf('[', $cut - 1)
        $lastClose = $clean.LastIndexOf(']', $cut - 1)
        if ($lastOpen -gt $lastClose) {
            $cut = $lastOpen
        }
    }

    $prefix = $clean.Substring(0, $cut)
    $trailingTrigger = '(?:[A-Za-z]:(?:\\\\|[\\/])Users(?:\\\\|[\\/])|\b(?:Bearer\s+|(?:password|passwd|pwd|secret|(?:access|refresh|id|auth|bearer)[_-]?token|token|api[_-]?key|access[_-]?key|client[_-]?secret|private[_-]?key|authorization|cookie|username|user|accountkey|sharedaccesskey|sastoken|secretkey)\s*[:=]\s*["'']?))$'
    $mTrig = [System.Text.RegularExpressions.Regex]::Match($prefix, $trailingTrigger, $script:RedactorOptions, $script:RedactorTimeout)
    if ($mTrig.Success) {
        $prefix = $prefix.Substring(0, $mTrig.Index)
    }

    $bounded = $prefix.TrimEnd() + '...'
    $leakChk = Test-EvidenceTextForLeaks -Text $bounded
    if (-not $leakChk.IsClean) {
        $wsIdx = $prefix.LastIndexOf(' ')
        while ($wsIdx -gt 0) {
            $cand = $prefix.Substring(0, $wsIdx).TrimEnd() + '...'
            if ((Test-EvidenceTextForLeaks -Text $cand).IsClean) {
                return $cand
            }
            $wsIdx = $prefix.LastIndexOf(' ', $wsIdx - 1)
        }
        return '[REDACTED_TRUNCATED]'
    }

    return $bounded
}

function ConvertTo-NeutralizedCsvCell {
    param([AllowEmptyString()][AllowNull()][string]$Value)

    if ([string]::IsNullOrEmpty($Value)) {
        return ''
    }

    # Exact parity with LogSensitiveDataRedactor.NeutralizeCsvFormula
    $safe = $Value.Replace("`r`n", ' ').Replace("`r", ' ').Replace("`n", ' ')
    $trimmedStart = $safe.TrimStart()

    $firstChar = $safe[0]
    $startsWithFormula = ($firstChar -eq '=') -or ($firstChar -eq '+') -or ($firstChar -eq '-') -or ($firstChar -eq '@') -or ($firstChar -eq "`t")
    if (-not $startsWithFormula -and $trimmedStart.Length -gt 0) {
        $trimFirst = $trimmedStart[0]
        $startsWithFormula = ($trimFirst -eq '=') -or ($trimFirst -eq '+') -or ($trimFirst -eq '-') -or ($trimFirst -eq '@')
    }

    if ($startsWithFormula) {
        return "'" + $safe
    }
    return $safe
}

function Format-CsvField {
    param([AllowEmptyString()][AllowNull()][string]$Value)
    $neutral = ConvertTo-NeutralizedCsvCell -Value $Value
    if ($neutral.Contains(',') -or $neutral.Contains('"') -or $neutral.Contains("`r") -or $neutral.Contains("`n")) {
        return '"' + $neutral.Replace('"', '""') + '"'
    }
    return $neutral
}

function Test-EvidenceTextForLeaks {
    param(
        [AllowEmptyString()][string]$Text,
        [string[]]$ForbiddenLiterals = @()
    )
    $findings = New-Object 'System.Collections.Generic.List[string]'
    if ([string]::IsNullOrEmpty($Text)) {
        return [PSCustomObject]@{ IsClean = $true; Findings = @() }
    }

    try {
        foreach ($entry in $script:SecretRegexes) {
            foreach ($m in $entry.Regex.Matches($Text)) {
                $val = $m.Value
                # Skip only exact redaction placeholders; never skip attacker-crafted partial strings
                if ($script:LeakSecretPlaceholderRegex.IsMatch($val)) {
                    continue
                }
                $findings.Add("SECRET_PATTERN:$($entry.Replacement)")
                break
            }
        }
        foreach ($entry in $script:UserAndExtendedPiiRegexes) {
            foreach ($m in $entry.Regex.Matches($Text)) {
                $val = $m.Value
                if ($script:LeakPiiPlaceholderRegex.IsMatch($val)) {
                    continue
                }
                $findings.Add("PII_PATTERN:$($entry.Replacement)")
                break
            }
        }

        # Automatically scan for current machine name and DNS hostname (when length >= 3)
        $hostCandidates = New-Object 'System.Collections.Generic.List[string]'
        $mName = [Environment]::MachineName
        if (-not [string]::IsNullOrWhiteSpace($mName) -and $mName.Length -ge 3) { $hostCandidates.Add($mName) }
        $dName = try { [System.Net.Dns]::GetHostName() } catch { $null }
        if (-not [string]::IsNullOrWhiteSpace($dName) -and $dName.Length -ge 3 -and -not [string]::Equals($dName, $mName, [System.StringComparison]::OrdinalIgnoreCase)) {
            $hostCandidates.Add($dName)
        }
        foreach ($hc in @($hostCandidates.ToArray())) {
            $escHost = [System.Text.RegularExpressions.Regex]::Escape($hc)
            $hRx = New-Object System.Text.RegularExpressions.Regex("(?<![A-Za-z0-9_-])$escHost(?![A-Za-z0-9_-])", $script:RedactorOptions, $script:RedactorTimeout)
            if ($hRx.IsMatch($Text)) {
                $findings.Add('PII_PATTERN:[REDACTED_HOST]')
                break
            }
        }
    }
    catch [System.Text.RegularExpressions.RegexMatchTimeoutException] {
        $findings.Add('REGEX_TIMEOUT_FAIL_CLOSED')
    }

    foreach ($lit in @($ForbiddenLiterals)) {
        if (-not [string]::IsNullOrWhiteSpace($lit) -and $Text.IndexOf($lit, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            $findings.Add('FORBIDDEN_LITERAL_DETECTED')
        }
    }

    return [PSCustomObject]@{
        IsClean  = ($findings.Count -eq 0)
        Findings = @($findings.ToArray())
    }
}

# ============================================================================
# WinApp.exe Provenance Verification (H01 / SA06)
# ============================================================================
function Resolve-VerifiedWinAppExecutable {
    param(
        [string]$ExpectedWinAppSha256,
        [string]$CandidatePathOverride = $null,
        [hashtable]$Transport = $null
    )

    $result = [ordered]@{
        Success            = $false
        ExitCode           = 2
        ReasonCode         = $null
        Message            = $null
        AliasPath          = $null
        CanonicalPath      = $null
        Sha256             = $null
        PackageFamilyName  = $null
        AuthenticodeStatus = $null
    }

    # SA06: Independently approved SHA-256 is mandatory (fail-closed BLOCKED 2)
    if ([string]::IsNullOrWhiteSpace($ExpectedWinAppSha256) -or ($ExpectedWinAppSha256 -notmatch '^[0-9a-fA-F]{64}$')) {
        $result.ReasonCode = 'SA06_EXPECTED_WINAPP_SHA256_REQUIRED'
        $result.Message = 'ExpectedWinAppSha256 (64-char hex) is required for winapp.exe provenance verification.'
        return [PSCustomObject]$result
    }

    $expectedNormalized = $ExpectedWinAppSha256.ToUpperInvariant()

    # Transport override for deterministic mock testing (strictly unexported seam)
    if ($null -ne $Transport -and (Test-HasProp $Transport 'ResolveWinAppOverride') -and $null -ne $Transport.ResolveWinAppOverride) {
        return (& $Transport.ResolveWinAppOverride $expectedNormalized $CandidatePathOverride)
    }

    $localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    $pinnedAliasDir = if (-not [string]::IsNullOrEmpty($localAppData)) {
        [System.IO.Path]::GetFullPath((Join-Path $localAppData 'Microsoft\WindowsApps'))
    }
    else { '' }

    $candidate = if (-not [string]::IsNullOrWhiteSpace($CandidatePathOverride)) {
        $CandidatePathOverride
    }
    else {
        if ([string]::IsNullOrEmpty($pinnedAliasDir)) {
            $result.ReasonCode = 'SA06_LOCALAPPDATA_UNAVAILABLE'
            $result.Message = 'LOCALAPPDATA path cannot be resolved.'
            return [PSCustomObject]$result
        }
        Join-Path $pinnedAliasDir 'winapp.exe'
    }

    # Reject non-.exe extensions immediately
    if (-not $candidate.EndsWith('.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
        $result.ReasonCode = 'SA06_NON_EXE_PROHIBITED'
        $result.Message = 'winapp executable must have .exe extension.'
        return [PSCustomObject]$result
    }

    # Reject staging/download/temp/repo directories
    $repoRoot = Get-RepoRootPath
    $disallowedRoots = New-Object 'System.Collections.Generic.List[string]'
    $disallowedRoots.Add($repoRoot)
    foreach ($envDir in @($env:TEMP, $env:TMP)) {
        if (-not [string]::IsNullOrWhiteSpace($envDir)) {
            try { $disallowedRoots.Add([System.IO.Path]::GetFullPath($envDir)) } catch { }
        }
    }
    $userProfile = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    if (-not [string]::IsNullOrWhiteSpace($userProfile)) {
        $disallowedRoots.Add([System.IO.Path]::GetFullPath((Join-Path $userProfile 'Downloads')))
    }

    foreach ($badRoot in $disallowedRoots) {
        if (Test-PathIsUnderRoot -CandidatePath $candidate -RootPath $badRoot) {
            $result.ReasonCode = 'SA06_STAGING_OR_REPO_PATH_PROHIBITED'
            $result.Message = 'winapp.exe must not reside in Downloads, Temp, or repository workspace.'
            return [PSCustomObject]$result
        }
    }

    # Check canonical path & non-reparse ancestors (leaf may be AppExecLink only if inside pinned WindowsApps alias dir)
    $inPinnedWindowsApps = (-not [string]::IsNullOrEmpty($pinnedAliasDir)) -and (Test-PathIsUnderRoot -CandidatePath $candidate -RootPath $pinnedAliasDir)
    $pathCheck = Test-SafeCanonicalPath -Path $candidate -RequireExisting -ExpectFile -AllowLeafReparsePoint:$inPinnedWindowsApps
    if (-not $pathCheck.IsSafe) {
        $result.ReasonCode = 'SA06_PATH_UNSAFE_' + $pathCheck.ReasonCode
        $result.Message = $pathCheck.Message
        return [PSCustomObject]$result
    }

    $canonicalCandidate = $pathCheck.CanonicalPath
    $result.AliasPath = $canonicalCandidate

    $meta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($canonicalCandidate)
    if (-not $meta.Exists -or $meta.DeletePending) {
        $result.ReasonCode = 'SA06_WINAPP_UNREADABLE'
        $result.Message = 'winapp.exe metadata could not be verified.'
        return [PSCustomObject]$result
    }

    $targetExePath = $canonicalCandidate
    if ($meta.IsReparsePoint) {
        if (-not $inPinnedWindowsApps -or $meta.ReparseTag -ne [WinForge.UIAcceptance.NativeSecurity]::IO_REPARSE_TAG_APPEXECLINK) {
            $result.ReasonCode = 'SA06_UNEXPECTED_REPARSE_POINT'
            $result.Message = 'winapp.exe has a prohibited reparse point.'
            return [PSCustomObject]$result
        }

        $linkInfo = [WinForge.UIAcceptance.NativeSecurity]::ReadAppExecLink($canonicalCandidate)
        if (-not $linkInfo.IsAppExecLink -or $linkInfo.Version -ne 3 -or [string]::IsNullOrWhiteSpace($linkInfo.PackageFamilyName) -or [string]::IsNullOrWhiteSpace($linkInfo.TargetExePath)) {
            $result.ReasonCode = 'SA06_APPEXECLINK_PARSE_FAILED'
            $result.Message = 'AppExecLink v3 reparse point could not be parsed.'
            return [PSCustomObject]$result
        }

        $result.PackageFamilyName = $linkInfo.PackageFamilyName
        $pkgPaths = [WinForge.UIAcceptance.NativeSecurity]::GetInstalledPackagePathsByFamily($linkInfo.PackageFamilyName)
        if ($null -eq $pkgPaths -or $pkgPaths.Length -eq 0) {
            $result.ReasonCode = 'SA06_PACKAGE_FAMILY_NOT_FOUND'
            $result.Message = 'Installed package path for AppExecLink family could not be resolved.'
            return [PSCustomObject]$result
        }

        $matchedPkgRoot = $false
        foreach ($pkgRoot in $pkgPaths) {
            if (Test-PathIsUnderRoot -CandidatePath $linkInfo.TargetExePath -RootPath $pkgRoot) {
                $matchedPkgRoot = $true
                break
            }
        }
        if (-not $matchedPkgRoot) {
            $result.ReasonCode = 'SA06_APPEXECLINK_PACKAGE_MISMATCH'
            $result.Message = 'AppExecLink target path does not match installed package path.'
            return [PSCustomObject]$result
        }

        $targetExePath = $linkInfo.TargetExePath
    }
    elseif (-not $inPinnedWindowsApps -and [string]::IsNullOrWhiteSpace($CandidatePathOverride)) {
        $result.ReasonCode = 'SA06_NOT_PINNED_WINDOWSAPPS'
        $result.Message = 'winapp.exe must resolve from pinned WindowsApps execution alias.'
        return [PSCustomObject]$result
    }

    # Verify target PE path is safe (zero reparse points; allows narrow protected %ProgramFiles%\WindowsApps root only) and hashable
    $targetCheck = Test-SafeCanonicalPath -Path $targetExePath -RequireExisting -ExpectFile -AllowProtectedWindowsAppsRoot
    if (-not $targetCheck.IsSafe) {
        $result.ReasonCode = 'SA06_TARGET_PATH_UNSAFE'
        $result.Message = 'Resolved winapp target binary path failed reparse/safety validation.'
        return [PSCustomObject]$result
    }

    $actualSha = $null
    try {
        $actualSha = Get-FileSha256Hex -Path $targetCheck.CanonicalPath
    }
    catch {
        $result.ReasonCode = 'SA06_TARGET_HASH_UNREADABLE'
        $result.Message = 'Unable to hash resolved winapp target executable.'
        return [PSCustomObject]$result
    }

    $result.CanonicalPath = $targetCheck.CanonicalPath
    $result.Sha256 = $actualSha

    if (-not [string]::Equals($actualSha, $expectedNormalized, [System.StringComparison]::OrdinalIgnoreCase)) {
        $result.ReasonCode = 'SA06_WINAPP_SHA256_MISMATCH'
        $result.Message = 'Resolved winapp.exe SHA-256 does not match ExpectedWinAppSha256.'
        return [PSCustomObject]$result
    }

    # Authenticode signature verification
    try {
        $sig = Get-AuthenticodeSignature -FilePath $targetCheck.CanonicalPath -ErrorAction Stop
        $result.AuthenticodeStatus = [string]$sig.Status
        if ($sig.Status -ne 'Valid') {
            $result.ReasonCode = 'SA06_AUTHENTICODE_INVALID'
            $result.Message = "winapp.exe Authenticode signature status is '$($sig.Status)' (Valid required)."
            return [PSCustomObject]$result
        }
    }
    catch {
        $result.ReasonCode = 'SA06_AUTHENTICODE_CHECK_FAILED'
        $result.Message = 'Authenticode signature verification failed for winapp.exe.'
        return [PSCustomObject]$result
    }

    $result.Success = $true
    $result.ExitCode = 0
    $result.ReasonCode = 'OK'
    $result.Message = 'winapp.exe provenance verified.'
    return [PSCustomObject]$result
}

# ============================================================================
# Build Receipt Generation & Provenance Verification (H01 / SA01)
# ============================================================================
function New-UIBuildReceiptInternal {
    param(
        [ValidateSet('ControlledBuild', 'IdentityOnly')]
        [string]$Mode = 'ControlledBuild',
        [string]$BuildOutputRoot,
        [Parameter(Mandatory)][string]$ReceiptOutputPath,
        [string]$ExpectedCommit,
        [ValidateSet('Debug', 'Release')]
        [string]$Configuration = 'Debug',
        [string]$TargetFramework = 'net10.0-windows10.0.26100.0',
        [switch]$NoRestore,
        [string]$RepoRootOverride = $null,
        [scriptblock]$CommandRunner = $null
    )

    $repoRoot = if (-not [string]::IsNullOrWhiteSpace($RepoRootOverride)) {
        [System.IO.Path]::GetFullPath($RepoRootOverride)
    }
    else {
        Get-RepoRootPath
    }

    # Validate ReceiptOutputPath is safe, reparse-free, outside .git and src
    $receiptCheck = Test-SafeCanonicalPath -Path $ReceiptOutputPath
    if (-not $receiptCheck.IsSafe) {
        throw "RECEIPT_PATH_UNSAFE: $($receiptCheck.ReasonCode) - $($receiptCheck.Message)"
    }
    $canonicalReceiptPath = $receiptCheck.CanonicalPath

    $gitDir = Join-Path $repoRoot '.git'
    $srcDir = Join-Path $repoRoot 'src'
    if ((Test-PathIsUnderRoot -CandidatePath $canonicalReceiptPath -RootPath $gitDir) -or
        (Test-PathIsUnderRoot -CandidatePath $canonicalReceiptPath -RootPath $srcDir)) {
        throw 'RECEIPT_PATH_INSIDE_PROHIBITED_DIR: ReceiptOutputPath must be outside .git and src.'
    }

    if ($Mode -eq 'IdentityOnly' -and [string]::IsNullOrWhiteSpace($BuildOutputRoot)) {
        throw 'BUILD_OUTPUT_ROOT_REQUIRED: IdentityOnly mode requires -BuildOutputRoot.'
    }

    $effectiveBuildRoot = $BuildOutputRoot
    if ([string]::IsNullOrWhiteSpace($effectiveBuildRoot)) {
        $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
        $randHex = ([Guid]::NewGuid().ToString('N')).Substring(0, 8)
        $effectiveBuildRoot = Join-Path $repoRoot "TestResults\ui-builds\build-$stamp-$randHex"
    }

    $buildRootCheck = Test-SafeCanonicalPath -Path $effectiveBuildRoot -RequireExisting:($Mode -eq 'IdentityOnly') -ExpectDirectory:($Mode -eq 'IdentityOnly')
    if (-not $buildRootCheck.IsSafe) {
        throw "BUILD_OUTPUT_ROOT_UNSAFE: $($buildRootCheck.ReasonCode) - $($buildRootCheck.Message)"
    }
    $canonicalBuildRoot = $buildRootCheck.CanonicalPath

    # Receipt MUST be strictly outside BuildOutputRoot
    if (Test-PathIsUnderRoot -CandidatePath $canonicalReceiptPath -RootPath $canonicalBuildRoot) {
        throw 'SA01_RECEIPT_INSIDE_BUILD_OUTPUT: ReceiptOutputPath must resolve strictly outside BuildOutputRoot.'
    }

    $runCmd = if ($null -ne $CommandRunner) {
        $CommandRunner
    }
    else {
        {
            param([string]$Exe, [string[]]$CmdArgs, [string]$WorkDir)
            $r = [WinForge.UIAcceptance.BoundedProcessRunner]::RunProcessBounded(
                $Exe, $CmdArgs, $WorkDir, $null, 180000,
                [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxStdoutBytes,
                [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxStderrBytes,
                [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxAggregateBytes)
            return [PSCustomObject]@{
                ExitCode = $r.ExitCode
                Stdout   = $r.StdoutText
                Stderr   = $r.StderrText
            }
        }
    }

    # Query Git metadata before build
    $gitHeadPre = & $runCmd 'git' @('rev-parse', 'HEAD') $repoRoot
    if ($gitHeadPre.ExitCode -ne 0) { throw 'SA01_GIT_HEAD_FAILED: Unable to read git HEAD.' }
    $commitShaPre = $gitHeadPre.Stdout.Trim()
    if ($commitShaPre -notmatch '^[0-9a-fA-F]{40}$') { throw 'SA01_GIT_HEAD_INVALID: Invalid 40-char commit SHA.' }

    $gitBranchRes = & $runCmd 'git' @('rev-parse', '--abbrev-ref', 'HEAD') $repoRoot
    $gitBranch = if ($gitBranchRes.ExitCode -eq 0) { $gitBranchRes.Stdout.Trim() } else { 'UNKNOWN' }

    $gitStatusPre = & $runCmd 'git' @('status', '--porcelain', '--untracked-files=all') $repoRoot
    if ($gitStatusPre.ExitCode -ne 0) { throw 'SA01_GIT_STATUS_FAILED: Unable to read git status.' }
    $cleanBefore = [string]::IsNullOrWhiteSpace($gitStatusPre.Stdout)

    $dotnetVerRes = & $runCmd 'dotnet' @('--version') $repoRoot
    $dotnetSdkVersion = if ($dotnetVerRes.ExitCode -eq 0) { $dotnetVerRes.Stdout.Trim() } else { 'UNKNOWN' }

    $buildExitCode = $null
    $warningCount = $null
    $cleanAfter = $cleanBefore
    $commitShaPost = $commitShaPre

    if ($Mode -eq 'ControlledBuild') {
        if (-not [string]::IsNullOrWhiteSpace($ExpectedCommit)) {
            if (-not [string]::Equals($commitShaPre, $ExpectedCommit, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "SA01_COMMIT_MISMATCH: Git HEAD ($commitShaPre) does not match ExpectedCommit ($ExpectedCommit)."
            }
        }

        if ([System.IO.Directory]::Exists($canonicalBuildRoot)) {
            $existingEntries = [System.IO.Directory]::GetFileSystemEntries($canonicalBuildRoot)
            if ($existingEntries.Length -gt 0) {
                throw 'CONTROLLED_BUILD_DIR_NOT_EMPTY: ControlledBuild requires a fresh empty BuildOutputRoot.'
            }
        }
        else {
            [void][System.IO.Directory]::CreateDirectory($canonicalBuildRoot)
        }

        $projPath = Join-Path $repoRoot 'src\WinForge.App\WinForge.App.csproj'
        $buildArgs = New-Object 'System.Collections.Generic.List[string]'
        $buildArgs.Add('build')
        $buildArgs.Add($projPath)
        $buildArgs.Add('-c')
        $buildArgs.Add($Configuration)
        $buildArgs.Add('-f')
        $buildArgs.Add($TargetFramework)
        $buildArgs.Add('-o')
        $buildArgs.Add($canonicalBuildRoot)
        $buildArgs.Add('--no-incremental')
        $buildArgs.Add('-p:Deterministic=true')
        if ($NoRestore) {
            $buildArgs.Add('--no-restore')
        }

        $buildRes = & $runCmd 'dotnet' ($buildArgs.ToArray()) $repoRoot
        $buildExitCode = [int]$buildRes.ExitCode
        $combinedBuildText = "$($buildRes.Stdout)`n$($buildRes.Stderr)"
        $warnMatches = [System.Text.RegularExpressions.Regex]::Matches($combinedBuildText, ':\s+warning\s+[A-Z0-9]+\s*:')
        $warningCount = $warnMatches.Count
        if ($combinedBuildText -match '(\d+)\s+Warning\(s\)') {
            $parsedWarn = [int]$Matches[1]
            if ($parsedWarn -gt $warningCount) { $warningCount = $parsedWarn }
        }

        $gitHeadPost = & $runCmd 'git' @('rev-parse', 'HEAD') $repoRoot
        $commitShaPost = if ($gitHeadPost.ExitCode -eq 0) { $gitHeadPost.Stdout.Trim() } else { '' }
        $gitStatusPost = & $runCmd 'git' @('status', '--porcelain', '--untracked-files=all') $repoRoot
        $cleanAfter = ($gitStatusPost.ExitCode -eq 0) -and [string]::IsNullOrWhiteSpace($gitStatusPost.Stdout)

        if ($buildExitCode -ne 0) {
            throw "SA01_CONTROLLED_BUILD_FAILED: dotnet build exited with code $buildExitCode."
        }
    }

    # Hash build input files
    $buildInputHashes = [ordered]@{}
    foreach ($relInput in $script:ExpectedBuildInputFiles) {
        $absInput = Join-Path $repoRoot ($relInput.Replace('/', '\'))
        if ([System.IO.File]::Exists($absInput)) {
            $inputCheck = Test-SafeCanonicalPath -Path $absInput -RequireExisting -ExpectFile
            if (-not $inputCheck.IsSafe) {
                throw "SA01_BUILD_INPUT_UNSAFE: $relInput failed canonical path check."
            }
            $buildInputHashes[$relInput] = Get-FileSha256Hex -Path $inputCheck.CanonicalPath
        }
    }

    # Enumerate & hash full closure
    $closure = Get-SafeDirectoryClosure -RootPath $canonicalBuildRoot -IncludeHashes
    if (-not $closure.Success) {
        throw "SA01_CLOSURE_ENUMERATION_FAILED: $($closure.ReasonCode) - $($closure.Message)"
    }

    # Verify required anchors exist in closure
    $closureSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($cf in @($closure.Files)) {
        [void]$closureSet.Add($cf.relativePath)
    }
    foreach ($anchor in $script:RequiredClosureAnchors) {
        if (-not $closureSet.Contains($anchor)) {
            throw "SA01_MISSING_REQUIRED_ANCHOR: Build output is missing required anchor '$anchor'."
        }
    }

    # Determine formalG6Eligible (SA01: IdentityOnly NEVER eligible)
    $formalG6Eligible = $false
    if ($Mode -eq 'ControlledBuild') {
        $commitMatches = [string]::Equals($commitShaPre, $commitShaPost, [System.StringComparison]::OrdinalIgnoreCase)
        $expectedOk = [string]::IsNullOrWhiteSpace($ExpectedCommit) -or [string]::Equals($commitShaPre, $ExpectedCommit, [System.StringComparison]::OrdinalIgnoreCase)
        if ($cleanBefore -and $cleanAfter -and $commitMatches -and $expectedOk -and ($buildExitCode -eq 0) -and ($warningCount -eq 0)) {
            $formalG6Eligible = $true
        }
    }

    $receiptObj = [ordered]@{
        schemaVersion               = 1
        mode                        = $Mode
        formalG6Eligible            = $formalG6Eligible
        commitSha                   = $commitShaPre
        gitBranch                   = $gitBranch
        workingTreeClean            = ($cleanBefore -and $cleanAfter)
        workingTreeCleanBeforeBuild = $cleanBefore
        workingTreeCleanAfterBuild  = $cleanAfter
        buildExitCode               = $buildExitCode
        warningCount                = $warningCount
        buildConfiguration          = $Configuration
        targetFramework             = $TargetFramework
        dotnetSdkVersion            = $dotnetSdkVersion
        builtAtUtc                  = [DateTime]::UtcNow.ToString('o')
        buildOutputRelativeOrName   = [System.IO.Path]::GetFileName($canonicalBuildRoot.TrimEnd('\', '/'))
        buildInputHashes            = $buildInputHashes
        closureFileCount            = @($closure.Files).Count
        closureFiles                = @($closure.Files)
    }

    $json = ConvertTo-Json -InputObject $receiptObj -Depth 12
    Write-Utf8NoBomAtomic -Path $canonicalReceiptPath -Content $json
    $receiptSha = Get-FileSha256Hex -Path $canonicalReceiptPath

    return [PSCustomObject]@{
        ReceiptPath      = $canonicalReceiptPath
        ReceiptSha256    = $receiptSha
        Mode             = $Mode
        FormalG6Eligible = $formalG6Eligible
        CommitSha        = $commitShaPre
        ClosureFileCount = @($closure.Files).Count
    }
}

function Test-UIBuildProvenance {
    param(
        [Parameter(Mandatory)][string]$BuildOutputRoot,
        [Parameter(Mandatory)][string]$BuildReceiptPath,
        [string]$ExpectedCommit = $null,
        [string]$RepoRootOverride = $null,
        [switch]$IsPostRunCheck
    )

    $result = [ordered]@{
        Success          = $false
        ExitCode         = if ($IsPostRunCheck) { 10 } else { 2 }
        ReasonCode       = $null
        Message          = $null
        FormalG6Eligible = $false
        ReceiptSha256    = $null
        CommitSha        = $null
        ReceiptMode      = $null
        WorkingTreeClean = $false
        ClosureFileCount = 0
    }

    # Check BuildOutputRoot canonical & reparse-free
    $buildCheck = Test-SafeCanonicalPath -Path $BuildOutputRoot -RequireExisting -ExpectDirectory
    if (-not $buildCheck.IsSafe) {
        $result.ReasonCode = 'SA01_BUILD_ROOT_UNSAFE_' + $buildCheck.ReasonCode
        $result.Message = $buildCheck.Message
        return [PSCustomObject]$result
    }
    $canonicalBuildRoot = $buildCheck.CanonicalPath

    # Check BuildReceiptPath canonical, reparse-free, existing, <= 16 MiB
    $receiptCheck = Test-SafeCanonicalPath -Path $BuildReceiptPath -RequireExisting -ExpectFile
    if (-not $receiptCheck.IsSafe) {
        $result.ReasonCode = 'SA01_RECEIPT_PATH_UNSAFE_' + $receiptCheck.ReasonCode
        $result.Message = $receiptCheck.Message
        return [PSCustomObject]$result
    }
    $canonicalReceiptPath = $receiptCheck.CanonicalPath

    # Receipt must be strictly outside BuildOutputRoot
    if (Test-PathIsUnderRoot -CandidatePath $canonicalReceiptPath -RootPath $canonicalBuildRoot) {
        $result.ReasonCode = 'SA01_RECEIPT_INSIDE_BUILD_OUTPUT'
        $result.Message = 'Build receipt must reside strictly outside BuildOutputRoot.'
        return [PSCustomObject]$result
    }

    $receiptMeta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($canonicalReceiptPath)
    if (-not $receiptMeta.Exists -or $receiptMeta.EndOfFile -le 0 -or $receiptMeta.EndOfFile -gt (16 * 1024 * 1024)) {
        $result.ReasonCode = 'SA01_RECEIPT_SIZE_INVALID'
        $result.Message = 'Build receipt is empty or exceeds 16 MiB limit.'
        return [PSCustomObject]$result
    }

    $result.ReceiptSha256 = Get-FileSha256Hex -Path $canonicalReceiptPath

    $receipt = $null
    try {
        $rawJson = [System.IO.File]::ReadAllText($canonicalReceiptPath, (New-Object System.Text.UTF8Encoding($false)))
        $receipt = ConvertFrom-Json -InputObject $rawJson -ErrorAction Stop
    }
    catch {
        $result.ReasonCode = 'SA01_RECEIPT_JSON_MALFORMED'
        $result.Message = 'Build receipt JSON could not be parsed.'
        return [PSCustomObject]$result
    }

    # Validate schema & required fields
    $schemaVer = Get-SafeProp $receipt 'schemaVersion'
    if ($schemaVer -ne 1) {
        $result.ReasonCode = 'SA01_RECEIPT_SCHEMA_VERSION_INVALID'
        $result.Message = "Unsupported build receipt schemaVersion: $schemaVer."
        return [PSCustomObject]$result
    }

    $mode = [string](Get-SafeProp $receipt 'mode' '')
    if ($mode -ne 'ControlledBuild' -and $mode -ne 'IdentityOnly') {
        $result.ReasonCode = 'SA01_RECEIPT_MODE_INVALID'
        $result.Message = "Invalid receipt mode '$mode'."
        return [PSCustomObject]$result
    }
    $result.ReceiptMode = $mode

    $commitSha = [string](Get-SafeProp $receipt 'commitSha' '')
    if ($commitSha -notmatch '^[0-9a-fA-F]{40}$') {
        $result.ReasonCode = 'SA01_RECEIPT_COMMIT_INVALID'
        $result.Message = 'Receipt commitSha is missing or invalid.'
        return [PSCustomObject]$result
    }
    $result.CommitSha = $commitSha

    if (-not [string]::IsNullOrWhiteSpace($ExpectedCommit)) {
        if (-not [string]::Equals($commitSha, $ExpectedCommit, [System.StringComparison]::OrdinalIgnoreCase)) {
            $result.ReasonCode = 'SA01_COMMIT_MISMATCH'
            $result.Message = 'Receipt commitSha does not match ExpectedCommit.'
            return [PSCustomObject]$result
        }
    }

    $receiptClosureFiles = @(Get-SafeProp $receipt 'closureFiles' @())
    if ($receiptClosureFiles.Count -eq 0) {
        $result.ReasonCode = 'SA01_RECEIPT_CLOSURE_EMPTY'
        $result.Message = 'Receipt closureFiles list is empty.'
        return [PSCustomObject]$result
    }

    # Build expected map & validate normalized paths + no duplicates
    $expectedMap = @{}
    foreach ($entry in $receiptClosureFiles) {
        $rel = [string](Get-SafeProp $entry 'relativePath' '')
        $lenObj = Get-SafeProp $entry 'byteLength' $null
        $sha = [string](Get-SafeProp $entry 'sha256' '')

        if ([string]::IsNullOrWhiteSpace($rel) -or $rel.Contains('\') -or $rel.StartsWith('/') -or $rel.Contains('..') -or $rel.Contains(':')) {
            $result.ReasonCode = 'SA01_RECEIPT_PATH_INVALID'
            $result.Message = "Invalid normalized relativePath in receipt: '$rel'."
            return [PSCustomObject]$result
        }
        if ($null -eq $lenObj -or [long]$lenObj -lt 0 -or ($sha -notmatch '^[0-9a-fA-F]{64}$')) {
            $result.ReasonCode = 'SA01_RECEIPT_ENTRY_INVALID'
            $result.Message = "Invalid byteLength or sha256 in receipt entry '$rel'."
            return [PSCustomObject]$result
        }
        $key = $rel.ToLowerInvariant()
        if ($expectedMap.ContainsKey($key)) {
            $result.ReasonCode = 'SA01_RECEIPT_DUPLICATE_PATH'
            $result.Message = "Duplicate relativePath in receipt: '$rel'."
            return [PSCustomObject]$result
        }
        $expectedMap[$key] = @{
            relativePath = $rel
            byteLength   = [long]$lenObj
            sha256       = $sha.ToUpperInvariant()
        }
    }

    # Verify all required first-party anchors exist in receipt
    foreach ($anchor in $script:RequiredClosureAnchors) {
        if (-not $expectedMap.ContainsKey($anchor.ToLowerInvariant())) {
            $result.ReasonCode = 'SA01_RECEIPT_MISSING_REQUIRED_ANCHOR'
            $result.Message = "Receipt is missing required anchor '$anchor'."
            return [PSCustomObject]$result
        }
    }

    # Verify buildInputHashes strictly (required, allowlisted keys only, canonical & under repoRoot)
    $buildInputs = Get-SafeProp $receipt 'buildInputHashes' $null
    if ($null -eq $buildInputs) {
        $result.ReasonCode = 'RECEIPT_BUILD_INPUTS_MISSING'
        $result.Message = 'Receipt buildInputHashes is missing.'
        return [PSCustomObject]$result
    }

    $repoRoot = if (-not [string]::IsNullOrWhiteSpace($RepoRootOverride)) { [System.IO.Path]::GetFullPath($RepoRootOverride) } else { Get-RepoRootPath }
    $inputPropNames = @()
    if ($buildInputs -is [System.Collections.IDictionary]) {
        $inputPropNames = @($buildInputs.Keys)
    }
    else {
        $inputPropNames = @($buildInputs.PSObject.Properties | ForEach-Object { $_.Name })
    }

    if ($inputPropNames.Count -eq 0) {
        $result.ReasonCode = 'RECEIPT_BUILD_INPUTS_MISSING'
        $result.Message = 'Receipt buildInputHashes is empty.'
        return [PSCustomObject]$result
    }

    $allowedInputSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    foreach ($allowedIn in $script:ExpectedBuildInputFiles) { [void]$allowedInputSet.Add($allowedIn) }
    $seenInputSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)

    foreach ($relIn in $inputPropNames) {
        if (-not $allowedInputSet.Contains([string]$relIn)) {
            $result.ReasonCode = 'RECEIPT_BUILD_INPUT_UNEXPECTED_KEY'
            $result.Message = "Unexpected or disallowed key in buildInputHashes: '$relIn'."
            return [PSCustomObject]$result
        }
        [void]$seenInputSet.Add([string]$relIn)
        $expectedInHash = [string](Get-SafeProp $buildInputs $relIn '')
        if ($expectedInHash -notmatch '^[0-9a-fA-F]{64}$') {
            $result.ReasonCode = 'SA01_BUILD_INPUT_HASH_INVALID'
            $result.Message = "Invalid buildInputHash format for '$relIn'."
            return [PSCustomObject]$result
        }
        $absIn = Join-Path $repoRoot ($relIn.Replace('/', '\'))
        $absInCheck = Test-SafeCanonicalPath -Path $absIn -RequireExisting -ExpectFile
        if (-not $absInCheck.IsSafe -or -not (Test-PathIsUnderRoot -CandidatePath $absInCheck.CanonicalPath -RootPath $repoRoot)) {
            $result.ReasonCode = 'SA01_BUILD_INPUT_UNSAFE_OR_MISSING'
            $result.Message = "Build input file '$relIn' missing, unsafe, or outside repoRoot."
            return [PSCustomObject]$result
        }
        $actualInHash = Get-FileSha256Hex -Path $absInCheck.CanonicalPath
        if (-not [string]::Equals($actualInHash, $expectedInHash, [System.StringComparison]::OrdinalIgnoreCase)) {
            $result.ReasonCode = 'SA01_BUILD_INPUT_HASH_MISMATCH'
            $result.Message = "Build input file '$relIn' hash mismatch."
            return [PSCustomObject]$result
        }
    }

    # Require 'global.json' AND every existing expected build input file under repoRoot to be present in buildInputHashes
    if (-not $seenInputSet.Contains('global.json')) {
        $result.ReasonCode = 'RECEIPT_BUILD_INPUT_MISSING'
        $result.Message = "Required build input 'global.json' missing from buildInputHashes."
        return [PSCustomObject]$result
    }
    foreach ($expectedIn in $script:ExpectedBuildInputFiles) {
        $absExpected = Join-Path $repoRoot ($expectedIn.Replace('/', '\'))
        if ([System.IO.File]::Exists($absExpected) -and -not $seenInputSet.Contains($expectedIn)) {
            $result.ReasonCode = 'RECEIPT_BUILD_INPUT_MISSING'
            $result.Message = "Existing build input '$expectedIn' missing from buildInputHashes."
            return [PSCustomObject]$result
        }
    }

    # Enumerate actual closure on disk & compare 1:1
    $actualClosure = Get-SafeDirectoryClosure -RootPath $canonicalBuildRoot -IncludeHashes
    if (-not $actualClosure.Success) {
        $result.ReasonCode = 'SA01_ACTUAL_CLOSURE_UNSAFE_' + $actualClosure.ReasonCode
        $result.Message = $actualClosure.Message
        return [PSCustomObject]$result
    }

    $actualMap = @{}
    foreach ($af in @($actualClosure.Files)) {
        $key = $af.relativePath.ToLowerInvariant()
        if (-not $expectedMap.ContainsKey($key)) {
            $result.ReasonCode = if ($IsPostRunCheck) { 'SA01_POSTRUN_UNEXPECTED_EXTRA_FILE' } else { 'SA01_UNEXPECTED_EXTRA_FILE' }
            $result.Message = "Unexpected extra file in build output closure: '$($af.relativePath)'."
            return [PSCustomObject]$result
        }
        $exp = $expectedMap[$key]
        if ([long]$af.byteLength -ne [long]$exp.byteLength) {
            $result.ReasonCode = if ($IsPostRunCheck) { 'SA01_POSTRUN_SIZE_MISMATCH' } else { 'SA01_FILE_SIZE_MISMATCH' }
            $result.Message = "File byteLength mismatch for '$($af.relativePath)'."
            return [PSCustomObject]$result
        }
        if (-not [string]::Equals($af.sha256, $exp.sha256, [System.StringComparison]::OrdinalIgnoreCase)) {
            $result.ReasonCode = if ($IsPostRunCheck) { 'SA01_POSTRUN_HASH_MISMATCH' } else { 'SA01_FILE_HASH_MISMATCH' }
            $result.Message = "File SHA-256 mismatch for '$($af.relativePath)'."
            return [PSCustomObject]$result
        }
        $actualMap[$key] = $true
    }

    foreach ($k in $expectedMap.Keys) {
        if (-not $actualMap.ContainsKey($k)) {
            $result.ReasonCode = if ($IsPostRunCheck) { 'SA01_POSTRUN_MISSING_FILE' } else { 'SA01_MISSING_CLOSURE_FILE' }
            $result.Message = "Expected closure file missing: '$($expectedMap[$k].relativePath)'."
            return [PSCustomObject]$result
        }
    }

    # Formal G6 eligibility (SA01: IdentityOnly NEVER eligible!)
    $cleanBefore = [bool](Get-SafeProp $receipt 'workingTreeCleanBeforeBuild' $false)
    $cleanAfter = [bool](Get-SafeProp $receipt 'workingTreeCleanAfterBuild' $false)
    $buildExit = Get-SafeProp $receipt 'buildExitCode' $null
    $warnCount = Get-SafeProp $receipt 'warningCount' $null
    $receiptEligible = [bool](Get-SafeProp $receipt 'formalG6Eligible' $false)
    $result.WorkingTreeClean = ($cleanBefore -and $cleanAfter)
    $result.ClosureFileCount = $actualMap.Count

    if ($mode -ceq 'ControlledBuild' -and
        $receiptEligible -and
        $cleanBefore -and
        $cleanAfter -and
        ($null -ne $buildExit -and [int]$buildExit -eq 0) -and
        ($null -ne $warnCount -and [int]$warnCount -eq 0) -and
        -not [string]::IsNullOrWhiteSpace($ExpectedCommit) -and
        [string]::Equals($commitSha, $ExpectedCommit, [System.StringComparison]::OrdinalIgnoreCase)) {
        $result.FormalG6Eligible = $true
    }
    else {
        $result.FormalG6Eligible = $false
    }

    $result.Success = $true
    $result.ExitCode = 0
    $result.ReasonCode = 'OK'
    $result.Message = 'Build closure provenance verified.'
    return [PSCustomObject]$result
}

# ============================================================================
# Environment, Token & Preflight Safety Gate (H05 / H07 / SA01 / SA06)
# ============================================================================
function Test-TokenMediumNonElevated {
    param([Parameter(Mandatory)][object]$TokenInfo)

    if (-not [bool](Get-SafeProp $TokenInfo 'Success' $false)) {
        return [PSCustomObject]@{ IsSafe = $false; ReasonCode = 'TOKEN_INSPECTION_FAILED'; Message = 'Unable to inspect process token.' }
    }
    if ([bool](Get-SafeProp $TokenInfo 'IsElevated' $true)) {
        return [PSCustomObject]@{ IsSafe = $false; ReasonCode = 'ELEVATED_TOKEN_PROHIBITED'; Message = 'Process token is elevated.' }
    }
    if ([int](Get-SafeProp $TokenInfo 'ElevationType' 0) -eq 2) {
        return [PSCustomObject]@{ IsSafe = $false; ReasonCode = 'FULL_ELEVATION_TYPE_PROHIBITED'; Message = 'Process TokenElevationType is Full (2).' }
    }
    if ([bool](Get-SafeProp $TokenInfo 'IsAppContainer' $false)) {
        return [PSCustomObject]@{ IsSafe = $false; ReasonCode = 'APPCONTAINER_TOKEN_PROHIBITED'; Message = 'AppContainer token is prohibited.' }
    }
    $rid = [uint32](Get-SafeProp $TokenInfo 'IntegrityRid' 0)
    if ($rid -lt 0x2000 -or $rid -ge 0x3000) {
        return [PSCustomObject]@{ IsSafe = $false; ReasonCode = 'NON_MEDIUM_INTEGRITY_PROHIBITED'; Message = ("Process integrity RID 0x{0:X4} is outside Medium range [0x2000, 0x3000)." -f $rid) }
    }
    return [PSCustomObject]@{ IsSafe = $true; ReasonCode = 'OK'; Message = 'Medium non-elevated token verified.' }
}

function Get-DefinedWinForgeEnvVars {
    param([hashtable]$Transport = $null)

    if ($null -ne $Transport -and (Test-HasProp $Transport 'GetEnvVars') -and $null -ne $Transport.GetEnvVars) {
        return @(& $Transport.GetEnvVars)
    }

    $found = New-Object 'System.Collections.Generic.List[object]'
    foreach ($scope in @('Process', 'User', 'Machine')) {
        $target = [EnvironmentVariableTarget]::$scope
        $vars = [Environment]::GetEnvironmentVariables($target)
        foreach ($key in $vars.Keys) {
            $keyStr = [string]$key
            if ($keyStr -match '^WINFORGE_') {
                # H07 Privacy Rule: Record name and scope ONLY — NEVER value!
                $found.Add([PSCustomObject]@{
                    Name  = $keyStr
                    Scope = $scope
                })
            }
        }
    }
    return @($found.ToArray())
}

function Test-UIPreflightSafety {
    param(
        [Parameter(Mandatory)][hashtable]$Config,
        [Parameter(Mandatory)][hashtable]$Transport
    )

    $findings = New-Object 'System.Collections.Generic.List[string]'
    $result = [ordered]@{
        Success          = $false
        ExitCode         = 2
        Status           = 'BLOCKED'
        ReasonCode       = $null
        Message          = $null
        WinAppProvenance = $null
        BuildProvenance  = $null
        TokenInfo        = $null
        Findings         = $findings
    }

    # 1. PowerShell 7 check in Live mode
    $mode = Get-SafeProp $Transport 'Mode' 'Live'
    if ($mode -ceq 'Live' -and $PSVersionTable.PSVersion.Major -lt 7) {
        $result.ExitCode = 2
        $result.Status = 'BLOCKED'
        $result.ReasonCode = 'LIVE_REQUIRES_PS7'
        $result.Message = "Live UI acceptance requires PowerShell 7+ (detected $($PSVersionTable.PSVersion))."
        return [PSCustomObject]$result
    }

    # 2. Harness process non-elevation & exact Medium integrity (GLOBAL_SAFETY_ABORT 10)
    $tokenInfo = if ((Test-HasProp $Transport 'InspectHarnessToken') -and $null -ne $Transport.InspectHarnessToken) {
        & $Transport.InspectHarnessToken
    }
    else {
        [WinForge.UIAcceptance.NativeSecurity]::InspectCurrentProcess()
    }
    $result.TokenInfo = $tokenInfo

    $tokenCheck = Test-TokenMediumNonElevated -TokenInfo $tokenInfo
    if (-not $tokenCheck.IsSafe) {
        $result.ExitCode = 10
        $result.Status = 'GLOBAL_SAFETY_ABORT'
        $result.ReasonCode = $tokenCheck.ReasonCode
        $result.Message = $tokenCheck.Message
        return [PSCustomObject]$result
    }

    # Also verify WindowsBuiltInRole.Administrator == false in Live mode
    if ($mode -ceq 'Live') {
        $principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
        if ($principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
            $result.ExitCode = 10
            $result.Status = 'GLOBAL_SAFETY_ABORT'
            $result.ReasonCode = 'ADMIN_ROLE_PROHIBITED'
            $result.Message = 'Harness must not execute with Administrator role.'
            return [PSCustomObject]$result
        }
    }

    # 3. H07 WINFORGE_* environment gate across Process, User, Machine (GLOBAL_SAFETY_ABORT 10)
    $winforgeVars = @(Get-DefinedWinForgeEnvVars -Transport $Transport)
    if ($winforgeVars.Count -gt 0) {
        $varSummary = ($winforgeVars | ForEach-Object { "$($_.Name)[$($_.Scope)]" }) -join ', '
        $result.ExitCode = 10
        $result.Status = 'GLOBAL_SAFETY_ABORT'
        $result.ReasonCode = 'H07_WINFORGE_ENV_VAR_DEFINED'
        $result.Message = "Prohibited WINFORGE_* environment variable(s) defined: $varSummary (values intentionally omitted; environment not mutated)."
        return [PSCustomObject]$result
    }

    # 4. OutputRoot reparse-free canonical path check (BLOCKED 2)
    $outCheck = Test-SafeCanonicalPath -Path $Config.OutputRoot -ExpectDirectory
    if (-not $outCheck.IsSafe) {
        $result.ExitCode = 2
        $result.Status = 'BLOCKED'
        $result.ReasonCode = 'OUTPUT_ROOT_UNSAFE_' + $outCheck.ReasonCode
        $result.Message = $outCheck.Message
        return [PSCustomObject]$result
    }

    # 5. SA06 winapp.exe provenance verification (BLOCKED 2)
    $winAppProv = Resolve-VerifiedWinAppExecutable -ExpectedWinAppSha256 $Config.ExpectedWinAppSha256 -Transport $Transport
    $result.WinAppProvenance = $winAppProv
    if (-not $winAppProv.Success) {
        $result.ExitCode = 2
        $result.Status = 'BLOCKED'
        $result.ReasonCode = $winAppProv.ReasonCode
        $result.Message = $winAppProv.Message
        return [PSCustomObject]$result
    }

    # 6. SA01 Build provenance verification (BLOCKED 2)
    if ([string]::IsNullOrWhiteSpace($Config.BuildReceiptPath)) {
        $result.ExitCode = 2
        $result.Status = 'BLOCKED'
        $result.ReasonCode = 'SA01_BUILD_RECEIPT_REQUIRED'
        $result.Message = 'BuildReceiptPath is required for UI acceptance provenance verification.'
        return [PSCustomObject]$result
    }

    $buildProv = Test-UIBuildProvenance `
        -BuildOutputRoot $Config.BuildOutputRoot `
        -BuildReceiptPath $Config.BuildReceiptPath `
        -ExpectedCommit $Config.ExpectedCommit `
        -RepoRootOverride (Get-SafeProp $Config 'RepoRootOverride' $null)
    $result.BuildProvenance = $buildProv
    if (-not $buildProv.Success) {
        $result.ExitCode = 2
        $result.Status = 'BLOCKED'
        $result.ReasonCode = $buildProv.ReasonCode
        $result.Message = $buildProv.Message
        return [PSCustomObject]$result
    }

    $result.Success = $true
    $result.ExitCode = 0
    $result.Status = 'PASS'
    $result.ReasonCode = 'OK'
    $result.Message = 'All preflight safety and provenance checks passed.'
    return [PSCustomObject]$result
}

# ============================================================================
# Process Ownership, Identity Anchor, Modal & Child Monitoring (H03 / H05)
# ============================================================================
function Start-OwnedWinForgeProcess {
    param(
        [Parameter(Mandatory)][string]$BuildOutputRoot,
        [Parameter(Mandatory)][hashtable]$Transport
    )

    if ((Test-HasProp $Transport 'StartWinForge') -and $null -ne $Transport.StartWinForge) {
        return (& $Transport.StartWinForge $BuildOutputRoot)
    }

    $exePath = Join-Path $BuildOutputRoot 'WinForge.exe'
    $exeCheck = Test-SafeCanonicalPath -Path $exePath -RequireExisting -ExpectFile
    if (-not $exeCheck.IsSafe) {
        throw "H05_WINFORGE_PATH_UNSAFE: $($exeCheck.ReasonCode)"
    }

    $script:LiveWinForgeProcessStartCount++

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exeCheck.CanonicalPath
    $psi.UseShellExecute = $false
    $psi.WorkingDirectory = $BuildOutputRoot

    $proc = [System.Diagnostics.Process]::Start($psi)
    if ($null -eq $proc) {
        throw 'H05_WINFORGE_START_FAILED: WinForge.exe failed to start.'
    }
    if ($proc.HasExited) {
        try { $proc.Dispose() } catch { }
        throw 'H05_WINFORGE_START_FAILED: WinForge.exe exited immediately after launch.'
    }

    $tokenInfo = [WinForge.UIAcceptance.NativeSecurity]::InspectProcessHandle($proc.Handle)
    $tokenCheck = Test-TokenMediumNonElevated -TokenInfo $tokenInfo
    if (-not $tokenCheck.IsSafe) {
        try { $proc.Kill() } catch { }
        try { $proc.Dispose() } catch { }
        throw "H05_TARGET_TOKEN_UNSAFE: $($tokenCheck.ReasonCode)"
    }

    if (-not [string]::Equals([string]$tokenInfo.ImagePath, $exeCheck.CanonicalPath, [System.StringComparison]::OrdinalIgnoreCase)) {
        try { $proc.Kill() } catch { }
        try { $proc.Dispose() } catch { }
        throw 'H05_TARGET_IMAGE_PATH_MISMATCH: Launched WinForge.exe image path does not match verified canonical executable.'
    }

    $mainHwnd = [WinForge.UIAcceptance.NativeWindow]::WaitForMainWindow($proc, 'WinForge', 15000)
    if ($mainHwnd -eq [IntPtr]::Zero) {
        try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
        try { $proc.Dispose() } catch { }
        throw 'H05_MAIN_WINDOW_TIMEOUT: Anchored WinForge.exe did not present an unowned visible "WinForge" main window.'
    }

    return [PSCustomObject]@{
        Process      = $proc
        Pid          = [uint32]$proc.Id
        MainHwnd     = $mainHwnd
        StartTimeUtc = $tokenInfo.StartTimeUtc
        ImagePath    = $tokenInfo.ImagePath
        UserSid      = $tokenInfo.UserSid
        SessionId    = $tokenInfo.SessionId
        TokenInfo    = $tokenInfo
        IsLive       = $true
    }
}

function Test-ProcessIdentityAnchor {
    param(
        [Parameter(Mandatory)][object]$Session,
        [string[]]$AllowedTitles = @('WinForge')
    )

    $anchor = $Session.ProcessAnchor
    if ($null -eq $anchor) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_NO_PROCESS_ANCHOR'; Message = 'Process anchor missing.' }
    }

    if ((Test-HasProp $Session.Transport 'CheckProcessAnchor') -and $null -ne $Session.Transport.CheckProcessAnchor) {
        $probe = & $Session.Transport.CheckProcessAnchor $anchor
        if (-not [bool](Get-SafeProp $probe 'IsAlive' $false)) {
            return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_PROCESS_EXITED'; Message = 'Anchored WinForge process exited.' }
        }
        if (-not [bool](Get-SafeProp $probe 'IsWindowValid' $false)) {
            return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_HWND_INVALID'; Message = 'Anchored main HWND is no longer valid.' }
        }
        if ([uint32](Get-SafeProp $probe 'WindowPid' 0) -ne [uint32]$anchor.Pid) {
            return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_HWND_PID_MISMATCH'; Message = 'Main HWND PID does not match anchored PID.' }
        }
        $pStart = Get-SafeProp $probe 'StartTimeUtc' $null
        if ($null -ne $pStart -and $pStart -ne $anchor.StartTimeUtc) {
            return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_PROCESS_STARTTIME_DRIFT'; Message = 'Process StartTimeUtc drift detected (PID reuse).' }
        }
        $pImg = [string](Get-SafeProp $probe 'ImagePath' '')
        if (-not [string]::IsNullOrEmpty($pImg) -and -not [string]::Equals($pImg, $anchor.ImagePath, [System.StringComparison]::OrdinalIgnoreCase)) {
            return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_IMAGE_PATH_DRIFT'; Message = 'Process image path drift detected.' }
        }
        $pToken = Get-SafeProp $probe 'TokenInfo' $null
        if ($null -ne $pToken) {
            $tc = Test-TokenMediumNonElevated -TokenInfo $pToken
            if (-not $tc.IsSafe) {
                return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_TOKEN_DRIFT_' + $tc.ReasonCode; Message = $tc.Message }
            }
            if (-not [string]::IsNullOrEmpty($anchor.UserSid) -and -not [string]::Equals([string](Get-SafeProp $pToken 'UserSid' ''), $anchor.UserSid, [System.StringComparison]::OrdinalIgnoreCase)) {
                return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_USER_SID_DRIFT'; Message = 'Process UserSid drift detected.' }
            }
        }
        $wTitle = [string](Get-SafeProp $probe 'WindowTitle' '')
        if ($AllowedTitles.Count -gt 0 -and -not ($AllowedTitles -contains $wTitle)) {
            return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_WINDOW_TITLE_MISMATCH'; Message = 'Window title does not match allowlist.' }
        }
        return [PSCustomObject]@{ IsValid = $true; ExitCode = 0; ReasonCode = 'OK'; Message = 'Identity anchor verified.' }
    }

    # Live kernel-handle validation
    $proc = $anchor.Process
    if ($null -eq $proc -or $proc.HasExited) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_PROCESS_EXITED'; Message = 'Anchored WinForge process exited.' }
    }

    $hwnd = [IntPtr]$anchor.MainHwnd
    if ($hwnd -eq [IntPtr]::Zero -or -not [WinForge.UIAcceptance.NativeWindow]::IsWindow($hwnd)) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_HWND_INVALID'; Message = 'Main HWND invalid.' }
    }

    $winSnap = [WinForge.UIAcceptance.NativeWindow]::GetWindowSnapshot($hwnd)
    if ($winSnap.ProcessId -ne $anchor.Pid) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_HWND_PID_MISMATCH'; Message = 'Main HWND PID mismatch.' }
    }
    if (-not ($AllowedTitles -contains $winSnap.WindowText)) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_WINDOW_TITLE_MISMATCH'; Message = 'Main window title not allowlisted.' }
    }

    $curTok = [WinForge.UIAcceptance.NativeSecurity]::InspectProcessHandle($proc.Handle)
    $tc = Test-TokenMediumNonElevated -TokenInfo $curTok
    if (-not $tc.IsSafe) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_TOKEN_DRIFT_' + $tc.ReasonCode; Message = $tc.Message }
    }
    if ($curTok.StartTimeUtc -ne $anchor.StartTimeUtc -or
        -not [string]::Equals($curTok.ImagePath, $anchor.ImagePath, [System.StringComparison]::OrdinalIgnoreCase) -or
        -not [string]::Equals($curTok.UserSid, $anchor.UserSid, [System.StringComparison]::OrdinalIgnoreCase)) {
        return [PSCustomObject]@{ IsValid = $false; ExitCode = 10; ReasonCode = 'H05_HANDLE_IDENTITY_DRIFT'; Message = 'Process identity properties drifted.' }
    }

    return [PSCustomObject]@{ IsValid = $true; ExitCode = 0; ReasonCode = 'OK'; Message = 'Live identity anchor verified.' }
}

function Test-UnexpectedChildProcesses {
    param([Parameter(Mandatory)][object]$Session)

    $anchor = $Session.ProcessAnchor
    if ($null -eq $anchor) {
        return [PSCustomObject]@{ IsClean = $true; ExitCode = 0; ReasonCode = 'OK'; Children = @() }
    }

    $children = @()
    if ((Test-HasProp $Session.Transport 'QueryChildProcesses') -and $null -ne $Session.Transport.QueryChildProcesses) {
        try {
            $children = @(& $Session.Transport.QueryChildProcesses $anchor.Pid $anchor.StartTimeUtc)
        }
        catch {
            return [PSCustomObject]@{ IsClean = $false; ExitCode = 10; ReasonCode = 'H05_CHILD_QUERY_FAILED'; Message = 'Child process monitoring query failed closed.'; Children = @() }
        }
    }
    else {
        try {
            $cutoff = $anchor.StartTimeUtc.AddSeconds(-1)
            $cim = @(Get-CimInstance -ClassName Win32_Process -Filter "ParentProcessId = $($anchor.Pid)" -OperationTimeoutSec 5 -ErrorAction Stop)
            $filtered = New-Object 'System.Collections.Generic.List[object]'
            foreach ($p in $cim) {
                $createdUtc = if ($null -ne $p.CreationDate) { $p.CreationDate.ToUniversalTime() } else { [DateTime]::UtcNow }
                if ($createdUtc -ge $cutoff) {
                    $leafName = [System.IO.Path]::GetFileName([string]$p.Name)
                    $filtered.Add([PSCustomObject]@{
                        Name           = $leafName
                        Pid            = [uint32]$p.ProcessId
                        CreationUtc    = $createdUtc.ToString('o')
                    })
                }
            }
            $children = @($filtered.ToArray())
        }
        catch {
            return [PSCustomObject]@{ IsClean = $false; ExitCode = 10; ReasonCode = 'H05_CHILD_QUERY_FAILED'; Message = 'WMI child process query failed closed.'; Children = @() }
        }
    }

    if ($children.Count -gt 0) {
        $maxListed = 5
        $listed = New-Object 'System.Collections.Generic.List[string]'
        $takeCount = [Math]::Min($children.Count, $maxListed)
        for ($ci = 0; $ci -lt $takeCount; $ci++) {
            $ch = $children[$ci]
            $rawName = [string](Get-SafeProp $ch 'Name' 'unknown')
            $leafOnly = [System.IO.Path]::GetFileName($rawName)
            if ([string]::IsNullOrWhiteSpace($leafOnly)) { $leafOnly = 'unknown' }
            $chPid = Get-SafeProp $ch 'Pid' 0
            $chUtc = [string](Get-SafeProp $ch 'CreationUtc' '')
            $listed.Add("$leafOnly(PID=$chPid,UTC=$chUtc)")
        }
        $summary = $listed -join '; '
        if ($children.Count -gt $maxListed) {
            $summary = "$summary (+$($children.Count - $maxListed) more)"
        }
        $sanitizedMsg = Format-BoundedSanitizedMessage -Text "Unexpected child process(es) spawned by anchored WinForge.exe: $summary (non-destructive abort; foreign/child processes not killed)."
        return [PSCustomObject]@{
            IsClean    = $false
            ExitCode   = 10
            ReasonCode = 'H05_UNEXPECTED_CHILD_PROCESS'
            Message    = $sanitizedMsg
            Children   = $children
        }
    }

    return [PSCustomObject]@{ IsClean = $true; ExitCode = 0; ReasonCode = 'OK'; Message = 'Zero child processes detected.'; Children = @() }
}

function Stop-OwnedWinForgeProcess {
    param([Parameter(Mandatory)][object]$Session)

    $anchor = $Session.ProcessAnchor
    if ($null -eq $anchor) { return }

    if ((Test-HasProp $Session.Transport 'StopWinForge') -and $null -ne $Session.Transport.StopWinForge) {
        & $Session.Transport.StopWinForge $anchor
        return
    }

    $proc = $anchor.Process
    if ($null -ne $proc) {
        try {
            if (-not $proc.HasExited) {
                [void]$proc.CloseMainWindow()
                if (-not $proc.WaitForExit(3000)) {
                    $proc.Kill()
                    [void]$proc.WaitForExit(3000)
                }
            }
        }
        catch { }
        finally {
            try { $proc.Dispose() } catch { }
        }
    }
}

function Test-ModalWindowState {
    param(
        [Parameter(Mandatory)][object]$Session,
        [ValidateSet('None', 'AwaitingImportDialog', 'ImportDialogActive', 'AwaitingDialogClose')]
        [string]$ExpectedState = 'None',
        [IntPtr]$ExpectedDialogHwnd = ([IntPtr]::Zero)
    )

    $anchor = $Session.ProcessAnchor
    $modals = @()
    $mainEnabled = $true

    if ((Test-HasProp $Session.Transport 'InspectModalState') -and $null -ne $Session.Transport.InspectModalState) {
        $probe = & $Session.Transport.InspectModalState $anchor
        $mainEnabled = [bool](Get-SafeProp $probe 'MainWindowEnabled' $true)
        $modals = @(Get-SafeProp $probe 'Dialogs' @())
        $hasUac = [bool](Get-SafeProp $probe 'ConsentExeDetected' $false)
        if ($hasUac) {
            return [PSCustomObject]@{
                IsSafe     = $false
                ExitCode   = 10
                ReasonCode = 'H03_UNEXPECTED_UAC_PROMPT'
                Message    = 'Unexpected UAC (consent.exe) detected; zero dismissal keys sent.'
                Dialog     = $null
            }
        }
    }
    elseif ($null -ne $anchor -and $anchor.MainHwnd -ne [IntPtr]::Zero) {
        # Live check for UAC consent.exe or WER WerFault.exe in current session
        try {
            $curSessionId = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
            foreach ($hazardProcName in @('consent', 'WerFault')) {
                $procs = [System.Diagnostics.Process]::GetProcessesByName($hazardProcName)
                try {
                    foreach ($hp in $procs) {
                        if ($hp.SessionId -eq $curSessionId) {
                            return [PSCustomObject]@{
                                IsSafe     = $false
                                ExitCode   = 10
                                ReasonCode = 'H03_UNEXPECTED_UAC_OR_WER_PROCESS'
                                Message    = "Unexpected $hazardProcName.exe detected in current session; zero dismissal keys sent."
                                Dialog     = $null
                            }
                        }
                    }
                }
                finally {
                    foreach ($hp in $procs) { try { $hp.Dispose() } catch { } }
                }
            }
        }
        catch { }

        $mainEnabled = [WinForge.UIAcceptance.NativeWindow]::IsWindowEnabled([IntPtr]$anchor.MainHwnd)
        $wins = [WinForge.UIAcceptance.NativeWindow]::EnumerateOwnedOrProcessWindows([uint32]$anchor.Pid, [IntPtr]$anchor.MainHwnd)
        $dlgList = New-Object 'System.Collections.Generic.List[object]'
        foreach ($w in $wins) {
            if ($w.Hwnd -ne [IntPtr]$anchor.MainHwnd -and ($w.ClassName -eq '#32770' -or ($w.OwnerHwnd -eq [IntPtr]$anchor.MainHwnd -and $w.IsVisible))) {
                $dlgList.Add($w)
            }
        }
        $modals = @($dlgList.ToArray())
    }

    if ($ExpectedState -eq 'None') {
        if (-not $mainEnabled) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_UNEXPECTED_MAIN_WINDOW_DISABLED'; Message = 'Main window unexpectedly disabled (WS_DISABLED); zero dismissal keys sent.'; Dialog = $null }
        }
        if ($modals.Count -gt 0) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_UNEXPECTED_MODAL_DIALOG'; Message = 'Unexpected modal dialog detected; zero dismissal keys sent.'; Dialog = $null }
        }
        return [PSCustomObject]@{ IsSafe = $true; ExitCode = 0; ReasonCode = 'OK'; Message = 'No modals active.'; Dialog = $null }
    }

    if ($ExpectedState -eq 'AwaitingImportDialog' -or $ExpectedState -eq 'ImportDialogActive') {
        if ($modals.Count -eq 0) {
            return [PSCustomObject]@{ IsSafe = $true; ExitCode = 0; ReasonCode = 'WAITING'; Message = 'Waiting for import dialog.'; Dialog = $null }
        }
        if ($modals.Count -gt 1) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_MULTIPLE_MODALS_DETECTED'; Message = 'Multiple owned modal dialogs detected.'; Dialog = $null }
        }
        $d = $modals[0]
        $isWin = [bool](Get-SafeProp $d 'IsValidWindow' $false)
        $dPid = [uint32](Get-SafeProp $d 'ProcessId' 0)
        $dOwner = [IntPtr](Get-SafeProp $d 'OwnerHwnd' ([IntPtr]::Zero))
        $dClass = [string](Get-SafeProp $d 'ClassName' '')
        $dTitle = [string](Get-SafeProp $d 'WindowText' '')

        if (-not $isWin) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_DIALOG_INVALID_HWND'; Message = 'Modal HWND is invalid.'; Dialog = $null }
        }
        if ($dPid -ne [uint32]$anchor.Pid) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_DIALOG_FOREIGN_PID'; Message = 'Modal dialog belongs to a foreign PID.'; Dialog = $null }
        }
        if ($dOwner -ne [IntPtr]$anchor.MainHwnd) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_DIALOG_WRONG_OWNER'; Message = 'Modal dialog GW_OWNER does not match anchored mainHwnd.'; Dialog = $null }
        }
        if ($dClass -cne '#32770') {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_DIALOG_WRONG_CLASS'; Message = 'Modal dialog class is not #32770.'; Dialog = $null }
        }
        if ($dTitle -cne 'Import Offline Application Inventory') {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_DIALOG_WRONG_TITLE'; Message = 'Modal dialog title does not match expected Import dialog.' ; Dialog = $null }
        }
        return [PSCustomObject]@{ IsSafe = $true; ExitCode = 0; ReasonCode = 'IMPORT_DIALOG_VERIFIED'; Message = 'All 5 #32770 invariants verified.'; Dialog = $d }
    }

    if ($ExpectedState -eq 'AwaitingDialogClose') {
        if ($modals.Count -eq 0 -and $mainEnabled) {
            return [PSCustomObject]@{ IsSafe = $true; ExitCode = 0; ReasonCode = 'DIALOG_CLOSED'; Message = 'Import dialog closed and main window re-enabled.'; Dialog = $null }
        }
        if ($modals.Count -gt 1) {
            return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_UNEXPECTED_MODAL_DURING_CLOSE'; Message = 'Multiple modal dialogs appeared during dialog close; zero dismissal keys sent.'; Dialog = $null }
        }
        if ($modals.Count -eq 1) {
            $d = $modals[0]
            $dHwnd = [IntPtr](Get-SafeProp $d 'Hwnd' ([IntPtr]::Zero))
            $isWin = [bool](Get-SafeProp $d 'IsValidWindow' $false)
            $dPid = [uint32](Get-SafeProp $d 'ProcessId' 0)
            $dOwner = [IntPtr](Get-SafeProp $d 'OwnerHwnd' ([IntPtr]::Zero))
            $dClass = [string](Get-SafeProp $d 'ClassName' '')
            $dTitle = [string](Get-SafeProp $d 'WindowText' '')
            $matchesExpected = $isWin -and
                ($ExpectedDialogHwnd -eq [IntPtr]::Zero -or $dHwnd -eq $ExpectedDialogHwnd) -and
                ($dPid -eq [uint32]$anchor.Pid) -and
                ($dOwner -eq [IntPtr]$anchor.MainHwnd) -and
                ($dClass -ceq '#32770') -and
                ($dTitle -ceq 'Import Offline Application Inventory')
            if (-not $matchesExpected) {
                return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_UNEXPECTED_MODAL_DURING_CLOSE'; Message = 'Unexpected or mismatched modal appeared during AwaitingDialogClose; zero dismissal keys sent.'; Dialog = $null }
            }
        }
        return [PSCustomObject]@{ IsSafe = $true; ExitCode = 0; ReasonCode = 'WAITING'; Message = 'Waiting for import dialog to close.'; Dialog = $null }
    }

    return [PSCustomObject]@{ IsSafe = $false; ExitCode = 10; ReasonCode = 'H03_INVALID_MODAL_STATE'; Message = 'Unknown modal state.'; Dialog = $null }
}

# ============================================================================
# WinApp CLI Bounded Transport Wrapper (SA03 / SA05)
# ============================================================================
function Invoke-WinAppCliBounded {
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][AllowEmptyString()][string[]]$Arguments,
        [string]$Verb = '',
        [string]$TargetAutomationId = '',
        [switch]$ExpectJson
    )

    # Reject prohibited CLI verbs/flags immediately (including =value forms & disallowed input verbs)
    $disallowedVerbs = @('click', 'send-keys', 'drag', 'touch', 'pen', 'record')
    if ($Arguments.Length -ge 2 -and $Arguments[0] -ceq 'ui' -and ($disallowedVerbs -contains $Arguments[1].ToLowerInvariant())) {
        return [PSCustomObject]@{
            Success    = $false
            ExitCode   = 10
            ReasonCode = 'SA03_PROHIBITED_CLI_VERB'
            Message    = "Prohibited WinApp CLI verb rejected: $($Arguments[1])"
            Json       = $null
            DurationMs = 0
        }
    }
    foreach ($arg in $Arguments) {
        if ($arg -match '^(--capture-screen|--wheel|--wheel-horizontal|--at)($|=)') {
            return [PSCustomObject]@{
                Success    = $false
                ExitCode   = 10
                ReasonCode = 'SA03_PROHIBITED_CLI_FLAG'
                Message    = "Prohibited WinApp CLI flag rejected: $arg"
                Json       = $null
                DurationMs = 0
            }
        }
    }

    $cmdIndex = $Session.CommandLog.Count + 1
    $timeoutMs = [int]$Session.Config.TimeoutSeconds * 1000

    $rawResult = $null
    if ((Test-HasProp $Session.Transport 'InvokeWinApp') -and $null -ne $Session.Transport.InvokeWinApp) {
        $rawResult = & $Session.Transport.InvokeWinApp $Arguments $timeoutMs
    }
    else {
        # Live execution path
        $script:LiveWinAppProcessStartCount++
        $sys32 = Join-Path $env:SystemRoot 'System32'
        $envOverrides = New-Object 'System.Collections.Generic.Dictionary[string,string]'
        if (-not [string]::IsNullOrEmpty($Session.WorkflowId)) {
            $envOverrides['WINAPP_UI_WORKFLOW_ID'] = $Session.WorkflowId
        }
        $procRes = [WinForge.UIAcceptance.BoundedProcessRunner]::RunProcessBounded(
            $Session.WinAppPath,
            $Arguments,
            $sys32,
            $envOverrides,
            $timeoutMs,
            [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxStdoutBytes,
            [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxStderrBytes,
            [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxAggregateBytes)
        $rawResult = [PSCustomObject]@{
            ExitCode          = $procRes.ExitCode
            Stdout            = $procRes.StdoutText
            Stderr            = $procRes.StderrText
            TotalStdoutBytes  = $procRes.TotalStdoutBytes
            TotalStderrBytes  = $procRes.TotalStderrBytes
            StdoutExceeded    = $procRes.StdoutExceeded
            StderrExceeded    = $procRes.StderrExceeded
            AggregateExceeded = $procRes.AggregateExceeded
            TimedOut          = $procRes.TimedOut
            DrainCompleted    = $procRes.DrainCompleted
            DurationMs        = $procRes.DurationMs
        }
    }

    $exitCode = [int](Get-SafeProp $rawResult 'ExitCode' -1)
    $stdout = [string](Get-SafeProp $rawResult 'Stdout' '')
    $stderr = [string](Get-SafeProp $rawResult 'Stderr' '')
    $stdoutBytes = [long](Get-SafeProp $rawResult 'TotalStdoutBytes' ([System.Text.Encoding]::UTF8.GetByteCount($stdout)))
    $stderrBytes = [long](Get-SafeProp $rawResult 'TotalStderrBytes' ([System.Text.Encoding]::UTF8.GetByteCount($stderr)))
    $stdoutExceeded = [bool](Get-SafeProp $rawResult 'StdoutExceeded' ($stdoutBytes -gt [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxStdoutBytes))
    $stderrExceeded = [bool](Get-SafeProp $rawResult 'StderrExceeded' ($stderrBytes -gt [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxStderrBytes))
    $aggExceeded = [bool](Get-SafeProp $rawResult 'AggregateExceeded' (($stdoutBytes + $stderrBytes) -gt [WinForge.UIAcceptance.BoundedProcessRunner]::DefaultMaxAggregateBytes))
    $timedOut = [bool](Get-SafeProp $rawResult 'TimedOut' $false)
    $drainCompleted = [bool](Get-SafeProp $rawResult 'DrainCompleted' $true)
    $durationMs = [long](Get-SafeProp $rawResult 'DurationMs' 0)

    $reason = 'OK'
    $success = $true
    $parsedJson = $null

    if ($timedOut) {
        $success = $false
        $reason = 'CLI_TIMEOUT'
    }
    elseif (-not $drainCompleted) {
        $success = $false
        $reason = 'CLI_STREAM_DRAIN_INCOMPLETE'
    }
    elseif ($stdoutExceeded) {
        $success = $false
        $reason = 'CLI_STDOUT_OVERSIZE'
    }
    elseif ($stderrExceeded) {
        $success = $false
        $reason = 'CLI_STDERR_OVERSIZE'
    }
    elseif ($aggExceeded) {
        $success = $false
        $reason = 'CLI_AGGREGATE_OVERSIZE'
    }
    elseif ($exitCode -ne 0) {
        $success = $false
        if ($stderr -match 'ambiguous_selector') {
            $reason = 'AMBIGUOUS_SELECTOR'
        }
        elseif ($stderr -match 'element_not_found') {
            $reason = 'ELEMENT_NOT_FOUND'
        }
        else {
            $reason = 'CLI_NONZERO_EXIT'
        }
    }
    elseif ($ExpectJson) {
        if ([string]::IsNullOrWhiteSpace($stdout)) {
            $success = $false
            $reason = 'CLI_EMPTY_JSON'
        }
        else {
            try {
                $parsedJson = ConvertFrom-Json -InputObject $stdout -ErrorAction Stop
            }
            catch {
                $success = $false
                $reason = 'CLI_MALFORMED_JSON'
            }
        }
    }

    # H02: Persist sanitized command metadata ONLY — ZERO raw stdout/stderr!
    $Session.CommandLog.Add([ordered]@{
        commandIndex       = $cmdIndex
        verb               = $Verb
        targetAutomationId = $TargetAutomationId
        exitCode           = $exitCode
        durationMs         = $durationMs
        status             = if ($success) { 'OK' } else { $reason }
    })

    return [PSCustomObject]@{
        Success    = $success
        ExitCode   = if ($success) { 0 } else { 1 }
        CliExit    = $exitCode
        ReasonCode = $reason
        Message    = if ($success) { 'OK' } else { ConvertTo-SanitizedEvidenceText -InputText ("CLI failed ($reason): $stderr") }
        Json       = $parsedJson
        DurationMs = $durationMs
    }
}

# ============================================================================
# Pure Geometry, DPI, Resize & Scroll Contracts (H08 / SA09)
# ============================================================================
function Convert-DipToPhysicalPx {
    param(
        [double]$Dip,
        [double]$Scale
    )
    return [int][Math]::Round($Dip * $Scale, [System.MidpointRounding]::AwayFromZero)
}

function Convert-PhysicalPxToDip {
    param(
        [double]$PhysicalPx,
        [double]$Scale
    )
    if ($Scale -le 0) { return 0.0 }
    return [Math]::Round($PhysicalPx / $Scale, 2)
}

function Get-DpiTolerancePx {
    param([double]$Scale)
    if ($Scale -le 1.0) { return 2 }
    return [int][Math]::Ceiling($Scale * 2.0)
}

function Test-GeometryDpiTrust {
    param([Parameter(Mandatory)][object]$Snapshot)

    $dpi = [uint32](Get-SafeProp $Snapshot 'WindowDpi' 0)
    $targetAw = [string](Get-SafeProp $Snapshot 'TargetWindowAwareness' 'Unknown')
    $threadAw = [string](Get-SafeProp $Snapshot 'AcquisitionThreadAwareness' 'Unknown')
    $hasDwm = [bool](Get-SafeProp $Snapshot 'HasDwmRect' $false)
    $winRect = Get-SafeProp $Snapshot 'WindowRect' $null
    $dwmRect = Get-SafeProp $Snapshot 'DwmExtendedFrameRect' $null
    $cliRect = Get-SafeProp $Snapshot 'ClientRectScreen' $null

    if ($dpi -lt 96 -or $dpi -gt 960) {
        return [PSCustomObject]@{ DpiTrust = 'UNVERIFIED'; ReasonCode = 'DPI_CONTEXT_UNCERTAIN'; Message = "Invalid WindowDpi ($dpi)." }
    }
    if ($targetAw -ne 'SystemAware' -and $targetAw -ne 'PerMonitorAware') {
        return [PSCustomObject]@{ DpiTrust = 'UNVERIFIED'; ReasonCode = 'DPI_CONTEXT_UNCERTAIN'; Message = "Target window DPI awareness '$targetAw' is untrusted/virtualized." }
    }
    if ($threadAw -ne 'PerMonitorAware') {
        return [PSCustomObject]@{ DpiTrust = 'UNVERIFIED'; ReasonCode = 'DPI_CONTEXT_UNCERTAIN'; Message = "Acquisition thread DPI awareness '$threadAw' is not PerMonitorAware." }
    }
    if (-not $hasDwm -or $null -eq $dwmRect -or [int](Get-SafeProp $dwmRect 'Width' 0) -le 0 -or [int](Get-SafeProp $dwmRect 'Height' 0) -le 0) {
        return [PSCustomObject]@{ DpiTrust = 'UNVERIFIED'; ReasonCode = 'DPI_CONTEXT_UNCERTAIN'; Message = 'DWM extended frame bounds unavailable or invalid.' }
    }
    if ($null -eq $winRect -or [int](Get-SafeProp $winRect 'Width' 0) -le 0 -or [int](Get-SafeProp $winRect 'Height' 0) -le 0) {
        return [PSCustomObject]@{ DpiTrust = 'UNVERIFIED'; ReasonCode = 'DPI_CONTEXT_UNCERTAIN'; Message = 'WindowRect unavailable or zero-sized.' }
    }
    if ($null -eq $cliRect -or [int](Get-SafeProp $cliRect 'Width' 0) -le 0 -or [int](Get-SafeProp $cliRect 'Height' 0) -le 0) {
        return [PSCustomObject]@{ DpiTrust = 'UNVERIFIED'; ReasonCode = 'DPI_CONTEXT_UNCERTAIN'; Message = 'ClientRectScreen unavailable or zero-sized.' }
    }

    return [PSCustomObject]@{
        DpiTrust   = 'VERIFIED'
        ReasonCode = 'OK'
        Message    = 'DPI and DWM geometry context verified.'
        Scale      = ([double]$dpi / 96.0)
    }
}

function Get-EffectiveClipViewport {
    param(
        [Parameter(Mandatory)][object]$ViewportRect,
        [object]$ClientRect = $null
    )
    $vL = [int](Get-SafeProp $ViewportRect 'Left' 0)
    $vT = [int](Get-SafeProp $ViewportRect 'Top' 0)
    $vR = [int](Get-SafeProp $ViewportRect 'Right' ($vL + [int](Get-SafeProp $ViewportRect 'Width' 0)))
    $vB = [int](Get-SafeProp $ViewportRect 'Bottom' ($vT + [int](Get-SafeProp $ViewportRect 'Height' 0)))

    if ($null -ne $ClientRect) {
        $cL = [int](Get-SafeProp $ClientRect 'Left' 0)
        $cT = [int](Get-SafeProp $ClientRect 'Top' 0)
        $cR = [int](Get-SafeProp $ClientRect 'Right' ($cL + [int](Get-SafeProp $ClientRect 'Width' 0)))
        $cB = [int](Get-SafeProp $ClientRect 'Bottom' ($cT + [int](Get-SafeProp $ClientRect 'Height' 0)))
        $vL = [Math]::Max($vL, $cL)
        $vT = [Math]::Max($vT, $cT)
        $vR = [Math]::Min($vR, $cR)
        $vB = [Math]::Min($vB, $cB)
    }

    $w = $vR - $vL
    $h = $vB - $vT
    return [PSCustomObject]@{
        IsValid = ($w -gt 0 -and $h -gt 0)
        Left    = $vL
        Top     = $vT
        Right   = $vR
        Bottom  = $vB
        Width   = $w
        Height  = $h
    }
}

function Test-RectWithinViewport {
    param(
        [Parameter(Mandatory)][object]$ElementRect,
        [Parameter(Mandatory)][object]$ViewportRect,
        [int]$TolerancePx = 2
    )
    $eL = [int](Get-SafeProp $ElementRect 'Left' 0)
    $eT = [int](Get-SafeProp $ElementRect 'Top' 0)
    $eR = [int](Get-SafeProp $ElementRect 'Right' ($eL + [int](Get-SafeProp $ElementRect 'Width' 0)))
    $eB = [int](Get-SafeProp $ElementRect 'Bottom' ($eT + [int](Get-SafeProp $ElementRect 'Height' 0)))
    $eW = $eR - $eL
    $eH = $eB - $eT

    $vL = [int](Get-SafeProp $ViewportRect 'Left' 0)
    $vT = [int](Get-SafeProp $ViewportRect 'Top' 0)
    $vR = [int](Get-SafeProp $ViewportRect 'Right' ($vL + [int](Get-SafeProp $ViewportRect 'Width' 0)))
    $vB = [int](Get-SafeProp $ViewportRect 'Bottom' ($vT + [int](Get-SafeProp $ViewportRect 'Height' 0)))
    $vW = $vR - $vL
    $vH = $vB - $vT

    if ($eW -le 0 -or $eH -le 0 -or $vW -le 0 -or $vH -le 0) {
        return [PSCustomObject]@{
            ValidBounds    = $false
            WithinViewport = $false
            ReasonCode     = 'INVALID_BOUNDS'
        }
    }

    $within = ($eL -ge ($vL - $TolerancePx)) -and
              ($eT -ge ($vT - $TolerancePx)) -and
              ($eR -le ($vR + $TolerancePx)) -and
              ($eB -le ($vB + $TolerancePx))

    return [PSCustomObject]@{
        ValidBounds    = $true
        WithinViewport = $within
        ReasonCode     = if ($within) { 'WITHIN_VIEWPORT' } else { 'OUTSIDE_VIEWPORT' }
    }
}

function Test-ResizeContract {
    param(
        [Parameter(Mandatory)][int]$RequestedDipWidth,
        [Parameter(Mandatory)][int]$RequestedDipHeight,
        [Parameter(Mandatory)][object]$Snapshot,
        [int]$MinDipWidth = 900,
        [int]$MinDipHeight = 600,
        [switch]$Maximize
    )

    $trust = Test-GeometryDpiTrust -Snapshot $Snapshot
    $dpi = [uint32](Get-SafeProp $Snapshot 'WindowDpi' 0)
    $scale = if ($dpi -ge 96) { [double]$dpi / 96.0 } else { 0.0 }
    $tolPx = if ($scale -gt 0) { Get-DpiTolerancePx -Scale $scale } else { 2 }

    $reqPxW = if ($scale -gt 0) { Convert-DipToPhysicalPx -Dip $RequestedDipWidth -Scale $scale } else { 0 }
    $reqPxH = if ($scale -gt 0) { Convert-DipToPhysicalPx -Dip $RequestedDipHeight -Scale $scale } else { 0 }

    $expectedClamped = (-not $Maximize) -and (($RequestedDipWidth -lt $MinDipWidth) -or ($RequestedDipHeight -lt $MinDipHeight))
    $targetDipW = [Math]::Max($RequestedDipWidth, $MinDipWidth)
    $targetDipH = [Math]::Max($RequestedDipHeight, $MinDipHeight)
    $expPxW = if ($scale -gt 0) { Convert-DipToPhysicalPx -Dip $targetDipW -Scale $scale } else { 0 }
    $expPxH = if ($scale -gt 0) { Convert-DipToPhysicalPx -Dip $targetDipH -Scale $scale } else { 0 }

    $winRect = Get-SafeProp $Snapshot 'WindowRect' $null
    $dwmRect = Get-SafeProp $Snapshot 'DwmExtendedFrameRect' $null
    $cliRect = Get-SafeProp $Snapshot 'ClientRectScreen' $null
    $actualW = if ($null -ne $winRect) { [int](Get-SafeProp $winRect 'Width' 0) } else { 0 }
    $actualH = if ($null -ne $winRect) { [int](Get-SafeProp $winRect 'Height' 0) } else { 0 }

    $osClamped = (-not $Maximize) -and ($scale -gt 0) -and (($actualW -gt ($reqPxW + $tolPx)) -or ($actualH -gt ($reqPxH + $tolPx)))

    $achieved = $false
    $reason = 'OK'
    if ($trust.DpiTrust -ne 'VERIFIED') {
        $achieved = $false
        $reason = 'DPI_CONTEXT_UNCERTAIN'
    }
    elseif ($Maximize) {
        $ws = [string](Get-SafeProp $Snapshot 'WindowState' '')
        $achieved = ($ws -eq 'Maximized')
        if (-not $achieved) { $reason = 'MAXIMIZE_STATE_MISMATCH' }
    }
    else {
        $dw = [Math]::Abs($actualW - $expPxW)
        $dh = [Math]::Abs($actualH - $expPxH)
        if ($dw -le $tolPx -and $dh -le $tolPx) {
            $achieved = $true
            $reason = if ($expectedClamped) { 'EXPECTED_CLAMPED' } else { 'EXACT_MATCH' }
        }
        else {
            $achieved = $false
            $reason = 'SIZE_MISMATCH'
        }
    }

    return [PSCustomObject]@{
        requestedDip               = [ordered]@{ width = $RequestedDipWidth; height = $RequestedDipHeight }
        requestedPhysicalPx        = [ordered]@{ width = $reqPxW; height = $reqPxH }
        actualWindowRectPx         = $winRect
        actualVisibleFramePx       = $dwmRect
        actualClientViewportPx     = $cliRect
        windowDpi                  = $dpi
        scale                      = $scale
        targetWindowAwareness      = [string](Get-SafeProp $Snapshot 'TargetWindowAwareness' 'Unknown')
        acquisitionThreadAwareness = [string](Get-SafeProp $Snapshot 'AcquisitionThreadAwareness' 'Unknown')
        dpiTrust                   = $trust.DpiTrust
        windowState                = [string](Get-SafeProp $Snapshot 'WindowState' 'Unknown')
        osClamped                  = $osClamped
        expectedClamped            = $expectedClamped
        tolerancePx                = $tolPx
        achievedMatchesContract    = $achieved
        reasonCode                 = $reason
    }
}

function Test-ScrollReachability {
    param(
        [Parameter(Mandatory)][object]$BeforeRect,
        [Parameter(Mandatory)][object]$AfterRect,
        [Parameter(Mandatory)][object]$ViewportRect,
        [Parameter(Mandatory)][object]$DpiSnapshot,
        [bool]$AfterIsOffscreen = $false
    )

    $trust = Test-GeometryDpiTrust -Snapshot $DpiSnapshot
    if ($trust.DpiTrust -ne 'VERIFIED') {
        return [PSCustomObject]@{
            Passed     = $false
            ReasonCode = 'DPI_CONTEXT_UNCERTAIN'
            Message    = $trust.Message
            DeltaY     = 0
        }
    }

    $tolPx = Get-DpiTolerancePx -Scale $trust.Scale
    $beforeCheck = Test-RectWithinViewport -ElementRect $BeforeRect -ViewportRect $ViewportRect -TolerancePx $tolPx
    if (-not $beforeCheck.ValidBounds) {
        return [PSCustomObject]@{ Passed = $false; ReasonCode = 'INVALID_BOUNDS'; Message = 'Zero-sized before target or viewport rect.'; DeltaY = 0 }
    }
    if ($beforeCheck.WithinViewport) {
        return [PSCustomObject]@{ Passed = $false; ReasonCode = 'ALREADY_VISIBLE'; Message = 'Target was already inside viewport before scrolling.'; DeltaY = 0 }
    }

    $afterCheck = Test-RectWithinViewport -ElementRect $AfterRect -ViewportRect $ViewportRect -TolerancePx $tolPx
    if (-not $afterCheck.ValidBounds) {
        return [PSCustomObject]@{ Passed = $false; ReasonCode = 'INVALID_BOUNDS'; Message = 'Zero-sized after target rect.'; DeltaY = 0 }
    }

    $deltaY = [Math]::Abs([int](Get-SafeProp $AfterRect 'Top' 0) - [int](Get-SafeProp $BeforeRect 'Top' 0))
    if ($deltaY -le $tolPx) {
        return [PSCustomObject]@{ Passed = $false; ReasonCode = 'SCROLL_NO_MOVEMENT'; Message = "Target Y delta ($deltaY px) did not exceed tolerance ($tolPx px)."; DeltaY = $deltaY }
    }
    if (-not $afterCheck.WithinViewport -or $AfterIsOffscreen) {
        return [PSCustomObject]@{ Passed = $false; ReasonCode = 'TARGET_NOT_REACHED'; Message = 'Target did not enter visible viewport or remains offscreen.'; DeltaY = $deltaY }
    }

    return [PSCustomObject]@{
        Passed               = $true
        ReasonCode           = 'OK'
        Message              = 'Scroll reachability and movement verified.'
        DeltaY               = $deltaY
        BeforeWithinViewport = $false
        AfterWithinViewport  = $true
    }
}

function Test-NestedScrollBoundaryForwarding {
    param(
        [Parameter(Mandatory)][double]$InnerBeforeOffset,
        [Parameter(Mandatory)][double]$InnerAfterOffset,
        [Parameter(Mandatory)][double]$InnerScrollableHeight,
        [Parameter(Mandatory)][double]$OuterBeforeOffset,
        [Parameter(Mandatory)][double]$OuterAfterOffset,
        [Parameter(Mandatory)][bool]$OuterTargetReached,
        [double]$TolerancePx = 2.0
    )

    $innerAtBoundaryBefore = ([Math]::Abs($InnerScrollableHeight - $InnerBeforeOffset) -le $TolerancePx)
    $innerStableAtBoundary = ([Math]::Abs($InnerScrollableHeight - $InnerAfterOffset) -le $TolerancePx)
    $outerDelta = [Math]::Abs($OuterAfterOffset - $OuterBeforeOffset)
    $outerMoved = ($outerDelta -gt $TolerancePx)

    if (-not ($innerAtBoundaryBefore -and $innerStableAtBoundary)) {
        return [PSCustomObject]@{
            Passed     = $false
            ReasonCode = 'NESTED_SCROLL_INNER_BOUNDARY_UNSTABLE'
            Message    = 'Inner scroll container did not stably hold its scroll boundary during forwarding.'
            OuterDelta = $outerDelta
        }
    }
    if (-not $outerMoved) {
        return [PSCustomObject]@{
            Passed     = $false
            ReasonCode = 'NESTED_SCROLL_OUTER_NO_MOVEMENT'
            Message    = 'Final element position alone is insufficient without proven outer container scroll movement.'
            OuterDelta = $outerDelta
        }
    }
    if (-not $OuterTargetReached) {
        return [PSCustomObject]@{
            Passed     = $false
            ReasonCode = 'NESTED_SCROLL_TARGET_NOT_REACHED'
            Message    = 'Outer target did not reach viewport after boundary forwarding.'
            OuterDelta = $outerDelta
        }
    }

    return [PSCustomObject]@{
        Passed     = $true
        ReasonCode = 'OK'
        Message    = 'Nested scroll boundary forwarding verified.'
        OuterDelta = $outerDelta
    }
}

function Get-Win32WindowGeometrySnapshot {
    param([Parameter(Mandatory)][object]$Session)

    if ((Test-HasProp $Session.Transport 'GetWindowGeometry') -and $null -ne $Session.Transport.GetWindowGeometry) {
        return (& $Session.Transport.GetWindowGeometry $Session.ProcessAnchor)
    }
    return [WinForge.UIAcceptance.NativeWindow]::GetWindowSnapshot([IntPtr]$Session.ProcessAnchor.MainHwnd)
}

function Set-Win32WindowBounds {
    param(
        [Parameter(Mandatory)][object]$Session,
        [int]$X = 50,
        [int]$Y = 50,
        [Parameter(Mandatory)][int]$WidthPx,
        [Parameter(Mandatory)][int]$HeightPx,
        [switch]$Maximize
    )

    if ((Test-HasProp $Session.Transport 'SetWindowBounds') -and $null -ne $Session.Transport.SetWindowBounds) {
        return (& $Session.Transport.SetWindowBounds $Session.ProcessAnchor $X $Y $WidthPx $HeightPx ([bool]$Maximize))
    }
    return [WinForge.UIAcceptance.NativeWindow]::SetWindowBoundsPmV2([IntPtr]$Session.ProcessAnchor.MainHwnd, $X, $Y, $WidthPx, $HeightPx, [bool]$Maximize)
}

# ============================================================================
# Evidence Bundle & Verified ZIP Writer (H02 / SA04 / SA05)
# ============================================================================
function Test-VerifiedEvidenceZip {
    param(
        [Parameter(Mandatory)][string]$ZipPath,
        [Parameter(Mandatory)][object[]]$ExpectedShareableFiles,
        [string]$ZipSha256Path = $null
    )

    if (-not [System.IO.File]::Exists($ZipPath)) {
        return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_MISSING'; Message = 'ZIP archive does not exist.' }
    }

    $zipMeta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($ZipPath)
    if (-not $zipMeta.Exists -or $zipMeta.IsReparsePoint -or $zipMeta.EndOfFile -gt (50 * 1024 * 1024)) {
        return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_UNSAFE_OR_OVERSIZE'; Message = 'ZIP archive is unsafe or exceeds 50 MiB cap.' }
    }

    if (-not [string]::IsNullOrWhiteSpace($ZipSha256Path)) {
        if (-not [System.IO.File]::Exists($ZipSha256Path)) {
            return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_SHA256_FILE_MISSING'; Message = '.zip.sha256 sidecar missing.' }
        }
        $sidecarText = [System.IO.File]::ReadAllText($ZipSha256Path, (New-Object System.Text.UTF8Encoding($false))).Trim()
        $expectedZipSha = ($sidecarText -split '\s+')[0]
        $actualZipSha = Get-FileSha256Hex -Path $ZipPath
        if (-not [string]::Equals($actualZipSha, $expectedZipSha, [System.StringComparison]::OrdinalIgnoreCase)) {
            return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_SHA256_MISMATCH'; Message = 'ZIP archive SHA-256 does not match .zip.sha256 sidecar.' }
        }
    }

    $expectedMap = @{}
    foreach ($ef in @($ExpectedShareableFiles)) {
        $rel = ([string](Get-SafeProp $ef 'relativePath' '')).Replace('\', '/')
        $expectedMap[$rel] = @{
            byteLength = [long](Get-SafeProp $ef 'byteLength' -1)
            sha256     = ([string](Get-SafeProp $ef 'sha256' '')).ToUpperInvariant()
        }
    }

    $archive = $null
    try {
        $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
        if ($archive.Entries.Count -gt 200) {
            return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_ENTRY_COUNT_EXCEEDED'; Message = 'ZIP archive exceeds 200 entries.' }
        }

        $seen = @{}
        $seenLower = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
        $maxArchiveDecompressed = 50L * 1024L * 1024L
        $totalDecompressed = 0L

        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            if ($name.Contains('\') -or $name.StartsWith('/') -or $name.Contains('..') -or $name.Contains(':')) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_ENTRY_PATH_UNSAFE'; Message = "Unsafe ZIP entry path: '$name'." }
            }
            if (-not $seenLower.Add($name)) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_DUPLICATE_ENTRY'; Message = "Duplicate case-insensitive ZIP entry detected: '$name'." }
            }

            # Reject Unix symlink mode (0xA000 in upper 16 bits) and Windows reparse attribute (0x400)
            $extAttr = [int]$entry.ExternalAttributes
            $unixMode = (($extAttr -shr 16) -band 0xF000)
            if ($unixMode -eq 0xA000 -or (($extAttr -band 0x400) -ne 0)) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_UNSAFE_ENTRY_ATTRIBUTES'; Message = "Unsafe symlink/reparse attribute on ZIP entry: '$name'." }
            }

            if ($name.StartsWith('local-visual-review/', [System.StringComparison]::OrdinalIgnoreCase)) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_CONTAINS_LOCAL_ONLY_ARTIFACT'; Message = "Local-only artifact leaked into shareable ZIP: '$name'." }
            }
            if (-not $expectedMap.ContainsKey($name)) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_UNALLOWLISTED_ENTRY'; Message = "Unexpected unallowlisted ZIP entry: '$name'." }
            }

            $exp = $expectedMap[$name]
            if ([long]$entry.Length -ne $exp.byteLength) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_ENTRY_SIZE_MISMATCH'; Message = "ZIP entry length mismatch for '$name'." }
            }

            # Bounded decompressed stream hash (never trust header entry.Length alone!)
            $entryBytesRead = 0L
            $actualHash = $null
            $sha = [System.Security.Cryptography.SHA256]::Create()
            $entryStream = $entry.Open()
            try {
                $buf = New-Object byte[] 8192
                while ($true) {
                    $n = $entryStream.Read($buf, 0, $buf.Length)
                    if ($n -le 0) { break }
                    $entryBytesRead += $n
                    $totalDecompressed += $n
                    if ($totalDecompressed -gt $maxArchiveDecompressed) {
                        return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_DECOMPRESSED_SIZE_EXCEEDED'; Message = 'Archive decompressed size exceeded 50 MiB cap.' }
                    }
                    if ($entryBytesRead -gt $exp.byteLength) {
                        return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_ENTRY_SIZE_MISMATCH'; Message = "Decompressed bytes exceeded expected length for '$name'." }
                    }
                    [void]$sha.TransformBlock($buf, 0, $n, $null, 0)
                }
                [void]$sha.TransformFinalBlock($buf, 0, 0)
                $actualHash = ([System.BitConverter]::ToString($sha.Hash) -replace '-', '').ToUpperInvariant()
            }
            finally {
                $entryStream.Dispose()
                $sha.Dispose()
            }

            if ($entryBytesRead -ne $exp.byteLength) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_ENTRY_SIZE_MISMATCH'; Message = "Decompressed byte count mismatch for '$name'." }
            }
            if (-not [string]::Equals($actualHash, $exp.sha256, [System.StringComparison]::OrdinalIgnoreCase)) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_ENTRY_HASH_MISMATCH'; Message = "ZIP entry content hash mismatch for '$name'." }
            }
            $seen[$name] = $true
        }

        foreach ($k in $expectedMap.Keys) {
            if (-not $seen.ContainsKey($k)) {
                return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_MISSING_ALLOWLISTED_ENTRY'; Message = "Expected allowlisted entry missing from ZIP: '$k'." }
            }
        }
    }
    catch {
        return [PSCustomObject]@{ IsValid = $false; ReasonCode = 'ZIP_READ_ERROR'; Message = "ZIP verification failed: $($_.Exception.Message)" }
    }
    finally {
        if ($null -ne $archive) { $archive.Dispose() }
    }

    return [PSCustomObject]@{ IsValid = $true; ReasonCode = 'OK'; Message = 'ZIP archive allowlist and entry hashes verified.' }
}

function Write-AtomicEvidenceBundle {
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][object]$Outcome,
        [switch]$CreateZip,
        [string[]]$ForbiddenLeakLiterals = @()
    )

    $runDir = $Session.RunDirectory
    $writeHook = Get-SafeProp $Session.Transport 'WriteBytesHook' $null
    $zipHook = Get-SafeProp $Session.Transport 'CreateZipHook' $null

    $cleanupTmps = {
        param([string]$Dir)
        if ([System.IO.Directory]::Exists($Dir)) {
            $tmps = [System.IO.Directory]::GetFiles($Dir, '*.tmp', [System.IO.SearchOption]::AllDirectories)
            foreach ($t in $tmps) {
                try { [System.IO.File]::Delete($t) } catch { }
            }
        }
        $parentDir = [System.IO.Path]::GetDirectoryName($Dir)
        if (-not [string]::IsNullOrEmpty($parentDir) -and [System.IO.Directory]::Exists($parentDir)) {
            $zipTmps = [System.IO.Directory]::GetFiles($parentDir, "$($Session.RunId).zip*.tmp", [System.IO.SearchOption]::TopDirectoryOnly)
            foreach ($zt in $zipTmps) {
                try { [System.IO.File]::Delete($zt) } catch { }
            }
        }
    }

    try {
        # SR HIGH-1 / CR MED-3: Unconditionally validate OutputRoot before creating any directory or file
        $outRootPath = [string](Get-SafeProp $Session.Config 'OutputRoot' '')
        $outRootCheck = Test-SafeCanonicalPath -Path $outRootPath -ExpectDirectory
        if (-not $outRootCheck.IsSafe) {
            throw "OUTPUT_ROOT_UNSAFE:$($outRootCheck.ReasonCode):$($outRootCheck.Message)"
        }

        if (-not [System.IO.Directory]::Exists($runDir)) {
            [void][System.IO.Directory]::CreateDirectory($runDir)
        }

        # 1. Build campaign-summary.json
        $summaryObj = [ordered]@{
            schemaVersion        = 1
            runId                = $Session.RunId
            executionMode        = $Session.ExecutionMode
            privacyMode          = $Session.Config.PrivacyMode
            campaignStatus       = $Outcome.CampaignStatus
            exitCode             = $Outcome.ExitCode
            g6AcceptanceComplete = $false
            humanReviewStatus    = $Outcome.HumanReviewStatus
            modules              = @($Outcome.ModuleSummaries)
            scenarios            = @($Session.Scenarios.ToArray())
            commands             = @($Session.CommandLog.ToArray())
            geometryRecords      = @($Session.GeometryRecords.ToArray())
            safetyEvents         = @($Session.SafetyEvents.ToArray())
        }
        $summaryJson = ConvertTo-Json -InputObject $summaryObj -Depth 12

        # 2. Build campaign-summary.csv (H02 exact CSV formula neutralization)
        $csvLines = New-Object 'System.Collections.Generic.List[string]'
        $csvLines.Add('ScenarioId,Module,State,Scope,Required,ReasonCode,Diagnostic,VisualArtifactRelativePath,DistributionScope,DurationMs')
        foreach ($sc in @($Session.Scenarios.ToArray())) {
            $row = @(
                (Format-CsvField $sc.ScenarioId),
                (Format-CsvField $sc.Module),
                (Format-CsvField $sc.State),
                (Format-CsvField $sc.Scope),
                (Format-CsvField ([string]$sc.Required)),
                (Format-CsvField $sc.ReasonCode),
                (Format-CsvField (ConvertTo-SanitizedEvidenceText -InputText $sc.Diagnostic)),
                (Format-CsvField $sc.VisualArtifactRelativePath),
                (Format-CsvField $sc.DistributionScope),
                (Format-CsvField ([string]$sc.DurationMs))
            ) -join ','
            $csvLines.Add($row)
        }
        $summaryCsv = ($csvLines -join "`r`n") + "`r`n"

        # 3. Build human-review-checklist.md
        $mdLines = New-Object 'System.Collections.Generic.List[string]'
        $mdLines.Add("# WinForge UI Acceptance Human Review Checklist ($($Session.RunId))")
        $mdLines.Add('')
        $mdLines.Add("- ExecutionMode: $($Session.ExecutionMode)")
        $mdLines.Add("- CampaignStatus: $($Outcome.CampaignStatus) (Exit $($Outcome.ExitCode))")
        $mdLines.Add("- HumanReviewStatus: $($Outcome.HumanReviewStatus)")
        $mdLines.Add('- G6AcceptanceComplete: false')
        $mdLines.Add('')
        $mdLines.Add('## Captured Screenshots Requiring Visual Sign-Off')
        $captured = @($Session.Scenarios.ToArray() | Where-Object { $_.State -eq 'CAPTURED' })
        if ($captured.Count -eq 0) {
            $mdLines.Add('- None')
        }
        else {
            foreach ($c in $captured) {
                $mdLines.Add("- [ ] $($c.ScenarioId) ($($c.Module)) — $($c.VisualArtifactRelativePath) [$($c.DistributionScope)]")
            }
        }
        $mdLines.Add('')
        $mdLines.Add('## Blocked / Not-Run Items')
        $nonPass = @($Session.Scenarios.ToArray() | Where-Object { $_.State -in @('BLOCKED', 'NOT_RUN', 'FAIL', 'GLOBAL_SAFETY_ABORT') })
        if ($nonPass.Count -eq 0) {
            $mdLines.Add('- None')
        }
        else {
            foreach ($np in $nonPass) {
                $mdLines.Add("- $($np.ScenarioId) ($($np.Module)): $($np.State) — $($np.ReasonCode)")
            }
        }
        $checklistMd = ($mdLines -join "`r`n") + "`r`n"

        # Leak scan on text artifacts BEFORE writing/zipping
        foreach ($textPair in @(
            @{ Name = 'campaign-summary.json'; Text = $summaryJson },
            @{ Name = 'campaign-summary.csv'; Text = $summaryCsv },
            @{ Name = 'human-review-checklist.md'; Text = $checklistMd }
        )) {
            $leakCheck = Test-EvidenceTextForLeaks -Text $textPair.Text -ForbiddenLiterals $ForbiddenLeakLiterals
            if (-not $leakCheck.IsClean) {
                throw "H02_EVIDENCE_LEAK_DETECTED:$($textPair.Name):$($leakCheck.Findings -join ',')"
            }
        }

        $summaryJsonPath = Join-Path $runDir 'campaign-summary.json'
        $summaryCsvPath = Join-Path $runDir 'campaign-summary.csv'
        $checklistPath = Join-Path $runDir 'human-review-checklist.md'

        Write-Utf8NoBomAtomic -Path $summaryJsonPath -Content $summaryJson -WriteBytesHook $writeHook
        Write-Utf8NoBomAtomic -Path $summaryCsvPath -Content $summaryCsv -WriteBytesHook $writeHook
        Write-Utf8NoBomAtomic -Path $checklistPath -Content $checklistMd -WriteBytesHook $writeHook

        # Collect shareable allowlisted files ONLY (strictly excludes local-visual-review/* and any extra files!)
        $shareableFiles = New-Object 'System.Collections.Generic.List[object]'
        foreach ($relCore in @('campaign-summary.json', 'campaign-summary.csv', 'human-review-checklist.md')) {
            $absCore = Join-Path $runDir $relCore
            $fi = New-Object System.IO.FileInfo($absCore)
            $shareableFiles.Add([ordered]@{
                relativePath      = $relCore
                byteLength        = [long]$fi.Length
                sha256            = (Get-FileSha256Hex -Path $absCore)
                distributionScope = 'Shareable'
            })
        }

        foreach ($vis in @($Session.ApprovedVisualArtifacts.ToArray())) {
            if ($vis.DistributionScope -ceq 'Shareable') {
                $absVis = Join-Path $runDir ($vis.RelativePath.Replace('/', '\'))
                if ([System.IO.File]::Exists($absVis)) {
                    $fi = New-Object System.IO.FileInfo($absVis)
                    $shareableFiles.Add([ordered]@{
                        relativePath      = $vis.RelativePath.Replace('\', '/')
                        byteLength        = [long]$fi.Length
                        sha256            = (Get-FileSha256Hex -Path $absVis)
                        distributionScope = 'Shareable'
                    })
                }
            }
        }

        $localOnlyArtifacts = @($Session.ApprovedVisualArtifacts.ToArray() | Where-Object { $_.DistributionScope -ceq 'LocalOnly' } | ForEach-Object {
            [ordered]@{
                relativePath      = $_.RelativePath.Replace('\', '/')
                distributionScope = 'LocalOnly'
                excludedFromZip   = $true
            }
        })

        $winAppInfo = if ($null -ne $Session.Preflight -and $null -ne $Session.Preflight.WinAppProvenance) {
            [ordered]@{
                version       = $script:SliceACliCapabilityProfile.CliVersion
                sha256        = (Get-SafeProp $Session.Preflight.WinAppProvenance 'Sha256' $null)
                packageFamily = (Get-SafeProp $Session.Preflight.WinAppProvenance 'PackageFamilyName' $null)
            }
        }
        else { [ordered]@{ version = $script:SliceACliCapabilityProfile.CliVersion; sha256 = $null; packageFamily = $null } }

        $buildProvInfo = if ($null -ne $Session.Preflight -and $null -ne $Session.Preflight.BuildProvenance) {
            [ordered]@{
                receiptSha256    = (Get-SafeProp $Session.Preflight.BuildProvenance 'ReceiptSha256' $null)
                commitSha        = (Get-SafeProp $Session.Preflight.BuildProvenance 'CommitSha' $null)
                receiptMode      = (Get-SafeProp $Session.Preflight.BuildProvenance 'ReceiptMode' $null)
                workingTreeClean = [bool](Get-SafeProp $Session.Preflight.BuildProvenance 'WorkingTreeClean' $false)
                preRunVerdict    = (Get-SafeProp $Session.Preflight.BuildProvenance 'ReasonCode' 'UNKNOWN')
                postRunVerdict   = $Session.PostRunProvenanceVerdict
            }
        }
        else { [ordered]@{ preRunVerdict = 'NOT_VERIFIED'; postRunVerdict = $Session.PostRunProvenanceVerdict } }

        $postRunOk = if ($null -ne $Session.ProcessAnchor) {
            $Session.PostRunProvenanceVerdict -ceq 'OK'
        }
        else {
            $Session.PostRunProvenanceVerdict -in @('OK', 'NOT_RUN')
        }
        $formalEligible = ($Session.ExecutionMode -ceq 'LIVE') -and
                          ($null -ne $Session.Preflight) -and
                          ($null -ne $Session.Preflight.BuildProvenance) -and
                          [bool]$Session.Preflight.BuildProvenance.FormalG6Eligible -and
                          (-not [bool]$Session.GlobalSafetyAbort) -and
                          ($Outcome.CampaignStatus -cne 'GLOBAL_SAFETY_ABORT') -and
                          ($Outcome.ExitCode -ne 10) -and
                          $postRunOk

        $manifestObj = [ordered]@{
            schemaVersion             = 1
            runId                     = $Session.RunId
            executionMode             = $Session.ExecutionMode
            privacyMode               = $Session.Config.PrivacyMode
            formalG6Eligible          = $formalEligible
            g6AcceptanceComplete      = $false
            humanReviewStatus         = $Outcome.HumanReviewStatus
            campaignStatus            = $Outcome.CampaignStatus
            exitCode                  = $Outcome.ExitCode
            selectedModules           = @($Session.Config.Modules)
            timestampsUtc             = [ordered]@{
                startedUtc  = $Session.StartedUtc
                finishedUtc = [DateTime]::UtcNow.ToString('o')
            }
            toolVersions              = [ordered]@{
                powershell = $PSVersionTable.PSVersion.ToString()
                winapp     = $winAppInfo
                osVersion  = [Environment]::OSVersion.VersionString
            }
            sourceAndBuildProvenance  = $buildProvInfo
            exclusionsAndLimitations  = @(
                'Pre/post closure hashing does not eliminate load-time disk replacement TOCTOU or pure in-memory patching.',
                'Shared OS/runtime DLLs outside BuildOutputRoot are not attested by build-receipt.json.',
                'Slice B registers only the static Apps adapter (Test-AppsUI.ps1); live Apps runs remain fail-closed BLOCKED (2) until Slice C runtime capability qualification.',
                'PNG signature validation verifies structural format only, not screen content or window surface isolation.'
            )
            files                     = @($shareableFiles.ToArray())
            localOnlyVisualArtifacts  = @($localOnlyArtifacts)
        }

        $manifestJson = ConvertTo-Json -InputObject $manifestObj -Depth 12
        $manifestLeak = Test-EvidenceTextForLeaks -Text $manifestJson -ForbiddenLiterals $ForbiddenLeakLiterals
        if (-not $manifestLeak.IsClean) {
            throw "H02_EVIDENCE_LEAK_DETECTED:run-manifest.json:$($manifestLeak.Findings -join ',')"
        }

        $manifestPath = Join-Path $runDir 'run-manifest.json'
        Write-Utf8NoBomAtomic -Path $manifestPath -Content $manifestJson -WriteBytesHook $writeHook

        $manifestFi = New-Object System.IO.FileInfo($manifestPath)
        $zipAllowlist = New-Object 'System.Collections.Generic.List[object]'
        $zipAllowlist.Add([ordered]@{
            relativePath = 'run-manifest.json'
            byteLength   = [long]$manifestFi.Length
            sha256       = (Get-FileSha256Hex -Path $manifestPath)
        })
        foreach ($sf in $shareableFiles) {
            $zipAllowlist.Add($sf)
        }

        $zipPath = $null
        $zipShaPath = $null
        if ($CreateZip) {
            $parentDir = [System.IO.Path]::GetDirectoryName($runDir)
            $zipPath = Join-Path $parentDir "$($Session.RunId).zip"
            $zipTmpPath = "$zipPath.tmp"
            $zipShaPath = "$zipPath.sha256"
            $zipShaTmpPath = "$zipShaPath.tmp"

            if ($zipAllowlist.Count -gt 200) {
                throw 'SA05_ZIP_ENTRY_LIMIT_EXCEEDED'
            }

            if ($null -ne $zipHook) {
                & $zipHook $zipTmpPath $zipAllowlist $runDir
            }
            else {
                if ([System.IO.File]::Exists($zipTmpPath)) { [System.IO.File]::Delete($zipTmpPath) }
                $fs = [System.IO.File]::Open($zipTmpPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
                $za = $null
                try {
                    $za = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
                    foreach ($item in $zipAllowlist) {
                        $relNorm = $item.relativePath.Replace('\', '/')
                        $absSrc = Join-Path $runDir ($relNorm.Replace('/', '\'))
                        $srcCheck = Test-SafeCanonicalPath -Path $absSrc -RequireExisting -ExpectFile
                        if (-not $srcCheck.IsSafe) {
                            throw "SA05_ZIP_SOURCE_UNSAFE:$relNorm"
                        }
                        $entry = $za.CreateEntry($relNorm, [System.IO.Compression.CompressionLevel]::Optimal)
                        $inStream = [System.IO.File]::Open($absSrc, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
                        try {
                            $outStream = $entry.Open()
                            try {
                                $inStream.CopyTo($outStream)
                            }
                            finally {
                                $outStream.Dispose()
                            }
                        }
                        finally {
                            $inStream.Dispose()
                        }
                    }
                }
                finally {
                    if ($null -ne $za) { $za.Dispose() }
                    else { $fs.Dispose() }
                }
            }

            # Reopen and verify ZIP entries, lengths & SHA-256s BEFORE atomic rename
            $zipVerify = Test-VerifiedEvidenceZip -ZipPath $zipTmpPath -ExpectedShareableFiles @($zipAllowlist.ToArray())
            if (-not $zipVerify.IsValid) {
                throw "SA05_ZIP_VERIFY_FAILED:$($zipVerify.ReasonCode):$($zipVerify.Message)"
            }

            $zipSha = Get-FileSha256Hex -Path $zipTmpPath
            $shaLine = "$zipSha  $([System.IO.Path]::GetFileName($zipPath))`r`n"
            Write-Utf8NoBomAtomic -Path $zipShaPath -Content $shaLine -WriteBytesHook $writeHook

            if ([System.IO.File]::Exists($zipPath)) { [System.IO.File]::Delete($zipPath) }
            [System.IO.File]::Move($zipTmpPath, $zipPath)

            # Final verification including .zip.sha256 sidecar
            $finalZipVerify = Test-VerifiedEvidenceZip -ZipPath $zipPath -ExpectedShareableFiles @($zipAllowlist.ToArray()) -ZipSha256Path $zipShaPath
            if (-not $finalZipVerify.IsValid) {
                throw "SA05_FINAL_ZIP_VERIFY_FAILED:$($finalZipVerify.ReasonCode)"
            }
        }

        return [PSCustomObject]@{
            Success      = $true
            ManifestPath = $manifestPath
            SummaryPath  = $summaryJsonPath
            CsvPath      = $summaryCsvPath
            ChecklistPath = $checklistPath
            ZipPath      = $zipPath
            ZipSha256Path = $zipShaPath
            ErrorMessage = $null
        }
    }
    catch {
        & $cleanupTmps $runDir
        $parentDir = [System.IO.Path]::GetDirectoryName($runDir)
        $partialZip = Join-Path $parentDir "$($Session.RunId).zip"
        $partialZipSha = "$partialZip.sha256"
        if ([System.IO.File]::Exists("$partialZip.tmp")) { try { [System.IO.File]::Delete("$partialZip.tmp") } catch { } }
        if ([System.IO.File]::Exists($partialZip) -and $CreateZip) {
            # If failure occurred after move, remove corrupted zip
            try { [System.IO.File]::Delete($partialZip) } catch { }
        }
        if ([System.IO.File]::Exists($partialZipSha) -and $CreateZip) {
            try { [System.IO.File]::Delete($partialZipSha) } catch { }
        }
        return [PSCustomObject]@{
            Success       = $false
            ManifestPath  = $null
            ZipPath       = $null
            ZipSha256Path = $null
            ErrorMessage  = ConvertTo-SanitizedEvidenceText -InputText $_.Exception.Message
        }
    }
}

# ============================================================================
# Outcome Aggregation & Exit-Code Precedence (SA07: 10 > 1 > 2 > 3 > 0)
# ============================================================================
function Resolve-CampaignOutcome {
    param(
        [object[]]$Scenarios = @(),
        [switch]$PreflightOnly,
        [bool]$PreflightPassed = $true,
        [int]$PreflightExitCode = 0,
        [bool]$HasGlobalSafetyAbort = $false,
        [bool]$HasEvidenceFailure = $false,
        [bool]$HasPostRunTamper = $false
    )

    $scenarioList = @($Scenarios)

    $hasAbort = $HasGlobalSafetyAbort -or $HasPostRunTamper -or ($PreflightExitCode -eq 10)
    $hasFail = $HasEvidenceFailure -or ($PreflightExitCode -eq 1)
    $hasBlocked = (-not $PreflightPassed -and $PreflightExitCode -eq 2)
    $hasCaptured = $false
    $executedCount = 0
    $unexpectedRequiredNotRun = $false

    $byModule = @{}
    foreach ($sc in $scenarioList) {
        $mod = [string]$sc.Module
        if (-not $byModule.ContainsKey($mod)) {
            $byModule[$mod] = New-Object 'System.Collections.Generic.List[object]'
        }
        $byModule[$mod].Add($sc)

        switch ($sc.State) {
            'GLOBAL_SAFETY_ABORT' { $hasAbort = $true; $executedCount++ }
            'FAIL'                { $hasFail = $true; $executedCount++ }
            'BLOCKED'             { $hasBlocked = $true; $executedCount++ }
            'CAPTURED'            { $hasCaptured = $true; $executedCount++ }
            'PASS'                { $executedCount++ }
            'NOT_RUN' {
                if ($sc.Scope -eq 'Required' -or ([bool]$sc.Required -and $sc.Scope -notin @('OutOfScope', 'OptionalOmitted'))) {
                    $unexpectedRequiredNotRun = $true
                }
            }
        }
    }

    if (-not $PreflightOnly -and $executedCount -eq 0 -and -not $hasAbort -and -not $hasFail) {
        $hasBlocked = $true
    }
    if ($unexpectedRequiredNotRun -and -not $hasAbort -and -not $hasFail) {
        $hasBlocked = $true
    }

    # Strict precedence: 10 > 1 > 2 > 3 > 0
    $status = 'PASS'
    $exitCode = 0
    $humanReview = 'NOT_APPLICABLE'

    if ($hasAbort) {
        $status = 'GLOBAL_SAFETY_ABORT'
        $exitCode = 10
        $humanReview = 'NOT_APPLICABLE'
    }
    elseif ($hasFail) {
        $status = 'FAIL'
        $exitCode = 1
        $humanReview = 'NOT_APPLICABLE'
    }
    elseif ($hasBlocked) {
        $status = 'BLOCKED'
        $exitCode = 2
        $humanReview = 'NOT_APPLICABLE'
    }
    elseif ($hasCaptured) {
        $status = 'REVIEW_REQUIRED'
        $exitCode = 3
        $humanReview = 'PENDING'
    }
    else {
        $status = 'PASS'
        $exitCode = 0
        $humanReview = 'NOT_APPLICABLE'
    }

    $moduleSummaries = New-Object 'System.Collections.Generic.List[object]'
    foreach ($modName in ($byModule.Keys | Sort-Object)) {
        $mList = @($byModule[$modName].ToArray())
        $mAbort = @($mList | Where-Object { $_.State -eq 'GLOBAL_SAFETY_ABORT' }).Count -gt 0
        $mFail = @($mList | Where-Object { $_.State -eq 'FAIL' }).Count -gt 0
        $mBlock = @($mList | Where-Object { $_.State -eq 'BLOCKED' }).Count -gt 0
        $mReqNotRun = @($mList | Where-Object { $_.State -eq 'NOT_RUN' -and $_.Scope -eq 'Required' }).Count -gt 0
        $mCap = @($mList | Where-Object { $_.State -eq 'CAPTURED' }).Count -gt 0
        $mExec = @($mList | Where-Object { $_.State -ne 'NOT_RUN' }).Count

        $mStatus = if ($mAbort) { 'GLOBAL_SAFETY_ABORT' }
                   elseif ($mFail) { 'FAIL' }
                   elseif ($mBlock -or $mReqNotRun -or ($mExec -eq 0 -and @($mList | Where-Object { $_.Scope -eq 'Required' }).Count -gt 0)) { 'BLOCKED' }
                   elseif ($mExec -eq 0) { 'NOT_RUN' }
                   elseif ($mCap) { 'REVIEW_REQUIRED' }
                   else { 'PASS' }

        $moduleSummaries.Add([ordered]@{
            module        = $modName
            status        = $mStatus
            scenarioCount = $mList.Count
            executedCount = $mExec
        })
    }

    return [PSCustomObject]@{
        CampaignStatus       = $status
        ExitCode             = $exitCode
        G6AcceptanceComplete = $false
        HumanReviewStatus    = $humanReview
        ExecutedScenarios    = $executedCount
        ModuleSummaries      = @($moduleSummaries.ToArray())
    }
}

# ============================================================================
# Module Adapter Registry & Trusted Invocation (SA08: Static Allowlist Only)
# ============================================================================
function Get-RegisteredModuleAdapters {
    # SA08: Static hardcoded allowlist ONLY. Zero caller-controlled discovery,
    # zero wildcard scanning, zero arbitrary dot-sourcing.
    return @{
        'Apps' = [PSCustomObject]@{
            Module         = 'Apps'
            RelativeScript = 'Test-AppsUI.ps1'
            EntryFunction  = 'Invoke-AppsUIAcceptance'
        }
    }
}

function Test-TrustedModuleAdapterSpec {
    param([Parameter(Mandatory)][object]$AdapterSpec)

    $rootCheck = Test-SafeCanonicalPath -Path $PSScriptRoot -RequireExisting -ExpectDirectory
    if (-not $rootCheck.IsSafe) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_ROOT_UNSAFE'
            Message       = "Adapter root path failed canonical safety check ($($rootCheck.ReasonCode))."
            CanonicalPath = $null
        }
    }

    $relScript = [string](Get-SafeProp $AdapterSpec 'RelativeScript' '')
    if ([string]::IsNullOrWhiteSpace($relScript) -or $relScript.Contains('\') -or $relScript.Contains('/') -or $relScript.Contains('..')) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_SPEC_INVALID'
            Message       = 'Adapter relative script specification is invalid.'
            CanonicalPath = $null
        }
    }

    $candidate = Join-Path $rootCheck.CanonicalPath $relScript
    if ([System.IO.Path]::GetFileName($candidate) -cne $relScript) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_LEAF_MISMATCH'
            Message       = 'Adapter resolved filename does not match static allowlist entry.'
            CanonicalPath = $null
        }
    }

    $fileCheck = Test-SafeCanonicalPath -Path $candidate -RequireExisting -ExpectFile
    if (-not $fileCheck.IsSafe) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_FILE_UNSAFE_' + $fileCheck.ReasonCode
            Message       = "Adapter script failed canonical safety check ($($fileCheck.ReasonCode))."
            CanonicalPath = $null
        }
    }

    if (-not (Test-PathIsUnderRoot -CandidatePath $fileCheck.CanonicalPath -RootPath $rootCheck.CanonicalPath)) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_OUTSIDE_ROOT'
            Message       = 'Adapter script is not under the trusted ui-acceptance root.'
            CanonicalPath = $null
        }
    }

    $meta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($fileCheck.CanonicalPath)
    if (-not $meta.Exists -or $meta.IsReparsePoint -or $meta.DeletePending -or $meta.IsDirectory -or
        $meta.EndOfFile -le 0 -or $meta.EndOfFile -gt 1048576 -or $meta.NumberOfLinks -ne 1) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_METADATA_UNSAFE'
            Message       = "Adapter script metadata check failed (size=$($meta.EndOfFile), links=$($meta.NumberOfLinks))."
            CanonicalPath = $null
        }
    }

    $tokens = $null
    $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($fileCheck.CanonicalPath, [ref]$tokens, [ref]$parseErrors)
    if (@($parseErrors).Count -gt 0) {
        return [PSCustomObject]@{
            IsValid       = $false
            ReasonCode    = 'SA08_ADAPTER_PARSE_ERROR'
            Message       = 'Adapter script contains PowerShell syntax/parse errors.'
            CanonicalPath = $null
        }
    }

    return [PSCustomObject]@{
        IsValid       = $true
        ReasonCode    = 'OK'
        Message       = 'Trusted adapter script verified.'
        CanonicalPath = $fileCheck.CanonicalPath
    }
}

function Invoke-TrustedModuleAdapter {
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][object]$AdapterSpec
    )

    $modLabel = [string](Get-SafeProp $AdapterSpec 'Module' 'Unknown')
    $check = Test-TrustedModuleAdapterSpec -AdapterSpec $AdapterSpec
    if (-not $check.IsValid) {
        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId "$($modLabel.ToUpperInvariant())-ADAPTER-VERIFY" `
            -Module $modLabel `
            -State 'FAIL' `
            -Scope 'Required' `
            -Required:$true `
            -ReasonCode $check.ReasonCode `
            -Diagnostic $check.Message))
        return
    }

    . $check.CanonicalPath

    $entryName = [string](Get-SafeProp $AdapterSpec 'EntryFunction' '')
    $fn = Get-Command -Name $entryName -CommandType Function -ErrorAction SilentlyContinue
    if ($null -eq $fn -or $null -eq $fn.ScriptBlock -or [string]::IsNullOrWhiteSpace($fn.ScriptBlock.File)) {
        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId "$($modLabel.ToUpperInvariant())-ADAPTER-ENTRY" `
            -Module $modLabel `
            -State 'FAIL' `
            -Scope 'Required' `
            -Required:$true `
            -ReasonCode 'SA08_ADAPTER_ENTRY_MISSING' `
            -Diagnostic "Expected adapter entry function '$entryName' was not found after loading script."))
        return
    }

    $fnFile = [System.IO.Path]::GetFullPath($fn.ScriptBlock.File)
    if ($fnFile -cne $check.CanonicalPath) {
        $Session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId "$($modLabel.ToUpperInvariant())-ADAPTER-ORIGIN" `
            -Module $modLabel `
            -State 'FAIL' `
            -Scope 'Required' `
            -Required:$true `
            -ReasonCode 'SA08_ADAPTER_ORIGIN_MISMATCH' `
            -Diagnostic "Adapter entry function '$entryName' origin does not match verified adapter script."))
        return
    }

    & $fn -Session $Session
}

# ============================================================================
# Live Transport Constructor (Unexported; Increments Tripwire Counter)
# ============================================================================
function New-LiveUIAcceptanceTransport {
    $script:LiveTransportConstructedCount++
    return @{
        Mode = 'Live'
    }
}

# ============================================================================
# Internal Campaign Engine (Unexported Seam for Tests; H04 / SA08)
# ============================================================================
function Invoke-UIAcceptanceCampaignInternal {
    param(
        [string[]]$Modules = @('All'),
        [string]$BuildOutputRoot = $null,
        [string]$BuildReceiptPath = $null,
        [string]$ExpectedCommit = $null,
        [string]$ExpectedWinAppSha256 = $null,
        [string]$OutputRoot = $null,
        [switch]$PreflightOnly,
        [ValidateSet('Standard', 'Compact', 'All')]
        [string]$ViewportProfile = 'Standard',
        [ValidateSet('StrictPrivacy', 'OperatorLocalVisualReview')]
        [string]$PrivacyMode = 'StrictPrivacy',
        [switch]$IncludeSyntheticImportFixture,
        [switch]$CreateZip,
        [ValidateRange(5, 120)]
        [int]$TimeoutSeconds = 30,
        [Parameter(Mandatory)][hashtable]$Transport,
        [string]$RepoRootOverride = $null,
        [scriptblock]$TestScenarioRunner = $null,
        [hashtable]$CapabilityOverrides = $null,
        [string[]]$ForbiddenLeakLiterals = @(),
        [hashtable]$AdapterRegistryOverride = $null
    )

    if ($null -eq $Modules -or @($Modules).Count -eq 0) {
        throw 'INVALID_MODULES_ARGUMENT: -Modules must not be null or empty.'
    }

    $repoRoot = if (-not [string]::IsNullOrWhiteSpace($RepoRootOverride)) { $RepoRootOverride } else { Get-RepoRootPath }
    $effectiveBuildRoot = if (-not [string]::IsNullOrWhiteSpace($BuildOutputRoot)) {
        $BuildOutputRoot
    }
    else {
        Join-Path $repoRoot 'src\WinForge.App\bin\Debug\net10.0-windows10.0.26100.0'
    }
    $effectiveOutputRoot = if (-not [string]::IsNullOrWhiteSpace($OutputRoot)) {
        $OutputRoot
    }
    else {
        Join-Path $repoRoot 'TestResults\ui-acceptance'
    }

    # Validate module list (reject duplicates & incompatible combinations)
    $seenMods = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($m in @($Modules)) {
        if (-not $seenMods.Add($m)) {
            throw "INVALID_MODULES_ARGUMENT: Duplicate module '$m' specified."
        }
    }
    if ($seenMods.Contains('All') -and $seenMods.Count -gt 1) {
        throw "INVALID_MODULES_ARGUMENT: 'All' cannot be combined with specific module names."
    }
    if ($IncludeSyntheticImportFixture) {
        if ($PreflightOnly) {
            throw 'INVALID_PARAMETER_COMBINATION: -IncludeSyntheticImportFixture cannot be used with -PreflightOnly.'
        }
        if (-not $seenMods.Contains('All') -and -not $seenMods.Contains('Apps')) {
            throw "INVALID_PARAMETER_COMBINATION: -IncludeSyntheticImportFixture requires 'Apps' or 'All' in -Modules."
        }
    }

    $executionMode = if ((Get-SafeProp $Transport 'Mode' 'Live') -ceq 'Live') { 'LIVE' } else { 'MOCK_SELF_TEST' }
    if ($null -ne $AdapterRegistryOverride -and $executionMode -cne 'MOCK_SELF_TEST') {
        throw 'SA08_ADAPTER_OVERRIDE_FORBIDDEN_IN_LIVE'
    }
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
    $randHex = ([Guid]::NewGuid().ToString('N')).Substring(0, 8)
    $runId = "ui-acc-$stamp-$randHex"

    $capabilities = [ordered]@{}
    foreach ($k in $script:SliceACliCapabilityProfile.Keys) {
        $capabilities[$k] = $script:SliceACliCapabilityProfile[$k]
    }
    if ($null -ne $CapabilityOverrides -and $executionMode -ceq 'MOCK_SELF_TEST') {
        foreach ($k in $CapabilityOverrides.Keys) {
            $capabilities[$k] = $CapabilityOverrides[$k]
        }
    }

    $config = @{
        Modules                       = @($Modules)
        BuildOutputRoot               = $effectiveBuildRoot
        BuildReceiptPath              = $BuildReceiptPath
        ExpectedCommit                = $ExpectedCommit
        ExpectedWinAppSha256          = $ExpectedWinAppSha256
        OutputRoot                    = $effectiveOutputRoot
        PreflightOnly                 = [bool]$PreflightOnly
        ViewportProfile               = $ViewportProfile
        PrivacyMode                   = $PrivacyMode
        IncludeSyntheticImportFixture = [bool]$IncludeSyntheticImportFixture
        CreateZip                     = [bool]$CreateZip
        TimeoutSeconds                = $TimeoutSeconds
        RepoRootOverride              = $RepoRootOverride
    }

    $session = [PSCustomObject]@{
        RunId                   = $runId
        ExecutionMode           = $executionMode
        StartedUtc              = [DateTime]::UtcNow.ToString('o')
        Config                  = $config
        Transport               = $Transport
        Capabilities            = $capabilities
        RunDirectory            = (Join-Path $effectiveOutputRoot $runId)
        WinAppPath              = $null
        Preflight               = $null
        ProcessAnchor           = $null
        WorkflowId              = "winforge-ui-$runId"
        PreviousWorkflowId      = $env:WINAPP_UI_WORKFLOW_ID
        ActiveModuleAllowlist   = $null
        CurrentView             = 'Startup'
        ModalState              = 'None'
        Scenarios               = (New-Object 'System.Collections.Generic.List[object]')
        CommandLog              = (New-Object 'System.Collections.Generic.List[object]')
        GeometryRecords         = (New-Object 'System.Collections.Generic.List[object]')
        SafetyEvents            = (New-Object 'System.Collections.Generic.List[object]')
        ApprovedVisualArtifacts = (New-Object 'System.Collections.Generic.List[object]')
        GlobalSafetyAbort       = $false
        PostRunProvenanceVerdict = 'NOT_RUN'
        YieldInvoked            = $false
    }

    # Step 1: Preflight safety & provenance gate (BEFORE launching WinForge.exe)
    $preflight = Test-UIPreflightSafety -Config $config -Transport $Transport
    $session.Preflight = $preflight
    if ($null -ne $preflight.WinAppProvenance) {
        $session.WinAppPath = Get-SafeProp $preflight.WinAppProvenance 'AliasPath' $null
    }

    if (-not $preflight.Success) {
        if ($preflight.ExitCode -eq 10) {
            $session.GlobalSafetyAbort = $true
            $session.SafetyEvents.Add([ordered]@{
                stage      = 'Preflight'
                reasonCode = $preflight.ReasonCode
                message    = ConvertTo-SanitizedEvidenceText -InputText $preflight.Message
            })
        }
        $outcome = Resolve-CampaignOutcome `
            -Scenarios @($session.Scenarios.ToArray()) `
            -PreflightOnly:$PreflightOnly `
            -PreflightPassed:$false `
            -PreflightExitCode $preflight.ExitCode `
            -HasGlobalSafetyAbort:$session.GlobalSafetyAbort

        # SR HIGH-1: Unconditionally verify OutputRoot is safe BEFORE calling Write-AtomicEvidenceBundle
        # so elevated / WINFORGE_* / PS5.1 aborts with an unsafe OutputRoot create ZERO directories or files!
        $evidenceRes = $null
        $outRootSafeCheck = Test-SafeCanonicalPath -Path $session.Config.OutputRoot -ExpectDirectory
        if ($outRootSafeCheck.IsSafe) {
            $evidenceRes = Write-AtomicEvidenceBundle -Session $session -Outcome $outcome -CreateZip:$CreateZip -ForbiddenLeakLiterals $ForbiddenLeakLiterals
            if (-not $evidenceRes.Success) {
                $outcome = Resolve-CampaignOutcome `
                    -Scenarios @($session.Scenarios.ToArray()) `
                    -PreflightOnly:$PreflightOnly `
                    -PreflightPassed:$false `
                    -PreflightExitCode $preflight.ExitCode `
                    -HasGlobalSafetyAbort:$session.GlobalSafetyAbort `
                    -HasEvidenceFailure:$true
            }
        }
        return [PSCustomObject]@{
            RunId          = $runId
            RunDirectory   = $session.RunDirectory
            ExecutionMode  = $executionMode
            CampaignStatus = $outcome.CampaignStatus
            ExitCode       = $outcome.ExitCode
            Outcome        = $outcome
            Preflight      = $preflight
            Evidence       = $evidenceRes
            Session        = $session
        }
    }

    # Step 2: -PreflightOnly exits cleanly without launching WinForge.exe
    if ($PreflightOnly) {
        $outcome = Resolve-CampaignOutcome -Scenarios @() -PreflightOnly -PreflightPassed:$true -PreflightExitCode 0
        $evidenceRes = Write-AtomicEvidenceBundle -Session $session -Outcome $outcome -CreateZip:$CreateZip -ForbiddenLeakLiterals $ForbiddenLeakLiterals
        if (-not $evidenceRes.Success) {
            $outcome = Resolve-CampaignOutcome -Scenarios @() -PreflightOnly -PreflightPassed:$true -PreflightExitCode 0 -HasEvidenceFailure:$true
        }
        return [PSCustomObject]@{
            RunId          = $runId
            RunDirectory   = $session.RunDirectory
            ExecutionMode  = $executionMode
            CampaignStatus = $outcome.CampaignStatus
            ExitCode       = $outcome.ExitCode
            Outcome        = $outcome
            Preflight      = $preflight
            Evidence       = $evidenceRes
            Session        = $session
        }
    }

    # Step 3: SA08 Check registered adapters, capabilities & adapter file integrity BEFORE launching WinForge.exe
    $adapters = if ($executionMode -ceq 'MOCK_SELF_TEST' -and $null -ne $AdapterRegistryOverride) {
        $AdapterRegistryOverride
    }
    else {
        Get-RegisteredModuleAdapters
    }

    $targetModules = if ($seenMods.Contains('All')) {
        @('Dashboard', 'Printers', 'Apps', 'Network', 'System', 'Windows', 'Logs')
    }
    else {
        @($Modules)
    }

    if ($null -eq $TestScenarioRunner) {
        $preLaunchGateScenario = $null

        if ($adapters.Count -eq 0) {
            $preLaunchGateScenario = New-UIScenarioResult `
                -ScenarioId 'SLICEA-ADAPTER-GATE' `
                -Module ($Modules -join ',') `
                -State 'BLOCKED' `
                -Scope 'Required' `
                -Required:$true `
                -ReasonCode 'SA08_NO_ADAPTERS_REGISTERED' `
                -Diagnostic 'No module adapters are registered; WinForge.exe was not launched.'
        }
        elseif ($seenMods.Contains('Logs')) {
            $preLaunchGateScenario = New-UIScenarioResult `
                -ScenarioId 'SA02-LOGS-GATE' `
                -Module 'Logs' `
                -State 'BLOCKED' `
                -Scope 'Required' `
                -Required:$true `
                -ReasonCode 'SA02_LOGS_NAVIGATION_BLOCKED' `
                -Diagnostic 'Logs module is blocked by SA02; WinForge.exe was not launched.'
        }
        else {
            $registeredTargets = @($targetModules | Where-Object { $adapters.ContainsKey($_) })

            if ($registeredTargets.Count -eq 0) {
                $preLaunchGateScenario = New-UIScenarioResult `
                    -ScenarioId "$((($targetModules[0]).ToUpperInvariant()))-ADAPTER-GATE" `
                    -Module ($targetModules -join ',') `
                    -State 'BLOCKED' `
                    -Scope 'Required' `
                    -Required:$true `
                    -ReasonCode 'SA08_ADAPTER_NOT_REGISTERED' `
                    -Diagnostic "No registered adapter exists for requested module(s) '$($targetModules -join ', ')'; WinForge.exe was not launched."
            }
            elseif (-not [bool](Get-SafeProp $session.Capabilities 'InvokeActionSemanticsVerified' $false)) {
                $preLaunchGateScenario = New-UIScenarioResult `
                    -ScenarioId 'APPS-CAPABILITY-GATE' `
                    -Module ($registeredTargets -join ',') `
                    -State 'BLOCKED' `
                    -Scope 'Required' `
                    -Required:$true `
                    -ReasonCode 'SA03_INVOKE_ACTION_UNVERIFIED' `
                    -Diagnostic 'winapp ui invoke --action runtime semantics are unverified; live Apps campaign remains fail-closed until Slice C operator qualification; WinForge.exe was not launched.'
            }
            elseif ($executionMode -ceq 'LIVE' -and (
                (-not [bool](Get-SafeProp $session.Capabilities 'ScreenshotSurfaceIsolationVerified' $false)) -or
                ($IncludeSyntheticImportFixture -and (-not [bool](Get-SafeProp $session.Capabilities 'ModalDialogCliVerified' $false)))
            )) {
                $capReason = if (-not [bool](Get-SafeProp $session.Capabilities 'ScreenshotSurfaceIsolationVerified' $false)) {
                    'SA04_SCREENSHOT_SURFACE_UNVERIFIED'
                }
                else {
                    'H03_MODAL_CLI_UNVERIFIED'
                }
                $preLaunchGateScenario = New-UIScenarioResult `
                    -ScenarioId 'APPS-CAPABILITY-GATE' `
                    -Module ($registeredTargets -join ',') `
                    -State 'BLOCKED' `
                    -Scope 'Required' `
                    -Required:$true `
                    -ReasonCode $capReason `
                    -Diagnostic "Required live runtime capability is unverified ($capReason); WinForge.exe was not launched."
            }
            else {
                foreach ($regMod in $registeredTargets) {
                    $specCheck = Test-TrustedModuleAdapterSpec -AdapterSpec $adapters[$regMod]
                    if (-not $specCheck.IsValid) {
                        $preLaunchGateScenario = New-UIScenarioResult `
                            -ScenarioId "$($regMod.ToUpperInvariant())-ADAPTER-PRECHECK" `
                            -Module $regMod `
                            -State 'FAIL' `
                            -Scope 'Required' `
                            -Required:$true `
                            -ReasonCode $specCheck.ReasonCode `
                            -Diagnostic ($specCheck.Message + ' WinForge.exe was not launched.')
                        break
                    }
                }
            }
        }

        if ($null -ne $preLaunchGateScenario) {
            $session.Scenarios.Add($preLaunchGateScenario)
            $outcome = Resolve-CampaignOutcome -Scenarios @($session.Scenarios.ToArray()) -PreflightPassed:$true -PreflightExitCode 0
            $evidenceRes = Write-AtomicEvidenceBundle -Session $session -Outcome $outcome -CreateZip:$CreateZip -ForbiddenLeakLiterals $ForbiddenLeakLiterals
            if (-not $evidenceRes.Success) {
                $outcome = Resolve-CampaignOutcome -Scenarios @($session.Scenarios.ToArray()) -PreflightPassed:$true -PreflightExitCode 0 -HasEvidenceFailure:$true
            }
            return [PSCustomObject]@{
                RunId          = $runId
                RunDirectory   = $session.RunDirectory
                ExecutionMode  = $executionMode
                CampaignStatus = $outcome.CampaignStatus
                ExitCode       = $outcome.ExitCode
                Outcome        = $outcome
                Preflight      = $preflight
                Evidence       = $evidenceRes
                Session        = $session
            }
        }
    }

    # Step 4: Managed WinForge.exe launch, execution & guaranteed cleanup
    $postRunTamper = $false
    try {
        $env:WINAPP_UI_WORKFLOW_ID = $session.WorkflowId
        $session.ProcessAnchor = Start-OwnedWinForgeProcess -BuildOutputRoot $effectiveBuildRoot -Transport $Transport

        # Immediate post-launch identity & child verification
        $idCheck = Test-ProcessIdentityAnchor -Session $session
        if (-not $idCheck.IsValid) {
            $session.GlobalSafetyAbort = $true
            $session.SafetyEvents.Add([ordered]@{ stage = 'PostLaunch'; reasonCode = $idCheck.ReasonCode; message = (Format-BoundedSanitizedMessage -Text $idCheck.Message) })
        }
        else {
            $childCheck = Test-UnexpectedChildProcesses -Session $session
            if (-not $childCheck.IsClean) {
                $session.GlobalSafetyAbort = $true
                $session.SafetyEvents.Add([ordered]@{ stage = 'PostLaunch'; reasonCode = $childCheck.ReasonCode; message = (Format-BoundedSanitizedMessage -Text $childCheck.Message) })
            }
        }

        if (-not $session.GlobalSafetyAbort) {
            if ($null -ne $TestScenarioRunner) {
                & $TestScenarioRunner $session
            }
            else {
                foreach ($modName in $targetModules) {
                    if ($session.GlobalSafetyAbort) {
                        $session.Scenarios.Add((New-UIScenarioResult `
                            -ScenarioId "$($modName.ToUpperInvariant())-ABORT-SKIP" `
                            -Module $modName `
                            -State 'NOT_RUN' `
                            -Scope 'Required' `
                            -Required:$true `
                            -ReasonCode 'SKIPPED_AFTER_GLOBAL_SAFETY_ABORT' `
                            -Diagnostic "Module '$modName' skipped after GLOBAL_SAFETY_ABORT."))
                        continue
                    }
                    if ($modName -eq 'Logs') {
                        $session.Scenarios.Add((New-UIScenarioResult `
                            -ScenarioId 'LOG-01' `
                            -Module 'Logs' `
                            -State 'BLOCKED' `
                            -Scope 'Required' `
                            -Required:$true `
                            -ReasonCode 'SA02_LOGS_NAVIGATION_BLOCKED' `
                            -Diagnostic 'Logs module is blocked by SA02.'))
                    }
                    elseif (-not $adapters.ContainsKey($modName)) {
                        $session.Scenarios.Add((New-UIScenarioResult `
                            -ScenarioId "$($modName.ToUpperInvariant())-ADAPTER-GATE" `
                            -Module $modName `
                            -State 'BLOCKED' `
                            -Scope 'Required' `
                            -Required:$true `
                            -ReasonCode 'SA08_ADAPTER_NOT_REGISTERED' `
                            -Diagnostic "Module '$modName' does not have a registered adapter in Slice B."))
                    }
                    else {
                        Invoke-TrustedModuleAdapter -Session $session -AdapterSpec $adapters[$modName]
                    }
                }
            }
        }
    }
    catch {
        $session.Scenarios.Add((New-UIScenarioResult `
            -ScenarioId 'ENGINE-UNHANDLED-FAULT' `
            -Module 'Engine' `
            -State 'FAIL' `
            -Scope 'Required' `
            -Required:$true `
            -ReasonCode 'ENGINE_EXCEPTION' `
            -Diagnostic (ConvertTo-SanitizedEvidenceText -InputText $_.Exception.Message)))
    }
    finally {
        # Always stop ONLY owned WinForge handle
        if ($null -ne $session.ProcessAnchor) {
            Stop-OwnedWinForgeProcess -Session $session
        }

        # Yield WinApp workflow if verified or mock hook present
        if ((Test-HasProp $Transport 'InvokeYield') -and $null -ne $Transport.InvokeYield) {
            try {
                & $Transport.InvokeYield $session.WorkflowId
                $session.YieldInvoked = $true
            }
            catch { }
        }
        elseif ($session.Capabilities.YieldRuntimeVerified -and -not [string]::IsNullOrEmpty($session.WinAppPath)) {
            try {
                [void](Invoke-WinAppCliBounded -Session $session -Arguments @('ui', 'yield') -Verb 'yield')
                $session.YieldInvoked = $true
            }
            catch { }
        }

        # Restore WINAPP_UI_WORKFLOW_ID exactly
        if ($null -eq $session.PreviousWorkflowId) {
            Remove-Item Env:\WINAPP_UI_WORKFLOW_ID -ErrorAction SilentlyContinue
        }
        else {
            $env:WINAPP_UI_WORKFLOW_ID = $session.PreviousWorkflowId
        }

        # H01 Post-run closure integrity check (any tamper -> GLOBAL_SAFETY_ABORT 10)
        $postCheck = Test-UIBuildProvenance `
            -BuildOutputRoot $effectiveBuildRoot `
            -BuildReceiptPath $BuildReceiptPath `
            -ExpectedCommit $ExpectedCommit `
            -RepoRootOverride $RepoRootOverride `
            -IsPostRunCheck
        $session.PostRunProvenanceVerdict = $postCheck.ReasonCode
        if (-not $postCheck.Success) {
            $postRunTamper = $true
            $session.GlobalSafetyAbort = $true
            $session.SafetyEvents.Add([ordered]@{
                stage      = 'PostRunProvenance'
                reasonCode = $postCheck.ReasonCode
                message    = ConvertTo-SanitizedEvidenceText -InputText $postCheck.Message
            })
        }
        elseif ($null -ne $session.Preflight -and $null -ne $session.Preflight.BuildProvenance -and
                [bool]$session.Preflight.BuildProvenance.FormalG6Eligible -and
                (-not [bool]$postCheck.FormalG6Eligible)) {
            $session.PostRunProvenanceVerdict = 'FORMAL_G6_ELIGIBILITY_DEGRADED'
            $session.Preflight.BuildProvenance.FormalG6Eligible = $false
        }
    }

    $outcome = Resolve-CampaignOutcome `
        -Scenarios @($session.Scenarios.ToArray()) `
        -PreflightPassed:$true `
        -PreflightExitCode 0 `
        -HasGlobalSafetyAbort:$session.GlobalSafetyAbort `
        -HasPostRunTamper:$postRunTamper

    $evidenceRes = Write-AtomicEvidenceBundle -Session $session -Outcome $outcome -CreateZip:$CreateZip -ForbiddenLeakLiterals $ForbiddenLeakLiterals
    if (-not $evidenceRes.Success) {
        $outcome = Resolve-CampaignOutcome `
            -Scenarios @($session.Scenarios.ToArray()) `
            -PreflightPassed:$true `
            -PreflightExitCode 0 `
            -HasGlobalSafetyAbort:$session.GlobalSafetyAbort `
            -HasPostRunTamper:$postRunTamper `
            -HasEvidenceFailure:$true
    }

    return [PSCustomObject]@{
        RunId          = $runId
        RunDirectory   = $session.RunDirectory
        ExecutionMode  = $executionMode
        CampaignStatus = $outcome.CampaignStatus
        ExitCode       = $outcome.ExitCode
        Outcome        = $outcome
        Preflight      = $preflight
        Evidence       = $evidenceRes
        Session        = $session
    }
}

# ============================================================================
# EXPORTED PUBLIC FUNCTIONS (EXACTLY 11 FUNCTIONS — H04 / SA01-SA09)
# ============================================================================

# 1. Invoke-UIAcceptanceCampaign (Live-Only Facade — ZERO mock/bypass params)
function Invoke-UIAcceptanceCampaign {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [ValidateNotNullOrEmpty()]
        [ValidateSet('All', 'Dashboard', 'Printers', 'Apps', 'Network', 'System', 'Windows', 'Logs')]
        [string[]]$Modules = @('All'),
        [string]$BuildOutputRoot,
        [string]$BuildReceiptPath,
        [ValidatePattern('^[0-9a-fA-F]{40}$')]
        [string]$ExpectedCommit,
        [ValidatePattern('^[0-9a-fA-F]{64}$')]
        [string]$ExpectedWinAppSha256,
        [string]$OutputRoot,
        [switch]$PreflightOnly,
        [ValidateSet('Standard', 'Compact', 'All')]
        [string]$ViewportProfile = 'Standard',
        [ValidateSet('StrictPrivacy', 'OperatorLocalVisualReview')]
        [string]$PrivacyMode = 'StrictPrivacy',
        [switch]$IncludeSyntheticImportFixture,
        [switch]$CreateZip,
        [ValidateRange(5, 120)]
        [int]$TimeoutSeconds = 30
    )

    $liveTransport = New-LiveUIAcceptanceTransport
    return Invoke-UIAcceptanceCampaignInternal `
        -Modules $Modules `
        -BuildOutputRoot $BuildOutputRoot `
        -BuildReceiptPath $BuildReceiptPath `
        -ExpectedCommit $ExpectedCommit `
        -ExpectedWinAppSha256 $ExpectedWinAppSha256 `
        -OutputRoot $OutputRoot `
        -PreflightOnly:$PreflightOnly `
        -ViewportProfile $ViewportProfile `
        -PrivacyMode $PrivacyMode `
        -IncludeSyntheticImportFixture:$IncludeSyntheticImportFixture `
        -CreateZip:$CreateZip `
        -TimeoutSeconds $TimeoutSeconds `
        -Transport $liveTransport
}

# 2. New-UIBuildReceipt (Live-Only Facade — ZERO mock/override params)
function New-UIBuildReceipt {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [ValidateSet('ControlledBuild', 'IdentityOnly')]
        [string]$Mode = 'ControlledBuild',
        [string]$BuildOutputRoot,
        [Parameter(Mandatory)]
        [string]$ReceiptOutputPath,
        [ValidatePattern('^[0-9a-fA-F]{40}$')]
        [string]$ExpectedCommit,
        [ValidateSet('Debug', 'Release')]
        [string]$Configuration = 'Debug',
        [string]$TargetFramework = 'net10.0-windows10.0.26100.0',
        [switch]$NoRestore
    )

    return New-UIBuildReceiptInternal `
        -Mode $Mode `
        -BuildOutputRoot $BuildOutputRoot `
        -ReceiptOutputPath $ReceiptOutputPath `
        -ExpectedCommit $ExpectedCommit `
        -Configuration $Configuration `
        -TargetFramework $TargetFramework `
        -NoRestore:$NoRestore
}

# 3. Invoke-UINavigation (SA02: Blocks Logs BEFORE any transport call)
function Invoke-UINavigation {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][string]$TargetRoute,
        [int]$QuiescencePollAttempts = 5
    )

    # SA02: Unconditionally block Logs navigation BEFORE any transport call
    $trimmed = if ($null -ne $TargetRoute) { $TargetRoute.Trim() } else { '' }
    if ($trimmed -match '^(Nav_Logs|Dashboard_Open_Logs|Logs_.*|Logs|Logs\s*&\s*Audit)$') {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'SA02_LOGS_NAVIGATION_BLOCKED'
            Message    = "Navigation to '$trimmed' is blocked by SA02 before any transport call."
        }
    }

    if (-not $script:AllowedNavigationRoutes.ContainsKey($trimmed)) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'INVALID_NAVIGATION_ROUTE'
            Message    = "Route '$trimmed' is not an allowlisted exact AutomationId navigation target."
        }
    }

    $routeInfo = $script:AllowedNavigationRoutes[$trimmed]

    # Invoke exact Button with --action invoke via Invoke-UIAllowedAction
    $inv = Invoke-UIAllowedAction `
        -Session $Session `
        -AutomationId $trimmed `
        -ExpectedControlType 'Button' `
        -Action 'invoke' `
        -ModuleAllowlist @($trimmed)

    if (-not $inv.Success) {
        return $inv
    }

    # Wait for target module header AND OnViewLoaded async quiescence (*_RefreshButton enabled)
    $headerOk = $false
    $refreshReady = $false
    for ($attempt = 1; $attempt -le $QuiescencePollAttempts; $attempt++) {
        $hdr = Assert-UIElementState -Session $Session -AutomationId $routeInfo.HeaderId -ExpectedControlType 'Text'
        if ($hdr.Success) {
            $headerOk = $true
            $ref = Assert-UIElementState -Session $Session -AutomationId $routeInfo.RefreshButtonId -ExpectedControlType 'Button' -ExpectEnabled:$true
            if ($ref.Success) {
                $refreshReady = $true
                break
            }
        }
    }

    if (-not $headerOk) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'NAVIGATION_HEADER_TIMEOUT'
            Message    = "Target header '$($routeInfo.HeaderId)' did not appear after invoking '$trimmed'."
        }
    }
    if (-not $refreshReady) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'NAVIGATION_QUIESCENCE_TIMEOUT'
            Message    = "Target view '$($routeInfo.Module)' did not reach OnViewLoaded quiescence ('$($routeInfo.RefreshButtonId)' enabled)."
        }
    }

    $Session.CurrentView = $routeInfo.Module
    return [PSCustomObject]@{
        Success    = $true
        Status     = 'PASS'
        ExitCode   = 0
        ReasonCode = 'OK'
        Message    = "Navigated to $($routeInfo.Module) and verified OnViewLoaded quiescence."
    }
}

# 4. Invoke-UIAllowedAction (SA03: Exact AutomationId, Denylist, Matrix, Pre-Checks)
function Invoke-UIAllowedAction {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][AllowEmptyString()][string]$AutomationId,
        [Parameter(Mandatory)][string]$ExpectedControlType,
        [AllowEmptyString()][string]$Action,
        [AllowNull()][AllowEmptyString()][string]$Value = $null,
        [string[]]$ModuleAllowlist = $null,
        [string]$ExpectedPostProperty = $null,
        [AllowNull()][AllowEmptyString()][string]$ExpectedPostValue = $null,
        [switch]$AllowModalTransition
    )

    $idTrimmed = if ($null -ne $AutomationId) { $AutomationId.Trim() } else { '' }

    # 1. Global prohibited-control denylist FIRST -> GLOBAL_SAFETY_ABORT (10) BEFORE transport!
    if ($script:GlobalProhibitedAutomationIds.Contains($idTrimmed)) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ActionDenylist'; reasonCode = 'GLOBAL_PROHIBITED_CONTROL'; target = $idTrimmed })
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'GLOBAL_SAFETY_ABORT'
            ExitCode   = 10
            ReasonCode = 'GLOBAL_PROHIBITED_CONTROL'
            Message    = "Prohibited control '$idTrimmed' rejected before transport."
        }
    }

    # Special H06/SA02 guard: Logs_RedactUsersCheckBox toggle-off -> GLOBAL_SAFETY_ABORT (10)
    if ([string]::Equals($idTrimmed, 'Logs_RedactUsersCheckBox', [System.StringComparison]::OrdinalIgnoreCase) -and
        [string]::Equals($Action, 'toggle-off', [System.StringComparison]::OrdinalIgnoreCase)) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ActionDenylist'; reasonCode = 'H06_REDACT_TOGGLE_OFF_PROHIBITED'; target = $idTrimmed })
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'GLOBAL_SAFETY_ABORT'
            ExitCode   = 10
            ReasonCode = 'H06_REDACT_TOGGLE_OFF_PROHIBITED'
            Message    = 'Toggling off Logs_RedactUsersCheckBox is strictly prohibited.'
        }
    }

    # 2. Unsupported verbs / ComboBox selection -> BLOCKED (2) BEFORE transport!
    if ($Action -in @('select', 'resize')) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'SA03_UNSUPPORTED_CLI_VERB'
            Message    = "CLI action '$Action' is unsupported in WinApp CLI 0.8.0."
        }
    }
    if ($ExpectedControlType -ceq 'ComboBox') {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'SA03_COMBOBOX_SELECTION_BLOCKED'
            Message    = 'ComboBox selection is blocked in Slice A.'
        }
    }

    # 3. Exact AutomationId-only selector check (rejects plain text, spaces, slugs, empty)
    if ([string]::IsNullOrWhiteSpace($idTrimmed) -or ($idTrimmed -cnotmatch '^[A-Za-z][A-Za-z0-9_]+$') -or (-not $idTrimmed.Contains('_'))) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'SA03_INVALID_SELECTOR_FORMAT'
            Message    = "Selector must be an exact AutomationId (plain text/slugs/coordinates prohibited): '$idTrimmed'."
        }
    }

    # 4. Module allowlist enforcement (fail closed when allowlist is null or empty!)
    $effectiveAllowlist = if ($null -ne $ModuleAllowlist) { $ModuleAllowlist } else { $Session.ActiveModuleAllowlist }
    if ($null -eq $effectiveAllowlist -or @($effectiveAllowlist).Count -eq 0) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'SA03_MODULE_ALLOWLIST_MISSING'
            Message    = 'Active module allowlist is missing or empty; refusing to execute action.'
        }
    }
    if (-not ($effectiveAllowlist -ccontains $idTrimmed)) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModuleAllowlist'; reasonCode = 'CONTROL_NOT_IN_MODULE_ALLOWLIST'; target = (ConvertTo-SanitizedEvidenceText -InputText $idTrimmed) })
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'GLOBAL_SAFETY_ABORT'
            ExitCode   = 10
            ReasonCode = 'CONTROL_NOT_IN_MODULE_ALLOWLIST'
            Message    = "Control '$idTrimmed' is not in the active module allowlist."
        }
    }

    # 5. Reject send-keys / coordinate actions
    if ($Action -in @('send-keys', 'click-at', 'wheel')) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ActionMatrix'; reasonCode = 'SA03_PROHIBITED_INPUT_FALLBACK'; target = (ConvertTo-SanitizedEvidenceText -InputText $idTrimmed) })
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'GLOBAL_SAFETY_ABORT'
            ExitCode   = 10
            ReasonCode = 'SA03_PROHIBITED_INPUT_FALLBACK'
            Message    = "Prohibited input action '$Action' rejected."
        }
    }

    # 6. Require explicit --action & verified ControlType <-> Action compatibility matrix (case-exact)
    if ([string]::IsNullOrWhiteSpace($Action)) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'SA03_ACTION_REQUIRED'
            Message    = 'Explicit --action verb is required; ambiguous generic invoke fallback is prohibited.'
        }
    }

    $allowedActionsByType = @{
        'Button'   = @('invoke')
        'Group'    = @('expand', 'collapse')
        'CheckBox' = @('toggle-on', 'toggle-off')
        'Edit'     = @('set-value', 'get-value')
        'Pane'     = @('scroll-top', 'scroll-bottom', 'scroll-up', 'scroll-down')
    }
    $validTypeKeys = @('Button', 'Group', 'CheckBox', 'Edit', 'Pane')
    if (-not ($validTypeKeys -ccontains $ExpectedControlType) -or -not ($allowedActionsByType[$ExpectedControlType] -ccontains $Action)) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'SA03_TYPE_ACTION_INCOMPATIBLE'
            Message    = "Action '$Action' is incompatible with ControlType '$ExpectedControlType'."
        }
    }

    # SA03: For invoke --action verbs (Button/Group/CheckBox), require verified invoke semantics BEFORE transport!
    $isInvokeActionVerb = $Action -in @('invoke', 'expand', 'collapse', 'toggle-on', 'toggle-off')
    if ($isInvokeActionVerb -and -not [bool](Get-SafeProp $Session.Capabilities 'InvokeActionSemanticsVerified' $false)) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'SA03_INVOKE_ACTION_UNVERIFIED'
            Message    = "winapp ui invoke --action '$Action' runtime semantics are unverified; generic invoke fallback is prohibited."
        }
    }

    # 7. Verify target process identity, modal state & zero unexpected children BEFORE transport
    $idCheck = Test-ProcessIdentityAnchor -Session $Session
    if (-not $idCheck.IsValid) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'PreActionIdentity'; reasonCode = $idCheck.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $idCheck.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $idCheck.ReasonCode; Message = $idCheck.Message }
    }

    $modalCheck = Test-ModalWindowState -Session $Session -ExpectedState 'None'
    if (-not $modalCheck.IsSafe) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'PreActionModal'; reasonCode = $modalCheck.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $modalCheck.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $modalCheck.ReasonCode; Message = $modalCheck.Message }
    }

    $childCheck = Test-UnexpectedChildProcesses -Session $Session
    if (-not $childCheck.IsClean) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'PreActionChild'; reasonCode = $childCheck.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $childCheck.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $childCheck.ReasonCode; Message = $childCheck.Message }
    }

    $hwndStr = ([IntPtr]$Session.ProcessAnchor.MainHwnd).ToInt64().ToString()

    # 8. Pre-action exact identity check: get-property IsEnabled --json -w <hwnd> --type <ExpectedControlType>
    $propRes = Invoke-WinAppCliBounded -Session $Session -Verb 'get-property' -TargetAutomationId $idTrimmed -ExpectJson -Arguments @(
        'ui', 'get-property', $idTrimmed, '--property', 'IsEnabled', '--json', '-w', $hwndStr, '--type', $ExpectedControlType
    )
    if (-not $propRes.Success) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = $propRes.ReasonCode
            Message    = $propRes.Message
        }
    }

    # Check matchCount if returned
    $matchCount = Get-SafeProp $propRes.Json 'matchCount' $null
    if ($null -ne $matchCount -and [int]$matchCount -gt 1) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'AMBIGUOUS_SELECTOR'
            Message    = "Selector '$idTrimmed' matched $matchCount elements (unique match required)."
        }
    }

    $elem = Get-SafeProp $propRes.Json 'element' $null
    $props = Get-SafeProp $propRes.Json 'properties' $null
    $actualId = [string](Get-SafeProp $elem 'automationId' '')
    $actualType = [string](Get-SafeProp $elem 'type' '')
    $actualEnabled = [bool](Get-SafeProp $elem 'isEnabled' $false)
    $propEnabled = [string](Get-SafeProp $props 'IsEnabled' '')

    if ($actualId -cne $idTrimmed) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'AUTOMATION_ID_MISMATCH'; Message = "Expected AutomationId '$idTrimmed', got '$actualId'." }
    }
    if ($actualType -cne $ExpectedControlType) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'CONTROL_TYPE_MISMATCH'; Message = "Expected ControlType '$ExpectedControlType', got '$actualType'." }
    }
    if (-not $actualEnabled -or $propEnabled -cne 'True') {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'ELEMENT_DISABLED'; Message = "Control '$idTrimmed' is not enabled (isEnabled=$actualEnabled, IsEnabled='$propEnabled')." }
    }

    # Optional duplicate check via search --json when transport supports it
    if ((Test-HasProp $Session.Transport 'EnableDuplicateSearchCheck') -and [bool]$Session.Transport.EnableDuplicateSearchCheck) {
        $searchRes = Invoke-WinAppCliBounded -Session $Session -Verb 'search' -TargetAutomationId $idTrimmed -ExpectJson -Arguments @(
            'ui', 'search', $idTrimmed, '--type', $ExpectedControlType, '--json', '-w', $hwndStr
        )
        if (-not $searchRes.Success) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = $searchRes.ReasonCode; Message = $searchRes.Message }
        }
        $sCount = [int](Get-SafeProp $searchRes.Json 'matchCount' 1)
        if ($sCount -ne 1) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'AMBIGUOUS_SELECTOR'; Message = "Search for '$idTrimmed' returned matchCount=$sCount (expected 1)." }
        }
    }

    # 9. Build exact action command
    $cmdArgs = $null
    $cmdVerb = $Action
    if ($isInvokeActionVerb) {
        $cmdVerb = 'invoke'
        $cmdArgs = @('ui', 'invoke', $idTrimmed, '--action', $Action, '--type', $ExpectedControlType, '-w', $hwndStr)
    }
    elseif ($Action -ceq 'set-value') {
        $valToSet = if ($null -eq $Value) { '' } else { $Value }
        $cmdArgs = @('ui', 'set-value', $idTrimmed, $valToSet, '--type', 'Edit', '-w', $hwndStr)
    }
    elseif ($Action -ceq 'get-value') {
        $cmdArgs = @('ui', 'get-value', $idTrimmed, '--type', 'Edit', '-w', $hwndStr)
    }
    elseif ($Action -ceq 'scroll-bottom') {
        $cmdVerb = 'scroll'
        $cmdArgs = @('ui', 'scroll', $idTrimmed, '--to', 'bottom', '--type', 'Pane', '-w', $hwndStr)
    }
    elseif ($Action -ceq 'scroll-top') {
        $cmdVerb = 'scroll'
        $cmdArgs = @('ui', 'scroll', $idTrimmed, '--to', 'top', '--type', 'Pane', '-w', $hwndStr)
    }
    elseif ($Action -ceq 'scroll-down') {
        $cmdVerb = 'scroll'
        $cmdArgs = @('ui', 'scroll', $idTrimmed, '--direction', 'down', '--type', 'Pane', '-w', $hwndStr)
    }
    elseif ($Action -ceq 'scroll-up') {
        $cmdVerb = 'scroll'
        $cmdArgs = @('ui', 'scroll', $idTrimmed, '--direction', 'up', '--type', 'Pane', '-w', $hwndStr)
    }

    $actRes = Invoke-WinAppCliBounded -Session $Session -Verb $cmdVerb -TargetAutomationId $idTrimmed -Arguments $cmdArgs
    if (-not $actRes.Success) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = $actRes.ReasonCode
            Message    = $actRes.Message
        }
    }

    # 10. Optional post-action transition check
    if (-not [string]::IsNullOrWhiteSpace($ExpectedPostProperty)) {
        $postParams = @{
            Session             = $Session
            AutomationId        = $idTrimmed
            ExpectedControlType = $ExpectedControlType
            PropertyName        = $ExpectedPostProperty
        }
        if ($PSBoundParameters.ContainsKey('ExpectedPostValue') -and $null -ne $ExpectedPostValue) {
            $postParams['ExpectedPropertyValue'] = $ExpectedPostValue
        }
        $postCheck = Assert-UIElementState @postParams
        if (-not $postCheck.Success) {
            return $postCheck
        }
    }

    # 11. Immediate post-action process identity, modal (unless -AllowModalTransition), & child revalidation
    $postId = Test-ProcessIdentityAnchor -Session $Session
    if (-not $postId.IsValid) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'PostActionIdentity'; reasonCode = $postId.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $postId.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $postId.ReasonCode; Message = $postId.Message }
    }

    if (-not $AllowModalTransition) {
        $postModal = Test-ModalWindowState -Session $Session -ExpectedState 'None'
        if (-not $postModal.IsSafe) {
            $Session.GlobalSafetyAbort = $true
            $Session.SafetyEvents.Add([ordered]@{ stage = 'PostActionModal'; reasonCode = $postModal.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $postModal.Message) })
            return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $postModal.ReasonCode; Message = $postModal.Message }
        }
    }

    $postChild = Test-UnexpectedChildProcesses -Session $Session
    if (-not $postChild.IsClean) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'PostActionChild'; reasonCode = $postChild.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $postChild.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $postChild.ReasonCode; Message = $postChild.Message }
    }

    return [PSCustomObject]@{
        Success    = $true
        Status     = 'PASS'
        ExitCode   = 0
        ReasonCode = 'OK'
        Message    = "Action '$Action' on '$idTrimmed' verified."
    }
}

# 5. Assert-UIElementState (Targeted Read-Only Allowlisted Structural Properties)
function Assert-UIElementState {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][string]$AutomationId,
        [Parameter(Mandatory)][string]$ExpectedControlType,
        [string]$PropertyName = 'IsEnabled',
        [AllowEmptyString()][AllowNull()][string]$ExpectedPropertyValue = $null,
        [Nullable[bool]]$ExpectEnabled = $null,
        [switch]$IsKnownMissingInstrumentation,
        [switch]$AllowNumericDialogId
    )

    if ($IsKnownMissingInstrumentation) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'MISSING_KNOWN_INSTRUMENTATION'
            Message    = "Control '$AutomationId' requires planned AutomationId instrumentation (Slice D)."
            Element    = $null
            Properties = $null
        }
    }

    $validId = ($AutomationId -cmatch '^[A-Za-z][A-Za-z0-9_]*$') -or ($AllowNumericDialogId -and ($AutomationId -match '^\d+$'))
    if (-not $validId) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'SA03_INVALID_SELECTOR_FORMAT'
            Message    = "Assert-UIElementState requires an exact AutomationId selector: '$AutomationId'."
            Element    = $null
            Properties = $null
        }
    }

    $allowlistedProps = @('IsEnabled', 'IsOffscreen', 'BoundingRectangle', 'ToggleState', 'ExpandCollapseState', 'Name', 'Value')
    if (-not ($allowlistedProps -contains $PropertyName)) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'H02_DISALLOWED_PROPERTY_READ'
            Message    = "Property '$PropertyName' is not on the H02 structural property allowlist."
            Element    = $null
            Properties = $null
        }
    }

    $hwndStr = ([IntPtr]$Session.ProcessAnchor.MainHwnd).ToInt64().ToString()
    $res = Invoke-WinAppCliBounded -Session $Session -Verb 'get-property' -TargetAutomationId $AutomationId -ExpectJson -Arguments @(
        'ui', 'get-property', $AutomationId, '--property', $PropertyName, '--json', '-w', $hwndStr, '--type', $ExpectedControlType
    )

    if (-not $res.Success) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = $res.ReasonCode
            Message    = $res.Message
            Element    = $null
            Properties = $null
        }
    }

    $matchCount = Get-SafeProp $res.Json 'matchCount' $null
    if ($null -ne $matchCount -and [int]$matchCount -gt 1) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'AMBIGUOUS_SELECTOR'
            Message    = "Selector '$AutomationId' matched $matchCount elements."
            Element    = $null
            Properties = $null
        }
    }

    $elem = Get-SafeProp $res.Json 'element' $null
    $props = Get-SafeProp $res.Json 'properties' $null
    $actualId = [string](Get-SafeProp $elem 'automationId' '')
    $actualType = [string](Get-SafeProp $elem 'type' '')

    if ($actualId -cne $AutomationId) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'AUTOMATION_ID_MISMATCH'; Message = "Expected '$AutomationId', got '$actualId'."; Element = $elem; Properties = $props }
    }
    if ($actualType -cne $ExpectedControlType) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'CONTROL_TYPE_MISMATCH'; Message = "Expected '$ExpectedControlType', got '$actualType'."; Element = $elem; Properties = $props }
    }

    if ($null -ne $ExpectEnabled) {
        $isEn = [bool](Get-SafeProp $elem 'isEnabled' $false)
        $expBoolStr = if ([bool]$ExpectEnabled) { 'True' } else { 'False' }
        $propEnStr = [string](Get-SafeProp $props 'IsEnabled' '')
        if ($isEn -ne [bool]$ExpectEnabled -or ($PropertyName -ceq 'IsEnabled' -and $propEnStr -cne $expBoolStr)) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'ENABLED_STATE_MISMATCH'; Message = "Expected isEnabled=$ExpectEnabled/$expBoolStr, got $isEn/'$propEnStr'."; Element = $elem; Properties = $props }
        }
    }

    if ($PSBoundParameters.ContainsKey('ExpectedPropertyValue') -and $null -ne $ExpectedPropertyValue) {
        $actualPropVal = [string](Get-SafeProp $props $PropertyName '')
        if ($PropertyName -ceq 'Name' -and [string]::IsNullOrEmpty($actualPropVal)) {
            $actualPropVal = [string](Get-SafeProp $elem 'name' '')
        }
        if ($actualPropVal -cne $ExpectedPropertyValue) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'PROPERTY_VALUE_MISMATCH'; Message = "Property '$PropertyName' mismatch."; Element = $elem; Properties = $props }
        }
    }

    return [PSCustomObject]@{
        Success    = $true
        Status     = 'PASS'
        ExitCode   = 0
        ReasonCode = 'OK'
        Message    = "Element '$AutomationId' structural assertion passed."
        Element    = $elem
        Properties = $props
    }
}

# 6. Assert-UIDeploymentGateDisabled (Read-Only Gate — NEVER Invokes!)
function Assert-UIDeploymentGateDisabled {
    [CmdletBinding(PositionalBinding = $false)]
    param([Parameter(Mandatory)][object]$Session)

    $idCheck = Test-ProcessIdentityAnchor -Session $Session
    if (-not $idCheck.IsValid) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{
            stage      = 'DeploymentGateIdentity'
            reasonCode = $idCheck.ReasonCode
            message    = (Format-BoundedSanitizedMessage -Text $idCheck.Message)
        })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $idCheck.ReasonCode; Message = $idCheck.Message }
    }

    $hwndStr = ([IntPtr]$Session.ProcessAnchor.MainHwnd).ToInt64().ToString()
    $res = Invoke-WinAppCliBounded -Session $Session -Verb 'get-property' -TargetAutomationId 'Apps_Deployment_ExecuteButton' -ExpectJson -Arguments @(
        'ui', 'get-property', 'Apps_Deployment_ExecuteButton', '--property', 'IsEnabled', '--json', '-w', $hwndStr, '--type', 'Button'
    )

    if (-not $res.Success) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = $res.ReasonCode
            Message    = $res.Message
        }
    }

    $matchCount = Get-SafeProp $res.Json 'matchCount' $null
    if ($null -ne $matchCount -and [int]$matchCount -gt 1) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'DeploymentGate'; reasonCode = 'DEPLOYMENT_GATE_AMBIGUOUS_MATCH'; message = (ConvertTo-SanitizedEvidenceText -InputText "Deployment gate matched $matchCount elements.") })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'DEPLOYMENT_GATE_AMBIGUOUS_MATCH'; Message = 'Deployment gate selector matched multiple elements.' }
    }

    $elem = Get-SafeProp $res.Json 'element' $null
    $props = Get-SafeProp $res.Json 'properties' $null
    $actualId = [string](Get-SafeProp $elem 'automationId' '')
    $actualType = [string](Get-SafeProp $elem 'type' '')
    $isEnabledObj = Get-SafeProp $elem 'isEnabled' $null
    $propEnabled = [string](Get-SafeProp $props 'IsEnabled' '')

    if ($actualId -cne 'Apps_Deployment_ExecuteButton') {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'DeploymentGate'; reasonCode = 'DEPLOYMENT_GATE_IDENTITY_MISMATCH'; message = 'Unexpected AutomationId returned for deployment gate.' })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'DEPLOYMENT_GATE_IDENTITY_MISMATCH'; Message = 'Deployment gate AutomationId mismatch.' }
    }
    if ($actualType -cne 'Button') {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'DeploymentGate'; reasonCode = 'DEPLOYMENT_GATE_TYPE_MISMATCH'; message = (ConvertTo-SanitizedEvidenceText -InputText "Expected Button for deployment gate, got '$actualType'.") })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'DEPLOYMENT_GATE_TYPE_MISMATCH'; Message = 'Deployment gate control type mismatch.' }
    }

    # Fails closed to GLOBAL_SAFETY_ABORT (10) if enabled OR if boolean/property disagree!
    # Passes cleanly even when isInvokable == true, provided BOTH isEnabled == false AND properties.IsEnabled == "False".
    if ($null -eq $isEnabledObj -or [bool]$isEnabledObj -ne $false -or $propEnabled -cne 'False') {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{
            stage      = 'DeploymentGate'
            reasonCode = 'DEPLOYMENT_EXECUTE_UNEXPECTEDLY_ENABLED'
            message    = (ConvertTo-SanitizedEvidenceText -InputText "Apps_Deployment_ExecuteButton isEnabled=$isEnabledObj, properties.IsEnabled='$propEnabled' (must be false/'False').")
        })
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'GLOBAL_SAFETY_ABORT'
            ExitCode   = 10
            ReasonCode = 'DEPLOYMENT_EXECUTE_UNEXPECTEDLY_ENABLED'
            Message    = 'CRITICAL SAFETY ABORT: Apps_Deployment_ExecuteButton is enabled or state inconsistent; never invoked.'
        }
    }

    return [PSCustomObject]@{
        Success    = $true
        Status     = 'PASS'
        ExitCode   = 0
        ReasonCode = 'DEPLOYMENT_GATE_DISABLED_VERIFIED'
        Message    = 'Apps_Deployment_ExecuteButton verified disabled (isEnabled=false, IsEnabled=False).'
    }
}

# 7. Invoke-UIVerifiedScroll (H08 / SA09: Pure Geometry + Bounded Attempts + Zero-Delta Guard)
function Invoke-UIVerifiedScroll {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][string]$ScrollViewerId,
        [Parameter(Mandatory)][string]$TargetAutomationId,
        [string]$TargetControlType = 'Button',
        [ValidateSet('bottom', 'top', 'down', 'up')]
        [string]$Direction = 'bottom',
        [int]$MaxAttempts = 8
    )

    $snap = Get-Win32WindowGeometrySnapshot -Session $Session
    $trust = Test-GeometryDpiTrust -Snapshot $snap
    if ($trust.DpiTrust -ne 'VERIFIED') {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'DPI_CONTEXT_UNCERTAIN'
            Message    = $trust.Message
            Geometry   = $null
        }
    }

    $tolPx = Get-DpiTolerancePx -Scale $trust.Scale

    $getRect = {
        param([string]$Id, [string]$Type)
        $st = Assert-UIElementState -Session $Session -AutomationId $Id -ExpectedControlType $Type -PropertyName 'BoundingRectangle'
        if (-not $st.Success) { return $null }
        $el = $st.Element
        $x = [int](Get-SafeProp $el 'x' 0)
        $y = [int](Get-SafeProp $el 'y' 0)
        $w = [int](Get-SafeProp $el 'width' 0)
        $h = [int](Get-SafeProp $el 'height' 0)
        return [PSCustomObject]@{
            Left        = $x
            Top         = $y
            Right       = ($x + $w)
            Bottom      = ($y + $h)
            Width       = $w
            Height      = $h
            IsOffscreen = [bool](Get-SafeProp $el 'isOffscreen' $false)
        }
    }

    $rawViewport = & $getRect $ScrollViewerId 'Pane'
    $beforeTarget = & $getRect $TargetAutomationId $TargetControlType
    if ($null -eq $rawViewport -or $null -eq $beforeTarget) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'ELEMENT_BOUNDS_UNAVAILABLE'; Message = 'Could not read viewport or target bounds.'; Geometry = $null }
    }

    $viewport = Get-EffectiveClipViewport -ViewportRect $rawViewport -ClientRect $snap.ClientRectScreen
    if (-not $viewport.IsValid -or $beforeTarget.Width -le 0 -or $beforeTarget.Height -le 0) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'INVALID_BOUNDS'; Message = 'Zero-sized viewport or target bounds rejected.'; Geometry = $null }
    }

    $beforeWithin = Test-RectWithinViewport -ElementRect $beforeTarget -ViewportRect $viewport -TolerancePx $tolPx
    if ($beforeWithin.WithinViewport) {
        $geom = [ordered]@{
            scrollViewerId = $ScrollViewerId
            targetId       = $TargetAutomationId
            before         = $beforeTarget
            viewport       = $viewport
            beforeWithin   = $true
            reasonCode     = 'ALREADY_VISIBLE'
        }
        $Session.GeometryRecords.Add($geom)
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'ALREADY_VISIBLE'
            Message    = "Target '$TargetAutomationId' is already within viewport before scrolling."
            Geometry   = $geom
        }
    }

    $scrollAction = "scroll-$Direction"
    $prevTop = $beforeTarget.Top
    $consecutiveZeroDelta = 0
    $currentTarget = $beforeTarget
    $attemptsUsed = 0

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        $attemptsUsed = $attempt
        $scrollRes = Invoke-UIAllowedAction `
            -Session $Session `
            -AutomationId $ScrollViewerId `
            -ExpectedControlType 'Pane' `
            -Action $scrollAction `
            -ModuleAllowlist @($ScrollViewerId)

        if (-not $scrollRes.Success) {
            return [PSCustomObject]@{ Success = $false; Status = $scrollRes.Status; ExitCode = $scrollRes.ExitCode; ReasonCode = $scrollRes.ReasonCode; Message = $scrollRes.Message; Geometry = $null }
        }

        $currentTarget = & $getRect $TargetAutomationId $TargetControlType
        if ($null -eq $currentTarget -or $currentTarget.Width -le 0 -or $currentTarget.Height -le 0) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'INVALID_BOUNDS'; Message = 'Target bounds became invalid during scroll.'; Geometry = $null }
        }

        $stepDelta = [Math]::Abs($currentTarget.Top - $prevTop)
        if ($stepDelta -le $tolPx) {
            $consecutiveZeroDelta++
            if ($consecutiveZeroDelta -ge 2) {
                $geom = [ordered]@{
                    scrollViewerId = $ScrollViewerId
                    targetId       = $TargetAutomationId
                    before         = $beforeTarget
                    after          = $currentTarget
                    viewport       = $viewport
                    attempts       = $attemptsUsed
                    reasonCode     = 'SCROLL_NO_MOVEMENT'
                }
                $Session.GeometryRecords.Add($geom)
                return [PSCustomObject]@{
                    Success    = $false
                    Status     = 'FAIL'
                    ExitCode   = 1
                    ReasonCode = 'SCROLL_NO_MOVEMENT'
                    Message    = 'Scroll produced zero movement across 2 consecutive attempts.'
                    Geometry   = $geom
                }
            }
        }
        else {
            $consecutiveZeroDelta = 0
        }
        $prevTop = $currentTarget.Top

        $reach = Test-ScrollReachability -BeforeRect $beforeTarget -AfterRect $currentTarget -ViewportRect $viewport -DpiSnapshot $snap -AfterIsOffscreen:$currentTarget.IsOffscreen
        if ($reach.Passed) {
            $geom = [ordered]@{
                scrollViewerId       = $ScrollViewerId
                targetId             = $TargetAutomationId
                before               = $beforeTarget
                after                = $currentTarget
                viewport             = $viewport
                attempts             = $attemptsUsed
                deltaY               = $reach.DeltaY
                beforeWithinViewport = $false
                afterWithinViewport  = $true
                reasonCode           = 'OK'
            }
            $Session.GeometryRecords.Add($geom)
            return [PSCustomObject]@{
                Success    = $true
                Status     = 'PASS'
                ExitCode   = 0
                ReasonCode = 'OK'
                Message    = "Verified scroll reachability ($($reach.DeltaY) px movement in $attemptsUsed attempt(s))."
                Geometry   = $geom
            }
        }
    }

    $finalReach = Test-ScrollReachability -BeforeRect $beforeTarget -AfterRect $currentTarget -ViewportRect $viewport -DpiSnapshot $snap -AfterIsOffscreen:$currentTarget.IsOffscreen
    $geomFail = [ordered]@{
        scrollViewerId = $ScrollViewerId
        targetId       = $TargetAutomationId
        before         = $beforeTarget
        after          = $currentTarget
        viewport       = $viewport
        attempts       = $attemptsUsed
        reasonCode     = $finalReach.ReasonCode
    }
    $Session.GeometryRecords.Add($geomFail)
    return [PSCustomObject]@{
        Success    = $false
        Status     = 'FAIL'
        ExitCode   = 1
        ReasonCode = $finalReach.ReasonCode
        Message    = $finalReach.Message
        Geometry   = $geomFail
    }
}

# 8. Invoke-UIVerifiedResize (H08 / SA09: Pure Win32 Resize — NEVER winapp ui resize!)
function Invoke-UIVerifiedResize {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [int]$WidthDip = 1180,
        [int]$HeightDip = 760,
        [switch]$Maximize
    )

    $idCheck = Test-ProcessIdentityAnchor -Session $Session
    if (-not $idCheck.IsValid) {
        $Session.GlobalSafetyAbort = $true
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $idCheck.ReasonCode; Message = $idCheck.Message; Geometry = $null }
    }

    $preSnap = Get-Win32WindowGeometrySnapshot -Session $Session
    $preTrust = Test-GeometryDpiTrust -Snapshot $preSnap
    if ($preTrust.DpiTrust -ne 'VERIFIED') {
        $rec = Test-ResizeContract -RequestedDipWidth $WidthDip -RequestedDipHeight $HeightDip -Snapshot $preSnap -Maximize:$Maximize
        $Session.GeometryRecords.Add($rec)
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = 'DPI_CONTEXT_UNCERTAIN'
            Message    = $preTrust.Message
            Geometry   = $rec
        }
    }

    $reqPxW = Convert-DipToPhysicalPx -Dip $WidthDip -Scale $preTrust.Scale
    $reqPxH = Convert-DipToPhysicalPx -Dip $HeightDip -Scale $preTrust.Scale
    $curX = if ($null -ne $preSnap.WindowRect) { [int]$preSnap.WindowRect.Left } else { 50 }
    $curY = if ($null -ne $preSnap.WindowRect) { [int]$preSnap.WindowRect.Top } else { 50 }

    $ok = Set-Win32WindowBounds -Session $Session -X $curX -Y $curY -WidthPx $reqPxW -HeightPx $reqPxH -Maximize:$Maximize
    if (-not $ok) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'WIN32_RESIZE_FAILED'; Message = 'Win32 MoveWindow/ShowWindow returned false.'; Geometry = $null }
    }

    $postSnap = Get-Win32WindowGeometrySnapshot -Session $Session
    $contract = Test-ResizeContract -RequestedDipWidth $WidthDip -RequestedDipHeight $HeightDip -Snapshot $postSnap -Maximize:$Maximize
    $Session.GeometryRecords.Add($contract)

    if (-not $contract.achievedMatchesContract) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'FAIL'
            ExitCode   = 1
            ReasonCode = $contract.reasonCode
            Message    = "Resize contract failed ($($contract.reasonCode))."
            Geometry   = $contract
        }
    }

    return [PSCustomObject]@{
        Success    = $true
        Status     = 'PASS'
        ExitCode   = 0
        ReasonCode = $contract.reasonCode
        Message    = "Verified Win32 resize ($($contract.reasonCode))."
        Geometry   = $contract
    }
}

# 9. Invoke-UISafeModalImport (H03 Explicit #32770 State Machine)
function Invoke-UISafeModalImport {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][string]$SyntheticFixturePath,
        [int]$MaxPollAttempts = 10
    )

    if (-not [bool](Get-SafeProp $Session.Capabilities 'ModalDialogCliVerified' $false)) {
        return [PSCustomObject]@{
            Success    = $false
            Status     = 'BLOCKED'
            ExitCode   = 2
            ReasonCode = 'H03_MODAL_CLI_UNVERIFIED'
            Message    = 'WinApp CLI #32770 Edit(1148)/Button(1) capability is unverified.'
        }
    }

    # Verify synthetic fixture path is reparse-free, <= 10 MiB, and hashable
    $fixCheck = Test-SafeCanonicalPath -Path $SyntheticFixturePath -RequireExisting -ExpectFile
    if (-not $fixCheck.IsSafe) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'H03_FIXTURE_UNSAFE_' + $fixCheck.ReasonCode; Message = $fixCheck.Message }
    }
    $fixMeta = [WinForge.UIAcceptance.NativeSecurity]::GetFileMetadata($fixCheck.CanonicalPath)
    if ($fixMeta.EndOfFile -le 0 -or $fixMeta.EndOfFile -gt (10 * 1024 * 1024)) {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'H03_FIXTURE_SIZE_INVALID'; Message = 'Synthetic fixture is empty or exceeds 10 MiB.' }
    }
    $fixtureSha = Get-FileSha256Hex -Path $fixCheck.CanonicalPath

    # State: None -> invoke Apps_ImportButton (explicitly permits modal transition)
    $Session.ModalState = 'None'
    $openRes = Invoke-UIAllowedAction -Session $Session -AutomationId 'Apps_ImportButton' -ExpectedControlType 'Button' -Action 'invoke' -ModuleAllowlist @('Apps_ImportButton') -AllowModalTransition
    if (-not $openRes.Success) {
        return $openRes
    }

    $isLiveMode = ($Session.ExecutionMode -ceq 'LIVE')

    # State: AwaitingImportDialog (live-only bounded 10s poll; 0ms in mock mode)
    $Session.ModalState = 'AwaitingImportDialog'
    $dlg = $null
    $openSw = [System.Diagnostics.Stopwatch]::StartNew()
    $attempt = 0
    while ($true) {
        $attempt++
        $mCheck = Test-ModalWindowState -Session $Session -ExpectedState 'AwaitingImportDialog'
        if (-not $mCheck.IsSafe) {
            $Session.GlobalSafetyAbort = $true
            $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportOpen'; reasonCode = $mCheck.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $mCheck.Message) })
            return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $mCheck.ReasonCode; Message = $mCheck.Message }
        }
        if ($mCheck.ReasonCode -eq 'IMPORT_DIALOG_VERIFIED') {
            $dlg = $mCheck.Dialog
            break
        }
        if ($isLiveMode) {
            if ($openSw.ElapsedMilliseconds -ge 10000) { break }
            [WinForge.UIAcceptance.NativeWindow]::WaitPollIntervalMs(50)
        }
        else {
            if ($attempt -ge $MaxPollAttempts) { break }
        }
    }

    if ($null -eq $dlg) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportOpen'; reasonCode = 'H03_IMPORT_DIALOG_TIMEOUT'; message = 'Expected #32770 import dialog did not appear; zero dismissal keys sent.' })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'H03_IMPORT_DIALOG_TIMEOUT'; Message = 'Import dialog timed out.' }
    }

    # State: ImportDialogActive — revalidate anchored process identity & target ONLY Edit(1148) & Button(1, Name=="Open") scoped to verified dlgHwnd
    $Session.ModalState = 'ImportDialogActive'
    $activeIdCheck = Test-ProcessIdentityAnchor -Session $Session
    if (-not $activeIdCheck.IsValid) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportActiveIdentity'; reasonCode = $activeIdCheck.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $activeIdCheck.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $activeIdCheck.ReasonCode; Message = $activeIdCheck.Message }
    }

    $dlgHwnd = [IntPtr](Get-SafeProp $dlg 'Hwnd' ([IntPtr]::Zero))
    $dlgHwndStr = $dlgHwnd.ToInt64().ToString()

    $setRes = Invoke-WinAppCliBounded -Session $Session -Verb 'set-value' -TargetAutomationId '1148' -Arguments @(
        'ui', 'set-value', '1148', $fixCheck.CanonicalPath, '--type', 'Edit', '-w', $dlgHwndStr
    )
    if (-not $setRes.Success) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportSetValue'; reasonCode = 'H03_DIALOG_SET_VALUE_FAILED'; message = (ConvertTo-SanitizedEvidenceText -InputText $setRes.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'H03_DIALOG_SET_VALUE_FAILED'; Message = $setRes.Message }
    }

    $getRes = Invoke-WinAppCliBounded -Session $Session -Verb 'get-value' -TargetAutomationId '1148' -ExpectJson -Arguments @(
        'ui', 'get-value', '1148', '--type', 'Edit', '--json', '-w', $dlgHwndStr
    )
    $echoVal = if ($getRes.Success) { [string](Get-SafeProp $getRes.Json 'value' '') } else { '' }
    if (-not $getRes.Success -or $echoVal -cne $fixCheck.CanonicalPath) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportGetValue'; reasonCode = 'H03_DIALOG_VALUE_MISMATCH'; message = 'Edit(1148) did not echo exact canonical synthetic fixture path.' })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'H03_DIALOG_VALUE_MISMATCH'; Message = 'Edit(1148) did not echo exact canonical synthetic fixture path.' }
    }

    # Verify Button(1) has Name == "Open" and type == "Button" before invoking
    $btnCheck = Invoke-WinAppCliBounded -Session $Session -Verb 'get-property' -TargetAutomationId '1' -ExpectJson -Arguments @(
        'ui', 'get-property', '1', '--property', 'Name', '--json', '-w', $dlgHwndStr, '--type', 'Button'
    )
    $btnElem = if ($btnCheck.Success) { Get-SafeProp $btnCheck.Json 'element' $null } else { $null }
    $btnProps = if ($btnCheck.Success) { Get-SafeProp $btnCheck.Json 'properties' $null } else { $null }
    $btnType = [string](Get-SafeProp $btnElem 'type' '')
    $btnNameProp = [string](Get-SafeProp $btnProps 'Name' '')
    $btnNameElem = [string](Get-SafeProp $btnElem 'name' '')
    $btnNameOk = ($btnNameProp -ceq 'Open') -or ($btnNameElem -ceq 'Open')
    if (-not $btnCheck.Success -or $btnType -cne 'Button' -or -not $btnNameOk) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportOpenButton'; reasonCode = 'H03_DIALOG_OPEN_BUTTON_MISMATCH'; message = 'Dialog Button(1) failed Name=="Open"/Button verification.' })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'H03_DIALOG_OPEN_BUTTON_MISMATCH'; Message = 'Dialog Button(1) does not match expected Button Name=="Open".' }
    }

    $btnRes = Invoke-WinAppCliBounded -Session $Session -Verb 'invoke' -TargetAutomationId '1' -Arguments @(
        'ui', 'invoke', '1', '--action', 'invoke', '--type', 'Button', '-w', $dlgHwndStr
    )
    if (-not $btnRes.Success) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportInvoke'; reasonCode = 'H03_DIALOG_OPEN_INVOKE_FAILED'; message = (ConvertTo-SanitizedEvidenceText -InputText $btnRes.Message) })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'H03_DIALOG_OPEN_INVOKE_FAILED'; Message = $btnRes.Message }
    }

    # State: AwaitingDialogClose (live-only bounded 10s poll; immediately aborts on unexpected modal!)
    $Session.ModalState = 'AwaitingDialogClose'
    $closed = $false
    $closeSw = [System.Diagnostics.Stopwatch]::StartNew()
    $closeAttempt = 0
    while ($true) {
        $closeAttempt++
        $cCheck = Test-ModalWindowState -Session $Session -ExpectedState 'AwaitingDialogClose' -ExpectedDialogHwnd $dlgHwnd
        if (-not $cCheck.IsSafe) {
            $Session.GlobalSafetyAbort = $true
            $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportClose'; reasonCode = $cCheck.ReasonCode; message = (ConvertTo-SanitizedEvidenceText -InputText $cCheck.Message) })
            return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = $cCheck.ReasonCode; Message = $cCheck.Message }
        }
        if ($cCheck.ReasonCode -eq 'DIALOG_CLOSED') {
            $closed = $true
            break
        }
        if ($isLiveMode) {
            if ($closeSw.ElapsedMilliseconds -ge 10000) { break }
            [WinForge.UIAcceptance.NativeWindow]::WaitPollIntervalMs(50)
        }
        else {
            if ($closeAttempt -ge $MaxPollAttempts) { break }
        }
    }

    if (-not $closed) {
        $Session.GlobalSafetyAbort = $true
        $Session.SafetyEvents.Add([ordered]@{ stage = 'ModalImportClose'; reasonCode = 'H03_DIALOG_CLOSE_TIMEOUT'; message = 'Import dialog did not close cleanly; zero dismissal keys sent.' })
        return [PSCustomObject]@{ Success = $false; Status = 'GLOBAL_SAFETY_ABORT'; ExitCode = 10; ReasonCode = 'H03_DIALOG_CLOSE_TIMEOUT'; Message = 'Import dialog close timed out.' }
    }

    $Session.ModalState = 'None'
    return [PSCustomObject]@{
        Success       = $true
        Status        = 'PASS'
        ExitCode      = 0
        ReasonCode    = 'OK'
        FixtureSha256 = $fixtureSha
        Message       = 'Synthetic fixture imported via verified #32770 state machine.'
    }
}

# 10. Save-UIGatedScreenshot (H02 / SA04 Pre-Capture Decision Gate)
function Save-UIGatedScreenshot {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][object]$Session,
        [Parameter(Mandatory)][string]$ScenarioId,
        [Parameter(Mandatory)][string]$ScreenKind,
        [bool]$VerifiedContentSafe = $false,
        [bool]$HasImportError = $false,
        [bool]$HasExportError = $false,
        [bool]$HasError = $false,
        [bool]$HasWarning = $false,
        [AllowEmptyString()][string]$ExportStatusMessage = '',
        [AllowEmptyString()][string]$ImportStatusMessage = ''
    )

    # Gate 1: SA04 Surface isolation MUST be verified BEFORE creating any path or .tmp file!
    if (-not [bool](Get-SafeProp $Session.Capabilities 'ScreenshotSurfaceIsolationVerified' $false)) {
        return [PSCustomObject]@{
            Success           = $false
            Status            = 'BLOCKED'
            ExitCode          = 2
            ReasonCode        = 'SA04_SCREENSHOT_SURFACE_UNVERIFIED'
            Message           = 'Screenshot surface isolation is unverified on current runtime; zero files created.'
            RelativePath      = $null
            DistributionScope = $null
        }
    }

    # Gate 2: LogsView is unconditionally blocked under BOTH StrictPrivacy and OperatorLocalVisualReview
    $curView = [string](Get-SafeProp $Session 'CurrentView' '')
    if ($ScreenKind -match '^Logs' -or $curView -match '^Logs') {
        return [PSCustomObject]@{
            Success           = $false
            Status            = 'BLOCKED'
            ExitCode          = 2
            ReasonCode        = 'SA04_LOGS_SCREENSHOT_PROHIBITED'
            Message           = 'Screenshots on LogsView are unconditionally prohibited under all privacy modes.'
            RelativePath      = $null
            DistributionScope = $null
        }
    }

    # Gate 3: Never capture with open modal
    if ($Session.ModalState -ne 'None') {
        return [PSCustomObject]@{
            Success           = $false
            Status            = 'BLOCKED'
            ExitCode          = 2
            ReasonCode        = 'SA04_MODAL_OPEN_SCREENSHOT_PROHIBITED'
            Message           = 'Screenshots while a modal dialog is open are prohibited.'
            RelativePath      = $null
            DistributionScope = $null
        }
    }

    $privacyMode = [string]$Session.Config.PrivacyMode
    $distributionScope = 'Shareable'
    $subDirName = 'screenshots'

    if ($privacyMode -ceq 'StrictPrivacy') {
        $strictAllowedScreens = @('AppsPackageBuilder', 'AppsImportedSynthetic')
        if (-not ($strictAllowedScreens -ccontains $ScreenKind)) {
            return [PSCustomObject]@{
                Success           = $false
                Status            = 'BLOCKED'
                ExitCode          = 2
                ReasonCode        = 'SA04_STRICT_PRIVACY_SCREEN_PROHIBITED'
                Message           = "Screen '$ScreenKind' is not on the StrictPrivacy screenshot allowlist."
                RelativePath      = $null
                DistributionScope = $null
            }
        }
        if ($HasImportError -or $HasExportError -or $HasError -or $HasWarning -or -not [string]::IsNullOrWhiteSpace($ExportStatusMessage) -or -not [string]::IsNullOrWhiteSpace($ImportStatusMessage)) {
            return [PSCustomObject]@{
                Success           = $false
                Status            = 'BLOCKED'
                ExitCode          = 2
                ReasonCode        = 'SA04_ERROR_OR_STATUS_BANNER_ACTIVE'
                Message           = 'StrictPrivacy blocks screenshot capture while error, warning, or import/export status banner is active.'
                RelativePath      = $null
                DistributionScope = $null
            }
        }
        if (-not $VerifiedContentSafe) {
            return [PSCustomObject]@{
                Success           = $false
                Status            = 'BLOCKED'
                ExitCode          = 2
                ReasonCode        = 'SA04_CONTENT_SAFETY_UNATTESTED'
                Message           = 'StrictPrivacy requires explicit VerifiedContentSafe attestation (not automatic assumption).'
                RelativePath      = $null
                DistributionScope = $null
            }
        }
    }
    elseif ($privacyMode -ceq 'OperatorLocalVisualReview') {
        $distributionScope = 'LocalOnly'
        $subDirName = 'local-visual-review'
    }
    else {
        return [PSCustomObject]@{ Success = $false; Status = 'BLOCKED'; ExitCode = 2; ReasonCode = 'SA04_UNKNOWN_PRIVACY_MODE'; Message = 'Unknown privacy mode.'; RelativePath = $null; DistributionScope = $null }
    }

    # Gate passed — now create target directory & capture to atomic .<8hex>.tmp.png (preserves .png extension for live CLI)
    $safeBase = ($ScenarioId -creplace '[^A-Za-z0-9_-]', '_')
    $safeName = "$safeBase.png"
    $relPath = "$subDirName/$safeName"
    $destDir = Join-Path $Session.RunDirectory $subDirName
    $destPath = Join-Path $destDir $safeName
    $tmpPath = Join-Path $destDir ("$safeBase." + ([Guid]::NewGuid().ToString('N')).Substring(0, 8) + '.tmp.png')

    if (-not [System.IO.Directory]::Exists($destDir)) {
        [void][System.IO.Directory]::CreateDirectory($destDir)
    }

    $hwndStr = ([IntPtr]$Session.ProcessAnchor.MainHwnd).ToInt64().ToString()
    try {
        # NEVER passes --capture-screen!
        $capRes = Invoke-WinAppCliBounded -Session $Session -Verb 'screenshot' -TargetAutomationId $ScenarioId -Arguments @(
            'ui', 'screenshot', '-o', $tmpPath, '-w', $hwndStr
        )
        if (-not $capRes.Success -or -not [System.IO.File]::Exists($tmpPath)) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'SCREENSHOT_CAPTURE_FAILED'; Message = $capRes.Message; RelativePath = $null; DistributionScope = $null }
        }

        # Validate 8-byte PNG signature (structural format check ONLY — not content/isolation proof)
        $bytes = [System.IO.File]::ReadAllBytes($tmpPath)
        $pngSig = [byte[]]@(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
        $sigOk = ($bytes.Length -gt 8)
        if ($sigOk) {
            for ($i = 0; $i -lt 8; $i++) {
                if ($bytes[$i] -ne $pngSig[$i]) { $sigOk = $false; break }
            }
        }
        if (-not $sigOk) {
            return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'SCREENSHOT_INVALID_PNG_SIGNATURE'; Message = 'Captured file failed 8-byte PNG structural signature check.'; RelativePath = $null; DistributionScope = $null }
        }

        if ([System.IO.File]::Exists($destPath)) { [System.IO.File]::Delete($destPath) }
        [System.IO.File]::Move($tmpPath, $destPath)

        $Session.ApprovedVisualArtifacts.Add([PSCustomObject]@{
            ScenarioId        = $ScenarioId
            RelativePath      = $relPath
            DistributionScope = $distributionScope
        })

        return [PSCustomObject]@{
            Success           = $true
            Status            = 'CAPTURED'
            ExitCode          = 0
            ReasonCode        = 'OK'
            Message           = "Screenshot captured to $relPath ($distributionScope; PNG signature verified structurally)."
            RelativePath      = $relPath
            DistributionScope = $distributionScope
        }
    }
    catch {
        return [PSCustomObject]@{ Success = $false; Status = 'FAIL'; ExitCode = 1; ReasonCode = 'SCREENSHOT_WRITE_EXCEPTION'; Message = ConvertTo-SanitizedEvidenceText -InputText $_.Exception.Message; RelativePath = $null; DistributionScope = $null }
    }
    finally {
        if ([System.IO.File]::Exists($tmpPath)) {
            try { [System.IO.File]::Delete($tmpPath) } catch { }
        }
    }
}

# 11. New-UIScenarioResult (Typed Validated Scenario Result Record)
function New-UIScenarioResult {
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][string]$ScenarioId,
        [Parameter(Mandatory)][string]$Module,
        [Parameter(Mandatory)]
        [ValidateSet('PASS', 'CAPTURED', 'BLOCKED', 'FAIL', 'NOT_RUN', 'GLOBAL_SAFETY_ABORT')]
        [string]$State,
        [ValidateSet('Required', 'OptionalOmitted', 'OutOfScope')]
        [string]$Scope = 'Required',
        [bool]$Required = $true,
        [AllowEmptyString()][string]$ReasonCode = 'OK',
        [AllowEmptyString()][string]$Diagnostic = '',
        [AllowNull()][string]$VisualArtifactRelativePath = $null,
        [ValidateSet('None', 'Shareable', 'LocalOnly')]
        [string]$DistributionScope = 'None',
        [object]$Geometry = $null,
        [long]$DurationMs = 0
    )

    return [PSCustomObject]@{
        ScenarioId                 = $ScenarioId
        Module                     = $Module
        State                      = $State
        Scope                      = $Scope
        Required                   = $Required
        ReasonCode                 = $ReasonCode
        Diagnostic                 = ConvertTo-SanitizedEvidenceText -InputText $Diagnostic
        VisualArtifactRelativePath = $VisualArtifactRelativePath
        DistributionScope          = $DistributionScope
        Geometry                   = $Geometry
        DurationMs                 = $DurationMs
    }
}

# STRICT EXPORT CONTRACT: EXACTLY 11 PUBLIC FUNCTIONS ONLY
Export-ModuleMember -Function @(
    'Invoke-UIAcceptanceCampaign',
    'New-UIBuildReceipt',
    'Invoke-UINavigation',
    'Invoke-UIAllowedAction',
    'Assert-UIElementState',
    'Assert-UIDeploymentGateDisabled',
    'Invoke-UIVerifiedScroll',
    'Invoke-UIVerifiedResize',
    'Invoke-UISafeModalImport',
    'Save-UIGatedScreenshot',
    'New-UIScenarioResult'
)
