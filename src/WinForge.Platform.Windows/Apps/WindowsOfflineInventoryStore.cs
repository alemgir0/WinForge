using System.IO;
using System.Runtime.InteropServices;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Provides local Windows target metadata and safe, atomic temporary-file export and bounded import file reads.
/// Never formats or erases storage media, never elevates, and never executes file contents.
/// </summary>
public sealed class WindowsOfflineInventoryStore : IOfflineInventoryStore
{
    private const int ErrorFileExistsHResult = unchecked((int)0x80070050);
    private readonly Architecture _architecture;
    private readonly Version _osVersion;

    public WindowsOfflineInventoryStore()
        : this(RuntimeInformation.OSArchitecture, Environment.OSVersion.Version)
    {
    }

    internal WindowsOfflineInventoryStore(Architecture architecture, Version osVersion)
    {
        _architecture = architecture;
        _osVersion = osVersion ?? throw new ArgumentNullException(nameof(osVersion));
    }

    public OfflineInventoryTarget GetLocalTarget() =>
        new(
            OfflineInventorySchema.WindowsOsFamily,
            _osVersion.ToString(),
            MapArchitecture(_architecture));

    public async Task<string> WriteExportFileAsync(
        string destinationPath,
        ReadOnlyMemory<byte> utf8Json,
        bool allowOverwrite = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("Destination path is required.", nameof(destinationPath));

        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = ResolveDestinationFilePath(destinationPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Destination directory does not exist: '{directory}'.");

        if (!allowOverwrite && File.Exists(fullPath))
            throw new IOException($"Destination file already exists: '{fullPath}'.", ErrorFileExistsHResult);

        string tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(utf8Json, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, fullPath, overwrite: allowOverwrite);
            return fullPath;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup of incomplete temporary export file.
            }
        }
    }

    public async Task<byte[]> ReadImportFileAsync(
        string sourcePath,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("Source file path is required.", nameof(sourcePath));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(sourcePath);
        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (stream.Length > maxBytes)
            throw new InvalidDataException($"File size ({stream.Length} bytes) exceeds maximum limit ({maxBytes} bytes).");

        using var memory = new MemoryStream(stream.Length > 0 && stream.Length <= int.MaxValue ? (int)stream.Length : 4096);
        byte[] buffer = new byte[4096];
        long totalRead = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            totalRead += read;
            if (totalRead > maxBytes)
                throw new InvalidDataException($"File size exceeds maximum limit ({maxBytes} bytes).");

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    internal static string ResolveDestinationFilePath(string destinationPath)
    {
        string trimmed = destinationPath.Trim();
        string fullPath = Path.GetFullPath(trimmed);
        if (Directory.Exists(fullPath) ||
            trimmed.EndsWith(Path.DirectorySeparatorChar) ||
            trimmed.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(fullPath, OfflineInventorySchema.DefaultFileName);
        }

        return fullPath;
    }

    internal static string MapArchitecture(Architecture architecture) =>
        architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            _ => architecture.ToString().ToLowerInvariant()
        };
}
