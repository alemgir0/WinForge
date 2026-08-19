using WinForge.Core.Printing;

namespace WinForge.Modules.Printers;

/// <summary>
/// Service managing print job capture sessions and comparison against the WinForge known-good A4 baseline.
/// </summary>
public sealed class PrinterJobInspectorService
{
    private readonly IPrinterJobMonitor _jobMonitor;

    public PrinterJobInspectorService(IPrinterJobMonitor jobMonitor)
    {
        _jobMonitor = jobMonitor ?? throw new ArgumentNullException(nameof(jobMonitor));
    }

    /// <summary>
    /// Starts non-intrusive monitoring for the next new print job on the specified printer
    /// and compares its configuration against the known-good A4 baseline upon capture.
    /// </summary>
    public async Task<CapturedJobInspectionResult> CaptureNextJobAndCompareAsync(string printerName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        try
        {
            var job = await _jobMonitor.WaitForNextJobAsync(printerName, cancellationToken).ConfigureAwait(false);

            if (job == null)
            {
                return new CapturedJobInspectionResult
                {
                    IsCancelled = cancellationToken.IsCancellationRequested,
                    ErrorMessage = cancellationToken.IsCancellationRequested ? null : "Monitoring ended without capturing a job."
                };
            }

            var comparisons = CompareCapturedJobWithBaseline(job);

            return new CapturedJobInspectionResult
            {
                Job = job,
                Comparisons = comparisons
            };
        }
        catch (OperationCanceledException)
        {
            return new CapturedJobInspectionResult
            {
                IsCancelled = true
            };
        }
        catch (Exception ex)
        {
            return new CapturedJobInspectionResult
            {
                ErrorMessage = $"Job capture error: {ex.Message}"
            };
        }
    }

    public static IReadOnlyList<JobComparisonResult> CompareCapturedJobWithBaseline(PrinterJobSnapshot job)
    {
        var list = new List<JobComparisonResult>();
        var config = job.Configuration;
        bool hasDevMode = config?.HasDevMode == true;

        // 1. Paper Size
        string knownPaper = "A4 (210 × 297 mm)";
        string capturedPaper = config?.Paper ?? (hasDevMode ? "Unspecified" : "DEVMODE Unavailable");
        var paperStatus = EvaluatePaperStatus(config?.Paper, hasDevMode);
        list.Add(new JobComparisonResult
        {
            SettingName = "Paper Size",
            KnownGoodA4Value = knownPaper,
            CapturedJobValue = capturedPaper,
            Status = paperStatus,
            Notes = paperStatus == JobComparisonStatus.Different ? "Potential job-specific difference detected (e.g. Letter requested instead of A4)." : null
        });

        // 2. Input Source / Tray
        string knownSource = "Auto Select";
        string capturedSource = config?.InputSource ?? (hasDevMode ? "Unspecified / Driver Default" : "DEVMODE Unavailable");
        var sourceStatus = EvaluateSourceStatus(config?.InputSource, hasDevMode);
        list.Add(new JobComparisonResult
        {
            SettingName = "Input Source",
            KnownGoodA4Value = knownSource,
            CapturedJobValue = capturedSource,
            Status = sourceStatus,
            Notes = sourceStatus == JobComparisonStatus.Different ? "Potential job-specific difference detected (specific tray forced instead of Auto Select)." : null
        });

        // 3. Media Type
        string knownMedia = "Auto Select / Plain Paper";
        string capturedMedia = config?.MediaType ?? (hasDevMode ? "Unspecified / Plain" : "DEVMODE Unavailable");
        var (mediaStatus, mediaNotes) = EvaluateMediaComparison(config, hasDevMode);
        list.Add(new JobComparisonResult
        {
            SettingName = "Media Type",
            KnownGoodA4Value = knownMedia,
            CapturedJobValue = capturedMedia,
            Status = mediaStatus,
            Notes = mediaNotes
        });

        // 4. Orientation
        string knownOrient = "Portrait";
        string capturedOrient = config != null && config.Orientation != PrinterOrientation.Unknown
            ? config.Orientation.ToString()
            : (hasDevMode ? "Unspecified" : "DEVMODE Unavailable");
        var orientStatus = EvaluateOrientStatus(config?.Orientation, hasDevMode);
        list.Add(new JobComparisonResult
        {
            SettingName = "Orientation",
            KnownGoodA4Value = knownOrient,
            CapturedJobValue = capturedOrient,
            Status = orientStatus,
            Notes = orientStatus == JobComparisonStatus.Different ? "Potential job-specific difference detected." : null
        });

        // 5. Duplex Mode
        string knownDuplex = "One-sided (Simplex)";
        string capturedDuplex = config != null && config.Duplex != PrinterDuplex.Unknown
            ? (config.Duplex == PrinterDuplex.Simplex ? "One-sided (Simplex)" : config.Duplex.ToString())
            : (hasDevMode ? "Unspecified" : "DEVMODE Unavailable");
        var duplexStatus = EvaluateDuplexStatus(config?.Duplex, hasDevMode);
        list.Add(new JobComparisonResult
        {
            SettingName = "Duplex Mode",
            KnownGoodA4Value = knownDuplex,
            CapturedJobValue = capturedDuplex,
            Status = duplexStatus,
            Notes = duplexStatus == JobComparisonStatus.Different ? "Potential job-specific difference detected." : null
        });

        // 6. Copies
        string knownCopies = "1 copy";
        string capturedCopies = config?.Copies.HasValue == true
            ? $"{config.Copies.Value} {(config.Copies.Value == 1 ? "copy" : "copies")}"
            : (hasDevMode ? "1 copy (Default)" : "DEVMODE Unavailable");
        var copiesStatus = !hasDevMode ? JobComparisonStatus.Unavailable : (config?.Copies.HasValue == true && config.Copies.Value != 1 ? JobComparisonStatus.Different : JobComparisonStatus.Same);
        list.Add(new JobComparisonResult
        {
            SettingName = "Copies",
            KnownGoodA4Value = knownCopies,
            CapturedJobValue = capturedCopies,
            Status = copiesStatus
        });

        return list;
    }

    private static JobComparisonStatus EvaluatePaperStatus(string? captured, bool hasDevMode)
    {
        if (!hasDevMode) return JobComparisonStatus.Unavailable;
        if (string.IsNullOrWhiteSpace(captured) || captured.StartsWith("Unspecified", StringComparison.OrdinalIgnoreCase))
            return JobComparisonStatus.Unknown;

        if (captured.Contains("A4", StringComparison.OrdinalIgnoreCase)) return JobComparisonStatus.Same;
        return JobComparisonStatus.Different;
    }

    private static JobComparisonStatus EvaluateSourceStatus(string? captured, bool hasDevMode)
    {
        if (!hasDevMode) return JobComparisonStatus.Unavailable;
        if (string.IsNullOrWhiteSpace(captured) || captured.StartsWith("Unspecified", StringComparison.OrdinalIgnoreCase))
            return JobComparisonStatus.Same;

        if (captured.Contains("Auto", StringComparison.OrdinalIgnoreCase) || captured.Contains("Form Source", StringComparison.OrdinalIgnoreCase))
            return JobComparisonStatus.Same;

        return JobComparisonStatus.Different;
    }

    private static (JobComparisonStatus Status, string? Notes) EvaluateMediaComparison(PrinterJobConfigurationSnapshot? config, bool hasDevMode)
    {
        if (!hasDevMode)
        {
            return (JobComparisonStatus.Unavailable, null);
        }

        string? captured = config?.MediaType;
        uint? rawCode = config?.MediaTypeCode;

        if (string.IsNullOrWhiteSpace(captured) || captured.StartsWith("Unspecified", StringComparison.OrdinalIgnoreCase))
        {
            return (JobComparisonStatus.Same, null);
        }

        // 1. Compatible with known-good Auto Select / Plain Paper baseline
        if (captured.Contains("Auto", StringComparison.OrdinalIgnoreCase) ||
            captured.Contains("Plain", StringComparison.OrdinalIgnoreCase) ||
            captured.Contains("Standard", StringComparison.OrdinalIgnoreCase))
        {
            return (JobComparisonStatus.Same, null);
        }

        // 2. Unresolved driver-defined media ID (never infer specialty media solely from ID >= 256)
        if (IsUnresolvedDriverMedia(captured, rawCode))
        {
            return (JobComparisonStatus.Unknown, "Driver-defined media ID could not be resolved from printer capabilities.");
        }

        // 3. Explicitly resolved specialty media (e.g. Heavyweight, Lightweight, Label, Envelope, Transparency, Glossy)
        return (JobComparisonStatus.Different, "Potential job-specific difference detected (specialty media forced).");
    }

    private static bool IsUnresolvedDriverMedia(string captured, uint? rawCode)
    {
        if (captured.StartsWith("Custom / Driver defined", StringComparison.OrdinalIgnoreCase) ||
            captured.StartsWith("Driver-defined", StringComparison.OrdinalIgnoreCase) ||
            captured.StartsWith("Driver defined", StringComparison.OrdinalIgnoreCase) ||
            captured.StartsWith("Unresolved", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (rawCode.HasValue && rawCode.Value >= 256)
        {
            if (captured.Contains("Driver defined", StringComparison.OrdinalIgnoreCase) ||
                captured.Contains("Driver-defined", StringComparison.OrdinalIgnoreCase) ||
                captured.Contains("User Defined", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static JobComparisonStatus EvaluateOrientStatus(PrinterOrientation? orient, bool hasDevMode)
    {
        if (!hasDevMode) return JobComparisonStatus.Unavailable;
        if (!orient.HasValue || orient.Value == PrinterOrientation.Unknown) return JobComparisonStatus.Unknown;
        return orient.Value == PrinterOrientation.Portrait ? JobComparisonStatus.Same : JobComparisonStatus.Different;
    }

    private static JobComparisonStatus EvaluateDuplexStatus(PrinterDuplex? duplex, bool hasDevMode)
    {
        if (!hasDevMode) return JobComparisonStatus.Unavailable;
        if (!duplex.HasValue || duplex.Value == PrinterDuplex.Unknown) return JobComparisonStatus.Unknown;
        return duplex.Value == PrinterDuplex.Simplex ? JobComparisonStatus.Same : JobComparisonStatus.Different;
    }
}
