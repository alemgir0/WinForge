using System.Collections.ObjectModel;
using System.Printing;
using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation of <see cref="IPrinterConfigurationProvider"/> using Win32 Spooler, GDI, and System.Printing APIs.
/// </summary>
public sealed class WindowsPrinterConfigurationProvider : IPrinterConfigurationProvider
{
    public Task<PrinterConfigurationSnapshot> GetConfigurationAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => GetConfigurationCore(printerName, cancellationToken), cancellationToken);
    }

    public Task<PrinterCapabilitiesSnapshot> GetCapabilitiesAsync(string printerName, string? portName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => GetCapabilitiesCore(printerName, portName, cancellationToken), cancellationToken);
    }

    public Task<PrintTicketDiagnosticsSnapshot> GetPrintTicketDiagnosticsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => GetPrintTicketDiagnosticsCore(printerName, cancellationToken), cancellationToken);
    }

    private static PrinterConfigurationSnapshot GetConfigurationCore(string printerName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();

        if (!WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) || hPrinter.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            warnings.Add($"OpenPrinter failed with Win32 error {error}.");
            return new PrinterConfigurationSnapshot
            {
                PrinterName = printerName,
                HasDevMode = false,
                DiagnosticWarnings = warnings
            };
        }

        using (hPrinter)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Attempt 1: DocumentProperties to get driver-validated DEVMODE
            int dmSizeNeeded = WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinter, printerName, IntPtr.Zero, IntPtr.Zero, 0);

            if (dmSizeNeeded > 0)
            {
                IntPtr pDevMode = Marshal.AllocHGlobal(dmSizeNeeded);
                try
                {
                    int docPropResult = WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinter, printerName, pDevMode, IntPtr.Zero, WinSpoolNative.DM_OUT_BUFFER);
                    if (docPropResult == 1 || docPropResult > 0) // IDOK
                    {
                        var devMode = Marshal.PtrToStructure<DEVMODEW>(pDevMode);
                        return MapDevModeToSnapshot(printerName, devMode, warnings);
                    }

                    int lastErr = Marshal.GetLastPInvokeError();
                    warnings.Add($"DocumentProperties returned error {docPropResult} (Win32 {lastErr}). Falling back to GetPrinter.");
                }
                finally
                {
                    Marshal.FreeHGlobal(pDevMode);
                }
            }
            else
            {
                warnings.Add("DocumentProperties buffer size query returned 0. Falling back to GetPrinter.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Attempt 2: Fallback to GetPrinter (Level 2) PRINTER_INFO_2.pDevMode
            WinSpoolNative.GetPrinter(hPrinter, 2, IntPtr.Zero, 0, out uint bytesNeeded);
            if (bytesNeeded > 0)
            {
                IntPtr pPrinterInfo = Marshal.AllocHGlobal((nint)bytesNeeded);
                try
                {
                    if (WinSpoolNative.GetPrinter(hPrinter, 2, pPrinterInfo, bytesNeeded, out _))
                    {
                        var info = Marshal.PtrToStructure<PRINTER_INFO_2>(pPrinterInfo);
                        if (info.pDevMode != IntPtr.Zero)
                        {
                            var devMode = Marshal.PtrToStructure<DEVMODEW>(info.pDevMode);
                            return MapDevModeToSnapshot(printerName, devMode, warnings);
                        }

                        warnings.Add("GetPrinter succeeded but pDevMode was null.");
                    }
                    else
                    {
                        int getPrinterErr = Marshal.GetLastPInvokeError();
                        warnings.Add($"GetPrinter level 2 failed with Win32 error {getPrinterErr}.");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(pPrinterInfo);
                }
            }
            else
            {
                warnings.Add("GetPrinter buffer size query returned 0.");
            }
        }

        return new PrinterConfigurationSnapshot
        {
            PrinterName = printerName,
            HasDevMode = false,
            DiagnosticWarnings = warnings
        };
    }

    private static PrinterConfigurationSnapshot MapDevModeToSnapshot(string printerName, DEVMODEW dm, List<string> warnings)
    {
        var fields = (DevModeFields)dm.dmFields;

        // Orientation
        var orientation = PrinterOrientation.Unknown;
        if ((fields & DevModeFields.Orientation) != 0)
        {
            orientation = dm.dmOrientation switch
            {
                1 => PrinterOrientation.Portrait,
                2 => PrinterOrientation.Landscape,
                _ => PrinterOrientation.Unknown
            };
        }

        // Paper
        PrinterPaperSize? paper = null;
        if ((fields & DevModeFields.PaperSize) != 0)
        {
            short rawKind = dm.dmPaperSize;
            int? width = ((fields & DevModeFields.PaperWidth) != 0 && dm.dmPaperWidth > 0) ? (int)dm.dmPaperWidth : null;
            int? length = ((fields & DevModeFields.PaperLength) != 0 && dm.dmPaperLength > 0) ? (int)dm.dmPaperLength : null;
            string name = StandardPrintingConstants.GetStandardPaperName(rawKind);
            bool isStd = StandardPrintingConstants.IsStandardPaper(rawKind);

            paper = new PrinterPaperSize
            {
                RawKind = rawKind,
                Name = name,
                WidthTenthsOfMm = width,
                LengthTenthsOfMm = length,
                IsStandard = isStd
            };
        }

        // Input Source / Tray (Standard semantics preserved explicitly)
        PrinterInputSource? inputSource = null;
        if ((fields & DevModeFields.DefaultSource) != 0)
        {
            short rawId = dm.dmDefaultSource;
            string stdName = StandardPrintingConstants.GetStandardBinName(rawId);
            bool isStd = StandardPrintingConstants.IsStandardBin(rawId);

            inputSource = new PrinterInputSource
            {
                RawId = rawId,
                StandardName = stdName,
                DriverName = null,
                IsStandard = isStd
            };
        }

        // Media Type (Standard semantics preserved explicitly)
        PrinterMediaType? mediaType = null;
        if ((fields & DevModeFields.MediaType) != 0)
        {
            uint rawMedia = dm.dmMediaType;
            string stdMediaName = StandardPrintingConstants.GetStandardMediaTypeName(rawMedia);
            bool isStdMedia = StandardPrintingConstants.IsStandardMediaType(rawMedia);

            mediaType = new PrinterMediaType
            {
                RawId = rawMedia,
                StandardName = stdMediaName,
                DriverName = null,
                IsStandard = isStdMedia
            };
        }

        // FormName
        string? formName = null;
        if ((fields & DevModeFields.FormName) != 0 && !string.IsNullOrWhiteSpace(dm.dmFormName))
        {
            formName = dm.dmFormName.Trim();
        }

        // Duplex
        var duplex = PrinterDuplex.Unknown;
        if ((fields & DevModeFields.Duplex) != 0)
        {
            duplex = dm.dmDuplex switch
            {
                1 => PrinterDuplex.Simplex,
                2 => PrinterDuplex.Vertical,
                3 => PrinterDuplex.Horizontal,
                _ => PrinterDuplex.Unknown
            };
        }

        // Color
        var color = PrinterColorMode.Unknown;
        if ((fields & DevModeFields.Color) != 0)
        {
            color = dm.dmColor switch
            {
                1 => PrinterColorMode.Monochrome,
                2 => PrinterColorMode.Color,
                _ => PrinterColorMode.Unknown
            };
        }

        // Copies
        int? copies = (fields & DevModeFields.Copies) != 0 && dm.dmCopies > 0 ? dm.dmCopies : null;

        // Scale
        int? scale = (fields & DevModeFields.Scale) != 0 && dm.dmScale > 0 ? dm.dmScale : null;

        // Print Quality
        string? printQuality = null;
        if ((fields & DevModeFields.PrintQuality) != 0)
        {
            printQuality = dm.dmPrintQuality switch
            {
                -4 => "High",
                -3 => "Medium",
                -2 => "Low",
                -1 => "Draft",
                > 0 => $"{dm.dmPrintQuality} DPI",
                _ => null
            };
        }

        int? yResolution = (fields & DevModeFields.YResolution) != 0 && dm.dmYResolution > 0 ? dm.dmYResolution : null;

        return new PrinterConfigurationSnapshot
        {
            PrinterName = printerName,
            Orientation = orientation,
            Paper = paper,
            InputSource = inputSource,
            MediaType = mediaType,
            Duplex = duplex,
            Color = color,
            Copies = copies,
            Scale = scale,
            FormName = formName,
            PrintQuality = printQuality,
            YResolution = yResolution,
            Fields = fields,
            PublicDevModeSize = dm.dmSize,
            DriverPrivateDataSize = dm.dmDriverExtra,
            HasDevMode = true,
            DiagnosticWarnings = warnings
        };
    }

    private static PrinterCapabilitiesSnapshot GetCapabilitiesCore(string printerName, string? portName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();

        var supportedPapers = QuerySupportedPapers(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        var supportedTrays = QuerySupportedTrays(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        var supportedMedia = QuerySupportedMediaTypes(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        var readyForms = QueryReadyMediaForms(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        bool? supportsDuplex = QueryDuplexSupport(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        bool? supportsColor = QueryColorSupport(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        bool? supportsCollate = QueryCollateSupport(printerName, portName, warnings);
        cancellationToken.ThrowIfCancellationRequested();

        int? maxCopies = QueryMaxCopies(printerName, portName, warnings);

        return new PrinterCapabilitiesSnapshot
        {
            PrinterName = printerName,
            SupportedPaperSizes = supportedPapers,
            SupportedInputSources = supportedTrays,
            SupportedMediaTypes = supportedMedia,
            ReadyMediaForms = readyForms,
            SupportsDuplex = supportsDuplex,
            SupportsColor = supportsColor,
            SupportsCollate = supportsCollate,
            MaxCopies = maxCopies,
            DiagnosticWarnings = warnings
        };
    }

    private static IReadOnlyList<PrinterPaperSize> QuerySupportedPapers(string printerName, string? portName, List<string> warnings)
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

    private static IReadOnlyList<PrinterInputSource> QuerySupportedTrays(string printerName, string? portName, List<string> warnings)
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

    private static IReadOnlyList<PrinterMediaType> QuerySupportedMediaTypes(string printerName, string? portName, List<string> warnings)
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

    private static IReadOnlyList<string> QueryReadyMediaForms(string printerName, string? portName, List<string> warnings)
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

    private static bool? QueryDuplexSupport(string printerName, string? portName, List<string> warnings)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_DUPLEX, IntPtr.Zero, IntPtr.Zero);
        return result switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    private static bool? QueryColorSupport(string printerName, string? portName, List<string> warnings)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_COLORDEVICE, IntPtr.Zero, IntPtr.Zero);
        return result switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    private static bool? QueryCollateSupport(string printerName, string? portName, List<string> warnings)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_COLLATE, IntPtr.Zero, IntPtr.Zero);
        return result switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    private static int? QueryMaxCopies(string printerName, string? portName, List<string> warnings)
    {
        int result = WinSpoolNative.DeviceCapabilities(printerName, portName, WinSpoolNative.DC_COPIES, IntPtr.Zero, IntPtr.Zero);
        return result > 0 ? result : null;
    }

    private static PrintTicketDiagnosticsSnapshot GetPrintTicketDiagnosticsCore(string printerName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();
        PrintTicketSnapshot? defaultTicketSnapshot = null;
        PrintTicketSnapshot? userTicketSnapshot = null;
        var mediaSizeCaps = new List<string>();
        var mediaTypeCaps = new List<string>();
        var inputBinCaps = new List<string>();
        var duplexCaps = new List<string>();
        var colorCaps = new List<string>();

        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(printerName);

            // 1. Read Queue DefaultPrintTicket
            try
            {
                var defaultTicket = queue.DefaultPrintTicket;
                if (defaultTicket != null)
                {
                    defaultTicketSnapshot = MapPrintTicket(defaultTicket);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"DefaultPrintTicket query error: {ex.Message}");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 2. Read UserPrintTicket
            try
            {
                var userTicket = queue.UserPrintTicket;
                if (userTicket != null)
                {
                    userTicketSnapshot = MapPrintTicket(userTicket);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"UserPrintTicket query error: {ex.Message}");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 3. Read PrintCapabilities
            try
            {
                var targetTicket = defaultTicketSnapshot != null ? queue.DefaultPrintTicket : (userTicketSnapshot != null ? queue.UserPrintTicket : new PrintTicket());
                var printCaps = queue.GetPrintCapabilities(targetTicket);
                if (printCaps != null)
                {
                    if (printCaps.PageMediaSizeCapability != null)
                    {
                        foreach (var item in printCaps.PageMediaSizeCapability)
                        {
                            if (item.PageMediaSizeName.HasValue)
                            {
                                mediaSizeCaps.Add(item.PageMediaSizeName.Value.ToString());
                            }
                        }
                    }

                    if (printCaps.PageMediaTypeCapability != null)
                    {
                        foreach (var item in printCaps.PageMediaTypeCapability)
                        {
                            mediaTypeCaps.Add(item.ToString());
                        }
                    }

                    if (printCaps.InputBinCapability != null)
                    {
                        foreach (var item in printCaps.InputBinCapability)
                        {
                            inputBinCaps.Add(item.ToString());
                        }
                    }

                    if (printCaps.DuplexingCapability != null)
                    {
                        foreach (var item in printCaps.DuplexingCapability)
                        {
                            duplexCaps.Add(item.ToString());
                        }
                    }

                    if (printCaps.OutputColorCapability != null)
                    {
                        foreach (var item in printCaps.OutputColorCapability)
                        {
                            colorCaps.Add(item.ToString());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"PrintCapabilities query error: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"System.Printing LocalPrintServer error: {ex.Message}");
        }

        return new PrintTicketDiagnosticsSnapshot
        {
            DefaultPrintTicket = defaultTicketSnapshot,
            UserPrintTicket = userTicketSnapshot,
            PageMediaSizeCapabilities = mediaSizeCaps,
            PageMediaTypeCapabilities = mediaTypeCaps,
            InputBinCapabilities = inputBinCaps,
            DuplexingCapabilities = duplexCaps,
            OutputColorCapabilities = colorCaps,
            DiagnosticWarnings = warnings
        };
    }

    private static PrintTicketSnapshot MapPrintTicket(PrintTicket ticket)
    {
        string? mediaSize = null;
        if (ticket.PageMediaSize != null)
        {
            mediaSize = ticket.PageMediaSize.PageMediaSizeName.HasValue
                ? ticket.PageMediaSize.PageMediaSizeName.Value.ToString()
                : (ticket.PageMediaSize.Width.HasValue && ticket.PageMediaSize.Height.HasValue
                    ? $"{ticket.PageMediaSize.Width.Value}x{ticket.PageMediaSize.Height.Value}"
                    : "Custom");
        }

        return new PrintTicketSnapshot
        {
            PageMediaSize = mediaSize,
            PageMediaType = ticket.PageMediaType?.ToString(),
            InputBin = ticket.InputBin?.ToString(),
            Duplexing = ticket.Duplexing?.ToString(),
            OutputColor = ticket.OutputColor?.ToString(),
            PageOrientation = ticket.PageOrientation?.ToString(),
            CopyCount = ticket.CopyCount,
            IsAvailable = true
        };
    }
}
