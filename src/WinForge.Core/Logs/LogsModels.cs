namespace WinForge.Core.Logs;

public enum LogSourceKind
{
    WinForgeAudit,
    LegacyV1SessionLogs,
    WindowsEventSystem,
    WindowsEventApplication,
    WindowsEventPrintService,
    WindowsEventWindowsUpdate,
    WindowsEventSecurity
}

public enum LogSeverity
{
    Trace = 0,
    Information = 1,
    Warning = 2,
    Error = 3,
    Critical = 4
}

public enum LogSourceAccessStatus
{
    Available,
    AccessLimited,
    Unavailable,
    Error
}

public enum LogExportFormat
{
    Json,
    Csv
}

public sealed record LogSourceDescriptor(
    LogSourceKind Source,
    string DisplayName,
    string ChannelOrPath,
    bool RequiresElevationTypically);

public sealed record LogEntry(
    string EntryId,
    DateTimeOffset TimestampUtc,
    LogSourceKind Source,
    string ProviderName,
    LogSeverity Severity,
    int? EventId,
    string Message,
    string? Category = null,
    string? UserIdentifier = null,
    bool WasRedacted = false)
{
    public SecurityLogonDetails? SecurityLogon { get; init; }
}

// Only field presence and the numeric logon type are retained from EventData.
public sealed record SecurityLogonDetails(
    int? LogonType,
    bool HasSubjectIdentity,
    bool HasTargetIdentity,
    bool HasOutboundIdentity);

public sealed record LogSourceStatus(
    LogSourceKind Source,
    string DisplayName,
    LogSourceAccessStatus AccessStatus,
    int EntriesReturned,
    bool IsTruncated,
    string? DiagnosticMessage = null);

public sealed record LogQueryRequest(
    IReadOnlyList<LogSourceKind> Sources,
    LogSeverity? MinimumSeverity = null,
    DateTimeOffset? SinceUtc = null,
    DateTimeOffset? UntilUtc = null,
    string? SearchText = null,
    int? EventIdFilter = null,
    int MaxEntries = 500,
    bool RedactSensitiveFields = true,
    bool RedactUserIdentifiers = false);

public sealed record LogQueryResult(
    IReadOnlyList<LogEntry> Entries,
    IReadOnlyList<LogSourceStatus> SourceStatuses,
    bool IsTruncated,
    int TotalScanned,
    bool IsElevated,
    DateTimeOffset QueriedAtUtc,
    IReadOnlyList<string> Warnings);

public sealed record LogExportRequest(
    string DestinationPath,
    LogExportFormat Format,
    IReadOnlyList<LogEntry> Entries,
    bool IsTruncated,
    bool RedactUserIdentifiers = true,
    int MaxExportEntries = 2000);

public sealed record LogExportResult(
    bool Succeeded,
    string? DestinationPath,
    LogExportFormat Format,
    int ExportedEntryCount,
    long BytesWritten,
    bool RedactedSensitiveFields,
    bool RedactedUserIdentifiers,
    string? ErrorMessage = null);

public interface IOperationAuditLog
{
    void Record(
        LogSeverity severity,
        string category,
        string providerName,
        string message,
        int? eventId = null);

    IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 500);
}

public interface ILogsProvider
{
    IReadOnlyList<LogSourceDescriptor> GetAvailableSources();

    Task<LogQueryResult> QueryAsync(
        LogQueryRequest request,
        CancellationToken cancellationToken = default);
}

public interface ILogsExportWriter
{
    Task<LogExportResult> ExportAsync(
        LogExportRequest request,
        CancellationToken cancellationToken = default);
}
