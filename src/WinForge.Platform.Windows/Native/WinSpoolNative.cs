using System.Runtime.InteropServices;

namespace WinForge.Platform.Windows.Native;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PRINTER_INFO_2
{
    public IntPtr pServerName;
    public IntPtr pPrinterName;
    public IntPtr pShareName;
    public IntPtr pPortName;
    public IntPtr pDriverName;
    public IntPtr pComment;
    public IntPtr pLocation;
    public IntPtr pDevMode;
    public IntPtr pSepFile;
    public IntPtr pPrintProcessor;
    public IntPtr pDatatype;
    public IntPtr pParameters;
    public IntPtr pSecurityDescriptor;
    public uint Attributes;
    public uint Priority;
    public uint DefaultPriority;
    public uint StartTime;
    public uint UntilTime;
    public uint Status;
    public uint cJobs;
    public uint AveragePPM;
}

[Flags]
internal enum PrinterAttributes : uint
{
    PRINTER_ATTRIBUTE_QUEUED = 0x00000001,
    PRINTER_ATTRIBUTE_DIRECT = 0x00000002,
    PRINTER_ATTRIBUTE_SHARED = 0x00000008,
    PRINTER_ATTRIBUTE_NETWORK = 0x00000010,
    PRINTER_ATTRIBUTE_HIDDEN = 0x00000020,
    PRINTER_ATTRIBUTE_LOCAL = 0x00000040,
    PRINTER_ATTRIBUTE_ENABLE_DEVQ = 0x00000080,
    PRINTER_ATTRIBUTE_KEEPPRINTEDJOBS = 0x00000100,
    PRINTER_ATTRIBUTE_DO_COMPLETE_FIRST = 0x00000200,
    PRINTER_ATTRIBUTE_WORK_OFFLINE = 0x00000400,
    PRINTER_ATTRIBUTE_ENABLE_BIDI = 0x00000800,
    PRINTER_ATTRIBUTE_RAW_ONLY = 0x00001000,
    PRINTER_ATTRIBUTE_PUBLISHED = 0x00002000,
    PRINTER_ATTRIBUTE_FAX = 0x00004000,
    PRINTER_ATTRIBUTE_TS = 0x00008000,
    PRINTER_ATTRIBUTE_PUSHED_USER = 0x00020000,
    PRINTER_ATTRIBUTE_PUSHED_MACHINE = 0x00040000,
    PRINTER_ATTRIBUTE_MACHINE = 0x00080000,
    PRINTER_ATTRIBUTE_FRIENDLY_NAME = 0x00100000,
}

internal static partial class WinSpoolNative
{
    public const uint PRINTER_ENUM_DEFAULT = 0x00000001;
    public const uint PRINTER_ENUM_LOCAL = 0x00000002;
    public const uint PRINTER_ENUM_CONNECTIONS = 0x00000004;

    public const int ERROR_SUCCESS = 0;
    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_INSUFFICIENT_BUFFER = 122;

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPrinters(
        uint flags,
        [MarshalAs(UnmanagedType.LPWStr)] string? name,
        uint level,
        IntPtr pPrinterEnum,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDefaultPrinter(
        IntPtr pszBuffer,
        ref uint pcchBuffer);
}
