using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Provides safe staging, symlink/reparse-point and path-traversal guards, SHA-256 hashing,
/// filesystem/FAT32/free-space checks, and atomic directory/ZIP package finalization.
/// Never formats drives, never deletes unrelated files, and never executes package contents.
/// </summary>
public sealed class WindowsOfflinePackageFileSystem : IOfflinePackageFileSystem
{
    internal const int ErrorFileExistsHResult = unchecked((int)0x80070050);
    internal const int ErrorDiskFullHResult = unchecked((int)0x80070070);
    internal const int ErrorFileTooLargeHResult = unchecked((int)0x800700DF);
    internal const int ErrorReparsePointHResult = unchecked((int)0x80071126);
    internal const int ErrorPathTraversalHResult = unchecked((int)0x800700A1);

    private readonly string _stagingBaseDirectory;
    private readonly Func<string, TargetVolumeInfo> _volumeInspector;
    private readonly OfflinePackageBuildLimits _limits;

    public WindowsOfflinePackageFileSystem()
        : this(
            Path.Combine(Path.GetTempPath(), "WinForge_PackageStaging"),
            InspectLocalVolume,
            OfflinePackageBuildLimits.Default)
    {
    }

    internal WindowsOfflinePackageFileSystem(
        string stagingBaseDirectory,
        Func<string, TargetVolumeInfo>? volumeInspector = null,
        OfflinePackageBuildLimits? limits = null)
    {
        if (string.IsNullOrWhiteSpace(stagingBaseDirectory))
            throw new ArgumentException("Staging base directory is required.", nameof(stagingBaseDirectory));

        _stagingBaseDirectory = Path.GetFullPath(stagingBaseDirectory);
        _volumeInspector = volumeInspector ?? InspectLocalVolume;
        _limits = limits ?? OfflinePackageBuildLimits.Default;
    }

    public TargetVolumeInfo InspectDestinationVolume(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("Destination path is required.", nameof(destinationPath));

        return _volumeInspector(destinationPath);
    }

    public string CreateStagingDirectory(string prefix)
    {
        string safePrefix = SanitizePathSegment(string.IsNullOrWhiteSpace(prefix) ? "pkg" : prefix);
        Directory.CreateDirectory(_stagingBaseDirectory);
        string path = Path.Combine(_stagingBaseDirectory, $"{safePrefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    public void DeleteDirectoryIfExists(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return;

        try
        {
            if (Directory.Exists(directoryPath))
                Directory.Delete(directoryPath, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temporary staging directory.
        }
    }

    public async Task<StagedFileInspection> InspectAndHashStagedFileAsync(
        string stagingRootDirectory,
        string relativeFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stagingRootDirectory))
            throw new ArgumentException("Staging root directory is required.", nameof(stagingRootDirectory));

        cancellationToken.ThrowIfCancellationRequested();

        if (!IsSafeRelativePath(relativeFilePath, _limits.MaxRelativePathLength))
        {
            throw new IOException(
                $"Unsafe or invalid relative path '{relativeFilePath}' rejected.",
                ErrorPathTraversalHResult);
        }

        string rootFull = EnsureTrailingSeparator(Path.GetFullPath(stagingRootDirectory));
        string candidateFull = Path.GetFullPath(Path.Combine(rootFull, relativeFilePath.Replace('/', Path.DirectorySeparatorChar)));

        if (!candidateFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                $"Path traversal outside staging root rejected for '{relativeFilePath}'.",
                ErrorPathTraversalHResult);
        }

        if (!File.Exists(candidateFull))
        {
            throw new FileNotFoundException($"Staged file was not found: '{relativeFilePath}'.", candidateFull);
        }

        EnsureNoReparsePointsInHierarchy(rootFull, candidateFull);

        var fileInfo = new FileInfo(candidateFull);
        if (fileInfo.Length <= 0)
        {
            throw new InvalidDataException($"Staged file '{fileInfo.Name}' is empty.");
        }

        if (fileInfo.Length > _limits.MaxSingleInstallerSizeBytes)
        {
            throw new IOException(
                $"Staged file '{fileInfo.Name}' ({fileInfo.Length} bytes) exceeds maximum allowed installer size ({_limits.MaxSingleInstallerSizeBytes} bytes).",
                ErrorFileTooLargeHResult);
        }

        string sha256 = await ComputeSha256Async(candidateFull, cancellationToken).ConfigureAwait(false);
        string normalizedRelative = Path.GetRelativePath(rootFull, candidateFull).Replace('\\', '/');

        return new StagedFileInspection(
            candidateFull,
            normalizedRelative,
            fileInfo.Name,
            fileInfo.Length,
            sha256);
    }

    public async Task<StagedFileInspection> InspectExternalFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path is required.", nameof(filePath));

        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Selected file does not exist.", fullPath);

        var attributes = File.GetAttributes(fullPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Selected file is a symbolic link or reparse point and was rejected.", ErrorReparsePointHResult);
        }

        var info = new FileInfo(fullPath);
        if (info.Length <= 0)
            throw new InvalidDataException("Selected file is empty.");

        if (info.Length > _limits.MaxSingleInstallerSizeBytes)
            throw new IOException("Selected file exceeds maximum size limit.", ErrorFileTooLargeHResult);

        string sha256 = await ComputeSha256Async(fullPath, cancellationToken).ConfigureAwait(false);
        return new StagedFileInspection(fullPath, info.Name, info.Name, info.Length, sha256);
    }

    public async Task<string> FinalizePackageOutputAsync(
        string stagingPackageRootDirectory,
        string destinationPath,
        string packageFolderName,
        OfflinePackageOutputFormat outputFormat,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stagingPackageRootDirectory))
            throw new ArgumentException("Staging package root directory is required.", nameof(stagingPackageRootDirectory));
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("Destination path is required.", nameof(destinationPath));

        cancellationToken.ThrowIfCancellationRequested();

        string safeFolderName = ValidatePackageFolderName(
            string.IsNullOrWhiteSpace(packageFolderName)
                ? OfflineDeploymentPackageSchema.DefaultPackageFolderName
                : packageFolderName);

        string stagingRootFull = EnsureTrailingSeparator(Path.GetFullPath(stagingPackageRootDirectory));
        if (!Directory.Exists(stagingRootFull))
            throw new DirectoryNotFoundException("Staging package directory does not exist.");

        var volume = InspectDestinationVolume(destinationPath);
        if (!volume.IsReady)
        {
            throw new DriveNotFoundException("Destination drive or USB storage is disconnected or not ready.");
        }

        var sourceFiles = Directory.GetFiles(stagingPackageRootDirectory, "*", SearchOption.AllDirectories);
        long totalBytes = 0;
        bool isFat32 = string.Equals(volume.FileSystemFormat, "FAT32", StringComparison.OrdinalIgnoreCase);

        foreach (string file in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNoReparsePointsInHierarchy(stagingRootFull, file);
            var info = new FileInfo(file);
            if (isFat32 && info.Length > _limits.Fat32MaxFileSizeBytes)
            {
                throw new IOException(
                    $"File '{info.Name}' ({info.Length} bytes) exceeds the FAT32 maximum single-file limit ({_limits.Fat32MaxFileSizeBytes} bytes).",
                    ErrorFileTooLargeHResult);
            }

            totalBytes += info.Length;
            if (totalBytes > _limits.MaxTotalPackageSizeBytes)
            {
                throw new IOException(
                    $"Total package size ({totalBytes} bytes) exceeds maximum limit ({_limits.MaxTotalPackageSizeBytes} bytes).",
                    ErrorFileTooLargeHResult);
            }
        }

        long requiredFreeSpace = totalBytes + _limits.MinimumFreeSpaceReserveBytes;
        if (volume.AvailableFreeSpaceBytes < requiredFreeSpace)
        {
            throw new IOException(
                $"Insufficient free space on target volume '{volume.RootPath}'. Required: {requiredFreeSpace} bytes; available: {volume.AvailableFreeSpaceBytes} bytes.",
                ErrorDiskFullHResult);
        }

        if (outputFormat == OfflinePackageOutputFormat.ZipArchive)
        {
            return await FinalizeZipOutputAsync(
                stagingPackageRootDirectory,
                destinationPath,
                safeFolderName,
                isFat32,
                cancellationToken).ConfigureAwait(false);
        }

        return await FinalizeDirectoryOutputAsync(
            stagingPackageRootDirectory,
            destinationPath,
            safeFolderName,
            cancellationToken).ConfigureAwait(false);
    }

    internal static bool IsSafeRelativePath(string? relativePath, int maxLength = 180)
    {
        if (string.IsNullOrWhiteSpace(relativePath) ||
            relativePath.Length > maxLength ||
            relativePath.Contains('\0') ||
            relativePath.Contains(':'))
        {
            return false;
        }

        if (relativePath.StartsWith('/') || relativePath.StartsWith('\\') || Path.IsPathRooted(relativePath))
            return false;

        string normalized = relativePath.Replace('\\', '/');
        string[] segments = normalized.Split('/');
        if (segments.Length == 0)
            return false;

        char[] invalidChars = Path.GetInvalidFileNameChars();
        foreach (string segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment) ||
                segment == "." ||
                segment == ".." ||
                segment.EndsWith('.') ||
                segment.EndsWith(' ') ||
                segment.IndexOfAny(invalidChars) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    internal static string SanitizePathSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";

        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim()
            .Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch)
            .ToArray();
        string cleaned = new string(chars).Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return "unknown";

        return cleaned;
    }

    private async Task<string> FinalizeDirectoryOutputAsync(
        string stagingPackageRootDirectory,
        string destinationPath,
        string safeFolderName,
        CancellationToken cancellationToken)
    {
        string destFull = Path.GetFullPath(destinationPath.Trim());
        string finalDir = ResolveTargetDirectoryPath(destFull, safeFolderName);

        if (finalDir.Length > _limits.MaxFullTargetPathLength)
        {
            throw new PathTooLongException($"Target package path '{finalDir}' exceeds safe length limit ({_limits.MaxFullTargetPathLength} chars).");
        }

        string? parentDir = Path.GetDirectoryName(finalDir);
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
        {
            throw new DirectoryNotFoundException($"Destination parent directory does not exist: '{parentDir}'.");
        }

        if (Directory.Exists(finalDir) || File.Exists(finalDir))
        {
            throw new IOException($"Output package path '{finalDir}' already exists. Existing packages are never overwritten silently.", ErrorFileExistsHResult);
        }

        string tempDir = Path.Combine(parentDir, $".{safeFolderName}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(tempDir);
            string stagingRootFull = EnsureTrailingSeparator(Path.GetFullPath(stagingPackageRootDirectory));

            foreach (string sourceFile in Directory.GetFiles(stagingPackageRootDirectory, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string rel = Path.GetRelativePath(stagingRootFull, sourceFile);
                string targetFile = Path.Combine(tempDir, rel);
                string finalTargetFile = Path.Combine(finalDir, rel);

                if (finalTargetFile.Length > _limits.MaxFullTargetPathLength)
                {
                    throw new PathTooLongException($"Target file path '{finalTargetFile}' exceeds safe length limit ({_limits.MaxFullTargetPathLength} chars).");
                }

                string? targetSubDir = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrWhiteSpace(targetSubDir))
                    Directory.CreateDirectory(targetSubDir);

                await CopyAndFlushFileAsync(sourceFile, targetFile, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(finalDir) || File.Exists(finalDir))
            {
                throw new IOException($"Output package path '{finalDir}' already exists.", ErrorFileExistsHResult);
            }

            Directory.Move(tempDir, finalDir);
            return finalDir;
        }
        finally
        {
            DeleteDirectoryIfExists(tempDir);
        }
    }

    private async Task<string> FinalizeZipOutputAsync(
        string stagingPackageRootDirectory,
        string destinationPath,
        string safeFolderName,
        bool isFat32,
        CancellationToken cancellationToken)
    {
        string destFull = Path.GetFullPath(destinationPath.Trim());
        string finalZipPath = destFull.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(destFull)
            ? destFull
            : Path.Combine(destFull, $"{safeFolderName}.zip");

        if (finalZipPath.Length > _limits.MaxFullTargetPathLength)
        {
            throw new PathTooLongException($"Target ZIP path '{finalZipPath}' exceeds safe length limit ({_limits.MaxFullTargetPathLength} chars).");
        }

        string? parentDir = Path.GetDirectoryName(finalZipPath);
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
        {
            throw new DirectoryNotFoundException($"Destination directory does not exist: '{parentDir}'.");
        }

        if (File.Exists(finalZipPath) || Directory.Exists(finalZipPath))
        {
            throw new IOException($"Output ZIP archive '{finalZipPath}' already exists. Existing packages are never overwritten silently.", ErrorFileExistsHResult);
        }

        string tempZipPath = Path.Combine(parentDir, $".{Path.GetFileName(finalZipPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var archiveStream = new FileStream(
                    tempZipPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    FileOptions.SequentialScan);
                using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    string rootFull = EnsureTrailingSeparator(Path.GetFullPath(stagingPackageRootDirectory));
                    foreach (string file in Directory.GetFiles(stagingPackageRootDirectory, "*", SearchOption.AllDirectories)
                                 .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
                        string entryName = $"{safeFolderName}/{rel}";
                        archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                    }
                }

                archiveStream.Flush(flushToDisk: true);
            }, cancellationToken).ConfigureAwait(false);

            var zipInfo = new FileInfo(tempZipPath);
            if (isFat32 && zipInfo.Length > _limits.Fat32MaxFileSizeBytes)
            {
                throw new IOException(
                    $"Generated ZIP archive ({zipInfo.Length} bytes) exceeds the FAT32 maximum single-file limit ({_limits.Fat32MaxFileSizeBytes} bytes).",
                    ErrorFileTooLargeHResult);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempZipPath, finalZipPath, overwrite: false);
            return finalZipPath;
        }
        finally
        {
            try
            {
                if (File.Exists(tempZipPath))
                    File.Delete(tempZipPath);
            }
            catch
            {
                // Best-effort cleanup of incomplete ZIP file.
            }
        }
    }

    private static async Task CopyAndFlushFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.WriteThrough);

        await source.CopyToAsync(destination, 81920, cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        destination.Flush(flushToDisk: true);
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static void EnsureNoReparsePointsInHierarchy(string rootFullWithSeparator, string targetFullPath)
    {
        var rootAttr = File.GetAttributes(rootFullWithSeparator.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if ((rootAttr & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Staging root directory is a reparse point or symbolic link.", ErrorReparsePointHResult);
        }

        string? current = targetFullPath;
        while (!string.IsNullOrWhiteSpace(current))
        {
            var attr = File.GetAttributes(current);
            if ((attr & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Reparse point or symbolic link rejected: '{current}'.", ErrorReparsePointHResult);
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) ||
                !EnsureTrailingSeparator(parent).StartsWith(rootFullWithSeparator, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(EnsureTrailingSeparator(parent), rootFullWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }
    }

    private static string ResolveTargetDirectoryPath(string destFull, string safeFolderName)
    {
        string trimmed = destFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Directory.Exists(trimmed))
        {
            return Path.Combine(trimmed, safeFolderName);
        }

        string leaf = Path.GetFileName(trimmed);
        if (string.Equals(leaf, safeFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return Path.Combine(trimmed, safeFolderName);
    }

    private static string ValidatePackageFolderName(string folderName)
    {
        string trimmed = folderName.Trim();
        if (!IsSafeRelativePath(trimmed, 80) || trimmed.Contains('/') || trimmed.Contains('\\'))
        {
            throw new IOException($"Invalid package folder name '{folderName}'.", ErrorPathTraversalHResult);
        }

        return trimmed;
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static TargetVolumeInfo InspectLocalVolume(string destinationPath)
    {
        string fullPath = Path.GetFullPath(destinationPath.Trim());
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return new TargetVolumeInfo("", IsReady: false, IsRemovable: false, FileSystemFormat: null, AvailableFreeSpaceBytes: 0);
        }

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return new TargetVolumeInfo(root, IsReady: false, IsRemovable: drive.DriveType == DriveType.Removable, FileSystemFormat: null, AvailableFreeSpaceBytes: 0);
            }

            return new TargetVolumeInfo(
                root,
                IsReady: true,
                IsRemovable: drive.DriveType == DriveType.Removable,
                FileSystemFormat: drive.DriveFormat,
                AvailableFreeSpaceBytes: drive.AvailableFreeSpace);
        }
        catch
        {
            return new TargetVolumeInfo(root, IsReady: false, IsRemovable: false, FileSystemFormat: null, AvailableFreeSpaceBytes: 0);
        }
    }
}
