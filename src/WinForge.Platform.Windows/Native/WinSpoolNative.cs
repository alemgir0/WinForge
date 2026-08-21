using System.Runtime.InteropServices;

namespace WinForge.Platform.Windows.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct SYSTEMTIME
{
    public ushort wYear;
    public ushort wMonth;
    public ushort wDayOfWeek;
    public ushort wDay;
    public ushort wHour;
    public ushort wMinute;
    public ushort wSecond;
    public ushort wMilliseconds;

    public DateTimeOffset? ToDateTimeOffset()
    {
        if (wYear == 0) return null;
        try
        {
            return new DateTimeOffset(new DateTime(wYear, wMonth, wDay, wHour, wMinute, wSecond, wMilliseconds, DateTimeKind.Utc));
        }
        catch
        {
            return null;
        }
    }
}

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

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DRIVER_INFO_2
{
    public uint cVersion;
    public IntPtr pName;
    public IntPtr pEnvironment;
    public IntPtr pDriverPath;
    public IntPtr pDataFile;
    public IntPtr pConfigFile;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DRIVER_INFO_8
{
    public uint cVersion;
    public IntPtr pName;
    public IntPtr pEnvironment;
    public IntPtr pDriverPath;
    public IntPtr pDataFile;
    public IntPtr pConfigFile;
    public IntPtr pHelpFile;
    public IntPtr pDependentFiles;
    public IntPtr pMonitorName;
    public IntPtr pDefaultDataType;
    public IntPtr pszzPreviousNames;
    public long ftDriverDate;
    public ulong dwlDriverVersion;
    public IntPtr pszMfgName;
    public IntPtr pszOEMUrl;
    public IntPtr pszHardwareID;
    public IntPtr pszProvider;
    public IntPtr pszPrintProcessor;
    public IntPtr pszVendorSetup;
    public IntPtr pszzColorProfiles;
    public IntPtr pszInfPath;
    public uint dwPrinterDriverAttributes;
    public IntPtr pszzCoreDriverDependencies;
    public long ftMinInboxDriverVerDate;
    public ulong dwlMinInboxDriverVerVersion;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PORT_INFO_1
{
    public IntPtr pPortName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PORT_INFO_2
{
    public IntPtr pPortName;
    public IntPtr pMonitorName;
    public IntPtr pDescription;
    public uint fPortType;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PRINTPROCESSOR_INFO_1
{
    public IntPtr pName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DATATYPES_INFO_1
{
    public IntPtr pName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PRINTER_INFO_9
{
    public IntPtr pDevMode;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MONITOR_INFO_1
{
    public IntPtr pName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MONITOR_INFO_2
{
    public IntPtr pName;
    public IntPtr pEnvironment;
    public IntPtr pDLLName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PORT_DATA_1
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    public string sztPortName;

    public uint dwVersion;
    public uint dwProtocol;
    public uint cbSize;
    public uint dwReserved;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 49)]
    public string sztHostAddress;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)]
    public string sztSNMPCommunity;

    public uint dwDoubleSpool;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)]
    public string sztQueue;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
    public string sztIPAddress;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 540)]
    public byte[] Reserved;

    public uint dwPortNumber;
    public uint dwSNMPEnabled;
    public uint dwSNMPDevIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CONFIG_INFO_DATA_1
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
    public byte[] Reserved;

    public uint dwVersion;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DELETE_PORT_DATA_1
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    public string sztPortName;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 98)]
    public byte[] Reserved;

    public uint dwVersion;
    public uint dwReserved;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PRINTER_DEFAULTS
{
    public IntPtr pDataType;
    public IntPtr pDevMode;
    public uint DesiredAccess;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct JOB_INFO_1
{
    public uint JobId;
    public IntPtr pPrinterName;
    public IntPtr pMachineName;
    public IntPtr pUserName;
    public IntPtr pDocument;
    public IntPtr pDatatype;
    public IntPtr pStatus;
    public uint Status;
    public uint Priority;
    public uint Position;
    public uint TotalPages;
    public uint PagesPrinted;
    public SYSTEMTIME Submitted;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct JOB_INFO_2
{
    public uint JobId;
    public IntPtr pPrinterName;
    public IntPtr pMachineName;
    public IntPtr pUserName;
    public IntPtr pDocument;
    public IntPtr pNotifyName;
    public IntPtr pDatatype;
    public IntPtr pPrintProcessor;
    public IntPtr pParameters;
    public IntPtr pDriverName;
    public IntPtr pDevMode;
    public IntPtr pStatus;
    public IntPtr pSecurityDescriptor;
    public uint Status;
    public uint Priority;
    public uint Position;
    public uint StartTime;
    public uint UntilTime;
    public uint TotalPages;
    public uint Size;
    public SYSTEMTIME Submitted;
    public uint Time;
    public uint PagesPrinted;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DEVMODEW
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string dmDeviceName;
    public ushort dmSpecVersion;
    public ushort dmDriverVersion;
    public ushort dmSize;
    public ushort dmDriverExtra;
    public uint dmFields;
    public short dmOrientation;
    public short dmPaperSize;
    public short dmPaperLength;
    public short dmPaperWidth;
    public short dmScale;
    public short dmCopies;
    public short dmDefaultSource;
    public short dmPrintQuality;
    public short dmColor;
    public short dmDuplex;
    public short dmYResolution;
    public short dmTTOption;
    public short dmCollate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string dmFormName;
    public ushort dmLogPixels;
    public uint dmBitsPerPel;
    public uint dmPelsWidth;
    public uint dmPelsHeight;
    public uint dmNup;
    public uint dmDisplayFrequency;
    public uint dmICMMethod;
    public uint dmICMIntent;
    public uint dmMediaType;
    public uint dmDitherType;
    public uint dmReserved1;
    public uint dmReserved2;
    public uint dmPanningWidth;
    public uint dmPanningHeight;
}

[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    public int x;
    public int y;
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

    public const uint DM_OUT_BUFFER = 2; // Copy current settings to output buffer

    // Printer Change Notification Constants (winspool.h)
    public const uint PRINTER_CHANGE_ADD_PRINTER = 0x00000001;
    public const uint PRINTER_CHANGE_SET_PRINTER = 0x00000002;
    public const uint PRINTER_CHANGE_DELETE_PRINTER = 0x00000004;
    public const uint PRINTER_CHANGE_FAILED_ADD_PRINTER = 0x00000008;
    public const uint PRINTER_CHANGE_ADD_JOB = 0x00000100;
    public const uint PRINTER_CHANGE_SET_JOB = 0x00000200;
    public const uint PRINTER_CHANGE_DELETE_JOB = 0x00000400;
    public const uint PRINTER_CHANGE_WRITE_JOB = 0x00000800;
    public const uint PRINTER_CHANGE_JOB = 0x0000FF00;
    public const uint PRINTER_CHANGE_ALL = 0x7777FFFF;

    // DeviceCapabilities capabilities constants (wingdi.h)
    public const ushort DC_FIELDS = 1;
    public const ushort DC_PAPERS = 2;
    public const ushort DC_PAPERSIZE = 3;
    public const ushort DC_MINEXTENT = 4;
    public const ushort DC_MAXEXTENT = 5;
    public const ushort DC_BINS = 6;
    public const ushort DC_DUPLEX = 7;
    public const ushort DC_SIZE = 8;
    public const ushort DC_EXTRA = 9;
    public const ushort DC_VERSION = 10;
    public const ushort DC_DRIVER = 11;
    public const ushort DC_BINNAMES = 12;
    public const ushort DC_ENUMRESOLUTIONS = 13;
    public const ushort DC_FILEDEPENDENCIES = 14;
    public const ushort DC_TRUETYPE = 15;
    public const ushort DC_PAPERNAMES = 16;
    public const ushort DC_ORIENTATION = 17;
    public const ushort DC_COPIES = 18;
    public const ushort DC_COLLATE = 22;
    public const ushort DC_MEDIAREADY = 29;
    public const ushort DC_COLORDEVICE = 32;
    public const ushort DC_NUP = 33;
    public const ushort DC_MEDIATYPENAMES = 34;
    public const ushort DC_MEDIATYPES = 35;

    // Standard DEVMODE media types (wingdi.h)
    public const uint DMMEDIA_STANDARD = 1;
    public const uint DMMEDIA_TRANSPARENCY = 2;
    public const uint DMMEDIA_GLOSSY = 3;
    public const uint DMMEDIA_USER = 256;

    // Standard Windows access rights (winnt.h)
    public const uint STANDARD_RIGHTS_REQUIRED = 0x000F0000;

    // Standard printer access rights (winspool.h)
    public const uint PRINTER_ACCESS_ADMINISTER = 0x00000004;
    public const uint PRINTER_ACCESS_USE = 0x00000008;
    public const uint PRINTER_ALL_ACCESS = STANDARD_RIGHTS_REQUIRED | PRINTER_ACCESS_ADMINISTER | PRINTER_ACCESS_USE; // 0x000F000C

    // Print Server Access Rights (winspool.h)
    public const uint SERVER_ACCESS_ADMINISTER = 0x00000001;
    public const uint SERVER_ACCESS_ENUMERATE = 0x00000002;
    public const uint SERVER_ALL_ACCESS = STANDARD_RIGHTS_REQUIRED | SERVER_ACCESS_ADMINISTER | SERVER_ACCESS_ENUMERATE;

    // TCPMON constants (tcpxcv.h)
    public const uint PROTOCOL_RAWTCP_TYPE = 1;
    public const uint PROTOCOL_LPR_TYPE = 2;
    public const int MAX_PORTNAME_LEN = 64;
    public const int MAX_NETWORKNAME_LEN = 49;
    public const int MAX_SNMP_COMMUNITY_STR_LEN = 33;
    public const int MAX_QUEUENAME_LEN = 33;
    public const int MAX_IPADDR_STR_LEN = 16;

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

    [LibraryImport("winspool.drv", EntryPoint = "SetDefaultPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetDefaultPrinter([MarshalAs(UnmanagedType.LPWStr)] string? pszPrinter);

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenPrinter(
        string pPrinterName,
        out SafePrinterHandle phPrinter,
        IntPtr pDefault);

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenPrinter(
        string pPrinterName,
        out SafePrinterHandle phPrinter,
        in PRINTER_DEFAULTS pDefault);

    [LibraryImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClosePrinter(IntPtr hPrinter);

    [LibraryImport("winspool.drv", EntryPoint = "DeletePrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeletePrinter(SafePrinterHandle hPrinter);

    [LibraryImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetPrinter(
        SafePrinterHandle hPrinter,
        uint level,
        IntPtr pPrinter,
        uint cbBuf,
        out uint pcbNeeded);

    [LibraryImport("winspool.drv", EntryPoint = "SetPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetPrinter(
        SafePrinterHandle hPrinter,
        uint level,
        IntPtr pPrinter,
        uint command);

    [LibraryImport("winspool.drv", EntryPoint = "DocumentPropertiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DocumentProperties(
        IntPtr hWnd,
        SafePrinterHandle hPrinter,
        string pDeviceName,
        IntPtr pDevModeOutput,
        IntPtr pDevModeInput,
        uint fMode);

    [LibraryImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DeviceCapabilities(
        string pDevice,
        string? pPort,
        ushort fwCapability,
        IntPtr pOutput,
        IntPtr pDevMode);

    [LibraryImport("winspool.drv", EntryPoint = "FindFirstPrinterChangeNotification", SetLastError = true)]
    public static partial SafePrinterChangeNotificationHandle FindFirstPrinterChangeNotification(
        SafePrinterHandle hPrinter,
        uint fdwFilter,
        uint fdwOptions,
        IntPtr pPrinterNotifyOptions);

    [LibraryImport("winspool.drv", EntryPoint = "FindNextPrinterChangeNotification", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindNextPrinterChangeNotification(
        SafePrinterChangeNotificationHandle hChange,
        out uint pdwChange,
        IntPtr pPrinterNotifyOptions,
        out IntPtr ppPrinterNotifyInfo);

    [LibraryImport("winspool.drv", EntryPoint = "FindClosePrinterChangeNotification", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClosePrinterChangeNotification(IntPtr hChange);

    [LibraryImport("winspool.drv", EntryPoint = "FreePrinterNotifyInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FreePrinterNotifyInfo(IntPtr pPrinterNotifyInfo);

    [LibraryImport("winspool.drv", EntryPoint = "EnumJobsW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumJobs(
        SafePrinterHandle hPrinter,
        uint firstJob,
        uint noJobs,
        uint level,
        IntPtr pJob,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "GetJobW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetJob(
        SafePrinterHandle hPrinter,
        uint jobId,
        uint level,
        IntPtr pJob,
        uint cbBuf,
        out uint pcbNeeded);

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrinterDriversW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPrinterDrivers(
        [MarshalAs(UnmanagedType.LPWStr)] string? pName,
        [MarshalAs(UnmanagedType.LPWStr)] string? pEnvironment,
        uint level,
        IntPtr pDriverInfo,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "EnumPortsW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPorts(
        [MarshalAs(UnmanagedType.LPWStr)] string? pName,
        uint level,
        IntPtr pPorts,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "AddPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafePrinterHandle AddPrinter(
        [MarshalAs(UnmanagedType.LPWStr)] string? pName,
        uint level,
        IntPtr pPrinter);

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintProcessorsW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPrintProcessors(
        [MarshalAs(UnmanagedType.LPWStr)] string? pName,
        [MarshalAs(UnmanagedType.LPWStr)] string? pEnvironment,
        uint level,
        IntPtr pPrintProcessorInfo,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintProcessorDatatypesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPrintProcessorDatatypes(
        [MarshalAs(UnmanagedType.LPWStr)] string? pName,
        [MarshalAs(UnmanagedType.LPWStr)] string? pPrintProcessorName,
        uint level,
        IntPtr pDatatypes,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "EnumMonitorsW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumMonitors(
        [MarshalAs(UnmanagedType.LPWStr)] string? pName,
        uint level,
        IntPtr pMonitors,
        uint cbBuf,
        out uint pcbNeeded,
        out uint pcReturned);

    [LibraryImport("winspool.drv", EntryPoint = "XcvDataW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool XcvData(
        SafePrinterHandle hXcv,
        string pszDataName,
        IntPtr pInputData,
        uint cbInputData,
        IntPtr pOutputData,
        uint cbOutputData,
        out uint pcbOutputNeeded,
        out uint pdwStatus);
}
