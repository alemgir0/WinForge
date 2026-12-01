using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WinForge.Platform.Windows.Apps;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsOfflineInventoryStoreTests : IDisposable
{
    private readonly string _tempDir;

    public WindowsOfflineInventoryStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinForge_M037_Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure in temp directory.
        }
    }

    [Theory]
    [InlineData(Architecture.X64, "10.0.26100.0", "x64")]
    [InlineData(Architecture.X86, "10.0.19045.0", "x86")]
    [InlineData(Architecture.Arm64, "10.0.22631.0", "arm64")]
    public void GetLocalTarget_ReturnsExpectedOsMetadata(Architecture arch, string version, string expectedArch)
    {
        var store = new WindowsOfflineInventoryStore(arch, Version.Parse(version));
        var target = store.GetLocalTarget();
        Assert.Equal("Windows", target.OsFamily);
        Assert.Equal(version, target.OsVersion);
        Assert.Equal(expectedArch, target.Architecture);
    }

    [Fact]
    public async Task WriteExportFile_SupportsFileAndDirectoryPaths_AndCleansUpTempFiles()
    {
        var store = new WindowsOfflineInventoryStore();
        byte[] payload = Encoding.UTF8.GetBytes("""{"schemaVersion":1}""");

        // 1. Export to directory path resolves to inventory.json
        string resolvedFromDir = await store.WriteExportFileAsync(_tempDir, payload);
        Assert.Equal(Path.Combine(_tempDir, "inventory.json"), resolvedFromDir);
        Assert.True(File.Exists(resolvedFromDir));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        // 2. Export to explicit file path
        string explicitFile = Path.Combine(_tempDir, "custom-inventory.json");
        string resolvedExplicit = await store.WriteExportFileAsync(explicitFile, payload);
        Assert.Equal(explicitFile, resolvedExplicit);
        byte[] readBack = await store.ReadImportFileAsync(explicitFile, 1024);
        Assert.Equal(payload, readBack);
    }

    [Fact]
    public async Task WriteExportFile_DoesNotSilentlyOverwriteExistingFile_UnlessExplicitlyAllowed()
    {
        var store = new WindowsOfflineInventoryStore();
        string filePath = Path.Combine(_tempDir, "inventory.json");
        byte[] original = Encoding.UTF8.GetBytes("original-content");
        byte[] replacement = Encoding.UTF8.GetBytes("replacement-content");

        await store.WriteExportFileAsync(filePath, original, allowOverwrite: false);

        var ex = await Assert.ThrowsAsync<IOException>(
            () => store.WriteExportFileAsync(filePath, replacement, allowOverwrite: false));
        Assert.Equal(unchecked((int)0x80070050), ex.HResult);
        Assert.Equal(original, await File.ReadAllBytesAsync(filePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        await store.WriteExportFileAsync(filePath, replacement, allowOverwrite: true);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(filePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task WriteExportFile_MissingDirectory_FailsWithoutCreatingFiles()
    {
        var store = new WindowsOfflineInventoryStore();
        string nonExistent = Path.Combine(_tempDir, "missing-subdir", "inventory.json");

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => store.WriteExportFileAsync(nonExistent, Encoding.UTF8.GetBytes("{}")));
    }

    [Fact]
    public async Task ReadImportFile_RejectsOversizedFiles()
    {
        var store = new WindowsOfflineInventoryStore();
        string filePath = Path.Combine(_tempDir, "oversized.json");
        await File.WriteAllBytesAsync(filePath, new byte[256]);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => store.ReadImportFileAsync(filePath, maxBytes: 128));
    }

    [Fact]
    public async Task Cancellation_LeavesNoOrphanedTempFiles()
    {
        var store = new WindowsOfflineInventoryStore();
        string filePath = Path.Combine(_tempDir, "canceled.json");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.WriteExportFileAsync(filePath, Encoding.UTF8.GetBytes("{}"), cancellationToken: cts.Token));

        Assert.False(File.Exists(filePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }
}
