using Microsoft.Management.Deployment;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsWinGetCatalogProviderIntegrationTests(ITestOutputHelper output)
{
    [WinGetIntegrationFact]
    [Trait("Category", "ReadOnlyWinGetCatalog")]
    public async Task QueryFiveCuratedIds_AndResolveAgainstRealReadOnlyRegistryInventory()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var inventory = await new WindowsInstalledApplicationInventoryProvider().CollectAsync(cancellation.Token);
        var result = await new PackageCatalogService(new WindowsWinGetCatalogProvider()).CheckAsync(inventory, cancellationToken: cancellation.Token);
        foreach (var diagnostic in result.Diagnostics)
            output.WriteLine($"{diagnostic.Code}: {diagnostic.Message} ({diagnostic.ErrorCode:X8})");
        foreach (var row in result.Packages)
            output.WriteLine($"{row.PackageId} | {row.Scope} | installed={row.InstalledVersion ?? "unknown"} | available={row.AvailableVersion ?? "unknown"} | {row.IdentityStatus} | {row.UpdateStatus} | {row.Source?.Id ?? "unavailable"} | {row.Evidence}");
        Assert.Equal(CatalogAvailability.Available, result.Availability);
        Assert.Equal(CuratedPackages.Ids.Order(), result.Packages.Select(row => row.PackageId).Distinct().Order());
        Assert.All(result.Packages, row =>
        {
            Assert.Equal(WinGetComCatalogClient.CommunitySourceId, row.Source?.Id);
            Assert.False(string.IsNullOrWhiteSpace(row.AvailableVersion));
            Assert.Equal(PackageCompatibilityStatus.NotEvaluated, row.CompatibilityStatus);
            if (row.UpdateStatus == PackageUpdateStatus.UpdateAvailable)
            {
                Assert.Equal(PackageIdentityStatus.Verified, row.IdentityStatus);
                Assert.Equal(VersionComparisonConfidence.WinGet, row.ComparisonConfidence);
                Assert.NotNull(row.RegistrationIdentity);
            }
        });
    }
}

/// <summary>Discovery probes only local activation, never a source connection. Unavailable APIs explicitly skip.</summary>
public sealed class WinGetIntegrationFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> UnavailableReason = new(Probe);

    public WinGetIntegrationFactAttribute()
    {
        Skip = new WindowsIntegrationFactAttribute().Skip;
        if (Skip is null) Skip = UnavailableReason.Value;
    }

    private static string? Probe()
    {
        var activation = Task.Run(() =>
        {
            try
            {
                _ = new PackageManager().GetPackageCatalogs().Count;
                return (string?)null;
            }
            catch (Exception ex) { return $"WinGet COM API activation unavailable: {ex.GetType().Name}, HRESULT 0x{ex.HResult:X8}. No installation or repair was attempted."; }
        });
        return activation.Wait(TimeSpan.FromSeconds(10)) ? activation.Result : "WinGet local COM activation exceeded the 10-second discovery limit.";
    }
}
