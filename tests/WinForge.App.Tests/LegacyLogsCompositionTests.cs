using System.IO;
using WinForge.Core.Logs;
using WinForge.Modules.Logs;

namespace WinForge.App.Tests;

public sealed class LegacyLogsCompositionTests
{
    [Theory]
    [InlineData("checkout", "checkout session")]
    [InlineData("portable", "app-local session")]
    [InlineData("publish", "app-local session")]
    public async Task CreateLogsQueryService_UsesLegacyLogsForCheckoutOrPortableAppBase(string layout, string expectedMessage)
    {
        string fixtureRoot = Path.Combine(Path.GetTempPath(), $"WinForge-legacy-composition-{Guid.NewGuid():N}");
        string checkout = Path.Combine(fixtureRoot, "checkout");
        string bin = Path.Combine(checkout, "src", "WinForge.App", "bin");
        string appBase = layout switch
        {
            "checkout" => Path.Combine(bin, "Debug", "net10.0-windows", "win-x64"),
            "publish" => Path.Combine(bin, "Release", "net10.0-windows", "win-x64", "publish"),
            _ => Path.Combine(checkout, "portable")
        };
        try
        {
            Directory.CreateDirectory(appBase);
            await File.WriteAllTextAsync(Path.Combine(checkout, "WinForge.ps1"), "# Fixture");
            await File.WriteAllTextAsync(Path.Combine(checkout, "WinForge.slnx"), "<Solution />");
            await WriteLegacyLogAsync(checkout, "checkout session");
            await WriteLegacyLogAsync(appBase, "app-local session");

            LogsQueryService service = App.CreateLogsQueryService(new InMemoryOperationAuditLog(), appBase);
            LogQueryResult result = await service.QueryAsync(new LogQueryRequest([LogSourceKind.LegacyV1SessionLogs]));

            Assert.Equal(LogSourceAccessStatus.Available, Assert.Single(result.SourceStatuses).AccessStatus);
            Assert.Equal(expectedMessage, Assert.Single(result.Entries).Message);
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
                Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private static Task WriteLegacyLogAsync(string root, string message)
    {
        string logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
        return File.WriteAllTextAsync(
            Path.Combine(logs, "WinForge_20261204_160000.log"),
            $"[2026-12-04 16:00:00] [INFO ] [Main] {message}");
    }
}
