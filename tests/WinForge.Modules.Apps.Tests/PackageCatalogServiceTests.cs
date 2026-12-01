using WinForge.Core.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class PackageCatalogServiceTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly PackageSourceIdentity Source = new("official", "winget", "Microsoft.PreIndexed.Package");
    private static InstalledApplication App(string code = "product-code", InstallationScope scope = InstallationScope.Machine,
        string? version = "1.0", string? publisher = "Vendor", string view = "Registry64", string name = "Similar Product")
    {
        var location = new ApplicationRegistryLocation(scope == InstallationScope.Machine ? "HKLM" : "HKCU",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + code, view);
        return new(new("Windows.UninstallRegistry", $"{location.Hive}\\{location.KeyPath} [{location.View}]".ToUpperInvariant()),
            name, version, publisher, scope, new() { RegistryLocation = location }, Timestamp);
    }
    private static WinGetPackageCandidate Candidate(string id = "7zip.7zip", InstallationScope scope = InstallationScope.Machine) =>
        new(id, "Catalog Product", "Vendor", Source, scope, "1.0", scope, ["product-code"], [new("product-code", "2.0")],
            "2.0", VersionComparison.Greater, true);
    private static ApplicationInventoryResult Inventory(params InstalledApplication[] apps) => new(apps, [], Timestamp);
    private static async Task<PackageCatalogCheckResult> Check(ApplicationInventoryResult inventory, params WinGetPackageCandidate[] candidates) =>
        await new PackageCatalogService(new FakeProvider(new(CatalogAvailability.Available, candidates, [], Timestamp))).CheckAsync(inventory);
    private static PackageResolution Row(PackageCatalogCheckResult result, string id = "7zip.7zip") => Assert.Single(result.Packages, row => row.PackageId == id);

    [Fact]
    public async Task ExactProductCodeAndScope_ProduceVerifiedIdentityAndWinGetUpdate()
    {
        var app = App();
        var row = Row(await Check(Inventory(app), Candidate()));
        Assert.Equal(PackageIdentityStatus.Verified, row.IdentityStatus);
        Assert.Equal(app.Identity, row.RegistrationIdentity);
        Assert.Equal(PackageUpdateStatus.UpdateAvailable, row.UpdateStatus);
        Assert.Equal(VersionComparisonConfidence.WinGet, row.ComparisonConfidence);
        Assert.Equal(PackageCompatibilityStatus.NotEvaluated, row.CompatibilityStatus);
        Assert.Equal(PackagePinStatus.NotExposed, row.PinStatus);
        Assert.Equal(Timestamp, row.QueriedAt);
        Assert.Contains("ProductCode", row.Evidence);
    }

    [Fact]
    public async Task CuratedQueries_AreExactlyTheFiveRequestedIds()
    {
        var provider = new FakeProvider(new(CatalogAvailability.Available, [], [], Timestamp));
        var result = await new PackageCatalogService(provider).CheckAsync(Inventory());
        string[] expected = ["7zip.7zip", "VideoLAN.VLC", "Notepad++.Notepad++", "Mozilla.Firefox", "Git.Git"];
        Assert.Equal(expected, provider.QueriedIds);
        Assert.Equal(expected, result.Packages.Select(row => row.PackageId));
        Assert.All(result.Packages, row => Assert.Equal(PackageIdentityStatus.NotMatched, row.IdentityStatus));
    }

    [Theory]
    [InlineData("Different Vendor")]
    [InlineData("Vendor Community Edition")]
    public async Task SimilarNamesWithDifferentPublishers_AreNeverVerified(string publisher)
    {
        var row = Row(await Check(Inventory(App(publisher: publisher)), Candidate()));
        Assert.Equal(PackageIdentityStatus.Ambiguous, row.IdentityStatus);
        Assert.Equal(PackageUpdateStatus.Unavailable, row.UpdateStatus);
    }

    [Fact]
    public async Task NamesAlone_AndCuratedIds_AreNotEvidence()
    {
        var candidate = Candidate() with { PackageName = "Similar Product", InstalledProductCodes = ["other"] };
        var row = Row(await Check(Inventory(App()), candidate));
        Assert.Equal(PackageIdentityStatus.NotMatched, row.IdentityStatus);
        Assert.Null(row.RegistrationIdentity);
        Assert.Null(row.InstalledVersion);
    }

    [Fact]
    public async Task CompositeHeuristicCorrelationWithoutRemoteProductCode_IsAmbiguous()
    {
        var row = Row(await Check(Inventory(App()), Candidate() with { CatalogProductCodes = [] }));
        Assert.Equal(PackageIdentityStatus.Ambiguous, row.IdentityStatus);
        Assert.Equal(PackageUpdateStatus.Unavailable, row.UpdateStatus);
    }

    [Fact]
    public async Task DifferentRegistryViewsWithSameCode_AreAmbiguous_EvenWithDifferentVersions()
    {
        var rows = (await Check(Inventory(App(), App(version: "0.9", view: "Registry32")), Candidate())).Packages.Where(row => row.PackageId == "7zip.7zip").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(PackageIdentityStatus.Ambiguous, row.IdentityStatus));
        Assert.All(rows, row => Assert.Equal(PackageUpdateStatus.Unavailable, row.UpdateStatus));
    }

    [Fact]
    public async Task Scopes_AreResolvedIndependentlyWithTheirOwnEvidence()
    {
        var result = await Check(Inventory(App(), App(scope: InstallationScope.CurrentUser, view: "Shared")),
            Candidate(), Candidate(scope: InstallationScope.CurrentUser));
        var rows = result.Packages.Where(row => row.PackageId == "7zip.7zip").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(PackageIdentityStatus.Verified, row.IdentityStatus));
        Assert.Contains(rows, row => row.Scope == InstallationScope.Machine);
        Assert.Contains(rows, row => row.Scope == InstallationScope.CurrentUser);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(InstallationScope.CurrentUser)]
    public async Task MissingOrConflictingApiScope_IsAmbiguous(InstallationScope? scope)
    {
        var row = Row(await Check(Inventory(App()), Candidate() with { InstalledScope = scope }));
        Assert.Equal(PackageIdentityStatus.Ambiguous, row.IdentityStatus);
    }

    [Fact]
    public async Task MultipleSourceMatches_AreAmbiguous()
    {
        var result = await Check(Inventory(App()), Candidate(), Candidate() with { Source = new("other", "private", "Microsoft.Rest") });
        Assert.Equal(PackageIdentityStatus.Ambiguous, Row(result).IdentityStatus);
        Assert.Null(Row(result).RegistrationIdentity);
    }

    [Fact]
    public async Task OneRegistrationMatchingTwoProducts_IsNotVerifiedForEither()
    {
        var result = await Check(Inventory(App()), Candidate(), Candidate(id: "Git.Git"));
        Assert.Equal(PackageIdentityStatus.Ambiguous, Row(result).IdentityStatus);
        Assert.Equal(PackageIdentityStatus.Ambiguous, Row(result, "Git.Git").IdentityStatus);
    }

    [Fact]
    public async Task PartialLocalInventory_CannotProveUniqueness()
    {
        var inventory = Inventory(App()) with { Errors = [new("Registry", "HKLM", "Denied")] };
        var row = Row(await Check(inventory, Candidate()));
        Assert.Equal(PackageIdentityStatus.Ambiguous, row.IdentityStatus);
    }

    [Theory]
    [InlineData(VersionComparison.Greater, true, PackageUpdateStatus.UpdateAvailable)]
    [InlineData(VersionComparison.Equal, false, PackageUpdateStatus.UpToDate)]
    [InlineData(VersionComparison.Lesser, false, PackageUpdateStatus.NewerInstalled)]
    [InlineData(VersionComparison.Greater, false, PackageUpdateStatus.BlockedOrPinned)]
    [InlineData(VersionComparison.Unknown, false, PackageUpdateStatus.UnknownVersion)]
    [InlineData(VersionComparison.Equal, true, PackageUpdateStatus.UnknownVersion)]
    public async Task VersionResolution_UsesOnlyWinGetComparisonAndAvailability(VersionComparison comparison, bool update, PackageUpdateStatus expected)
    {
        var row = Row(await Check(Inventory(App(version: "1-custom+preview")), Candidate() with
        {
            InstalledVersion = "1-custom+preview", AvailableVersion = "2-custom+preview", Comparison = comparison, IsUpdateAvailable = update
        }));
        Assert.Equal(expected, row.UpdateStatus);
        Assert.Equal("1-custom+preview", row.InstalledVersion);
        Assert.Equal("2-custom+preview", row.AvailableVersion);
        Assert.Equal(expected == PackageUpdateStatus.BlockedOrPinned ? PackagePinStatus.PotentiallyBlocked : PackagePinStatus.NotExposed, row.PinStatus);
    }

    [Theory]
    [InlineData(null, "1.0", "2.0")]
    [InlineData("1.0", "1.0", null)]
    [InlineData("1.0", null, "2.0")]
    [InlineData("Unknown", "Unknown", "2.0")]
    [InlineData("1.0", "< 2.0", "2.0")]
    [InlineData("1.0", "1.0-mapped", "2.0")]
    public async Task MissingUnknownOrMappedVersions_DoNotRecommendUpdates(string? registryVersion, string? apiVersion, string? available)
    {
        var row = Row(await Check(Inventory(App(version: registryVersion)), Candidate() with { InstalledVersion = apiVersion, AvailableVersion = available }));
        Assert.Equal(PackageIdentityStatus.Verified, row.IdentityStatus);
        Assert.Equal(PackageUpdateStatus.UnknownVersion, row.UpdateStatus);
        Assert.Equal(VersionComparisonConfidence.Unknown, row.ComparisonConfidence);
        Assert.Equal(registryVersion, row.InstalledVersion);
    }

    [Theory]
    [InlineData(CatalogAvailability.SourceUnavailable)]
    [InlineData(CatalogAvailability.Unavailable)]
    [InlineData(CatalogAvailability.TimedOut)]
    public async Task SourceAndApiFailures_AreExplicit(CatalogAvailability availability)
    {
        var diagnostic = new PackageCatalogDiagnostic("Unavailable", "Safe diagnostic", ErrorCode: 5);
        var service = new PackageCatalogService(new FakeProvider(new(availability, [], [diagnostic], Timestamp)));
        var result = await service.CheckAsync(Inventory(App()));
        Assert.Equal(availability, result.Availability);
        Assert.Equal(diagnostic, Assert.Single(result.Diagnostics));
        Assert.All(result.Packages, row => Assert.Equal(PackageIdentityStatus.Unavailable, row.IdentityStatus));
    }

    [Fact]
    public async Task PartialCatalogQuery_CannotVerifyTheAffectedPackageScope()
    {
        var provider = new FakeProvider(new(CatalogAvailability.Partial, [Candidate()],
            [new("PackageQueryFailed", "A second metadata result failed.", "7zip.7zip", InstallationScope.Machine)], Timestamp));
        var result = await new PackageCatalogService(provider).CheckAsync(Inventory(App()));
        Assert.Equal(PackageIdentityStatus.Ambiguous, Row(result).IdentityStatus);
        Assert.Equal(PackageUpdateStatus.Unavailable, Row(result).UpdateStatus);
    }

    [Fact]
    public async Task ApiException_PropagatesAsSafeDiagnostic_WithoutRawExceptionText()
    {
        var provider = new FakeProvider(new(CatalogAvailability.Available, [], [], Timestamp))
        {
            Callback = _ => throw new InvalidOperationException("secret token should not be logged")
        };
        var result = await new PackageCatalogService(provider).CheckAsync(Inventory());
        Assert.Equal(CatalogAvailability.Error, result.Availability);
        Assert.Equal("ProviderError", Assert.Single(result.Diagnostics).Code);
        Assert.DoesNotContain("secret", result.Diagnostics[0].Message);
    }

    [Fact]
    public async Task Cancellation_PassesThroughAndIsNotAnApiFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = new FakeProvider(new(CatalogAvailability.Available, [], [], Timestamp))
        {
            Callback = token => { cancellation.Cancel(); token.ThrowIfCancellationRequested(); return Task.FromResult(new WinGetCatalogSnapshot(CatalogAvailability.Available, [], [], Timestamp)); }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PackageCatalogService(provider).CheckAsync(Inventory(), cancellationToken: cancellation.Token));
        Assert.Equal(cancellation.Token, provider.Token);
        int calls = provider.Calls;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PackageCatalogService(provider).CheckAsync(Inventory(), cancellationToken: cancellation.Token));
        Assert.Equal(calls, provider.Calls);
    }

    [Fact]
    public async Task OfflineMode_DoesNotInvokeProvider_OrAlterLocalInventory()
    {
        var provider = new FakeProvider(new(CatalogAvailability.Available, [], [], Timestamp));
        var app = App();
        var inventory = Inventory(app);
        var result = await new PackageCatalogService(provider).CheckAsync(inventory, offline: true);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(CatalogAvailability.Offline, result.Availability);
        Assert.Same(app, Assert.Single(inventory.Applications));
        Assert.Equal(PackageIdentityStatus.Unavailable, Row(result).IdentityStatus);
    }

    private sealed class FakeProvider(WinGetCatalogSnapshot snapshot) : IWinGetCatalogProvider
    {
        public IReadOnlyList<string>? QueriedIds { get; private set; }
        public CancellationToken Token { get; private set; }
        public int Calls { get; private set; }
        public Func<CancellationToken, Task<WinGetCatalogSnapshot>>? Callback { get; init; }
        public Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken = default)
        {
            Calls++;
            QueriedIds = packageIds;
            Token = cancellationToken;
            return Callback?.Invoke(cancellationToken) ?? Task.FromResult(snapshot);
        }
    }
}
