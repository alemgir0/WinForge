using System.Globalization;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class InstalledApplicationInventoryServiceTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static InstalledApplication App(string id, string name = "Example", string? publisher = null,
        string? version = null, InstallationScope scope = InstallationScope.Machine) =>
        new(new("Fake.Registry", id), name, version, publisher, scope, new(), Timestamp);

    [Fact]
    public async Task Collect_PreservesDataAndOnlyDeduplicatesIdenticalSourceIdentity()
    {
        var app = App("one", version: " release-7.0+custom ");
        var sameName = App("two");
        var differentSource = app with { Identity = new("OtherSource", "one") };
        var provider = new FakeProvider(new([app, app, sameName, differentSource], [], Timestamp));
        var result = await new InstalledApplicationInventoryService(provider).CollectAsync();
        Assert.Equal([app, sameName, differentSource], result.Applications);
        Assert.Equal(" release-7.0+custom ", result.Applications[0].DisplayVersion);
        Assert.Equal(Timestamp, result.CollectedAt);
        Assert.Equal(1, provider.Calls);
    }

    [Theory]
    [InlineData("EXAMPle", "A")]
    [InlineData("PUBLiSHER", "B")]
    [InlineData("BeTA+FOO", "C")]
    public void Search_IsOrdinalCaseInsensitive_AcrossNamePublisherAndVersion(string term, string expectedId)
    {
        var apps = new[] { App("A", "example"), App("B", "Other", "publisher"), App("C", "Third", version: "beta+foo") };
        Assert.Equal(expectedId, Assert.Single(InstalledApplicationInventoryService.Query(apps, $" {term} ")).Identity.Id);
    }

    [Theory]
    [InlineData(ApplicationSort.Name, "A,B,C")]
    [InlineData(ApplicationSort.Publisher, "C,B,A")]
    [InlineData(ApplicationSort.Version, "B,C,A")]
    public void Sort_IsDisplayTextWithDeterministicTieBreaks(ApplicationSort sort, string expected)
    {
        var apps = new[] { App("C", "Zulu", "A", "2"), App("B", "Beta", "B", "10"), App("A", "Alpha", "C", "beta") };
        Assert.Equal(expected.Split(','), InstalledApplicationInventoryService.Query(apps, sort: sort).Select(app => app.Identity.Id));
        Assert.Equal(expected.Split(',').Reverse(), InstalledApplicationInventoryService.Query(apps, sort: sort, descending: true).Select(app => app.Identity.Id));
    }

    [Fact]
    public void Sort_TiesAndNullValues_AreStableAcrossInputOrderAndCulture()
    {
        var apps = new[] { App("Z", "Identical"), App("A", "Identical"), App("I", "India", "Z") };
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var forward = InstalledApplicationInventoryService.Query(apps, sort: ApplicationSort.Publisher);
            var reverse = InstalledApplicationInventoryService.Query(apps.Reverse(), sort: ApplicationSort.Publisher);
            Assert.Equal(forward, reverse);
            Assert.Equal(["A", "Z", "I"], forward.Select(app => app.Identity.Id));
            Assert.Equal("I", Assert.Single(InstalledApplicationInventoryService.Query(apps, "INDIA")).Identity.Id);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(InstallationScope.Machine, "M")]
    [InlineData(InstallationScope.CurrentUser, "U")]
    public void ScopeFilter_PreservesRegistrationScope(InstallationScope scope, string id)
    {
        var apps = new[] { App("M"), App("U", scope: InstallationScope.CurrentUser) };
        Assert.Equal(id, Assert.Single(InstalledApplicationInventoryService.Query(apps, scope: scope)).Identity.Id);
        Assert.Equal(2, InstalledApplicationInventoryService.Query(apps).Count);
    }

    [Fact]
    public async Task EmptyInventory_IsSuccessful_AndQueryCanBeEmpty()
    {
        var result = await new InstalledApplicationInventoryService(new FakeProvider(new([], [], Timestamp))).CollectAsync();
        Assert.Empty(result.Applications);
        Assert.False(result.IsPartial);
        Assert.Empty(InstalledApplicationInventoryService.Query(result.Applications));
        Assert.Empty(InstalledApplicationInventoryService.Query([App("A")], "no match"));
    }

    [Fact]
    public async Task PartialResult_PreservesApplicationsAndErrors()
    {
        var error = new ApplicationInventoryError("Fake.Registry", "HKLM", "Denied", 5);
        var result = await new InstalledApplicationInventoryService(new FakeProvider(new([App("A")], [error], Timestamp))).CollectAsync();
        Assert.Single(result.Applications);
        Assert.Equal(error, Assert.Single(result.Errors));
        Assert.True(result.IsPartial);
    }

    [Fact]
    public async Task ProviderFailure_ReturnsSafeStructuredError()
    {
        var provider = new FakeProvider(new([], [], Timestamp)) { Failure = new IOException("sensitive raw exception") };
        var result = await new InstalledApplicationInventoryService(provider).CollectAsync();
        Assert.Empty(result.Applications);
        Assert.True(result.IsPartial);
        Assert.DoesNotContain("sensitive", Assert.Single(result.Errors).Message);
    }

    [Fact]
    public async Task Cancellation_IsPassedThrough_AndNeverConvertedToProviderError()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = new FakeProvider(new([], [], Timestamp)) { OnCollect = () => cancellation.Cancel() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new InstalledApplicationInventoryService(provider).CollectAsync(cancellation.Token));
        Assert.Equal(cancellation.Token, provider.Token);
        int calls = provider.Calls;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new InstalledApplicationInventoryService(provider).CollectAsync(cancellation.Token));
        Assert.Equal(calls, provider.Calls);
        Assert.ThrowsAny<OperationCanceledException>(() => InstalledApplicationInventoryService.Query([App("A")], cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task ReadOnlyService_DoesNotModifyProviderSnapshot_WhenCollectingOrQuerying()
    {
        var original = new[] { App("B", "Zulu"), App("A", "Alpha") };
        var snapshot = original.ToArray();
        var providerResult = new ApplicationInventoryResult(original, [], Timestamp);
        var service = new InstalledApplicationInventoryService(new FakeProvider(providerResult));
        var result = await service.CollectAsync();
        _ = InstalledApplicationInventoryService.Query(result.Applications, sort: ApplicationSort.Version);
        Assert.Equal(snapshot, original);
        Assert.NotSame(original, result.Applications);
        Assert.Same(original, providerResult.Applications);
    }

    private sealed class FakeProvider(ApplicationInventoryResult result) : IInstalledApplicationInventoryProvider
    {
        public int Calls { get; private set; }
        public CancellationToken Token { get; private set; }
        public Action? OnCollect { get; init; }
        public Exception? Failure { get; init; }
        public Task<ApplicationInventoryResult> CollectAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            Token = cancellationToken;
            OnCollect?.Invoke();
            return Failure is null ? Task.FromResult(result) : Task.FromException<ApplicationInventoryResult>(Failure);
        }
    }
}
