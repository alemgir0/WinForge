using System.IO;
using WinForge.Core.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsWinGetCatalogProviderTests
{
    private static readonly WinGetCatalogSnapshot Empty = new(CatalogAvailability.Available, [], [], DateTimeOffset.UtcNow);

    [Fact]
    public void DeploymentOutput_ContainsOfficialFactoryMetadataAndNotices()
    {
        foreach (string file in new[] { "Microsoft.Management.Deployment.dll", "Microsoft.Management.Deployment.winmd", "WinGet-NOTICE.txt" })
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, file)), $"Required deployment artifact is missing: {file}");
    }

    [Fact]
    public async Task StructuredResultAndDiagnostics_ArePreserved()
    {
        var expected = Empty with { Availability = CatalogAvailability.Partial, Diagnostics = [new("SourceUnavailable", "Source is offline.", ErrorCode: 5)] };
        var client = new FakeClient((_, _) => Task.FromResult(expected));
        var provider = new WindowsWinGetCatalogProvider(client, TimeSpan.FromSeconds(5));
        Assert.Same(expected, await provider.QueryAsync(["7zip.7zip"]));
        Assert.Equal(["7zip.7zip"], client.Ids);
    }

    [Fact]
    public async Task ActivationFailure_IsUnavailableWithSafeErrorCode()
    {
        var client = new FakeClient((_, _) => throw new InvalidOperationException("private sensitive details"));
        var result = await new WindowsWinGetCatalogProvider(client, TimeSpan.FromSeconds(5)).QueryAsync(["Git.Git"]);
        Assert.Equal(CatalogAvailability.Unavailable, result.Availability);
        var error = Assert.Single(result.Diagnostics);
        Assert.NotNull(error.ErrorCode);
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task UnresponsiveClient_IsBoundedByTimeout_AndCannotAccumulateWorkers()
    {
        var finish = new TaskCompletionSource<WinGetCatalogSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeClient((_, _) => { entered.SetResult(); return finish.Task; });
        var provider = new WindowsWinGetCatalogProvider(client, TimeSpan.FromMilliseconds(200));
        try
        {
            var pending = provider.QueryAsync(["Git.Git"]);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(CatalogAvailability.TimedOut, result.Availability);
            var busy = await provider.QueryAsync(["Git.Git"]);
            Assert.Equal("Busy", Assert.Single(busy.Diagnostics).Code);
            Assert.Equal(1, client.Calls);
        }
        finally { finish.TrySetResult(Empty); }
    }

    [Fact]
    public async Task Cancellation_IsForwarded_AndNeverConvertedToUnavailable()
    {
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeClient(async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Empty;
        });
        var provider = new WindowsWinGetCatalogProvider(client, TimeSpan.FromSeconds(5));
        var pending = provider.QueryAsync(["Git.Git"], cancellation.Token);
        await entered.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(client.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task PreCanceledRequest_DoesNotAccessApi()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new FakeClient((_, _) => Task.FromResult(Empty));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsWinGetCatalogProvider(client, TimeSpan.FromSeconds(5)).QueryAsync(["Git.Git"], cancellation.Token));
        Assert.Equal(0, client.Calls);
    }

    private sealed class FakeClient(Func<IReadOnlyList<string>, CancellationToken, Task<WinGetCatalogSnapshot>> query) : IWinGetCatalogClient
    {
        public IReadOnlyList<string>? Ids { get; private set; }
        public CancellationToken Token { get; private set; }
        public int Calls { get; private set; }
        public Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken)
        {
            Calls++;
            Ids = packageIds;
            Token = cancellationToken;
            return query(packageIds, cancellationToken);
        }
    }
}
