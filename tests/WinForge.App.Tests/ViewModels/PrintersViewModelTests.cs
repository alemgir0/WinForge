using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.Tests.ViewModels;

public sealed class PrintersViewModelTests
{
    [Fact]
    public void InitialState_IsCorrect()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        Assert.Empty(vm.Printers);
        Assert.Equal(0, vm.PrinterCount);
        Assert.False(vm.IsLoading);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.HasError);
        Assert.False(vm.HasPrinters);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task RefreshAsync_PopulatesPrintersAndUpdatesProperties()
    {
        var p1 = new PrinterQueueInfo
        {
            Name = "HP OfficeJet",
            IsDefault = true,
            DriverName = "HP PCL6",
            PortName = "WSD-1",
            Status = PrinterQueueStatus.None,
            JobCount = 0
        };
        var p2 = new PrinterQueueInfo
        {
            Name = "Canon Copier",
            IsDefault = false,
            DriverName = "Canon Generic",
            PortName = "IP_192.168.1.100",
            Status = PrinterQueueStatus.Offline,
            JobCount = 2
        };

        var provider = new FakePrinterInventoryProvider([p1, p2]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        await vm.RefreshAsync();

        Assert.Equal(2, vm.PrinterCount);
        Assert.Equal(2, vm.Printers.Count);
        Assert.True(vm.HasPrinters);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Null(vm.ErrorMessage);

        Assert.Equal("HP OfficeJet", vm.Printers[0].Name);
        Assert.True(vm.Printers[0].IsDefault);
        Assert.Equal("Ready", vm.Printers[0].StatusText);

        Assert.Equal("Canon Copier", vm.Printers[1].Name);
        Assert.False(vm.Printers[1].IsDefault);
        Assert.Equal("Offline", vm.Printers[1].StatusText);
    }

    [Fact]
    public async Task RefreshAsync_WhenEmpty_SetsIsEmptyTrue()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        await vm.RefreshAsync();

        Assert.Empty(vm.Printers);
        Assert.Equal(0, vm.PrinterCount);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasPrinters);
        Assert.False(vm.HasError);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task RefreshAsync_WhenProviderThrows_CapturesErrorGracefully()
    {
        var provider = new FakePrinterInventoryProvider(new InvalidOperationException("Print Spooler RPC failed"));
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        await vm.RefreshAsync();

        Assert.True(vm.HasError);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("Print Spooler RPC failed", vm.ErrorMessage);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task RefreshAsync_WhenCalledConcurrently_PreventsSecondExecution()
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<PrinterQueueInfo>>();
        int callCount = 0;

        var provider = new FakePrinterInventoryProvider(ct =>
        {
            Interlocked.Increment(ref callCount);
            return tcs.Task;
        });
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        var task1 = vm.RefreshAsync();
        var task2 = vm.RefreshAsync();

        tcs.SetResult([]);
        await Task.WhenAll(task1, task2);

        Assert.Equal(1, callCount);
    }

    [Fact]
    public void OpenDetailsCommand_TriggersRequestOpenDetailsEvent()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        string? requestedName = null;
        vm.RequestOpenDetails += name => requestedName = name;

        var item = new PrinterItemViewModel(new PrinterQueueInfo { Name = "Canon MF750C", Status = PrinterQueueStatus.None, JobCount = 0 });
        vm.OpenDetailsCommand.Execute(item);

        Assert.Equal("Canon MF750C", requestedName);

        // Also test passing string directly
        string? requestedString = null;
        vm.RequestOpenDetails += name => requestedString = name;
        vm.OpenDetailsCommand.Execute("HP LaserJet");
        Assert.Equal("HP LaserJet", requestedString);
    }
}
