using WinForge.App.Presentation;
using WinForge.Core.Printing;

namespace WinForge.App.Tests.Presentation;

public sealed class PrinterStatusFormatterTests
{
    [Theory]
    [InlineData(PrinterQueueStatus.None, "Ready", PrinterStatusSeverity.Normal)]
    [InlineData(PrinterQueueStatus.Offline, "Offline", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.Paused, "Paused", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.Error, "Error", PrinterStatusSeverity.Error)]
    [InlineData(PrinterQueueStatus.PaperOut, "Paper out", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.PaperJam, "Paper jam", PrinterStatusSeverity.Error)]
    [InlineData(PrinterQueueStatus.DoorOpen, "Door open", PrinterStatusSeverity.Error)]
    [InlineData(PrinterQueueStatus.TonerLow, "Toner low", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.NoToner, "No toner", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.UserIntervention, "Needs attention", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.Printing, "Printing", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.PendingDeletion, "Pending deletion", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.OutOfMemory, "Out of memory", PrinterStatusSeverity.Error)]
    [InlineData(PrinterQueueStatus.OutputBinFull, "Output bin full", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.PaperProblem, "Paper problem", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.NotAvailable, "Not available", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.DriverUpdateNeeded, "Driver update needed", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.ManualFeed, "Manual feed required", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.Processing, "Processing", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.Busy, "Busy", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.WarmingUp, "Warming up", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.Initializing, "Initializing", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.Waiting, "Waiting", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.PowerSave, "Power save", PrinterStatusSeverity.Info)]
    [InlineData(PrinterQueueStatus.ServerUnknown, "Server unknown", PrinterStatusSeverity.Warning)]
    [InlineData(PrinterQueueStatus.ServerOffline, "Server offline", PrinterStatusSeverity.Warning)]
    public void GetStatusInfo_MapsIndividualFlagsCorrectly(PrinterQueueStatus status, string expectedText, PrinterStatusSeverity expectedSeverity)
    {
        var (displayText, severity) = PrinterStatusFormatter.GetStatusInfo(status);

        Assert.Equal(expectedText, displayText);
        Assert.Equal(expectedSeverity, severity);
        Assert.Equal(expectedText, PrinterStatusFormatter.ToDisplayStatus(status));
    }

    [Fact]
    public void GetStatusInfo_PrioritizesErrorOverOffline()
    {
        var status = PrinterQueueStatus.Error | PrinterQueueStatus.Offline;
        var (displayText, severity) = PrinterStatusFormatter.GetStatusInfo(status);

        Assert.Equal("Error", displayText);
        Assert.Equal(PrinterStatusSeverity.Error, severity);
    }

    [Fact]
    public void GetStatusInfo_PrioritizesDoorOpenOverPaperOut()
    {
        var status = PrinterQueueStatus.DoorOpen | PrinterQueueStatus.PaperOut;
        var (displayText, severity) = PrinterStatusFormatter.GetStatusInfo(status);

        Assert.Equal("Door open", displayText);
        Assert.Equal(PrinterStatusSeverity.Error, severity);
    }

    [Fact]
    public void GetStatusInfo_PrioritizesTonerLowOverPrinting()
    {
        var status = PrinterQueueStatus.TonerLow | PrinterQueueStatus.Printing;
        var (displayText, severity) = PrinterStatusFormatter.GetStatusInfo(status);

        Assert.Equal("Toner low", displayText);
        Assert.Equal(PrinterStatusSeverity.Warning, severity);
    }

    [Fact]
    public void GetStatusInfo_PrioritizesOfflineOverPaused()
    {
        var status = PrinterQueueStatus.Offline | PrinterQueueStatus.Paused;
        var (displayText, severity) = PrinterStatusFormatter.GetStatusInfo(status);

        Assert.Equal("Offline", displayText);
        Assert.Equal(PrinterStatusSeverity.Warning, severity);
    }
}
