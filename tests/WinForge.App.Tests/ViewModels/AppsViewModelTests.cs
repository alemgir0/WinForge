using System.IO;
using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.App.Tests.ViewModels;

public sealed class AppsViewModelTests
{
    private static InstalledApplication App(string id, string name, InstallationScope scope = InstallationScope.Machine) =>
        new(new("Fake", id), name, "preview+1", null, scope, new(), DateTimeOffset.UtcNow);

    [Fact]
    public async Task Refresh_PopulatesSummaryAndFiltersWithoutRecollecting()
    {
        var provider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new([App("B", "Beta"), App("A", "Alpha", InstallationScope.CurrentUser)], [], DateTimeOffset.UtcNow)
        };
        var vm = new AppsViewModel(new(provider));
        Assert.False(vm.HasCollected);
        Assert.False(vm.IsEmpty);
        await vm.RefreshAsync();
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal(1, vm.MachineCount);
        Assert.Equal(1, vm.CurrentUserCount);
        Assert.Equal(["Alpha", "Beta"], vm.Applications.Select(app => app.DisplayName));
        vm.SearchText = "ALPHA";
        Assert.Single(vm.Applications);
        vm.SelectedScope = vm.ScopeOptions.Single(option => option.Scope == InstallationScope.Machine);
        Assert.Empty(vm.Applications);
        Assert.True(vm.HasNoSearchResults);
        Assert.False(vm.IsEmpty);
        Assert.Equal(2, vm.TotalCount);
        vm.SearchText = "";
        Assert.Equal("Beta", Assert.Single(vm.Applications).DisplayName);
        vm.SelectedScope = vm.ScopeOptions[0];
        vm.SortDescending = true;
        Assert.Equal("Beta", vm.Applications[0].DisplayName);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task EmptyAndErrorAndPartialStates_AreDistinctAndRecoverOnRefresh()
    {
        var provider = new FakeInstalledApplicationInventoryProvider();
        var vm = new AppsViewModel(new(provider));
        await vm.RefreshAsync();
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasError);
        var error = new ApplicationInventoryError("Fake", "HKLM", "Read denied", 5);
        provider.Result = provider.Result with { Errors = [error] };
        await vm.RefreshAsync();
        Assert.True(vm.HasError);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.HasWarning);
        provider.Result = provider.Result with { Applications = [App("A", "Alpha")] };
        await vm.RefreshAsync();
        Assert.True(vm.HasWarning);
        Assert.False(vm.HasError);
        Assert.Contains("HKLM", vm.ErrorDetails);
        provider.Result = provider.Result with { Errors = [] };
        await vm.RefreshAsync();
        Assert.False(vm.HasWarning);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Loading_IsAsynchronous_PreventsReentry_AndCancellationRetainsPreviousSnapshot()
    {
        var provider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new([App("A", "Alpha")], [], DateTimeOffset.UtcNow)
        };
        var vm = new AppsViewModel(new(provider));
        await vm.RefreshAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Collect = async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return provider.Result;
        };
        var refresh = vm.RefreshAsync();
        await entered.Task;
        Assert.True(vm.IsLoading);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null));
        await vm.RefreshAsync();
        Assert.Equal(2, provider.Calls);
        vm.CancelRefresh();
        await refresh;
        Assert.False(vm.IsLoading);
        Assert.Equal("Alpha", Assert.Single(vm.Applications).DisplayName);
        Assert.Contains("Previous inventory retained", vm.NotificationMessage);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task FailedProvider_ShowsError_AndCancellationBeforeFirstCollectionIsRetryable()
    {
        var provider = new FakeInstalledApplicationInventoryProvider
        {
            Collect = _ => Task.FromException<ApplicationInventoryResult>(new IOException("private details"))
        };
        var vm = new AppsViewModel(new(provider));
        await vm.RefreshAsync();
        Assert.True(vm.HasError);
        Assert.DoesNotContain("private details", vm.ErrorDetails);
        vm = new AppsViewModel(new(provider));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await vm.RefreshAsync(cancellation.Token);
        Assert.False(vm.HasCollected);
        Assert.False(vm.HasError);
        Assert.False(vm.IsLoading);
        Assert.Contains("canceled", vm.NotificationMessage);
    }

    [Fact]
    public async Task Selection_IsPreservedByIdentityAndClearedWhenFilteredOut()
    {
        var provider = new FakeInstalledApplicationInventoryProvider { Result = new([App("A", "Alpha")], [], DateTimeOffset.UtcNow) };
        var vm = new AppsViewModel(new(provider));
        await vm.RefreshAsync();
        vm.SelectedApplication = vm.Applications[0];
        await vm.RefreshAsync();
        Assert.NotNull(vm.SelectedApplication);
        vm.SearchText = "missing";
        Assert.Null(vm.SelectedApplication);
    }
}
