using System.Globalization;
using System.IO;
using System.Text;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps.Tests;

public sealed class OfflineInventoryServiceTests
{
    private static readonly DateTimeOffset ExportTime = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly OfflineInventoryTarget DefaultTarget = new("Windows", "10.0.26100.0", "x64");
    private static readonly PackageSourceIdentity OfficialSource = new("Microsoft.Winget.Source_8wekyb3d8bbwe", "winget", "Microsoft.PreIndexed.Package");

    private static InstalledApplication CreateApp(
        string keyName,
        string displayName,
        string? version = "1.0.0",
        string? publisher = "Example Corp",
        InstallationScope scope = InstallationScope.Machine,
        string view = "Registry64",
        string? installLocation = @"C:\Program Files\Example",
        string? installDate = "20261106",
        string? url = "https://example.invalid")
    {
        string hive = scope == InstallationScope.Machine ? "HKLM" : "HKCU";
        string effectiveView = scope == InstallationScope.CurrentUser ? "Shared" : view;
        string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + keyName;
        var regLocation = new ApplicationRegistryLocation(hive, keyPath, effectiveView);
        return new InstalledApplication(
            new ApplicationRegistrationIdentity(
                "Windows.UninstallRegistry",
                $"{hive}\\{keyPath} [{effectiveView}]".ToUpperInvariant()),
            displayName,
            version,
            publisher,
            scope,
            new InstalledApplicationMetadata
            {
                RegistryLocation = regLocation,
                InstallLocation = installLocation,
                InstallDate = installDate,
                EstimatedSizeKb = 4096,
                InformationUrl = url,
                WindowsInstaller = true
            },
            ExportTime);
    }

    [Fact]
    public async Task ExportAndImport_RoundTrip_RetainsSchemaAndMinimizesPrivateData()
    {
        var sevenZip = CreateApp("7-Zip", "7-Zip 25.01 (x64)", "25.01", "Igor Pavlov");
        var vlc = CreateApp("VLC media player", "VLC media player", "3.0.21", "VideoLAN");
        var git = CreateApp("Git_is1", "Git", "2.55.0.3", "The Git Development Community");
        var notepad = CreateApp("Notepad++", "Notepad++ (64-bit x64)", "8.9.8", "Notepad++ Team");
        var firefox = CreateApp("Mozilla Firefox", "Mozilla Firefox (x64 en-US)", "158.0", "Mozilla", InstallationScope.CurrentUser);

        var inventory = new ApplicationInventoryResult([firefox, git, notepad, vlc, sevenZip], [], ExportTime);
        var catalog = new PackageCatalogCheckResult(
            [
                new("7zip.7zip", "7-Zip", "Igor Pavlov", OfficialSource, sevenZip.Identity, InstallationScope.Machine,
                    "25.01", "26.05", PackageIdentityStatus.Verified, PackageUpdateStatus.UpdateAvailable,
                    VersionComparisonConfidence.WinGet, PackagePinStatus.NotExposed, "Verified ProductCode", ExportTime),
                new("VideoLAN.VLC", "VLC media player", "VideoLAN", OfficialSource, vlc.Identity, InstallationScope.Machine,
                    "3.0.21", "3.0.24", PackageIdentityStatus.Verified, PackageUpdateStatus.UpdateAvailable,
                    VersionComparisonConfidence.WinGet, PackagePinStatus.NotExposed, "Verified ProductCode", ExportTime),
                new("Git.Git", "Git", "The Git Development Community", OfficialSource, git.Identity, InstallationScope.Machine,
                    "2.55.0.3", "2.56.0.4", PackageIdentityStatus.Ambiguous, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "Missing catalog ProductCode", ExportTime),
                new("Notepad++.Notepad++", "Notepad++", "Notepad++ Team", OfficialSource, null, null,
                    null, "8.9.8.1", PackageIdentityStatus.NotMatched, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "No local match", ExportTime),
                new("Mozilla.Firefox", "Mozilla Firefox", "Mozilla", OfficialSource, null, null,
                    null, "159.0", PackageIdentityStatus.NotMatched, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "No local match", ExportTime)
            ],
            CatalogAvailability.Available,
            [],
            ExportTime);

        var store = new InMemoryOfflineInventoryStore();
        var service = new OfflineInventoryService(store);

        var exportResult = await service.ExportAsync(inventory, @"D:\Exports\inventory.json", catalog, exportedAtUtc: ExportTime);
        Assert.True(exportResult.IsSuccess);
        Assert.Empty(exportResult.Diagnostics);
        Assert.NotNull(exportResult.Document);

        string json = store.GetWrittenText(@"D:\Exports\inventory.json");
        Assert.DoesNotContain(@"C:\Program Files\Example", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://example.invalid", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("20261106", json, StringComparison.OrdinalIgnoreCase);

        var importResult = await service.ImportAsync(@"D:\Exports\inventory.json");
        Assert.True(importResult.IsSuccess);
        Assert.Empty(importResult.Diagnostics);
        Assert.NotNull(importResult.Document);

        Assert.Equal(1, importResult.Document.SchemaVersion);
        Assert.Equal(ExportTime, importResult.Document.ExportedAtUtc);
        Assert.Equal("WinForge", importResult.Document.Producer.Name);
        Assert.Equal("Windows", importResult.Document.Target.OsFamily);
        Assert.Equal("10.0.26100.0", importResult.Document.Target.OsVersion);
        Assert.Equal("x64", importResult.Document.Target.Architecture);
        Assert.Equal(5, importResult.Document.Applications.Count);
        Assert.Equal(exportResult.Document.Applications, importResult.Document.Applications);
    }

    [Fact]
    public void VerifiedAmbiguousNotMatchedAndUnavailableIdentities_AreRetainedWithoutFabricatingMatches()
    {
        var verifiedApp = CreateApp("7-Zip", "7-Zip", "25.01", "Igor Pavlov");
        var ambiguousApp = CreateApp("Git_is1", "Git", "2.55.0.3", "Git");
        var unmatchedApp = CreateApp("Firefox", "Mozilla Firefox", "158.0", "Mozilla");

        var inventory = new ApplicationInventoryResult([verifiedApp, ambiguousApp, unmatchedApp], [], ExportTime);
        var catalog = new PackageCatalogCheckResult(
            [
                new("7zip.7zip", "7-Zip", "Igor Pavlov", OfficialSource, verifiedApp.Identity, InstallationScope.Machine,
                    "25.01", "26.05", PackageIdentityStatus.Verified, PackageUpdateStatus.UpdateAvailable,
                    VersionComparisonConfidence.WinGet, PackagePinStatus.NotExposed, "Verified", ExportTime),
                new("Git.Git", "Git", "Git", OfficialSource, ambiguousApp.Identity, InstallationScope.Machine,
                    "2.55.0.3", "2.56.0.4", PackageIdentityStatus.Ambiguous, PackageUpdateStatus.Unavailable,
                    VersionComparisonConfidence.Unknown, PackagePinStatus.NotExposed, "Ambiguous", ExportTime)
            ],
            CatalogAvailability.Available,
            [],
            ExportTime);

        var service = new OfflineInventoryService(new InMemoryOfflineInventoryStore());
        var doc = service.CreateDocument(inventory, catalog, ExportTime);
        var roundTrip = OfflineInventoryService.ValidateAndParse(OfflineInventoryService.Serialize(doc));

        Assert.True(roundTrip.IsSuccess);
        var apps = roundTrip.Document!.Applications;

        var exported7Zip = Assert.Single(apps, a => a.DisplayName == "7-Zip");
        Assert.Equal(PackageIdentityStatus.Verified, exported7Zip.IdentityStatus);
        Assert.Equal("7zip.7zip", exported7Zip.VerifiedPackageId);
        Assert.Equal(OfficialSource, exported7Zip.PackageSource);
        Assert.Equal(PackageUpdateStatus.UpdateAvailable, exported7Zip.UpdateStatus);
        Assert.Equal("26.05", exported7Zip.AvailableVersion);

        var exportedGit = Assert.Single(apps, a => a.DisplayName == "Git");
        Assert.Equal(PackageIdentityStatus.Ambiguous, exportedGit.IdentityStatus);
        Assert.Null(exportedGit.VerifiedPackageId);
        Assert.Null(exportedGit.PackageSource);
        Assert.Equal(PackageUpdateStatus.Unavailable, exportedGit.UpdateStatus);
        Assert.Null(exportedGit.AvailableVersion);

        var exportedFirefox = Assert.Single(apps, a => a.DisplayName == "Mozilla Firefox");
        Assert.Equal(PackageIdentityStatus.NotMatched, exportedFirefox.IdentityStatus);
        Assert.Null(exportedFirefox.VerifiedPackageId);
        Assert.Null(exportedFirefox.PackageSource);
        Assert.Equal(PackageUpdateStatus.Unavailable, exportedFirefox.UpdateStatus);
        Assert.Null(exportedFirefox.AvailableVersion);
    }

    [Fact]
    public async Task ExportWithoutWinGetOrNetwork_SucceedsAndMarksCatalogUnavailable()
    {
        var app = CreateApp("App1", "Offline Tool", "1.2.3", "Vendor");
        var inventory = new ApplicationInventoryResult([app], [], ExportTime);
        var store = new InMemoryOfflineInventoryStore();
        var service = new OfflineInventoryService(store);

        // 1. Null catalog result (WinGet never invoked / not installed)
        var noCatalogResult = await service.ExportAsync(inventory, @"D:\usb\no-winget.json", catalogResult: null, exportedAtUtc: ExportTime);
        Assert.True(noCatalogResult.IsSuccess);
        var exported1 = Assert.Single(noCatalogResult.Document!.Applications);
        Assert.Equal(PackageIdentityStatus.Unavailable, exported1.IdentityStatus);
        Assert.Equal(PackageUpdateStatus.Unavailable, exported1.UpdateStatus);
        Assert.Null(exported1.VerifiedPackageId);
        Assert.Null(exported1.PackageSource);

        // 2. Offline / SourceUnavailable catalog result (no network)
        var offlineCatalog = new PackageCatalogCheckResult([], CatalogAvailability.Offline,
            [new("Offline", "No network")], ExportTime);
        var offlineResult = await service.ExportAsync(inventory, @"D:\usb\offline.json", offlineCatalog, exportedAtUtc: ExportTime);
        Assert.True(offlineResult.IsSuccess);
        var exported2 = Assert.Single(offlineResult.Document!.Applications);
        Assert.Equal(PackageIdentityStatus.Unavailable, exported2.IdentityStatus);
        Assert.Equal(PackageUpdateStatus.Unavailable, exported2.UpdateStatus);
        Assert.Null(exported2.VerifiedPackageId);
    }

    [Fact]
    public void MissingOptionalMetadata_AndUnknownRawVersions_ArePreserved()
    {
        var noMetaApp = new InstalledApplication(
            new("Custom.Source", "id-1"),
            "Minimal App",
            DisplayVersion: null,
            Publisher: null,
            InstallationScope.CurrentUser,
            new InstalledApplicationMetadata(),
            ExportTime);
        var rawVersionApp = CreateApp("RawVer", "Custom Version App", "  v2.0-beta+build.42 (Unknown)  ", "   ");

        var service = new OfflineInventoryService(new InMemoryOfflineInventoryStore());
        var doc = service.CreateDocument(new([rawVersionApp, noMetaApp], [], ExportTime), exportedAtUtc: ExportTime);
        var parsed = OfflineInventoryService.ValidateAndParse(OfflineInventoryService.Serialize(doc));

        Assert.True(parsed.IsSuccess);
        var min = Assert.Single(parsed.Document!.Applications, a => a.DisplayName == "Minimal App");
        Assert.Null(min.DisplayVersion);
        Assert.Null(min.Publisher);
        Assert.Null(min.RegistryView);
        Assert.Null(min.VerifiedPackageId);
        Assert.Null(min.PackageSource);

        var raw = Assert.Single(parsed.Document.Applications, a => a.DisplayName == "Custom Version App");
        Assert.Equal("  v2.0-beta+build.42 (Unknown)  ", raw.DisplayVersion);
        Assert.Null(raw.Publisher);
        Assert.Equal("Registry64", raw.RegistryView);
    }

    [Fact]
    public void UnicodeAndTurkishText_RoundTripsDeterministicallyAcrossCultures()
    {
        var turkishApp = CreateApp(
            "Turkce_Uygulama",
            "Geliştirici Araçları — Çağdaş Şifreleme & İletişim (Özel Sürüm)",
            "sürüm-ğüşıöç-1.0",
            "Türkiye Bilişim A.Ş.");

        var service = new OfflineInventoryService(new InMemoryOfflineInventoryStore());
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var doc = service.CreateDocument(new([turkishApp], [], ExportTime), exportedAtUtc: ExportTime);
            string json = OfflineInventoryService.Serialize(doc);
            Assert.Contains("Geliştirici Araçları", json, StringComparison.Ordinal);
            Assert.Contains("Türkiye Bilişim A.Ş.", json, StringComparison.Ordinal);

            var imported = OfflineInventoryService.ValidateAndParse(json);
            Assert.True(imported.IsSuccess);
            var app = Assert.Single(imported.Document!.Applications);
            Assert.Equal(turkishApp.DisplayName, app.DisplayName);
            Assert.Equal(turkishApp.DisplayVersion, app.DisplayVersion);
            Assert.Equal(turkishApp.Publisher, app.Publisher);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void EmptyApplicationInventory_IsValidOnExportAndImport()
    {
        var service = new OfflineInventoryService(new InMemoryOfflineInventoryStore());
        var doc = service.CreateDocument(new([], [], ExportTime), exportedAtUtc: ExportTime);
        string json = OfflineInventoryService.Serialize(doc);

        var imported = OfflineInventoryService.ValidateAndParse(json);
        Assert.True(imported.IsSuccess);
        Assert.Empty(imported.Document!.Applications);
    }

    [Fact]
    public void Serialization_IsDeterministic_IndependentOfInputOrder()
    {
        var appA = CreateApp("A", "Alpha", "1.0");
        var appB = CreateApp("B", "Beta", "2.0");
        var appC = CreateApp("C", "Charlie", "3.0", scope: InstallationScope.CurrentUser);
        var service = new OfflineInventoryService(new InMemoryOfflineInventoryStore());

        byte[] first = OfflineInventoryService.SerializeToUtf8Bytes(
            service.CreateDocument(new([appC, appA, appB], [], ExportTime), exportedAtUtc: ExportTime));
        byte[] second = OfflineInventoryService.SerializeToUtf8Bytes(
            service.CreateDocument(new([appB, appC, appA], [], ExportTime), exportedAtUtc: ExportTime));

        Assert.Equal(first, second);
    }

    [Fact]
    public void PrivacySanitization_RedactsPersonalProfilePathsInRegistrationIdentity()
    {
        var leakyApp = new InstalledApplication(
            new("Windows.UninstallRegistry", @"HKCU\SOFTWARE\C:\Users\SecretUser\AppData\Local\MyApp [SHARED]"),
            "Leaky Installer App",
            "1.0",
            "Vendor",
            InstallationScope.CurrentUser,
            new InstalledApplicationMetadata
            {
                InstallLocation = @"C:\Users\SecretUser\AppData\Local\MyApp"
            },
            ExportTime);

        var service = new OfflineInventoryService(new InMemoryOfflineInventoryStore());
        var doc = service.CreateDocument(new([leakyApp], [], ExportTime), exportedAtUtc: ExportTime);
        string json = OfflineInventoryService.Serialize(doc);

        Assert.DoesNotContain("SecretUser", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", doc.Applications[0].RegistrationIdentity.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateRegistrationIdentities_AreRejectedOnImport()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "exportedAtUtc": "2026-11-06T12:00:00Z",
          "producer": { "name": "WinForge", "schemaVersion": 1 },
          "target": { "osFamily": "Windows", "osVersion": "10.0.26100.0", "architecture": "x64" },
          "applications": [
            {
              "registrationIdentity": { "source": "Windows.UninstallRegistry", "id": "HKLM\\SOFTWARE\\APP1 [REGISTRY64]" },
              "displayName": "App One",
              "scope": "Machine"
            },
            {
              "registrationIdentity": { "source": "Windows.UninstallRegistry", "id": "HKLM\\SOFTWARE\\APP1 [REGISTRY64]" },
              "displayName": "App One Duplicate",
              "scope": "Machine"
            }
          ]
        }
        """;

        var result = OfflineInventoryService.ValidateAndParse(json);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Document);
        Assert.Equal("DuplicateRegistrationIdentity", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not valid json ")]
    [InlineData("[]")]
    [InlineData("123")]
    [InlineData("null")]
    [InlineData("""{"schemaVersion": 1, }""")]
    public void MalformedJson_IsRejectedSafely(string payload)
    {
        var result = OfflineInventoryService.ValidateAndParse(payload);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Document);
        Assert.Equal("MalformedJson", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(99)]
    public void UnsupportedSchemaVersion_IsRejected(int version)
    {
        string json = $$"""
        {
          "schemaVersion": {{version}},
          "exportedAtUtc": "2026-11-06T12:00:00Z",
          "producer": { "name": "WinForge", "schemaVersion": {{version}} },
          "target": { "osFamily": "Windows", "osVersion": "10.0.26100.0", "architecture": "x64" },
          "applications": []
        }
        """;

        var result = OfflineInventoryService.ValidateAndParse(json);
        Assert.False(result.IsSuccess);
        Assert.Equal("UnsupportedSchemaVersion", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task OversizedInput_IsRejectedBeforeAndDuringParse()
    {
        var limits = new OfflineInventoryValidationLimits { MaxFileSizeBytes = 128 };
        string json = """
        {
          "schemaVersion": 1,
          "exportedAtUtc": "2026-11-06T12:00:00Z",
          "producer": { "name": "WinForge", "schemaVersion": 1 },
          "target": { "osFamily": "Windows", "osVersion": "10.0.26100.0", "architecture": "x64" },
          "applications": []
        }
        """;

        var directResult = OfflineInventoryService.ValidateAndParse(json, limits: limits);
        Assert.False(directResult.IsSuccess);
        Assert.Equal("OversizedInput", Assert.Single(directResult.Diagnostics).Code);

        var store = new InMemoryOfflineInventoryStore();
        await store.WriteExportFileAsync(@"D:\test\large.json", Encoding.UTF8.GetBytes(json), allowOverwrite: true);
        var service = new OfflineInventoryService(store, limits);
        var fileResult = await service.ImportAsync(@"D:\test\large.json");
        Assert.False(fileResult.IsSuccess);
        Assert.Equal("OversizedInput", Assert.Single(fileResult.Diagnostics).Code);
    }

    [Fact]
    public void ExcessiveApplicationCount_IsRejected()
    {
        var limits = new OfflineInventoryValidationLimits { MaxApplicationCount = 2 };
        const string json = """
        {
          "schemaVersion": 1,
          "exportedAtUtc": "2026-11-06T12:00:00Z",
          "producer": { "name": "WinForge", "schemaVersion": 1 },
          "target": { "osFamily": "Windows", "osVersion": "10.0.26100.0", "architecture": "x64" },
          "applications": [
            { "registrationIdentity": { "source": "S", "id": "1" }, "displayName": "A1", "scope": "Machine" },
            { "registrationIdentity": { "source": "S", "id": "2" }, "displayName": "A2", "scope": "Machine" },
            { "registrationIdentity": { "source": "S", "id": "3" }, "displayName": "A3", "scope": "Machine" }
          ]
        }
        """;

        var result = OfflineInventoryService.ValidateAndParse(json, limits: limits);
        Assert.False(result.IsSuccess);
        Assert.Equal("ExcessiveApplicationCount", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("""{"schemaVersion": "1", "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[]}""", "InvalidFieldType")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": 12345, "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[]}""", "InvalidFieldType")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": "WinForge", "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[]}""", "InvalidFieldType")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Linux","osVersion":"6.0","architecture":"x64"}, "applications":[]}""", "UnsupportedOperatingSystem")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"mips"}, "applications":[]}""", "UnsupportedArchitecture")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":"none"}""", "InvalidFieldType")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[123]}""", "MalformedApplicationRecord")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[{"registrationIdentity":{"source":"S","id":"1"},"displayName":42,"scope":"Machine"}]}""", "InvalidFieldType")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[{"registrationIdentity":{"source":"S","id":"1"},"displayName":"App","scope":"Global"}]}""", "InvalidFieldValue")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[{"registrationIdentity":{"source":"S","id":"1"},"displayName":"App","scope":"Machine","identityStatus":"Ambiguous","verifiedPackageId":"7zip.7zip"}]}""", "MalformedApplicationRecord")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[{"registrationIdentity":{"source":"S","id":"1"},"displayName":"App","scope":"Machine","identityStatus":"NotMatched","verifiedPackageId":"7zip.7zip"}]}""", "MalformedApplicationRecord")]
    [InlineData("""{"schemaVersion": 1, "exportedAtUtc": "2026-11-06T12:00:00Z", "producer": {"name":"WinForge","schemaVersion":1}, "target":{"osFamily":"Windows","osVersion":"10.0","architecture":"x64"}, "applications":[{"registrationIdentity":{"source":"S","id":"1"},"displayName":"App","scope":"Machine","identityStatus":"Verified"}]}""", "MalformedApplicationRecord")]
    public void InvalidFieldTypesAndMalformedRecords_AreRejected(string json, string expectedCode)
    {
        var result = OfflineInventoryService.ValidateAndParse(json);
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedCode, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("not-a-date")]
    [InlineData("2026-13-45T00:00:00Z")]
    [InlineData("2026-11-06")]
    [InlineData("2026-11-06T12:00:00")]
    [InlineData("")]
    public void InvalidDateTimeFields_AreRejected(string exportedAt)
    {
        string json = $$"""
        {
          "schemaVersion": 1,
          "exportedAtUtc": "{{exportedAt}}",
          "producer": { "name": "WinForge", "schemaVersion": 1 },
          "target": { "osFamily": "Windows", "osVersion": "10.0.26100.0", "architecture": "x64" },
          "applications": []
        }
        """;

        var result = OfflineInventoryService.ValidateAndParse(json);
        Assert.False(result.IsSuccess);
        Assert.Equal("InvalidDateTime", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void UnknownOptionalFields_AndOmittedOptionalFields_AreHandledSafelyWithoutExecutingCommands()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "exportedAtUtc": "2026-11-06T12:00:00+03:00",
          "futureRootHint": "ignored-safely",
          "producer": {
            "name": "WinForge",
            "schemaVersion": 1,
            "buildChannel": "canary"
          },
          "target": {
            "osFamily": "Windows",
            "osVersion": "10.0.26100.0",
            "architecture": "x64",
            "edition": "Enterprise"
          },
          "applications": [
            {
              "registrationIdentity": {
                "source": "Windows.UninstallRegistry",
                "id": "HKLM\\SOFTWARE\\7-ZIP [REGISTRY64]",
                "extraIdMetadata": "ignored"
              },
              "displayName": "7-Zip",
              "scope": "Machine",
              "uninstallCommand": "cmd.exe /c calc.exe",
              "installLocation": "\\\\10.0.0.1\\share\\payload.exe",
              "scriptHook": "powershell -EncodedCommand ZWNobyBoYWNr"
            }
          ]
        }
        """;

        var result = OfflineInventoryService.ValidateAndParse(json);
        Assert.True(result.IsSuccess);
        var app = Assert.Single(result.Document!.Applications);
        Assert.Equal("7-Zip", app.DisplayName);
        Assert.Null(app.DisplayVersion);
        Assert.Null(app.Publisher);
        Assert.Null(app.RegistryView);
        Assert.Null(app.VerifiedPackageId);
        Assert.Equal(PackageIdentityStatus.Unavailable, app.IdentityStatus);
        Assert.Equal(PackageUpdateStatus.Unavailable, app.UpdateStatus);
    }

    [Fact]
    public async Task Cancellation_IsRespectedDuringExportImportAndQuery()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var store = new InMemoryOfflineInventoryStore();
        var service = new OfflineInventoryService(store);
        var inventory = new ApplicationInventoryResult([CreateApp("A", "App")], [], ExportTime);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ExportAsync(inventory, @"D:\out\inventory.json", cancellationToken: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ImportAsync(@"D:\out\inventory.json", cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(
            () => OfflineInventoryService.ValidateAndParse("{}", cancellationToken: cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(
            () => OfflineInventoryService.Query([], cancellationToken: cts.Token));
    }

    [Fact]
    public async Task FileWriteFailure_ReturnsStructuredDiagnosticWithoutThrowing()
    {
        var store = new InMemoryOfflineInventoryStore
        {
            WriteFailure = new IOException("Disk full on removable drive.")
        };
        var service = new OfflineInventoryService(store);
        var inventory = new ApplicationInventoryResult([CreateApp("A", "App")], [], ExportTime);

        var result = await service.ExportAsync(inventory, @"E:\inventory.json");
        Assert.False(result.IsSuccess);
        Assert.Null(result.Document);
        Assert.Equal("FileWriteFailed", Assert.Single(result.Diagnostics).Code);
    }

    private sealed class InMemoryOfflineInventoryStore : IOfflineInventoryStore
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

        public Exception? WriteFailure { get; init; }

        public OfflineInventoryTarget GetLocalTarget() => DefaultTarget;

        public Task<string> WriteExportFileAsync(
            string destinationPath,
            ReadOnlyMemory<byte> utf8Json,
            bool allowOverwrite = false,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WriteFailure is not null)
                throw WriteFailure;

            if (!allowOverwrite && _files.ContainsKey(destinationPath))
                throw new IOException("Already exists.", unchecked((int)0x80070050));

            _files[destinationPath] = utf8Json.ToArray();
            return Task.FromResult(destinationPath);
        }

        public Task<byte[]> ReadImportFileAsync(
            string sourcePath,
            long maxBytes,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_files.TryGetValue(sourcePath, out byte[]? data))
                throw new FileNotFoundException("Not found.", sourcePath);

            if (data.Length > maxBytes)
                throw new InvalidDataException("Too large.");

            return Task.FromResult(data.ToArray());
        }

        public string GetWrittenText(string path) => Encoding.UTF8.GetString(_files[path]);
    }
}
