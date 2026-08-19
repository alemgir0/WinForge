using WinForge.Core.Printing;
using WinForge.Modules.Printers.Tests.Fakes;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterInventoryServiceTests
{
    [Fact]
    public async Task GetPrintersAsync_PlacesDefaultPrinterFirst()
    {
        // Arrange
        var p1 = CreatePrinter("Beta-Queue", isDefault: false);
        var p2 = CreatePrinter("Zebra-Queue", isDefault: true);
        var p3 = CreatePrinter("Alpha-Queue", isDefault: false);

        var provider = new FakePrinterInventoryProvider([p1, p2, p3]);
        var service = new PrinterInventoryService(provider);

        // Act
        var results = await service.GetPrintersAsync();

        // Assert
        Assert.Equal(3, results.Count);
        Assert.Equal("Zebra-Queue", results[0].Name);
        Assert.True(results[0].IsDefault);
        Assert.Equal("Alpha-Queue", results[1].Name);
        Assert.Equal("Beta-Queue", results[2].Name);
    }

    [Fact]
    public async Task GetPrintersAsync_SortsNonDefaultPrintersAlphabetically()
    {
        // Arrange
        var p1 = CreatePrinter("zebra", isDefault: false);
        var p2 = CreatePrinter("Alpha", isDefault: false);
        var p3 = CreatePrinter("beta", isDefault: false);
        var p4 = CreatePrinter("CHARLIE", isDefault: false);

        var provider = new FakePrinterInventoryProvider([p1, p2, p3, p4]);
        var service = new PrinterInventoryService(provider);

        // Act
        var results = await service.GetPrintersAsync();

        // Assert
        Assert.Equal(4, results.Count);
        Assert.Equal("Alpha", results[0].Name);
        Assert.Equal("beta", results[1].Name);
        Assert.Equal("CHARLIE", results[2].Name);
        Assert.Equal("zebra", results[3].Name);
    }

    [Fact]
    public async Task GetPrintersAsync_WhenEmpty_ReturnsEmpty()
    {
        // Arrange
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);

        // Act
        var results = await service.GetPrintersAsync();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public async Task GetPrintersAsync_WhenCancellationRequested_PropagatesCancellation()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var provider = new FakePrinterInventoryProvider(ct =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<PrinterQueueInfo>>([]);
        });
        var service = new PrinterInventoryService(provider);

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.GetPrintersAsync(cts.Token));
    }

    [Fact]
    public async Task GetPrintersAsync_DoesNotMutateInventoryItems()
    {
        // Arrange
        var original = new PrinterQueueInfo
        {
            Name = "Office-LaserJet",
            ServerName = "PRN-SRV-01",
            ShareName = "OfficeLaser",
            PortName = "192.168.1.50",
            DriverName = "HP Universal Printing PCL 6",
            Location = "Floor 2, Rm 204",
            Comment = "Main marketing printer",
            PrintProcessor = "winprint",
            DataType = "RAW",
            IsDefault = true,
            IsShared = true,
            IsNetwork = true,
            IsLocal = false,
            Status = PrinterQueueStatus.PaperProblem | PrinterQueueStatus.PaperOut,
            JobCount = 3
        };

        var provider = new FakePrinterInventoryProvider([original]);
        var service = new PrinterInventoryService(provider);

        // Act
        var results = await service.GetPrintersAsync();

        // Assert
        var result = Assert.Single(results);
        Assert.Same(original, result);
        Assert.Equal("Office-LaserJet", result.Name);
        Assert.Equal("PRN-SRV-01", result.ServerName);
        Assert.Equal("OfficeLaser", result.ShareName);
        Assert.Equal("192.168.1.50", result.PortName);
        Assert.Equal("HP Universal Printing PCL 6", result.DriverName);
        Assert.Equal("Floor 2, Rm 204", result.Location);
        Assert.Equal("Main marketing printer", result.Comment);
        Assert.Equal("winprint", result.PrintProcessor);
        Assert.Equal("RAW", result.DataType);
        Assert.True(result.IsDefault);
        Assert.True(result.IsShared);
        Assert.True(result.IsNetwork);
        Assert.False(result.IsLocal);
        Assert.Equal(PrinterQueueStatus.PaperProblem | PrinterQueueStatus.PaperOut, result.Status);
        Assert.Equal(3, result.JobCount);
    }

    private static PrinterQueueInfo CreatePrinter(string name, bool isDefault) =>
        new()
        {
            Name = name,
            IsDefault = isDefault,
            IsShared = false,
            IsNetwork = false,
            IsLocal = true,
            Status = PrinterQueueStatus.None,
            JobCount = 0
        };
}
