using WinForge.Core.WindowsConfig;
using WinForge.Modules.Windows;

namespace WinForge.Modules.Windows.Tests;

public sealed class WindowsTweakCatalogTests
{
    [Fact]
    public void Catalog_ExcludesSecurityWeakeningAndIrreversibleLegacyTweaks()
    {
        Assert.Equal(14, WindowsTweakCatalog.AllTweaks.Count);

        foreach (string excluded in new[] { "DisableWindowsDefenderRealtime", "DisableHibernation", "DisableWindowsSearch" })
        {
            Assert.Contains(excluded, WindowsTweakCatalog.ExcludedTweakIds);
            Assert.Null(WindowsTweakCatalog.FindById(excluded));
            Assert.DoesNotContain(WindowsTweakCatalog.AllTweaks, t => string.Equals(t.Id, excluded, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Presets_ReferenceOnlyApprovedCatalogTweaks_AndDeveloperIsUserOnly()
    {
        Assert.Equal(4, WindowsTweakCatalog.Presets.Count);

        foreach (WindowsTweakPreset preset in WindowsTweakCatalog.Presets)
        {
            Assert.NotEmpty(preset.TweakIds);
            foreach (string id in preset.TweakIds)
            {
                WindowsTweakDefinition? def = WindowsTweakCatalog.FindById(id);
                Assert.NotNull(def);
                if (preset.Id == "Developer")
                    Assert.Equal(TweakScope.User, def.Scope);
            }
        }
    }
}
