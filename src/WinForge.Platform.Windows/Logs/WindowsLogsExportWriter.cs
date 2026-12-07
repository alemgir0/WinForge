using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Logs;
using WinForge.Core.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Logs;

public sealed class WindowsLogsExportWriter : ILogsExportWriter
{
    public const long MaxExportBytes = 10 * 1024 * 1024;
    public const int HardMaxExportEntries = 2000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Action? _onBeforeWriteChunk;

    private readonly OpenExportDirectory _openDirectory;

    internal delegate bool OpenExportDirectory(
        string path, out SafeFileHandle? handle, out string canonicalPath, out bool isUnsafe, out int win32Error);

    public WindowsLogsExportWriter()
        : this(() => DateTimeOffset.UtcNow, null)
    {
    }

    internal WindowsLogsExportWriter(
        Func<DateTimeOffset> utcNowProvider,
        Action? onBeforeWriteChunk = null,
        OpenExportDirectory? openDirectory = null)
    {
        _utcNowProvider = utcNowProvider ?? throw new ArgumentNullException(nameof(utcNowProvider));
        _onBeforeWriteChunk = onBeforeWriteChunk;
        _openDirectory = openDirectory ?? OpenDirectoryForExport;
    }

    public Task<LogExportResult> ExportAsync(
        LogExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() => ExportCore(request, cancellationToken), cancellationToken);
    }

    private LogExportResult ExportCore(
        LogExportRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Enum.IsDefined(request.Format))
        {
            return Failure(request, fullPath: null, "Unsupported log export format.");
        }

        if (!LocalPathSecurityGuard.TryValidateLocalPath(request.DestinationPath, "Export path", out string fullPath, out string? pathError))
        {
            return Failure(request, fullPath: null, pathError!);
        }

        string expectedExtension = request.Format == LogExportFormat.Json ? ".json" : ".csv";
        string actualExtension = Path.GetExtension(fullPath);
        if (!string.Equals(actualExtension, expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            return Failure(request, fullPath, $"Export file extension '{actualExtension}' must be '{expectedExtension}' for {request.Format} exports.");
        }

        // Expand 8.3 short aliases on existing path prefixes before evaluating protected directories.
        string resolvedTargetPath = ResolveCanonicalPrefixPath(fullPath);
        string? parentDir = Path.GetDirectoryName(resolvedTargetPath);
        string leafName = Path.GetFileName(resolvedTargetPath);
        if (string.IsNullOrWhiteSpace(parentDir) || string.IsNullOrWhiteSpace(leafName))
        {
            return Failure(request, resolvedTargetPath, "Export destination must include a valid parent directory and filename.");
        }

        if (LocalPathSecurityGuard.IsProtectedSystemDirectory(fullPath) ||
            LocalPathSecurityGuard.IsProtectedSystemDirectory(resolvedTargetPath) ||
            LocalPathSecurityGuard.IsProtectedSystemDirectory(parentDir))
        {
            return Failure(request, resolvedTargetPath, "Exporting logs into protected Windows system or root directories is prohibited.");
        }

        if (LocalPathSecurityGuard.HasReparsePointAncestor(resolvedTargetPath, includeSelf: true, requireExistingAncestors: false))
        {
            return Failure(request, resolvedTargetPath, "Export path or one of its existing parent directories is a symlink or reparse point.");
        }

        int boundedLimit = request.MaxExportEntries <= 0
            ? HardMaxExportEntries
            : Math.Clamp(request.MaxExportEntries, 1, HardMaxExportEntries);

        // Enforce secret & user-ID redaction at the writer boundary even when called directly.
        IReadOnlyList<LogEntry> rawEntries = request.Entries ?? [];
        IReadOnlyList<LogEntry> sanitizedEntries = rawEntries
            .Take(boundedLimit)
            .Select(e => LogSensitiveDataRedactor.RedactEntry(
                e,
                redactSensitiveFields: true,
                redactUserIdentifiers: request.RedactUserIdentifiers))
            .ToArray();

        bool effectiveTruncated = request.IsTruncated || rawEntries.Count > boundedLimit;
        var sanitizedRequest = request with
        {
            DestinationPath = resolvedTargetPath,
            Entries = sanitizedEntries,
            IsTruncated = effectiveTruncated,
            MaxExportEntries = boundedLimit
        };

        string payload = sanitizedRequest.Format switch
        {
            LogExportFormat.Json => SerializeJson(sanitizedRequest),
            LogExportFormat.Csv => SerializeCsv(sanitizedRequest.Entries),
            _ => throw new ArgumentOutOfRangeException(nameof(request.Format))
        };

        byte[] bytes = Utf8NoBom.GetBytes(payload);
        if (bytes.LongLength > MaxExportBytes)
        {
            return Failure(sanitizedRequest, resolvedTargetPath, $"Serialized export payload ({bytes.LongLength} bytes) exceeds maximum limit of {MaxExportBytes} bytes.");
        }

        try
        {
            if (!TryFindNearestExistingAncestor(parentDir, out string? existingAncestor, out string relativeRemainder))
                return Failure(sanitizedRequest, resolvedTargetPath, "No valid existing local ancestor directory was found.");

            string[] childDirectories = relativeRemainder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string tempName = $"{leafName}.{Guid.NewGuid():N}.tmp";
            if (!WindowsSystemHealthNative.IsValidSinglePathSegment(leafName) ||
                !WindowsSystemHealthNative.IsValidSinglePathSegment(tempName) ||
                !childDirectories.All(WindowsSystemHealthNative.IsValidSinglePathSegment))
            {
                return Failure(sanitizedRequest, resolvedTargetPath, "Export path contains an invalid file or directory name.");
            }

            if (!_openDirectory(existingAncestor!, out SafeFileHandle? anchor, out _, out bool anchorUnsafe, out int anchorError))
            {
                string reason = anchorUnsafe
                    ? "Export directory or an ancestor is a symlink or reparse point."
                    : $"Failed to pin export directory (Win32 {anchorError}).";
                return Failure(sanitizedRequest, resolvedTargetPath, reason);
            }

            using (anchor)
            {
                if (anchor is null || !WindowsSystemHealthNative.TryVerifyDirectoryHandle(anchor, existingAncestor!, out _, out _))
                    return Failure(sanitizedRequest, resolvedTargetPath, "The verified directory does not match the selected export path.");

                var openedChildren = new List<SafeFileHandle>(childDirectories.Length);
                try
                {
                    SafeFileHandle parent = anchor;
                    string canonicalParent = existingAncestor!;
                    foreach (string segment in childDirectories)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string nextPath = Path.Combine(canonicalParent, segment);
                        if (LocalPathSecurityGuard.IsProtectedSystemDirectory(nextPath))
                            return Failure(sanitizedRequest, resolvedTargetPath, "Exporting logs into protected Windows system or root directories is prohibited.");

                        if (!WindowsSystemHealthNative.TryOpenOrCreateRelativeDirectory(
                                parent, segment, nextPath, out SafeFileHandle? child, out bool childUnsafe, out int childError))
                        {
                            string reason = childUnsafe
                                ? "An export subdirectory is unsafe or does not match the selected path."
                                : $"Failed to open or create export subdirectory (Win32 {childError}).";
                            return Failure(sanitizedRequest, resolvedTargetPath, reason);
                        }

                        parent = child!;
                        openedChildren.Add(parent);
                        canonicalParent = nextPath;
                    }

                    return WriteToDirectory(sanitizedRequest, bytes, parent, leafName, tempName, cancellationToken);
                }
                finally
                {
                    for (int i = openedChildren.Count - 1; i >= 0; i--)
                        openedChildren[i].Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return Failure(sanitizedRequest, resolvedTargetPath, ex.Message);
        }
    }

    private LogExportResult WriteToDirectory(
        LogExportRequest request,
        byte[] bytes,
        SafeFileHandle directory,
        string leafName,
        string tempName,
        CancellationToken cancellationToken)
    {
        string destinationPath = request.DestinationPath;
        cancellationToken.ThrowIfCancellationRequested();

        string? targetError = CheckTarget();
        if (targetError is not null)
            return Failure(request, destinationPath, targetError);

        if (!WindowsSystemHealthNative.TryCreateUniqueFileHandle(
                directory, tempName, out SafeFileHandle? tempHandle, out bool tempUnsafe, out int tempError, out int cleanupError))
        {
            string reason = tempUnsafe
                ? "Temporary export file resolved to an unsafe or reparse target and was refused."
                : $"Failed to create temporary export file safely (Win32 {tempError}).";
            if (cleanupError != 0)
                reason += $" Temporary file cleanup failed (Win32 {cleanupError}).";
            return Failure(request, destinationPath, reason);
        }

        bool finalized = false;
        using SafeFileHandle ownedTemp = tempHandle!;
        try
        {
            const int writeChunkSize = 65536;
            for (int offset = 0; offset < bytes.Length; offset += writeChunkSize)
            {
                _onBeforeWriteChunk?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(writeChunkSize, bytes.Length - offset);
                RandomAccess.Write(ownedTemp, bytes.AsSpan(offset, count), offset);
            }

            cancellationToken.ThrowIfCancellationRequested();
            targetError = CheckTarget();
            if (targetError is not null)
                return Failure(request, destinationPath, targetError);

            if (!WindowsSystemHealthNative.TryRenameHandle(ownedTemp, directory, leafName, out int renameError))
            {
                string reason = renameError is 80 or 183
                    ? "Export destination file already exists. Choose a new file name."
                    : $"Failed to finalize export file cleanly (Win32 {renameError}).";
                return Failure(request, destinationPath, reason);
            }

            finalized = true;
            return new LogExportResult(
                Succeeded: true,
                DestinationPath: destinationPath,
                Format: request.Format,
                ExportedEntryCount: request.Entries.Count,
                BytesWritten: bytes.LongLength,
                RedactedSensitiveFields: true,
                RedactedUserIdentifiers: request.RedactUserIdentifiers);
        }
        finally
        {
            if (!finalized && !WindowsSystemHealthNative.TryMarkHandleForDelete(ownedTemp, out cleanupError))
                throw new IOException($"Temporary export file cleanup failed (Win32 {cleanupError}).");
        }

        string? CheckTarget()
        {
            if (!WindowsSystemHealthNative.TryCheckRelativeExportTarget(
                    directory, leafName, out bool exists, out bool unsafeTarget, out int error))
            {
                return unsafeTarget
                    ? "Existing export target is a symlink, reparse point, directory, or hardlinked file and was refused."
                    : $"Failed to validate export target file (Win32 {error}).";
            }

            return exists ? "Export destination file already exists. Choose a new file name." : null;
        }
    }

    private static bool OpenDirectoryForExport(
        string path, out SafeFileHandle? handle, out string canonicalPath, out bool isUnsafe, out int win32Error) =>
        WindowsSystemHealthNative.TryOpenPinnedDirectory(path, out handle, out canonicalPath, out isUnsafe, out win32Error, forRelativeAccess: true);

    private static string ResolveCanonicalPrefixPath(string fullPath)
    {
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
            return WindowsSystemHealthNative.TryResolveLongPath(fullPath);

        if (TryFindNearestExistingAncestor(fullPath, out string? existingAncestor, out string relativeRemainder) &&
            !string.IsNullOrEmpty(existingAncestor))
        {
            string resolvedAncestor = WindowsSystemHealthNative.TryResolveLongPath(existingAncestor);
            return string.IsNullOrEmpty(relativeRemainder)
                ? resolvedAncestor
                : Path.Combine(resolvedAncestor, relativeRemainder);
        }

        return fullPath;
    }

    private static bool TryFindNearestExistingAncestor(
        string fullPath,
        out string? existingAncestor,
        out string relativeRemainder)
    {
        var trailingSegments = new Stack<string>();
        string current = Path.TrimEndingDirectorySeparator(fullPath);

        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current))
            {
                existingAncestor = current;
                relativeRemainder = trailingSegments.Count > 0
                    ? Path.Combine(trailingSegments.ToArray())
                    : string.Empty;
                return true;
            }

            string leaf = Path.GetFileName(current);
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(current))
                {
                    existingAncestor = current;
                    relativeRemainder = trailingSegments.Count > 0
                        ? Path.Combine(trailingSegments.ToArray())
                        : string.Empty;
                    return true;
                }

                break;
            }

            if (!string.IsNullOrEmpty(leaf))
                trailingSegments.Push(leaf);

            current = Path.TrimEndingDirectorySeparator(parent);
        }

        existingAncestor = null;
        relativeRemainder = string.Empty;
        return false;
    }

    private string SerializeJson(LogExportRequest request)
    {
        var envelope = new
        {
            schemaName = "WinForge.LogExport",
            schemaVersion = 1,
            exportedAtUtc = _utcNowProvider(),
            redactedSensitiveFields = true,
            redactedUserIdentifiers = request.RedactUserIdentifiers,
            isTruncated = request.IsTruncated,
            entryCount = request.Entries.Count,
            entries = request.Entries.Select(e => new
            {
                entryId = e.EntryId,
                timestampUtc = e.TimestampUtc,
                source = e.Source.ToString(),
                providerName = e.ProviderName,
                severity = e.Severity.ToString(),
                eventId = e.EventId,
                category = e.Category,
                userIdentifier = e.UserIdentifier,
                wasRedacted = e.WasRedacted,
                message = e.Message
            })
        };

        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    private static string SerializeCsv(IReadOnlyList<LogEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("TimestampUtc,Source,Severity,ProviderName,EventId,Category,UserIdentifier,WasRedacted,Message");

        foreach (LogEntry e in entries)
        {
            string[] cells =
            [
                EscapeCsv(e.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)),
                EscapeCsv(e.Source.ToString()),
                EscapeCsv(e.Severity.ToString()),
                EscapeCsv(e.ProviderName),
                EscapeCsv(e.EventId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
                EscapeCsv(e.Category ?? string.Empty),
                EscapeCsv(e.UserIdentifier ?? string.Empty),
                EscapeCsv(e.WasRedacted ? "true" : "false"),
                EscapeCsv(e.Message)
            ];
            sb.AppendLine(string.Join(",", cells));
        }

        return sb.ToString();
    }

    private static string EscapeCsv(string raw)
    {
        string neutralized = LogSensitiveDataRedactor.NeutralizeCsvFormula(raw);
        return "\"" + neutralized.Replace("\"", "\"\"") + "\"";
    }

    private static LogExportResult Failure(LogExportRequest request, string? fullPath, string errorMessage) =>
        new(
            Succeeded: false,
            DestinationPath: fullPath,
            Format: request.Format,
            ExportedEntryCount: 0,
            BytesWritten: 0,
            RedactedSensitiveFields: true,
            RedactedUserIdentifiers: request.RedactUserIdentifiers,
            ErrorMessage: errorMessage);
}
