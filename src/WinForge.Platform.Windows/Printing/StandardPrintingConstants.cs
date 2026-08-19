namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Reference tables and lookup helpers for standard Windows GDI printing constants,
/// preserving standard Win32 semantic definitions.
/// </summary>
internal static class StandardPrintingConstants
{
    private static readonly Dictionary<short, string> StandardPaperNames = new()
    {
        { 1, "Letter (8.5 × 11 in)" },
        { 2, "Letter Small (8.5 × 11 in)" },
        { 3, "Tabloid (11 × 17 in)" },
        { 4, "Ledger (17 × 11 in)" },
        { 5, "Legal (8.5 × 14 in)" },
        { 6, "Statement (5.5 × 8.5 in)" },
        { 7, "Executive (7.25 × 10.5 in)" },
        { 8, "A3 (297 × 420 mm)" },
        { 9, "A4 (210 × 297 mm)" },
        { 10, "A4 Small (210 × 297 mm)" },
        { 11, "A5 (148 × 210 mm)" },
        { 12, "B4 JIS (250 × 354 mm)" },
        { 13, "B5 JIS (182 × 257 mm)" },
        { 14, "Folio (8.5 × 13 in)" },
        { 15, "Quarto (215 × 275 mm)" },
        { 16, "10×14 in" },
        { 17, "11×17 in" },
        { 18, "Note (8.5 × 11 in)" },
        { 19, "Envelope #9 (3.875 × 8.875 in)" },
        { 20, "Envelope #10 (4.125 × 9.5 in)" },
        { 21, "Envelope #11 (4.5 × 10.375 in)" },
        { 22, "Envelope #12 (4.75 × 11 in)" },
        { 23, "Envelope #14 (5 × 11.5 in)" },
        { 24, "C Sheet (17 × 22 in)" },
        { 25, "D Sheet (22 × 34 in)" },
        { 26, "E Sheet (34 × 44 in)" },
        { 27, "Envelope DL (110 × 220 mm)" },
        { 28, "Envelope C5 (162 × 229 mm)" },
        { 29, "Envelope C3 (324 × 458 mm)" },
        { 30, "Envelope C4 (229 × 324 mm)" },
        { 31, "Envelope C6 (114 × 162 mm)" },
        { 32, "Envelope C65 (114 × 229 mm)" },
        { 33, "Envelope B4 (250 × 353 mm)" },
        { 34, "Envelope B5 (176 × 250 mm)" },
        { 35, "Envelope B6 (176 × 125 mm)" },
        { 36, "Envelope Italy (110 × 230 mm)" },
        { 37, "Envelope Monarch (3.875 × 7.5 in)" },
        { 38, "Envelope 6 3/4 (3.625 × 6.5 in)" },
        { 39, "US Std Fanfold (14.875 × 11 in)" },
        { 40, "German Std Fanfold (8.5 × 12 in)" },
        { 41, "German Legal Fanfold (8.5 × 13 in)" },
        { 42, "B4 ISO (250 × 353 mm)" },
        { 43, "Japanese Postcard (100 × 148 mm)" },
        { 44, "9×11 in" },
        { 45, "10×11 in" },
        { 46, "15×11 in" },
        { 47, "Envelope Invite (220 × 220 mm)" },
        { 50, "Letter Extra (9.275 × 12 in)" },
        { 51, "Legal Extra (9.275 × 15 in)" },
        { 52, "Tabloid Extra (11.69 × 18 in)" },
        { 53, "A4 Extra (236 × 322 mm)" },
        { 54, "Letter Transverse (8.5 × 11 in)" },
        { 55, "A4 Transverse (210 × 297 mm)" },
        { 56, "Letter Extra Transverse (9.275 × 12 in)" },
        { 57, "A Plus (227 × 356 mm)" },
        { 58, "B Plus (305 × 487 mm)" },
        { 59, "Letter Plus (8.5 × 12.69 in)" },
        { 60, "A4 Plus (210 × 330 mm)" },
        { 61, "A5 Transverse (148 × 210 mm)" },
        { 62, "B5 JIS Transverse (182 × 257 mm)" },
        { 63, "A3 Extra (322 × 445 mm)" },
        { 64, "A5 Extra (174 × 235 mm)" },
        { 65, "B5 JIS Extra (201 × 276 mm)" },
        { 66, "A2 (420 × 594 mm)" },
        { 67, "A3 Transverse (297 × 420 mm)" },
        { 68, "A3 Extra Transverse (322 × 445 mm)" },
        { 69, "Double Japanese Postcard (200 × 148 mm)" },
        { 70, "A6 (105 × 148 mm)" },
        { 71, "Japanese Envelope Kaku #2" },
        { 72, "Japanese Envelope Kaku #3" },
        { 73, "Japanese Envelope Chou #3" },
        { 74, "Japanese Envelope Chou #4" },
        { 75, "Letter Rotated (11 × 8.5 in)" },
        { 76, "A3 Rotated (420 × 297 mm)" },
        { 77, "A4 Rotated (297 × 210 mm)" },
        { 78, "A5 Rotated (210 × 148 mm)" },
        { 79, "B4 JIS Rotated (354 × 250 mm)" },
        { 80, "B5 JIS Rotated (257 × 182 mm)" },
        { 81, "Japanese Postcard Rotated (148 × 100 mm)" },
        { 82, "Double Japanese Postcard Rotated (148 × 200 mm)" },
        { 83, "A6 Rotated (148 × 105 mm)" },
        { 84, "Japanese Envelope Kaku #2 Rotated" },
        { 85, "Japanese Envelope Kaku #3 Rotated" },
        { 86, "Japanese Envelope Chou #3 Rotated" },
        { 87, "Japanese Envelope Chou #4 Rotated" },
        { 88, "B6 JIS (128 × 182 mm)" },
        { 89, "B6 JIS Rotated (182 × 128 mm)" },
        { 90, "12×11 in" },
        { 91, "Japanese Envelope You #4" },
        { 92, "Japanese Envelope You #4 Rotated" },
        { 93, "PRC 16K (146 × 215 mm)" },
        { 94, "PRC 32K (97 × 151 mm)" },
        { 95, "PRC 32K Big (97 × 151 mm)" },
        { 96, "PRC Envelope #1 (102 × 165 mm)" },
        { 97, "PRC Envelope #2 (102 × 176 mm)" },
        { 98, "PRC Envelope #3 (125 × 176 mm)" },
        { 99, "PRC Envelope #4 (110 × 208 mm)" },
        { 100, "PRC Envelope #5 (110 × 220 mm)" },
        { 101, "PRC Envelope #6 (120 × 277 mm)" },
        { 102, "PRC Envelope #7 (160 × 230 mm)" },
        { 103, "PRC Envelope #8 (120 × 309 mm)" },
        { 104, "PRC Envelope #9 (229 × 324 mm)" },
        { 105, "PRC Envelope #10 (324 × 458 mm)" },
        { 256, "Custom / User Defined" }
    };

    private static readonly Dictionary<short, string> StandardBinNames = new()
    {
        { 1, "Upper / Tray 1" },
        { 2, "Lower / Tray 2" },
        { 3, "Middle Tray" },
        { 4, "Manual Feed" },
        { 5, "Envelope Feeder" },
        { 6, "Envelope Manual" },
        { 7, "Auto Select" },
        { 8, "Tractor Feeder" },
        { 9, "Small Format" },
        { 10, "Large Format" },
        { 11, "Large Capacity" },
        { 14, "Cassette" },
        { 15, "Form Source" },
        { 256, "User Defined Bin" }
    };

    private static readonly Dictionary<uint, string> StandardMediaNames = new()
    {
        { 1, "Standard / Plain Paper" },
        { 2, "Transparency" },
        { 3, "Glossy Paper" },
        { 256, "User Defined Media" }
    };

    public static string GetStandardPaperName(short rawKind)
    {
        if (StandardPaperNames.TryGetValue(rawKind, out var name))
        {
            return name;
        }

        return rawKind >= 256
            ? $"Custom / Driver defined (ID {rawKind})"
            : $"Standard Paper (ID {rawKind})";
    }

    public static bool IsStandardPaper(short rawKind)
    {
        return StandardPaperNames.ContainsKey(rawKind) && rawKind < 256;
    }

    public static string GetStandardBinName(short rawId)
    {
        if (StandardBinNames.TryGetValue(rawId, out var name))
        {
            return name;
        }

        return rawId >= 256
            ? $"Custom / Driver defined (ID {rawId})"
            : $"Standard Bin (ID {rawId})";
    }

    public static bool IsStandardBin(short rawId)
    {
        return StandardBinNames.ContainsKey(rawId) && rawId < 256;
    }

    public static string GetStandardMediaTypeName(uint rawId)
    {
        if (StandardMediaNames.TryGetValue(rawId, out var name))
        {
            return name;
        }

        return rawId >= 256
            ? $"Custom / Driver defined (ID {rawId})"
            : $"Standard Media (ID {rawId})";
    }

    public static bool IsStandardMediaType(uint rawId)
    {
        return StandardMediaNames.ContainsKey(rawId) && rawId < 256;
    }

    public static string FormatMediaType(uint rawId, string? driverName)
    {
        if (!string.IsNullOrWhiteSpace(driverName))
        {
            return rawId >= 256
                ? $"{driverName} (Driver ID {rawId})"
                : driverName;
        }

        return GetStandardMediaTypeName(rawId);
    }

    public static string FormatBin(short rawId, string? driverName)
    {
        if (!string.IsNullOrWhiteSpace(driverName))
        {
            return rawId >= 256
                ? $"{driverName} (Driver ID {rawId})"
                : driverName;
        }

        return GetStandardBinName(rawId);
    }
}
