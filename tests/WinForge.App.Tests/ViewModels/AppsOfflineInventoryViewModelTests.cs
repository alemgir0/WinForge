using System.IO;
using System.Text;
using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.App.Tests.ViewModels;

public sealed class AppsOfflineInventoryViewModelTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 11, 6, 13, 0, 0, TimeSpan.Zero);
    private static readonly OfflineInventoryTarget Target = new("Windows", "10.0.26100.0", "x64");
    private static readonly PackageSourceIdentity OfficialSource = new("Microsoft.Winget.Source_8wekyb3d8bbwe", "winget", "Microsoft.PreIndexed.Package");

    private static InstalledApplication LocalApp(string code, string name, string? version = "1.0", string? publisher = "Vendor",
        InstallationScope scope = InstallationScope.Machine)
    {
        string hive = scope == InstallationScope.Machine ? "HKLM" : "HKCU";
        string view = scope == InstallationScope.Machine ? "Registry64" : "Shared";
        string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + code;
        return new InstalledApplication(
            new ApplicationRegistrationIdentity("Windows.UninstallRegistry", $"{hive}\\{keyPath} [{view}]".ToUpperInvariant()),
            name,
            version,
            publisher,
            scope,
            new InstalledApplicationMetadata { RegistryLocation = new(hive, keyPath, view) },
            Timestamp);
    }

    [Fact]
    public async Task ExportInventory_WorksOfflineWithoutCatalogCheck_AndRetainsVerifiedCatalogMatchWhenPresent()
    {
        var app7Zip = LocalApp("7-Zip", "7-Zip", "25.01", "Igor Pavlov");
        var appGit = LocalApp("Git_is1", "Git", "2.55.0.3", "Git");
        var inventoryProvider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new([app7Zip, appGit], [], Timestamp)
        };
        var catalogProvider = new FakeCatalogProvider(new(
            CatalogAvailability.Available,
            [
                new("7zip.7zip", "7-Zip", "Igor Pavlov", OfficialSource, InstallationScope.Machine,
                    "25.01", InstallationScope.Machine, ["7-Zip"], [new("7-Zip", "26.05")], "26.05", VersionComparison.Greater, true),
                new("Git.Git", "Git", "Git", OfficialSource, InstallationScope.Machine,
                    "2.55.0.3", InstallationScope.Machine, ["Git_is1"], [], "2.56.0.4", VersionComparison.Greater, true)
            ],
            [],
            Timestamp));
        var store = new FakeOfflineInventoryStore();

        var vm = new AppsViewModel(
            new InstalledApplicationInventoryService(inventoryProvider),
            new PackageCatalogService(catalogProvider),
            new OfflineInventoryService(store),
            selectExportPath: () => @"D:\usb\inventory.json");

        Assert.False(vm.ExportInventoryCommand.CanExecute(null));
        await vm.RefreshAsync();
        Assert.True(vm.ExportInventoryCommand.CanExecute(null));
        Assert.Equal(0, catalogProvider.Calls);

        // 1. Export without running catalog check (offline operation)
        await vm.ExportInventoryCommand.ExecuteAsync(null);
        Assert.Equal(0, catalogProvider.Calls);
        Assert.False(vm.HasExportError);
        Assert.Contains("Exported 2 application(s)", vm.ExportStatusMessage);

        var exportedOffline = OfflineInventoryService.ValidateAndParse(store.GetText(@"D:\usb\inventory.json"));
        Assert.True(exportedOffline.IsSuccess);
        Assert.All(exportedOffline.Document!.Applications, a => Assert.Equal(PackageIdentityStatus.Unavailable, a.IdentityStatus));

        // 2. Run catalog check, then export again
        await vm.Catalog!.CheckAsync();
        Assert.Equal(1, catalogProvider.Calls);
        await vm.ExportInventoryAsync(@"D:\usb\with-catalog.json", allowOverwrite: true);
        Assert.Equal(1, catalogProvider.Calls);

        var exportedWithCatalog = OfflineInventoryService.ValidateAndParse(store.GetText(@"D:\usb\with-catalog.json"));
        Assert.True(exportedWithCatalog.IsSuccess);
        var exp7Zip = Assert.Single(exportedWithCatalog.Document!.Applications, a => a.DisplayName == "7-Zip");
        Assert.Equal(PackageIdentityStatus.Verified, exp7Zip.IdentityStatus);
        Assert.Equal("7zip.7zip", exp7Zip.VerifiedPackageId);
        Assert.Equal(PackageUpdateStatus.UpdateAvailable, exp7Zip.UpdateStatus);

        var expGit = Assert.Single(exportedWithCatalog.Document.Applications, a => a.DisplayName == "Git");
        Assert.Equal(PackageIdentityStatus.Ambiguous, expGit.IdentityStatus);
        Assert.Null(expGit.VerifiedPackageId);
    }

    [Fact]
    public async Task ImportInventory_SwitchesToImportedView_NeverMutatesLocalInventory_AndNeverQueriesOnlineCatalog()
    {
        var localApp = LocalApp("LocalOnly", "Local Workstation App", "1.0", "Internal");
        var inventoryProvider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new([localApp], [], Timestamp)
        };
        var catalogProvider = new FakeCatalogProvider(new(CatalogAvailability.Available, [], [], Timestamp));
        var store = new FakeOfflineInventoryStore();

        const string remoteJson = """
        {
          "schemaVersion": 1,
          "exportedAtUtc": "2026-11-06T09:30:00Z",
          "producer": { "name": "WinForge", "schemaVersion": 1 },
          "target": { "osFamily": "Windows", "osVersion": "10.0.19045.0", "architecture": "x64" },
          "applications": [
            {
              "registrationIdentity": { "source": "Windows.UninstallRegistry", "id": "HKLM\\SOFTWARE\\7-ZIP [REGISTRY64]" },
              "displayName": "7-Zip",
              "displayVersion": "25.01",
              "publisher": "Igor Pavlov",
              "scope": "Machine",
              "registrationSource": "Windows.UninstallRegistry",
              "registryView": "Registry64",
              "verifiedPackageId": "7zip.7zip",
              "packageSource": { "id": "Microsoft.Winget.Source_8wekyb3d8bbwe", "name": "winget", "type": "Microsoft.PreIndexed.Package" },
              "identityStatus": "Verified",
              "updateStatus": "UpdateAvailable",
              "availableVersion": "26.05"
            },
            {
              "registrationIdentity": { "source": "Windows.UninstallRegistry", "id": "HKCU\\SOFTWARE\\FIREFOX [SHARED]" },
              "displayName": "Mozilla Firefox",
              "displayVersion": "158.0",
              "publisher": "Mozilla",
              "scope": "CurrentUser",
              "registrationSource": "Windows.UninstallRegistry",
              "registryView": "Shared",
              "verifiedPackageId": null,
              "packageSource": null,
              "identityStatus": "NotMatched",
              "updateStatus": "Unavailable",
              "availableVersion": null
            }
          ]
        }
        """;
        store.SetText(@"E:\remote\inventory.json", remoteJson);

        var vm = new AppsViewModel(
            new InstalledApplicationInventoryService(inventoryProvider),
            new PackageCatalogService(catalogProvider),
            new OfflineInventoryService(store),
            selectImportPath: () => @"E:\remote\inventory.json");

        await vm.RefreshAsync();
        Assert.True(vm.IsViewingLocalInventory);
        Assert.False(vm.IsViewingImportedInventory);
        Assert.Equal("LOCAL INVENTORY", vm.CurrentInventoryModeTitle);

        await vm.ImportInventoryCommand.ExecuteAsync(null);

        // View switched to IMPORTED OFFLINE INVENTORY
        Assert.True(vm.HasImportedInventory);
        Assert.True(vm.IsViewingImportedInventory);
        Assert.False(vm.IsViewingLocalInventory);
        Assert.Equal("IMPORTED OFFLINE INVENTORY", vm.CurrentInventoryModeTitle);
        Assert.Equal("inventory.json", vm.ImportedSourceFileName);
        Assert.Equal("2026-11-06 09:30:00 UTC", vm.ImportedExportedAtText);
        Assert.Equal("Windows 10.0.19045.0 (x64)", vm.ImportedTargetText);
        Assert.Equal(2, vm.ImportedTotalCount);
        Assert.Equal(1, vm.ImportedMachineCount);
        Assert.Equal(1, vm.ImportedCurrentUserCount);
        Assert.Equal(1, vm.ImportedVerifiedCount);

        // Local inventory is untouched and online catalog was never called
        Assert.Single(vm.Applications);
        Assert.Equal("Local Workstation App", vm.Applications[0].DisplayName);
        Assert.Equal(1, vm.TotalCount);
        Assert.Equal(0, catalogProvider.Calls);

        // Search, scope filter, and sort on imported inventory
        vm.ImportedSearchText = "7zip.7zip";
        Assert.Equal("7-Zip", Assert.Single(vm.ImportedApplications).DisplayName);
        vm.ImportedSearchText = "";
        vm.SelectedImportedScope = vm.ScopeOptions.Single(o => o.Scope == InstallationScope.CurrentUser);
        Assert.Equal("Mozilla Firefox", Assert.Single(vm.ImportedApplications).DisplayName);
        vm.SelectedImportedScope = vm.ScopeOptions[0];
        vm.ImportedSortDescending = true;
        Assert.Equal(["Mozilla Firefox", "7-Zip"], vm.ImportedApplications.Select(a => a.DisplayName));

        // Switch back and forth between Local and Imported views
        vm.ShowLocalInventoryCommand.Execute(null);
        Assert.True(vm.IsViewingLocalInventory);
        Assert.Single(vm.Applications);

        vm.ShowImportedInventoryCommand.Execute(null);
        Assert.True(vm.IsViewingImportedInventory);

        vm.CloseImportedInventoryCommand.Execute(null);
        Assert.False(vm.HasImportedInventory);
        Assert.True(vm.IsViewingLocalInventory);
        Assert.Empty(vm.ImportedApplications);
    }

    [Fact]
    public async Task InvalidImportFile_ShowsExplicitError_WithoutModifyingLocalOrPreviousState()
    {
        var localApp = LocalApp("Local1", "Local App");
        var inventoryProvider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new([localApp], [], Timestamp)
        };
        var store = new FakeOfflineInventoryStore();
        store.SetText(@"E:\bad.json", """{"schemaVersion": 99}""");

        var vm = new AppsViewModel(
            new InstalledApplicationInventoryService(inventoryProvider),
            offlineInventoryService: new OfflineInventoryService(store));

        await vm.RefreshAsync();
        var result = await vm.ImportInventoryAsync(@"E:\bad.json");

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);
        Assert.True(vm.HasImportError);
        Assert.Contains("UnsupportedSchemaVersion", vm.ImportErrorMessage);
        Assert.True(vm.IsViewingLocalInventory);
        Assert.False(vm.HasImportedInventory);
        Assert.Equal("Local App", Assert.Single(vm.Applications).DisplayName);
    }

    [Fact]
    public async Task ExportAndImport_SupportCancellationAndReportFileWriteErrors()
    {
        var inventoryProvider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new([LocalApp("A", "Alpha")], [], Timestamp)
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakeOfflineInventoryStore
        {
            OnWrite = async token =>
            {
                entered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };

        var vm = new AppsViewModel(
            new InstalledApplicationInventoryService(inventoryProvider),
            offlineInventoryService: new OfflineInventoryService(store));
        await vm.RefreshAsync();

        var exportTask = vm.ExportInventoryAsync(@"D:\usb\inventory.json");
        await entered.Task;
        Assert.True(vm.IsExporting);
        Assert.True(vm.CancelExportCommand.CanExecute(null));
        vm.CancelExport();
        var canceledResult = await exportTask;
        Assert.Null(canceledResult);
        Assert.False(vm.IsExporting);
        Assert.Contains("canceled", vm.ExportStatusMessage);

        // Write failure
        store.OnWrite = _ => throw new IOException("Media write protected.");
        var failedResult = await vm.ExportInventoryAsync(@"D:\usb\inventory.json");
        Assert.NotNull(failedResult);
        Assert.False(failedResult.IsSuccess);
        Assert.True(vm.HasExportError);
        Assert.Contains("FileWriteFailed", vm.ExportErrorMessage);
    }

    private sealed class FakeCatalogProvider(WinGetCatalogSnapshot snapshot) : IWinGetCatalogProvider
    {
        public int Calls { get; private set; }
        public Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(snapshot);
        }
    }

    private sealed class FakeOfflineInventoryStore : IOfflineInventoryStore
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

        public Func<CancellationToken, Task>? OnWrite { get; set; }

        public OfflineInventoryTarget GetLocalTarget() => Target;

        public async Task<string> WriteExportFileAsync(
            string destinationPath,
            ReadOnlyMemory<byte> utf8Json,
            bool allowOverwrite = false,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (OnWrite is not null)
                await OnWrite(cancellationToken);

            if (!allowOverwrite && _files.ContainsKey(destinationPath))
                throw new IOException("Exists", unchecked((int)0x80070050));

            _files[destinationPath] = utf8Json.ToArray();
            return destinationPath;
        }

        public Task<byte[]> ReadImportFileAsync(
            string sourcePath,
            long maxBytes,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_files.TryGetValue(sourcePath, out byte[]? bytes))
                throw new FileNotFoundException("Missing", sourcePath);

            if (bytes.Length > maxBytes)
                throw new InvalidDataException("Too large");

            return Task.FromResult(bytes.ToArray());
        }

        public string GetText(string path) => Encoding.UTF8.GetString(_files[path]);
        public void SetText(string path, string json) => _files[path] = Encoding.UTF8.GetBytes(json);
    }
}
