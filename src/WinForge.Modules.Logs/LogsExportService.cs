using WinForge.Core.Logs;
using WinForge.Core.Security;

namespace WinForge.Modules.Logs;

public sealed class LogsExportService
{
    public const int HardMaxExportEntries = 2000;

    private readonly ILogsExportWriter _writer;
    private readonly IOperationAuditLog? _auditLog;

    public LogsExportService(
        ILogsExportWriter writer,
        IOperationAuditLog? auditLog = null)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _auditLog = auditLog;
    }

    public async Task<LogExportResult> ExportAsync(
        LogExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!Enum.IsDefined(request.Format))
        {
            return FailAndAudit(request, fullPath: null, "Unsupported export format.");
        }

        if (!LocalPathSecurityGuard.TryValidateLocalPath(request.DestinationPath, "Export path", out string fullPath, out string? pathError))
        {
            return FailAndAudit(request, fullPath: null, pathError!);
        }

        string? parentDir = Path.GetDirectoryName(fullPath);
        if (LocalPathSecurityGuard.IsProtectedSystemDirectory(fullPath) ||
            (!string.IsNullOrWhiteSpace(parentDir) && LocalPathSecurityGuard.IsProtectedSystemDirectory(parentDir)))
        {
            return FailAndAudit(request, fullPath, "Exporting logs into protected Windows system or root directories is prohibited.");
        }

        if (LocalPathSecurityGuard.HasReparsePointAncestor(fullPath, includeSelf: true, requireExistingAncestors: false))
        {
            return FailAndAudit(request, fullPath, "Export path or one of its existing parent directories is a symlink or reparse point.");
        }

        string expectedExtension = request.Format == LogExportFormat.Json ? ".json" : ".csv";
        string actualExtension = Path.GetExtension(fullPath);
        if (!string.Equals(actualExtension, expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            return FailAndAudit(
                request,
                fullPath,
                $"Export file extension '{actualExtension}' must be '{expectedExtension}' for {request.Format} exports.");
        }

        int boundedLimit = request.MaxExportEntries <= 0
            ? HardMaxExportEntries
            : Math.Clamp(request.MaxExportEntries, 1, HardMaxExportEntries);

        // Always scrub secrets on export regardless of prior in-memory entry state.
        IReadOnlyList<LogEntry> sanitizedEntries = (request.Entries ?? [])
            .Take(boundedLimit)
            .Select(e => LogSensitiveDataRedactor.RedactEntry(
                e,
                redactSensitiveFields: true,
                redactUserIdentifiers: request.RedactUserIdentifiers))
            .ToArray();

        bool effectiveTruncated = request.IsTruncated || (request.Entries?.Count ?? 0) > boundedLimit;

        var sanitizedRequest = request with
        {
            DestinationPath = fullPath,
            Entries = sanitizedEntries,
            IsTruncated = effectiveTruncated,
            MaxExportEntries = boundedLimit
        };

        LogExportResult result = await _writer.ExportAsync(sanitizedRequest, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            _auditLog?.Record(
                LogSeverity.Information,
                "LogsExport",
                nameof(LogsExportService),
                $"Exported {result.ExportedEntryCount} log entry/entries ({result.Format}) to '{result.DestinationPath}'.");
        }
        else
        {
            _auditLog?.Record(
                LogSeverity.Warning,
                "LogsExport",
                nameof(LogsExportService),
                $"Log export failed: {result.ErrorMessage}");
        }

        return result;
    }

    private LogExportResult FailAndAudit(LogExportRequest request, string? fullPath, string errorMessage)
    {
        _auditLog?.Record(LogSeverity.Warning, "LogsExport", nameof(LogsExportService), $"Log export rejected: {errorMessage}");
        return new LogExportResult(
            Succeeded: false,
            DestinationPath: fullPath,
            Format: request.Format,
            ExportedEntryCount: 0,
            BytesWritten: 0,
            RedactedSensitiveFields: true,
            RedactedUserIdentifiers: request.RedactUserIdentifiers,
            ErrorMessage: errorMessage);
    }
}
