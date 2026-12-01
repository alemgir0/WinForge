using System.IO;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsOfflineInventoryIntegrationTests(ITestOutputHelper output)
{
    [WindowsIntegrationFact]
    [Trait("Category", "ReadOnlyOfflineInventory")]
    public async Task LiveRegistryInventory_ExportsAndImportsRoundTrip_InIsolatedTempDirectory()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"WinForge_M037_Live_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var inventoryService = new InstalledApplicationInventoryService(new WindowsInstalledApplicationInventoryProvider());
            var inventory = await inventoryService.CollectAsync(cancellation.Token);
            Assert.NotEmpty(inventory.Applications);
            Assert.False(inventory.IsPartial);

            var offlineService = new OfflineInventoryService(new WindowsOfflineInventoryStore());
            var exportResult = await offlineService.ExportAsync(inventory, tempDir, cancellationToken: cancellation.Token);

            Assert.True(exportResult.IsSuccess);
            Assert.NotNull(exportResult.DestinationPath);
            Assert.True(File.Exists(exportResult.DestinationPath));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            var importResult = await offlineService.ImportAsync(exportResult.DestinationPath, cancellation.Token);
            Assert.True(importResult.IsSuccess);
            Assert.NotNull(importResult.Document);
            Assert.Equal(OfflineInventorySchema.CurrentVersion, importResult.Document.SchemaVersion);
            Assert.Equal("Windows", importResult.Document.Target.OsFamily);
            Assert.Equal(inventory.Applications.Count, importResult.Document.Applications.Count);
            Assert.Equal(exportResult.Document!.Applications, importResult.Document.Applications);

            output.WriteLine($"Exported & re-imported {importResult.Document.Applications.Count} applications at {exportResult.DestinationPath} ({new FileInfo(exportResult.DestinationPath).Length} bytes).");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup errors.
            }
        }
    }
}
