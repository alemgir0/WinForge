using WinForge.Core.Printing;

namespace WinForge.Core.Tests;

public sealed class PrinterQueueInfoTests
{
    [Fact]
    public void PrinterQueueInfo_InitializesCorrectly_AndPreservesProperties()
    {
        var info = new PrinterQueueInfo
        {
            Name = "Accounting-Printer",
            ServerName = "SRV-ACC",
            ShareName = "Accounting",
            PortName = "SECURE_PORT",
            DriverName = "Canon Generic Plus PCL6",
            Location = "Accounting Dept",
            Comment = "Confidential printing only",
            PrintProcessor = "winprint",
            DataType = "RAW",
            IsDefault = false,
            IsShared = true,
            IsNetwork = true,
            IsLocal = false,
            Status = PrinterQueueStatus.Busy | PrinterQueueStatus.Printing,
            JobCount = 5
        };

        Assert.Equal("Accounting-Printer", info.Name);
        Assert.Equal("SRV-ACC", info.ServerName);
        Assert.Equal("Accounting", info.ShareName);
        Assert.Equal("SECURE_PORT", info.PortName);
        Assert.Equal("Canon Generic Plus PCL6", info.DriverName);
        Assert.Equal("Accounting Dept", info.Location);
        Assert.Equal("Confidential printing only", info.Comment);
        Assert.Equal("winprint", info.PrintProcessor);
        Assert.Equal("RAW", info.DataType);
        Assert.False(info.IsDefault);
        Assert.True(info.IsShared);
        Assert.True(info.IsNetwork);
        Assert.False(info.IsLocal);
        Assert.Equal(PrinterQueueStatus.Busy | PrinterQueueStatus.Printing, info.Status);
        Assert.Equal(5, info.JobCount);
    }
}
