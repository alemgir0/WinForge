using WinForge.Core.Printing;

namespace WinForge.App.Presentation;

/// <summary>
/// Classifies printer status for UI badge styling.
/// </summary>
public enum PrinterStatusSeverity
{
    Normal,
    Info,
    Warning,
    Error
}

/// <summary>
/// Converts <see cref="PrinterQueueStatus"/> flags to human-readable text and UI status severity.
/// </summary>
public static class PrinterStatusFormatter
{
    /// <summary>
    /// Formats the printer queue status into a primary user-friendly label.
    /// </summary>
    public static string ToDisplayStatus(PrinterQueueStatus status)
    {
        var (text, _) = GetStatusInfo(status);
        return text;
    }

    /// <summary>
    /// Returns both the display label and severity level for UI presentation.
    /// </summary>
    public static (string DisplayText, PrinterStatusSeverity Severity) GetStatusInfo(PrinterQueueStatus status)
    {
        if (status == PrinterQueueStatus.None)
        {
            return ("Ready", PrinterStatusSeverity.Normal);
        }

        // Check flags in descending order of operational severity:
        if ((status & PrinterQueueStatus.Error) != 0)
        {
            return ("Error", PrinterStatusSeverity.Error);
        }

        if ((status & PrinterQueueStatus.Offline) != 0)
        {
            return ("Offline", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.ServerOffline) != 0)
        {
            return ("Server offline", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.DoorOpen) != 0)
        {
            return ("Door open", PrinterStatusSeverity.Error);
        }

        if ((status & PrinterQueueStatus.PaperJam) != 0)
        {
            return ("Paper jam", PrinterStatusSeverity.Error);
        }

        if ((status & PrinterQueueStatus.PaperOut) != 0)
        {
            return ("Paper out", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.NoToner) != 0)
        {
            return ("No toner", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.OutOfMemory) != 0)
        {
            return ("Out of memory", PrinterStatusSeverity.Error);
        }

        if ((status & PrinterQueueStatus.OutputBinFull) != 0)
        {
            return ("Output bin full", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.PaperProblem) != 0)
        {
            return ("Paper problem", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.UserIntervention) != 0)
        {
            return ("Needs attention", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.NotAvailable) != 0)
        {
            return ("Not available", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.PendingDeletion) != 0)
        {
            return ("Pending deletion", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.Paused) != 0)
        {
            return ("Paused", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.TonerLow) != 0)
        {
            return ("Toner low", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.DriverUpdateNeeded) != 0)
        {
            return ("Driver update needed", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.ManualFeed) != 0)
        {
            return ("Manual feed required", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.Printing) != 0)
        {
            return ("Printing", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.Processing) != 0)
        {
            return ("Processing", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.Busy) != 0)
        {
            return ("Busy", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.IoActive) != 0)
        {
            return ("Busy", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.WarmingUp) != 0)
        {
            return ("Warming up", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.Initializing) != 0)
        {
            return ("Initializing", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.Waiting) != 0)
        {
            return ("Waiting", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.PowerSave) != 0)
        {
            return ("Power save", PrinterStatusSeverity.Info);
        }

        if ((status & PrinterQueueStatus.ServerUnknown) != 0)
        {
            return ("Server unknown", PrinterStatusSeverity.Warning);
        }

        if ((status & PrinterQueueStatus.PagePunt) != 0)
        {
            return ("Page punt", PrinterStatusSeverity.Warning);
        }

        return ("Ready", PrinterStatusSeverity.Normal);
    }
}
