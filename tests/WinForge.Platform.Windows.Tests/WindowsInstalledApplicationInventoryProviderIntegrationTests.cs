using WinForge.Core.Apps;
using WinForge.Platform.Windows.Apps;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsInstalledApplicationInventoryProviderIntegrationTests(ITestOutputHelper output)
{
    [WindowsIntegrationFact]
    [Trait("Category", "ReadOnlyAppsInventory")]
    public async Task Collect_RealUninstallRegistry_ReadOnly()
    {
        var provider = new WindowsInstalledApplicationInventoryProvider();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var result = await provider.CollectAsync(cancellation.Token);
        output.WriteLine($"Registrations: {result.Applications.Count}; machine: {result.Applications.Count(app => app.Scope == InstallationScope.Machine)}; current user: {result.Applications.Count(app => app.Scope == InstallationScope.CurrentUser)}; errors: {result.Errors.Count}");
        foreach (var error in result.Errors) output.WriteLine($"{error.Location}: {error.Message} ({error.ErrorCode})");
        Assert.NotEmpty(result.Applications);
        Assert.False(result.IsPartial, "The live inventory was incomplete; inspect registry read errors in test output.");
        Assert.Equal(result.Applications.Count, result.Applications.Select(app => app.Identity).Distinct().Count());
        Assert.All(result.Applications, app =>
        {
            Assert.False(string.IsNullOrWhiteSpace(app.DisplayName));
            Assert.Equal("Windows.UninstallRegistry", app.Identity.Source);
            Assert.NotNull(app.Metadata.RegistryLocation);
            Assert.Equal(app.Scope == InstallationScope.Machine ? "HKLM" : "HKCU", app.Metadata.RegistryLocation.Hive);
            Assert.Equal(result.CollectedAt, app.CollectedAt);
        });
    }
}
