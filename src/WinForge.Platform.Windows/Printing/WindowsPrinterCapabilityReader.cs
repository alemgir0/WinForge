using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Helper for querying device capabilities from printer drivers via Win32 DeviceCapabilities API.
/// </summary>
internal static class WindowsPrinterCapabilityReader
{
    public static IReadOnlyList<PrinterPaperSize> QuerySupportedPapers(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int paperCount = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_PAPERS, IntPtr.Zero, IntPtr.Zero);
        if (paperCount <= 0)
        {
            return Array.Empty<PrinterPaperSize>();
        }

        short[] paperIds = new short[paperCount];
        string[] paperNames = new string[paperCount];
        POINT[] paperSizes = new POINT[paperCount];

        // 1. Read DC_PAPERS (WORD[])
        IntPtr pIds = Marshal.AllocHGlobal(paperCount * sizeof(short));
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_PAPERS, pIds, IntPtr.Zero);
            if (res > 0)
            {
                Marshal.Copy(pIds, paperIds, 0, Math.Min(res, paperCount));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pIds);
        }

        // 2. Read DC_PAPERNAMES (char[64][])
        int nameBufSize = paperCount * 64 * sizeof(char);
        IntPtr pNames = Marshal.AllocHGlobal(nameBufSize);
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_PAPERNAMES, pNames, IntPtr.Zero);
            if (res > 0)
            {
                for (int i = 0; i < Math.Min(res, paperCount); i++)
                {
                    IntPtr namePtr = IntPtr.Add(pNames, i * 64 * sizeof(char));
                    string? rawName = Marshal.PtrToStringUni(namePtr, 64);
                    int nullIndex = rawName != null ? rawName.IndexOf('\0') : -1;
                    paperNames[i] = (nullIndex >= 0 ? rawName![..nullIndex] : rawName)?.Trim() ?? string.Empty;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pNames);
        }

        // 3. Read DC_PAPERSIZE (POINT[])
        int sizeBufSize = paperCount * Marshal.SizeOf<POINT>();
        IntPtr pSizes = Marshal.AllocHGlobal(sizeBufSize);
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_PAPERSIZE, pSizes, IntPtr.Zero);
            if (res > 0)
            {
                int pointSize = Marshal.SizeOf<POINT>();
                for (int i = 0; i < Math.Min(res, paperCount); i++)
                {
                    IntPtr structPtr = IntPtr.Add(pSizes, i * pointSize);
                    paperSizes[i] = Marshal.PtrToStructure<POINT>(structPtr);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pSizes);
        }

        var results = new List<PrinterPaperSize>(paperCount);
        for (int i = 0; i < paperCount; i++)
        {
            short rawKind = paperIds[i];
            string displayName = !string.IsNullOrWhiteSpace(paperNames[i])
                ? paperNames[i]
                : StandardPrintingConstants.GetStandardPaperName(rawKind);

            int width = paperSizes[i].x;
            int length = paperSizes[i].y;

            results.Add(new PrinterPaperSize
            {
                RawKind = rawKind,
                Name = displayName,
                WidthTenthsOfMm = width > 0 ? width : null,
                LengthTenthsOfMm = length > 0 ? length : null,
                IsStandard = StandardPrintingConstants.IsStandardPaper(rawKind)
            });
        }

        return results;
    }

    public static IReadOnlyList<PrinterInputSource> QuerySupportedTrays(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int binCount = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_BINS, IntPtr.Zero, IntPtr.Zero);
        if (binCount <= 0)
        {
            return Array.Empty<PrinterInputSource>();
        }

        short[] binIds = new short[binCount];
        string[] binNames = new string[binCount];

        // 1. Read DC_BINS (WORD[])
        IntPtr pIds = Marshal.AllocHGlobal(binCount * sizeof(short));
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_BINS, pIds, IntPtr.Zero);
            if (res > 0)
            {
                Marshal.Copy(pIds, binIds, 0, Math.Min(res, binCount));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pIds);
        }

        // 2. Read DC_BINNAMES (char[24][])
        int nameBufSize = binCount * 24 * sizeof(char);
        IntPtr pNames = Marshal.AllocHGlobal(nameBufSize);
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_BINNAMES, pNames, IntPtr.Zero);
            if (res > 0)
            {
                for (int i = 0; i < Math.Min(res, binCount); i++)
                {
                    IntPtr namePtr = IntPtr.Add(pNames, i * 24 * sizeof(char));
                    string? rawName = Marshal.PtrToStringUni(namePtr, 24);
                    int nullIndex = rawName != null ? rawName.IndexOf('\0') : -1;
                    binNames[i] = (nullIndex >= 0 ? rawName![..nullIndex] : rawName)?.Trim() ?? string.Empty;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pNames);
        }

        var results = new List<PrinterInputSource>(binCount);
        for (int i = 0; i < binCount; i++)
        {
            short rawId = binIds[i];
            string stdName = StandardPrintingConstants.GetStandardBinName(rawId);
            string? driverName = !string.IsNullOrWhiteSpace(binNames[i]) ? binNames[i] : null;

            results.Add(new PrinterInputSource
            {
                RawId = rawId,
                StandardName = stdName,
                DriverName = driverName,
                IsStandard = StandardPrintingConstants.IsStandardBin(rawId)
            });
        }

        return results;
    }

    public static IReadOnlyList<PrinterMediaType> QuerySupportedMediaTypes(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int mediaCount = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_MEDIATYPES, IntPtr.Zero, IntPtr.Zero);
        if (mediaCount <= 0)
        {
            return Array.Empty<PrinterMediaType>();
        }

        uint[] mediaIds = new uint[mediaCount];
        string[] mediaNames = new string[mediaCount];

        // 1. Read DC_MEDIATYPES (DWORD[])
        IntPtr pIds = Marshal.AllocHGlobal(mediaCount * sizeof(uint));
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_MEDIATYPES, pIds, IntPtr.Zero);
            if (res > 0)
            {
                int[] temp = new int[mediaCount];
                Marshal.Copy(pIds, temp, 0, Math.Min(res, mediaCount));
                for (int i = 0; i < temp.Length; i++)
                {
                    mediaIds[i] = (uint)temp[i];
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pIds);
        }

        // 2. Read DC_MEDIATYPENAMES (char[64][])
        int nameBufSize = mediaCount * 64 * sizeof(char);
        IntPtr pNames = Marshal.AllocHGlobal(nameBufSize);
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_MEDIATYPENAMES, pNames, IntPtr.Zero);
            if (res > 0)
            {
                for (int i = 0; i < Math.Min(res, mediaCount); i++)
                {
                    IntPtr namePtr = IntPtr.Add(pNames, i * 64 * sizeof(char));
                    string? rawName = Marshal.PtrToStringUni(namePtr, 64);
                    int nullIndex = rawName != null ? rawName.IndexOf('\0') : -1;
                    mediaNames[i] = (nullIndex >= 0 ? rawName![..nullIndex] : rawName)?.Trim() ?? string.Empty;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pNames);
        }

        var results = new List<PrinterMediaType>(mediaCount);
        for (int i = 0; i < mediaCount; i++)
        {
            uint rawId = mediaIds[i];
            string stdName = StandardPrintingConstants.GetStandardMediaTypeName(rawId);
            string? driverName = !string.IsNullOrWhiteSpace(mediaNames[i]) ? mediaNames[i] : null;

            results.Add(new PrinterMediaType
            {
                RawId = rawId,
                StandardName = stdName,
                DriverName = driverName,
                IsStandard = StandardPrintingConstants.IsStandardMediaType(rawId)
            });
        }

        return results;
    }

    public static IReadOnlyList<string> QueryReadyMediaForms(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int formCount = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_MEDIAREADY, IntPtr.Zero, IntPtr.Zero);
        if (formCount <= 0)
        {
            return Array.Empty<string>();
        }

        int nameBufSize = formCount * 64 * sizeof(char);
        IntPtr pNames = Marshal.AllocHGlobal(nameBufSize);
        try
        {
            int res = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_MEDIAREADY, pNames, IntPtr.Zero);
            if (res > 0)
            {
                var forms = new List<string>(res);
                for (int i = 0; i < res; i++)
                {
                    IntPtr namePtr = IntPtr.Add(pNames, i * 64 * sizeof(char));
                    string? rawName = Marshal.PtrToStringUni(namePtr, 64);
                    int nullIndex = rawName != null ? rawName.IndexOf('\0') : -1;
                    string cleaned = (nullIndex >= 0 ? rawName![..nullIndex] : rawName)?.Trim() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        forms.Add(cleaned);
                    }
                }
                return forms;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pNames);
        }

        return Array.Empty<string>();
    }

    public static bool? QueryDuplexSupport(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_DUPLEX, IntPtr.Zero, IntPtr.Zero);
        return result switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    public static bool? QueryColorSupport(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_COLORDEVICE, IntPtr.Zero, IntPtr.Zero);
        return result switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    public static bool? QueryCollateSupport(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_COLLATE, IntPtr.Zero, IntPtr.Zero);
        return result switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    public static int? QueryMaxCopies(string printerName, string? portName = null, List<string>? warnings = null)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_COPIES, IntPtr.Zero, IntPtr.Zero);
        return result > 0 ? result : null;
    }
}
