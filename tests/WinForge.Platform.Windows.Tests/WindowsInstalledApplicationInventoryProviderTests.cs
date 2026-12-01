using System.IO;
using System.Security;
using Microsoft.Win32;
using WinForge.Core.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsInstalledApplicationInventoryProviderTests
{
    private static FakeKey Entry(string? name = "Example") => new() { Values = { ["DisplayName"] = name } };
    private static FakeRegistry RegistryWith(FakeKey entry)
    {
        var registry = new FakeRegistry();
        registry.Add(RegistryHive.LocalMachine, RegistryView.Registry64, "App", entry);
        return registry;
    }

    [Fact]
    public async Task ValidEntry_PreservesMetadataProvenanceAndTimestamp()
    {
        var entry = Entry();
        entry.Values["Publisher"] = "Example publisher";
        entry.Values["DisplayVersion"] = " 2026.preview+custom ";
        entry.Values["InstallLocation"] = @"%ProgramFiles%\Example";
        entry.Values["InstallDate"] = "20260102";
        entry.Values["EstimatedSize"] = 123;
        entry.Values["WindowsInstaller"] = 1;
        entry.Values["URLInfoAbout"] = "https://example.invalid";
        var before = DateTimeOffset.UtcNow;
        var result = await new WindowsInstalledApplicationInventoryProvider(RegistryWith(entry), true).CollectAsync();
        var app = Assert.Single(result.Applications);
        Assert.Equal("Example", app.DisplayName);
        Assert.Equal(" 2026.preview+custom ", app.DisplayVersion);
        Assert.Equal("Example publisher", app.Publisher);
        Assert.Equal(InstallationScope.Machine, app.Scope);
        Assert.Equal(@"%ProgramFiles%\Example", app.Metadata.InstallLocation);
        Assert.Equal("20260102", app.Metadata.InstallDate);
        Assert.Equal(123L, app.Metadata.EstimatedSizeKb);
        Assert.True(app.Metadata.WindowsInstaller);
        Assert.Equal("https://example.invalid", app.Metadata.InformationUrl);
        Assert.Equal(new("HKLM", WindowsInstalledApplicationInventoryProvider.UninstallPath + @"\App", "Registry64"), app.Metadata.RegistryLocation);
        Assert.Equal(WindowsInstalledApplicationInventoryProvider.Source, app.Identity.Source);
        Assert.Contains("HKLM", app.Identity.Id);
        Assert.InRange(app.CollectedAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(result.CollectedAt, app.CollectedAt);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(42)]
    public async Task MissingOrMalformedDisplayName_IsExcluded(object? value)
    {
        var entry = Entry();
        entry.Values["DisplayName"] = value;
        var result = await new WindowsInstalledApplicationInventoryProvider(RegistryWith(entry), true).CollectAsync();
        Assert.Empty(result.Applications);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task MissingPublisherAndVersion_DoNotExcludeLegitimateRegistration()
    {
        var app = Assert.Single((await new WindowsInstalledApplicationInventoryProvider(RegistryWith(Entry()), true).CollectAsync()).Applications);
        Assert.Null(app.Publisher);
        Assert.Null(app.DisplayVersion);
        Assert.Null(app.Metadata.InstallDate);
        Assert.Null(app.Metadata.EstimatedSizeKb);
        Assert.Null(app.Metadata.WindowsInstaller);
    }

    [Fact]
    public async Task WrongRegistryValueTypes_AreNotConvertedToInventedText()
    {
        var entry = Entry();
        entry.Values["Publisher"] = 5;
        entry.Values["DisplayVersion"] = new[] { "1", "2" };
        entry.Values["InstallDate"] = new byte[] { 1, 2 };
        entry.Values["EstimatedSize"] = "100";
        entry.Values["WindowsInstaller"] = "1";
        var app = Assert.Single((await new WindowsInstalledApplicationInventoryProvider(RegistryWith(entry), true).CollectAsync()).Applications);
        Assert.Null(app.Publisher);
        Assert.Null(app.DisplayVersion);
        Assert.Null(app.Metadata.InstallDate);
        Assert.Null(app.Metadata.EstimatedSizeKb);
        Assert.Null(app.Metadata.WindowsInstaller);
    }

    [Theory]
    [InlineData("SystemComponent", 1)]
    [InlineData("ReleaseType", "Update")]
    [InlineData("ReleaseType", "Security Update")]
    [InlineData("ReleaseType", "Hotfix")]
    [InlineData("ReleaseType", "Update Rollup")]
    [InlineData("ReleaseType", "Service Pack")]
    public async Task ConfidentComponentAndUpdateMarkers_AreExcluded(string field, object value)
    {
        var entry = Entry();
        entry.Values[field] = value;
        Assert.Empty((await new WindowsInstalledApplicationInventoryProvider(RegistryWith(entry), true).CollectAsync()).Applications);
    }

    [Fact]
    public async Task DisplayNamesAndUnrecognizedMarkers_DoNotCauseHeuristicExclusion()
    {
        var entry = Entry("Security Update Tools");
        entry.Values["SystemComponent"] = "1";
        entry.Values["ReleaseType"] = "Application";
        Assert.Single((await new WindowsInstalledApplicationInventoryProvider(RegistryWith(entry), true).CollectAsync()).Applications);
    }

    [Fact]
    public async Task SeparateMachineViewsAndDifferentKeys_KeepSameDisplayNames()
    {
        var registry = RegistryWith(Entry());
        registry.Add(RegistryHive.LocalMachine, RegistryView.Registry32, "App", Entry());
        registry.Add(RegistryHive.LocalMachine, RegistryView.Registry64, "Another", Entry());
        var result = await new WindowsInstalledApplicationInventoryProvider(registry, true).CollectAsync();
        Assert.Equal(3, result.Applications.Count);
        Assert.Equal(3, result.Applications.Select(app => app.Identity).Distinct().Count());
        Assert.All(result.Applications, app => Assert.Equal("Example", app.DisplayName));
    }

    [Fact]
    public async Task SharedCurrentUserView_IsReadOnce_AndDuplicateRegistrationIdentityIsCollapsed()
    {
        var registry = RegistryWith(Entry());
        var userRoot = registry.Add(RegistryHive.CurrentUser, RegistryView.Registry64, "UserApp", Entry());
        userRoot.SubKeyNames = ["UserApp", "USERAPP"];
        var result = await new WindowsInstalledApplicationInventoryProvider(registry, true).CollectAsync();
        Assert.Equal(2, result.Applications.Count);
        Assert.Single(registry.Opened, location => location.Hive == RegistryHive.CurrentUser);
        var user = Assert.Single(result.Applications, app => app.Scope == InstallationScope.CurrentUser);
        Assert.Equal("Shared", user.Metadata.RegistryLocation!.View);
        Assert.Equal("HKCU", user.Metadata.RegistryLocation.Hive);
        Assert.Equal(InstallationScope.Machine, result.Applications[0].Scope);
        // Shared HKCU identity is independent of the view used to access it.
        Assert.Equal(new RegistryInventoryLocation(RegistryHive.CurrentUser, RegistryView.Registry64).IdentityView,
            new RegistryInventoryLocation(RegistryHive.CurrentUser, RegistryView.Registry32).IdentityView);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 2)]
    public async Task ExplicitViews_AvoidWow6432NodeDoubleEnumeration(bool is64Bit, int sourceCount)
    {
        var registry = new FakeRegistry();
        var result = await new WindowsInstalledApplicationInventoryProvider(registry, is64Bit).CollectAsync();
        Assert.Empty(result.Applications);
        Assert.False(result.IsPartial);
        Assert.Equal(sourceCount, registry.Opened.Count);
        Assert.Equal(sourceCount, registry.Opened.Distinct().Count());
        Assert.All(registry.Opened, location => Assert.NotEqual(RegistryView.Default, location.View));
        Assert.All(registry.BaseKeys.SelectMany(key => key.OpenedNames), path => Assert.Equal(WindowsInstalledApplicationInventoryProvider.UninstallPath, path));
        Assert.Equal(is64Bit, registry.Opened.Any(location => location.View == RegistryView.Registry64));
    }

    [Theory]
    [InlineData("entry")]
    [InlineData("root")]
    [InlineData("enumeration")]
    [InlineData("value")]
    [InlineData("disappeared")]
    public async Task InaccessibleOrDisappearingRegistration_ReturnsPartialInventory(string failure)
    {
        var registry = RegistryWith(Entry());
        var bad = Entry("Broken");
        var root = registry.Add(RegistryHive.LocalMachine, RegistryView.Registry32, "Broken", bad);
        if (failure == "entry") root.OpenFailure = new UnauthorizedAccessException();
        if (failure == "root") registry.FailedLocation = new(RegistryHive.LocalMachine, RegistryView.Registry32);
        if (failure == "enumeration") root.EnumerationFailure = new IOException();
        if (failure == "value") bad.ValueFailure = "Publisher";
        if (failure == "disappeared") root.Children["Broken"] = null;
        var result = await new WindowsInstalledApplicationInventoryProvider(registry, true).CollectAsync();
        Assert.True(result.IsPartial);
        Assert.Equal(failure == "value" ? 2 : 1, result.Applications.Count);
        var error = Assert.Single(result.Errors);
        Assert.Equal(WindowsInstalledApplicationInventoryProvider.Source, error.Source);
        if (failure != "disappeared") Assert.NotNull(error.ErrorCode);
    }

    [Fact]
    public async Task Cancellation_DuringEnumeration_StopsAndDisposesKeys()
    {
        using var cancellation = new CancellationTokenSource();
        var registry = RegistryWith(Entry());
        var root = registry.Root(RegistryHive.LocalMachine, RegistryView.Registry64);
        root.OnEnumeration = () => cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsInstalledApplicationInventoryProvider(registry, true).CollectAsync(cancellation.Token));
        Assert.True(root.Disposed);
        Assert.All(registry.BaseKeys, key => Assert.True(key.Disposed));
        Assert.Single(registry.Opened);
    }

    [Fact]
    public async Task PreCanceledCollection_DoesNotAccessRegistry()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var registry = new FakeRegistry();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsInstalledApplicationInventoryProvider(registry, true).CollectAsync(cancellation.Token));
        Assert.Empty(registry.Opened);
    }

    [Fact]
    public async Task ReadOnlyCollection_DoesNotReadExecutableCommands_AndDisposesHandles()
    {
        var entry = Entry();
        entry.Values["UninstallString"] = "must never run";
        entry.Values["QuietUninstallString"] = "must never run";
        var registry = RegistryWith(entry);
        await new WindowsInstalledApplicationInventoryProvider(registry, true).CollectAsync();
        Assert.DoesNotContain("UninstallString", entry.ReadValues);
        Assert.DoesNotContain("QuietUninstallString", entry.ReadValues);
        Assert.True(entry.Disposed);
        Assert.True(registry.Root(RegistryHive.LocalMachine, RegistryView.Registry64).Disposed);
        Assert.All(registry.BaseKeys, key => Assert.True(key.Disposed));
        Assert.Equal("must never run", entry.Values["UninstallString"]);
    }

    private sealed class FakeRegistry : IReadOnlyRegistry
    {
        private readonly Dictionary<RegistryInventoryLocation, FakeKey> _roots = [];
        public List<RegistryInventoryLocation> Opened { get; } = [];
        public List<FakeKey> BaseKeys { get; } = [];
        public RegistryInventoryLocation? FailedLocation { get; set; }
        public FakeKey Root(RegistryHive hive, RegistryView view) => _roots[new(hive, view)];
        public FakeKey Add(RegistryHive hive, RegistryView view, string name, FakeKey key)
        {
            var location = new RegistryInventoryLocation(hive, view);
            if (!_roots.TryGetValue(location, out var root)) _roots[location] = root = new();
            root.Children[name] = key;
            return root;
        }
        public IReadOnlyRegistryKey OpenBaseKey(RegistryHive hive, RegistryView view)
        {
            var location = new RegistryInventoryLocation(hive, view);
            Opened.Add(location);
            if (location == FailedLocation) throw new SecurityException();
            var key = new FakeKey();
            BaseKeys.Add(key);
            key.Children[WindowsInstalledApplicationInventoryProvider.UninstallPath] = _roots.GetValueOrDefault(location);
            return key;
        }
    }

    private sealed class FakeKey : IReadOnlyRegistryKey
    {
        public Dictionary<string, object?> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FakeKey?> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> OpenedNames { get; } = [];
        public List<string> ReadValues { get; } = [];
        public string[]? SubKeyNames { get; set; }
        public Exception? OpenFailure { get; set; }
        public Exception? EnumerationFailure { get; set; }
        public string? ValueFailure { get; set; }
        public Action? OnEnumeration { get; set; }
        public bool Disposed { get; private set; }
        public IReadOnlyRegistryKey? OpenSubKey(string name)
        {
            OpenedNames.Add(name);
            if (OpenFailure is not null) throw OpenFailure;
            return Children.GetValueOrDefault(name);
        }
        public string[] GetSubKeyNames()
        {
            OnEnumeration?.Invoke();
            if (EnumerationFailure is not null) throw EnumerationFailure;
            return SubKeyNames ?? Children.Keys.ToArray();
        }
        public object? GetValue(string name)
        {
            ReadValues.Add(name);
            if (name == ValueFailure) throw new UnauthorizedAccessException();
            return Values.GetValueOrDefault(name);
        }
        public void Dispose() => Disposed = true;
    }
}
