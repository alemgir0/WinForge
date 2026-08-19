using WinForge.App.Presentation;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;

namespace WinForge.App.Tests.ViewModels;

public sealed class PrinterItemViewModelTests
{
    [Fact]
    public void Constructor_MapsAllPropertiesAccurately()
    {
        var info = new PrinterQueueInfo
        {
            Name = "HP OfficeJet Pro 7720 series",
            ServerName = "PRN-SRV-01",
            ShareName = "OfficeJet7720",
            PortName = "WSD-ee88a81b-c38f-4b8a-b6d5-6996a294e925",
            DriverName = "HP OfficeJet Pro 7720 series PCL-6",
            Location = "Building B, Room 102",
            Comment = "Main color printer",
            PrintProcessor = "winprint",
            DataType = "RAW",
            IsDefault = true,
            IsShared = true,
            IsNetwork = true,
            IsLocal = false,
            Status = PrinterQueueStatus.None,
            JobCount = 2
        };

        var vm = new PrinterItemViewModel(info);

        Assert.Equal("HP OfficeJet Pro 7720 series", vm.Name);
        Assert.True(vm.IsDefault);
        Assert.Equal(PrinterQueueStatus.None, vm.Status);
        Assert.Equal("Ready", vm.StatusText);
        Assert.Equal(PrinterStatusSeverity.Normal, vm.StatusSeverity);
        Assert.Equal("HP OfficeJet Pro 7720 series PCL-6", vm.DriverName);
        Assert.True(vm.HasDriverName);
        Assert.Equal("WSD-ee88a81b-c38f-4b8a-b6d5-6996a294e925", vm.PortName);
        Assert.Equal("WSD · ee88a81b…", vm.PortDisplayName);
        Assert.True(vm.HasPortName);
        Assert.Equal(2, vm.JobCount);
        Assert.Equal("2 jobs", vm.JobCountText);
        Assert.Equal("Building B, Room 102", vm.Location);
        Assert.True(vm.HasLocation);
        Assert.True(vm.HasDisplayLocation);
        Assert.Equal("OfficeJet7720", vm.ShareName);
        Assert.True(vm.HasShareName);
        Assert.Equal("PRN-SRV-01", vm.ServerName);
        Assert.True(vm.HasServerName);
        Assert.True(vm.IsShared);
        Assert.True(vm.IsNetwork);
        Assert.False(vm.IsLocal);
    }

    [Fact]
    public void OptionalFields_WhenNullOrWhitespace_SetGuardsToFalse()
    {
        var info = new PrinterQueueInfo
        {
            Name = "Generic Printer",
            ServerName = null,
            ShareName = "   ",
            PortName = null,
            DriverName = "",
            Location = null,
            IsDefault = false,
            IsShared = false,
            IsNetwork = false,
            IsLocal = true,
            Status = PrinterQueueStatus.Offline,
            JobCount = 0
        };

        var vm = new PrinterItemViewModel(info);

        Assert.False(vm.HasDriverName);
        Assert.False(vm.HasPortName);
        Assert.Equal(string.Empty, vm.PortDisplayName);
        Assert.False(vm.HasLocation);
        Assert.False(vm.HasDisplayLocation);
        Assert.False(vm.HasShareName);
        Assert.False(vm.HasServerName);
        Assert.False(vm.IsDefault);
        Assert.Equal("Offline", vm.StatusText);
        Assert.Equal(PrinterStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Equal("0 jobs", vm.JobCountText);
    }

    [Theory]
    [InlineData("http://192.168.1.100:80/wsd", false)]
    [InlineData("https://10.0.0.5:443/wsd/print", false)]
    [InlineData("Room 204 - 2nd Floor", true)]
    [InlineData("Warehouse Loading Dock", true)]
    public void HasDisplayLocation_FiltersOutRawUrls(string location, bool expectedDisplay)
    {
        var info = new PrinterQueueInfo
        {
            Name = "Printer1",
            Location = location
        };

        var vm = new PrinterItemViewModel(info);

        Assert.Equal(location, vm.Location);
        Assert.True(vm.HasLocation);
        Assert.Equal(expectedDisplay, vm.HasDisplayLocation);
    }

    [Fact]
    public void JobCountText_HandlesSingularAndPlural()
    {
        var singleJob = new PrinterQueueInfo
        {
            Name = "Queue1",
            JobCount = 1
        };
        var multipleJobs = new PrinterQueueInfo
        {
            Name = "Queue2",
            JobCount = 5
        };

        Assert.Equal("1 job", new PrinterItemViewModel(singleJob).JobCountText);
        Assert.Equal("5 jobs", new PrinterItemViewModel(multipleJobs).JobCountText);
    }
}
