using WinForge.Core.Printing;

namespace WinForge.Modules.Printers;

/// <summary>
/// Compares configuration settings across DEVMODE, Queue Default PrintTicket, and User PrintTicket layers
/// without mutating or guessing unknown state.
/// </summary>
public static class PrinterConfigurationComparator
{
    public static IReadOnlyList<LayerComparisonItem> CompareLayers(
        PrinterConfigurationSnapshot config,
        PrintTicketDiagnosticsSnapshot? ticketDiag,
        PrinterCapabilitiesSnapshot capabilities)
    {
        var items = new List<LayerComparisonItem>();

        // 1. Paper Format Comparison
        string devModePaper = config.Paper?.Name ?? "Unknown / Unspecified";
        string defTicketPaper = ticketDiag?.DefaultPrintTicket?.PageMediaSize ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");
        string userTicketPaper = ticketDiag?.UserPrintTicket?.PageMediaSize ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");

        var paperStatus = EvaluateStatus(devModePaper, defTicketPaper, userTicketPaper, NormalizePaper);
        string? paperNotes = null;
        if (capabilities.ReadyMediaForms.Count > 0)
        {
            paperNotes = $"Ready forms (DC_MEDIAREADY): {string.Join(", ", capabilities.ReadyMediaForms)}";
        }

        items.Add(new LayerComparisonItem
        {
            FeatureName = "Paper Format",
            DevModeValue = devModePaper,
            DefaultPrintTicketValue = defTicketPaper,
            UserPrintTicketValue = userTicketPaper,
            Status = paperStatus,
            Notes = paperNotes
        });

        // 2. Media Type Comparison
        string devModeMedia = config.MediaType?.DisplayName ?? "Unknown / Unspecified";
        string defTicketMedia = ticketDiag?.DefaultPrintTicket?.PageMediaType ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");
        string userTicketMedia = ticketDiag?.UserPrintTicket?.PageMediaType ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");

        var mediaStatus = EvaluateStatus(devModeMedia, defTicketMedia, userTicketMedia, NormalizeMedia);
        items.Add(new LayerComparisonItem
        {
            FeatureName = "Media Type",
            DevModeValue = devModeMedia,
            DefaultPrintTicketValue = defTicketMedia,
            UserPrintTicketValue = userTicketMedia,
            Status = mediaStatus,
            Notes = config.MediaType != null ? $"Raw ID {config.MediaType.RawId} (Standard: {config.MediaType.StandardName})" : null
        });

        // 3. Input Source / Tray Comparison
        string devModeBin = config.InputSource?.DisplayName ?? "Unknown / Unspecified";
        string defTicketBin = ticketDiag?.DefaultPrintTicket?.InputBin ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");
        string userTicketBin = ticketDiag?.UserPrintTicket?.InputBin ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");

        var binStatus = EvaluateStatus(devModeBin, defTicketBin, userTicketBin, NormalizeBin);
        string? binNotes = config.InputSource != null
            ? $"Raw ID {config.InputSource.RawId} (Standard Win32 semantic: {config.InputSource.StandardName})"
            : null;

        items.Add(new LayerComparisonItem
        {
            FeatureName = "Input Source",
            DevModeValue = devModeBin,
            DefaultPrintTicketValue = defTicketBin,
            UserPrintTicketValue = userTicketBin,
            Status = binStatus,
            Notes = binNotes
        });

        // 4. Duplex Mode Comparison
        string devModeDuplex = config.Duplex switch
        {
            PrinterDuplex.Simplex => "Simplex (1-sided)",
            PrinterDuplex.Vertical => "Vertical (2-sided long)",
            PrinterDuplex.Horizontal => "Horizontal (2-sided short)",
            _ => "Unknown / Unspecified"
        };
        string defTicketDuplex = ticketDiag?.DefaultPrintTicket?.Duplexing ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");
        string userTicketDuplex = ticketDiag?.UserPrintTicket?.Duplexing ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");

        var duplexStatus = EvaluateStatus(devModeDuplex, defTicketDuplex, userTicketDuplex, NormalizeDuplex);
        items.Add(new LayerComparisonItem
        {
            FeatureName = "Duplex Mode",
            DevModeValue = devModeDuplex,
            DefaultPrintTicketValue = defTicketDuplex,
            UserPrintTicketValue = userTicketDuplex,
            Status = duplexStatus
        });

        // 5. Color Mode Comparison
        string devModeColor = config.Color switch
        {
            PrinterColorMode.Color => "Color",
            PrinterColorMode.Monochrome => "Monochrome",
            _ => "Unknown / Unspecified"
        };
        string defTicketColor = ticketDiag?.DefaultPrintTicket?.OutputColor ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");
        string userTicketColor = ticketDiag?.UserPrintTicket?.OutputColor ?? (ticketDiag?.IsAvailable == true ? "Unspecified" : "Unavailable");

        var colorStatus = EvaluateStatus(devModeColor, defTicketColor, userTicketColor, NormalizeColor);
        items.Add(new LayerComparisonItem
        {
            FeatureName = "Output Color",
            DevModeValue = devModeColor,
            DefaultPrintTicketValue = defTicketColor,
            UserPrintTicketValue = userTicketColor,
            Status = colorStatus
        });

        return items;
    }

    private static ComparisonStatus EvaluateStatus(
        string dmVal,
        string defTicketVal,
        string userTicketVal,
        Func<string, string?> normalizer)
    {
        string? dmNorm = normalizer(dmVal);
        string? defNorm = normalizer(defTicketVal);
        string? userNorm = normalizer(userTicketVal);

        if (defTicketVal == "Unavailable" && userTicketVal == "Unavailable")
        {
            return ComparisonStatus.Unavailable;
        }

        if (dmNorm == null || (defNorm == null && userNorm == null))
        {
            return ComparisonStatus.Unknown;
        }

        // Compare non-null available values
        var presentValues = new List<string>();
        if (dmNorm != null) presentValues.Add(dmNorm);
        if (defNorm != null) presentValues.Add(defNorm);
        if (userNorm != null) presentValues.Add(userNorm);

        if (presentValues.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            return ComparisonStatus.Consistent;
        }

        return ComparisonStatus.Different;
    }

    private static string? NormalizePaper(string val)
    {
        if (string.IsNullOrWhiteSpace(val) || val.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || val == "Unavailable" || val == "Unspecified")
            return null;

        if (val.Contains("A4", StringComparison.OrdinalIgnoreCase)) return "A4";
        if (val.Contains("Letter", StringComparison.OrdinalIgnoreCase)) return "Letter";
        if (val.Contains("Legal", StringComparison.OrdinalIgnoreCase)) return "Legal";
        if (val.Contains("A3", StringComparison.OrdinalIgnoreCase)) return "A3";
        if (val.Contains("A5", StringComparison.OrdinalIgnoreCase)) return "A5";
        if (val.Contains("Tabloid", StringComparison.OrdinalIgnoreCase)) return "Tabloid";
        if (val.Contains("Executive", StringComparison.OrdinalIgnoreCase)) return "Executive";

        return val.Trim().ToLowerInvariant();
    }

    private static string? NormalizeMedia(string val)
    {
        if (string.IsNullOrWhiteSpace(val) || val.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || val == "Unavailable" || val == "Unspecified")
            return null;

        if (val.Contains("Plain", StringComparison.OrdinalIgnoreCase) || val.Contains("Standard", StringComparison.OrdinalIgnoreCase)) return "plain";
        if (val.Contains("Glossy", StringComparison.OrdinalIgnoreCase)) return "glossy";
        if (val.Contains("Transparency", StringComparison.OrdinalIgnoreCase)) return "transparency";

        return val.Trim().ToLowerInvariant();
    }

    private static string? NormalizeBin(string val)
    {
        if (string.IsNullOrWhiteSpace(val) || val.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || val == "Unavailable" || val == "Unspecified")
            return null;

        if (val.Contains("Auto", StringComparison.OrdinalIgnoreCase) || val.Contains("Form Source", StringComparison.OrdinalIgnoreCase)) return "autoselect";
        if (val.Contains("Manual", StringComparison.OrdinalIgnoreCase)) return "manual";
        if (val.Contains("Cassette", StringComparison.OrdinalIgnoreCase)) return "cassette";
        if (val.Contains("Tray 1", StringComparison.OrdinalIgnoreCase) || val.Contains("Tray1", StringComparison.OrdinalIgnoreCase)) return "tray1";
        if (val.Contains("Multipurpose", StringComparison.OrdinalIgnoreCase)) return "multipurpose";

        return val.Trim().ToLowerInvariant();
    }

    private static string? NormalizeDuplex(string val)
    {
        if (string.IsNullOrWhiteSpace(val) || val.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || val == "Unavailable" || val == "Unspecified")
            return null;

        if (val.Contains("Simplex", StringComparison.OrdinalIgnoreCase) || val.Contains("OneSided", StringComparison.OrdinalIgnoreCase) || val.Contains("1-sided", StringComparison.OrdinalIgnoreCase)) return "simplex";
        if (val.Contains("Vertical", StringComparison.OrdinalIgnoreCase) || val.Contains("TwoSidedLongEdge", StringComparison.OrdinalIgnoreCase) || val.Contains("long", StringComparison.OrdinalIgnoreCase)) return "duplex-long";
        if (val.Contains("Horizontal", StringComparison.OrdinalIgnoreCase) || val.Contains("TwoSidedShortEdge", StringComparison.OrdinalIgnoreCase) || val.Contains("short", StringComparison.OrdinalIgnoreCase)) return "duplex-short";

        return val.Trim().ToLowerInvariant();
    }

    private static string? NormalizeColor(string val)
    {
        if (string.IsNullOrWhiteSpace(val) || val.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || val == "Unavailable" || val == "Unspecified")
            return null;

        if (val.Contains("Color", StringComparison.OrdinalIgnoreCase)) return "color";
        if (val.Contains("Mono", StringComparison.OrdinalIgnoreCase) || val.Contains("Gray", StringComparison.OrdinalIgnoreCase)) return "monochrome";

        return val.Trim().ToLowerInvariant();
    }
}
