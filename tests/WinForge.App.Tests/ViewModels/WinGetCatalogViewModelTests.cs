using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.App.Tests.ViewModels;

public sealed class WinGetCatalogViewModelTests
{
    private static readonly WinGetCatalogSnapshot Snapshot = new(CatalogAvailability.Available, [], [], DateTimeOffset.UtcNow);
    private static AppsViewModel Create(FakeCatalogProvider provider) => new(new(new FakeInstalledApplicationInventoryProvider()), new(provider));

    [Fact]
    public async Task LocalInventoryLoadsWithoutWinGetQuery_AndKeepsExistingFiltering()
    {
        var provider = new FakeCatalogProvider();
        var vm = Create(provider);
        Assert.False(vm.Catalog!.CheckCommand.CanExecute(null));
        await vm.RefreshAsync();
        Assert.True(vm.HasCollected);
        Assert.True(vm.IsEmpty);
        Assert.Equal(0, provider.Calls);
        Assert.True(vm.Catalog.CheckCommand.CanExecute(null));
        vm.SearchText = "unmatched";
        vm.SelectedScope = vm.ScopeOptions[1];
        vm.SelectedSort = ApplicationSort.Publisher;
        Assert.Equal(0, provider.Calls);
        Assert.Empty(vm.Applications);
    }

    [Fact]
    public async Task UserCheck_ShowsFiveExplicitResults_AndRefreshInvalidatesThem()
    {
        var provider = new FakeCatalogProvider();
        var vm = Create(provider);
        await vm.RefreshAsync();
        await vm.Catalog!.CheckAsync();
        Assert.Equal(1, provider.Calls);
        Assert.Equal(5, vm.Catalog.Packages.Count);
        Assert.Contains("Available", vm.Catalog.Status);
        await vm.RefreshAsync();
        Assert.Empty(vm.Catalog.Packages);
        Assert.Contains("Local inventory changed", vm.Catalog.Status);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task OfflineMode_DoesNotQueryWinGet_AndLeavesInventoryAvailable()
    {
        var provider = new FakeCatalogProvider();
        var vm = Create(provider);
        await vm.RefreshAsync();
        vm.Catalog!.Offline = true;
        await vm.Catalog.CheckAsync();
        Assert.Equal(0, provider.Calls);
        Assert.Contains("Offline", vm.Catalog.Status);
        Assert.True(vm.HasCollected);
        Assert.False(vm.HasError);
        Assert.All(vm.Catalog.Packages, row => Assert.Equal(PackageIdentityStatus.Unavailable, row.IdentityStatus));
    }

    [Fact]
    public async Task UnavailableApi_ShowsSafeDiagnostic_WithoutAffectingLocalInventory()
    {
        var provider = new FakeCatalogProvider
        {
            Query = _ => Task.FromResult(Snapshot with { Availability = CatalogAvailability.Unavailable, Diagnostics = [new("ApiUnavailable", "WinGet is not available.", ErrorCode: 5)] })
        };
        var vm = Create(provider);
        await vm.RefreshAsync();
        await vm.Catalog!.CheckAsync();
        Assert.Contains("Unavailable", vm.Catalog.Status);
        Assert.Contains("ApiUnavailable", vm.Catalog.Diagnostics);
        Assert.Contains("00000005", vm.Catalog.Diagnostics);
        Assert.True(vm.HasCollected);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task LoadingSupportsCancellationAndPreventsReentry()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeCatalogProvider
        {
            Query = async token => { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return Snapshot; }
        };
        var vm = Create(provider);
        await vm.RefreshAsync();
        var pending = vm.Catalog!.CheckAsync();
        await entered.Task;
        Assert.True(vm.Catalog.IsLoading);
        Assert.False(vm.Catalog.CheckCommand.CanExecute(null));
        Assert.True(vm.Catalog.CancelCommand.CanExecute(null));
        await vm.Catalog.CheckAsync();
        Assert.Equal(1, provider.Calls);
        Assert.True(vm.HasCollected);
        vm.Catalog.Cancel();
        await pending;
        Assert.False(vm.Catalog.IsLoading);
        Assert.Empty(vm.Catalog.Packages);
        Assert.Contains("canceled", vm.Catalog.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefreshOrOfflineSwitch_DiscardsLateCatalogResults(bool refreshInventory)
    {
        var finish = new TaskCompletionSource<WinGetCatalogSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeCatalogProvider { Query = _ => { entered.SetResult(); return finish.Task; } };
        var vm = Create(provider);
        await vm.RefreshAsync();
        var pending = vm.Catalog!.CheckAsync();
        await entered.Task;
        if (refreshInventory) await vm.RefreshAsync(); else vm.Catalog.Offline = true;
        finish.SetResult(Snapshot);
        await pending;
        Assert.Empty(vm.Catalog.Packages);
        Assert.Contains(refreshInventory ? "Local inventory changed" : "Offline mode", vm.Catalog.Status);
        Assert.False(vm.Catalog.IsLoading);
    }

    private sealed class FakeCatalogProvider : IWinGetCatalogProvider
    {
        public int Calls { get; private set; }
        public Func<CancellationToken, Task<WinGetCatalogSnapshot>>? Query { get; init; }
        public Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Query?.Invoke(cancellationToken) ?? Task.FromResult(Snapshot);
        }
    }
}
