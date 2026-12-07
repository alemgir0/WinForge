using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Logs;
using WinForge.Core.Security;
using WinForge.Platform.Windows.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Logs;

public sealed class WindowsLogsProvider : ILogsProvider
{
    private const long MaxLegacyLogFileBytes = 2 * 1024 * 1024;
    private const int MaxLegacyLogFiles = 10;

    private static readonly Regex LegacyLineRegex = new(
        @"^\[(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})\]\s+\[(?<lvl>[A-Z]+)\s*\]\s+\[(?<src>[^\]]+)\]\s*(?<msg>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly IReadOnlyList<LogSourceDescriptor> SourceCatalog =
    [
        new(LogSourceKind.WinForgeAudit, "WinForge Audit Log", "In-memory operation audit log", RequiresElevationTypically: false),
        new(LogSourceKind.WindowsEventSystem, "Windows Event Log: System", "System", RequiresElevationTypically: false),
        new(LogSourceKind.WindowsEventApplication, "Windows Event Log: Application", "Application", RequiresElevationTypically: false),
        new(LogSourceKind.WindowsEventPrintService, "Windows Event Log: PrintService", "Microsoft-Windows-PrintService/Operational", RequiresElevationTypically: false),
        new(LogSourceKind.WindowsEventWindowsUpdate, "Windows Event Log: WindowsUpdateClient", "Microsoft-Windows-WindowsUpdateClient/Operational", RequiresElevationTypically: false),
        new(LogSourceKind.WindowsEventSecurity, "Windows Event Log: Security", "Security", RequiresElevationTypically: true),
        new(LogSourceKind.LegacyV1SessionLogs, "Legacy v1 Session Logs", "WinForge_*.log", RequiresElevationTypically: false)
    ];

    private readonly IOperationAuditLog _auditLog;
    private readonly string? _legacyLogsDirectory;
    private readonly Func<bool> _isAdminProbe;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public WindowsLogsProvider(
        IOperationAuditLog auditLog,
        string? legacyLogsDirectory = null)
        : this(
            auditLog,
            legacyLogsDirectory,
            WindowsPrivilegeProbe.IsCurrentProcessAdministrator,
            () => DateTimeOffset.UtcNow)
    {
    }

    internal WindowsLogsProvider(
        IOperationAuditLog auditLog,
        string? legacyLogsDirectory,
        Func<bool> isAdminProbe,
        Func<DateTimeOffset> utcNowProvider)
    {
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _legacyLogsDirectory = legacyLogsDirectory;
        _isAdminProbe = isAdminProbe ?? throw new ArgumentNullException(nameof(isAdminProbe));
        _utcNowProvider = utcNowProvider ?? throw new ArgumentNullException(nameof(utcNowProvider));
    }

    public IReadOnlyList<LogSourceDescriptor> GetAvailableSources() => SourceCatalog;

    public Task<LogQueryResult> QueryAsync(
        LogQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => QueryCore(request, cancellationToken), cancellationToken);
    }

    private LogQueryResult QueryCore(LogQueryRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset nowUtc = _utcNowProvider();
        bool isElevated = _isAdminProbe();
        int maxPerQuery = Math.Clamp(request.MaxEntries, 1, 2000);
        int maxScanPerSource = Math.Clamp(maxPerQuery * 4, 400, 4000);

        var collected = new List<LogEntry>();
        var statuses = new List<LogSourceStatus>();
        var warnings = new List<string>();
        int totalScanned = 0;
        bool anyTruncated = false;

        foreach (LogSourceKind source in request.Sources.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();

            LogSourceDescriptor descriptor = SourceCatalog.FirstOrDefault(s => s.Source == source)
                ?? new LogSourceDescriptor(source, source.ToString(), source.ToString(), false);

            var perSourceEntries = new List<LogEntry>();
            bool sourceTruncated = false;
            LogSourceAccessStatus accessStatus;
            string? diagnostic;
            int sourceScanned = 0;

            switch (source)
            {
                case LogSourceKind.WinForgeAudit:
                    (accessStatus, diagnostic, sourceScanned, sourceTruncated) = QueryAuditLog(
                        request, maxPerQuery, perSourceEntries, cancellationToken);
                    break;

                case LogSourceKind.LegacyV1SessionLogs:
                    (accessStatus, diagnostic, sourceScanned, sourceTruncated) = QueryLegacyLogs(
                        request, maxPerQuery, perSourceEntries, cancellationToken);
                    break;

                case LogSourceKind.WindowsEventSystem:
                case LogSourceKind.WindowsEventApplication:
                case LogSourceKind.WindowsEventPrintService:
                case LogSourceKind.WindowsEventWindowsUpdate:
                case LogSourceKind.WindowsEventSecurity:
                    (accessStatus, diagnostic, sourceScanned, sourceTruncated) = QueryEventLogChannel(
                        source, descriptor.ChannelOrPath, request, nowUtc, maxPerQuery, maxScanPerSource, perSourceEntries, cancellationToken);
                    break;

                default:
                    accessStatus = LogSourceAccessStatus.Unavailable;
                    diagnostic = $"Unsupported log source '{source}'.";
                    break;
            }

            totalScanned += sourceScanned;
            if (sourceTruncated)
                anyTruncated = true;

            collected.AddRange(perSourceEntries);
            statuses.Add(new LogSourceStatus(
                Source: source,
                DisplayName: descriptor.DisplayName,
                AccessStatus: accessStatus,
                EntriesReturned: perSourceEntries.Count,
                IsTruncated: sourceTruncated,
                DiagnosticMessage: diagnostic));

            if (!string.IsNullOrWhiteSpace(diagnostic))
            {
                warnings.Add($"{descriptor.DisplayName}: {diagnostic}");
            }
        }

        List<LogEntry> ordered = collected
            .OrderByDescending(e => e.TimestampUtc)
            .ThenBy(e => e.EntryId, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count > maxPerQuery)
        {
            anyTruncated = true;
            ordered = ordered.Take(maxPerQuery).ToList();
        }

        IReadOnlyList<LogEntry> finalEntries = (request.RedactSensitiveFields || request.RedactUserIdentifiers)
            ? ordered
                .Select(e => LogSensitiveDataRedactor.RedactEntry(e, request.RedactSensitiveFields, request.RedactUserIdentifiers))
                .ToArray()
            : ordered.ToArray();

        return new LogQueryResult(
            Entries: finalEntries,
            SourceStatuses: statuses,
            IsTruncated: anyTruncated,
            TotalScanned: totalScanned,
            IsElevated: isElevated,
            QueriedAtUtc: nowUtc,
            Warnings: warnings);
    }

    private (LogSourceAccessStatus Status, string? Diagnostic, int Scanned, bool Truncated) QueryAuditLog(
        LogQueryRequest request,
        int maxReturn,
        List<LogEntry> output,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<LogEntry> snapshot = _auditLog.GetRecentEntries(1000);
        int scanned = 0;
        bool truncated = false;

        foreach (LogEntry rawEntry in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scanned++;

            LogEntry entry = PrepareEntryForFiltering(rawEntry, request);
            if (!MatchesFilters(entry, request))
                continue;

            output.Add(entry);
            if (output.Count >= maxReturn)
            {
                if (scanned < snapshot.Count)
                    truncated = true;
                break;
            }
        }

        return (LogSourceAccessStatus.Available, null, scanned, truncated);
    }

    private (LogSourceAccessStatus Status, string? Diagnostic, int Scanned, bool Truncated) QueryLegacyLogs(
        LogQueryRequest request,
        int maxReturn,
        List<LogEntry> output,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_legacyLogsDirectory))
            return (LogSourceAccessStatus.Unavailable, "Legacy v1 logs directory is not configured.", 0, false);

        if (!LocalPathSecurityGuard.TryValidateLocalPath(_legacyLogsDirectory, "Legacy logs directory", out string fullDir, out string? pathError))
            return (LogSourceAccessStatus.Error, pathError, 0, false);

        if (LocalPathSecurityGuard.HasReparsePointAncestor(fullDir, includeSelf: true, requireExistingAncestors: false))
            return (LogSourceAccessStatus.Error, "Legacy v1 logs directory contains a symlink or reparse point and was refused.", 0, false);

        if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                fullDir,
                out SafeFileHandle? pinnedDirHandle,
                out string canonicalDir,
                out bool isDirReparseOrInvalid,
                out int dirWin32Error))
        {
            if (isDirReparseOrInvalid)
                return (LogSourceAccessStatus.Error, "Legacy v1 logs directory contains a symlink or reparse point and was refused.", 0, false);

            if (dirWin32Error is 2 or 3)
                return (LogSourceAccessStatus.Unavailable, $"Legacy v1 logs directory does not exist: '{fullDir}'.", 0, false);

            return (dirWin32Error == 5 ? LogSourceAccessStatus.AccessLimited : LogSourceAccessStatus.Error,
                $"Failed to open pinned legacy logs directory (Win32 error {dirWin32Error}).", 0, false);
        }

        using SafeFileHandle ownedPinnedDir = pinnedDirHandle!;
        string canonicalDirPrefix = canonicalDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        FileInfo[] allOrdered;
        try
        {
            allOrdered = new DirectoryInfo(canonicalDir)
                .EnumerateFiles("WinForge_*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return (ex is UnauthorizedAccessException ? LogSourceAccessStatus.AccessLimited : LogSourceAccessStatus.Error, ex.Message, 0, false);
        }

        if (allOrdered.Length == 0)
            return (LogSourceAccessStatus.Unavailable, "No WinForge_*.log session files found in legacy logs directory.", 0, false);

        bool truncated = allOrdered.Length > MaxLegacyLogFiles;
        FileInfo[] files = allOrdered
            .Take(MaxLegacyLogFiles)
            .OrderBy(f => f.LastWriteTimeUtc)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int scanned = 0;
        int skippedUnsafeFiles = 0;
        var tailQueue = new Queue<LogEntry>(Math.Min(maxReturn, 256));

        foreach (FileInfo file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!WindowsSystemHealthNative.TryOpenVerifiedFileForRead(
                    file.FullName,
                    canonicalDirPrefix,
                    canonicalDirPrefix,
                    out SafeFileHandle? verifiedFileHandle,
                    out DateTime verifiedLastWriteUtc,
                    out long verifiedLength,
                    out bool isFileReparseOrUnsafe,
                    out int fileWin32Error))
            {
                if (isFileReparseOrUnsafe)
                {
                    skippedUnsafeFiles++;
                    continue;
                }

                if (fileWin32Error is 2 or 3)
                    continue;

                return (fileWin32Error == 5 ? LogSourceAccessStatus.AccessLimited : LogSourceAccessStatus.Error,
                    $"Failed to open legacy log file '{file.Name}' safely (Win32 error {fileWin32Error}).",
                    scanned,
                    truncated);
            }

            using SafeFileHandle ownedFile = verifiedFileHandle!;
            if (verifiedLength > MaxLegacyLogFileBytes)
            {
                truncated = true;
                continue;
            }

            try
            {
                using var boundedStream = new MemoryStream((int)Math.Min(Math.Max(verifiedLength, 0), 65536));
                byte[] buffer = new byte[8192];
                long rawBytesRead = 0;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int read = RandomAccess.Read(ownedFile, buffer, rawBytesRead);
                    if (read == 0)
                        break;

                    rawBytesRead += read;
                    if (rawBytesRead > MaxLegacyLogFileBytes)
                    {
                        truncated = true;
                        break;
                    }

                    boundedStream.Write(buffer, 0, read);
                }

                boundedStream.Position = 0;
                using var reader = new StreamReader(boundedStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                int lineNumber = 0;

                while (reader.ReadLine() is { } line)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    lineNumber++;
                    scanned++;

                    LogEntry? rawParsed = TryParseLegacyLine(line, file.Name, lineNumber, verifiedLastWriteUtc);
                    if (rawParsed is null)
                        continue;

                    LogEntry parsed = PrepareEntryForFiltering(rawParsed, request);
                    if (!MatchesFilters(parsed, request))
                        continue;

                    if (tailQueue.Count >= maxReturn)
                    {
                        tailQueue.Dequeue();
                        truncated = true;
                    }

                    tailQueue.Enqueue(parsed);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                return (ex is UnauthorizedAccessException ? LogSourceAccessStatus.AccessLimited : LogSourceAccessStatus.Error, ex.Message, scanned, truncated);
            }
        }

        output.AddRange(tailQueue);
        string? diagnostic = skippedUnsafeFiles > 0
            ? $"Skipped {skippedUnsafeFiles} unsafe or symlinked legacy log file(s)."
            : null;
        return (LogSourceAccessStatus.Available, diagnostic, scanned, truncated);
    }

    private static LogEntry? TryParseLegacyLine(
        string line,
        string fileName,
        int lineNumber,
        DateTime fallbackUtc)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        Match match;
        try
        {
            match = LegacyLineRegex.Match(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        if (!match.Success)
            return null;

        string tsRaw = match.Groups["ts"].Value;
        DateTimeOffset timestampUtc;
        if (DateTime.TryParseExact(
                tsRaw,
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out DateTime localDt))
        {
            if (TimeZoneInfo.Local.IsInvalidTime(localDt))
                localDt = localDt.AddHours(1);

            timestampUtc = new DateTimeOffset(localDt).ToUniversalTime();
        }
        else
        {
            timestampUtc = new DateTimeOffset(fallbackUtc, TimeSpan.Zero);
        }

        LogSeverity severity = match.Groups["lvl"].Value.Trim().ToUpperInvariant() switch
        {
            "FATAL" => LogSeverity.Critical,
            "ERROR" => LogSeverity.Error,
            "WARN" => LogSeverity.Warning,
            "OK" or "INFO" => LogSeverity.Information,
            _ => LogSeverity.Information
        };

        return new LogEntry(
            EntryId: $"v1-{fileName}:{lineNumber}",
            TimestampUtc: timestampUtc,
            Source: LogSourceKind.LegacyV1SessionLogs,
            ProviderName: match.Groups["src"].Value.Trim(),
            Severity: severity,
            EventId: null,
            Message: match.Groups["msg"].Value,
            Category: "LegacySession",
            UserIdentifier: null);
    }

    private static (LogSourceAccessStatus Status, string? Diagnostic, int Scanned, bool Truncated) QueryEventLogChannel(
        LogSourceKind sourceKind,
        string channelName,
        LogQueryRequest request,
        DateTimeOffset nowUtc,
        int maxReturn,
        int maxScanPerSource,
        List<LogEntry> output,
        CancellationToken cancellationToken)
    {
        string queryXPath = BuildSafeEventXPath(request.SinceUtc, nowUtc);
        var query = new EventLogQuery(channelName, PathType.LogName, queryXPath)
        {
            ReverseDirection = true,
            TolerateQueryErrors = true
        };

        int scanned = 0;
        bool truncated = false;

        try
        {
            using var reader = new EventLogReader(query);
            while (scanned < maxScanPerSource)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using EventRecord? record = reader.ReadEvent();
                if (record is null)
                    break;

                scanned++;

                LogEntry? entry = PrepareEventEntry(record, sourceKind, channelName, request);
                if (entry is null)
                    continue;

                output.Add(entry);
                if (output.Count >= maxReturn)
                {
                    using EventRecord? nextPeek = reader.ReadEvent();
                    if (nextPeek is not null)
                        truncated = true;
                    break;
                }
            }

            if (scanned >= maxScanPerSource)
                truncated = true;

            return (LogSourceAccessStatus.Available, null, scanned, truncated);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return (
                LogSourceAccessStatus.AccessLimited,
                $"Access denied reading channel '{channelName}'. Administrator privileges or Event Log Readers membership may be required.",
                scanned,
                truncated);
        }
        catch (EventLogNotFoundException)
        {
            return (
                LogSourceAccessStatus.Unavailable,
                $"Windows Event Log channel '{channelName}' was not found or is not enabled on this system.",
                scanned,
                truncated);
        }
        catch (EventLogException ex)
        {
            return (LogSourceAccessStatus.Error, ex.Message, scanned, truncated);
        }
    }

    private static string BuildSafeEventXPath(DateTimeOffset? sinceUtc, DateTimeOffset nowUtc)
    {
        if (!sinceUtc.HasValue)
            return "*";

        long elapsedMs = (long)Math.Ceiling((nowUtc - sinceUtc.Value).TotalMilliseconds);
        if (elapsedMs <= 0)
            elapsedMs = 1;

        return $"*[System[TimeCreated[timediff(@SystemTime) <= {elapsedMs.ToString(CultureInfo.InvariantCulture)}]]]";
    }

    internal static LogEntry? PrepareEventEntry(
        EventRecord record, LogSourceKind sourceKind, string channelName, LogQueryRequest request)
    {
        LogEntry entry = MapEventRecord(record, sourceKind, channelName, request.RedactUserIdentifiers);
        entry = PrepareEntryForFiltering(entry, request);
        return MatchesFilters(entry, request) ? entry : null;
    }

    private static LogEntry MapEventRecord(
        EventRecord record, LogSourceKind sourceKind, string channelName, bool redactUserIdentifiers)
    {
        DateTimeOffset timestampUtc = record.TimeCreated.HasValue
            ? new DateTimeOffset(record.TimeCreated.Value.ToUniversalTime(), TimeSpan.Zero)
            : DateTimeOffset.UtcNow;

        LogSeverity severity = MapEventSeverity(record.Level, record.Keywords);
        bool isSecurityEvent = sourceKind == LogSourceKind.WindowsEventSecurity;
        string message = isSecurityEvent && redactUserIdentifiers ? string.Empty : TryFormatEventMessage(record);
        SecurityLogonDetails? logon = isSecurityEvent && record.Id == 4624 ? TryReadSecurityLogonDetails(record) : null;
        string? userSid = record.UserId?.Value;
        string entryId = record.RecordId.HasValue
            ? $"{channelName}#{record.RecordId.Value.ToString(CultureInfo.InvariantCulture)}"
            : $"{channelName}@{timestampUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}";

        return new LogEntry(
            EntryId: entryId,
            TimestampUtc: timestampUtc,
            Source: sourceKind,
            ProviderName: string.IsNullOrWhiteSpace(record.ProviderName) ? channelName : record.ProviderName,
            Severity: severity,
            EventId: record.Id,
            Message: message,
            Category: TryReadTaskDisplayName(record),
            UserIdentifier: userSid)
        {
            SecurityLogon = logon
        };
    }

    private static SecurityLogonDetails? TryReadSecurityLogonDetails(EventRecord record)
    {
        try
        {
            XNamespace events = "http://schemas.microsoft.com/win/2004/08/events/event";
            using var text = new StringReader(record.ToXml());
            using XmlReader reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 128 * 1024
            });

            XElement? eventData = XElement.Load(reader).Element(events + "EventData");
            if (eventData is null)
                return null;

            int? logonType = null;
            bool hasSubject = false;
            bool hasTarget = false;
            bool hasOutbound = false;
            foreach (XElement field in eventData.Elements(events + "Data"))
            {
                switch ((string?)field.Attribute("Name"))
                {
                    case "LogonType" when int.TryParse(field.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int type):
                        logonType = type;
                        break;
                    case "SubjectUserName" or "SubjectDomainName" or "SubjectUserSid":
                        hasSubject |= HasIdentityValue(field.Value);
                        break;
                    case "TargetUserName" or "TargetDomainName" or "TargetUserSid":
                        hasTarget |= HasIdentityValue(field.Value);
                        break;
                    case "TargetOutboundUserName" or "TargetOutboundDomainName":
                        hasOutbound |= HasIdentityValue(field.Value);
                        break;
                }
            }

            return new SecurityLogonDetails(logonType, hasSubject, hasTarget, hasOutbound);
        }
        catch (Exception ex) when (ex is EventLogException or XmlException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }

        static bool HasIdentityValue(string value) => !string.IsNullOrWhiteSpace(value) && value != "-";
    }

    private static string? TryReadTaskDisplayName(EventRecord record)
    {
        try
        {
            return record.TaskDisplayName;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static LogSeverity MapEventSeverity(byte? level, long? keywords)
    {
        // Standard Windows event levels: 1=Critical, 2=Error, 3=Warning, 4=Information, 5=Verbose, 0=LogAlways.
        if (level == 1) return LogSeverity.Critical;
        if (level == 2) return LogSeverity.Error;
        if (level == 3) return LogSeverity.Warning;
        if (level == 4) return LogSeverity.Information;
        if (level == 5) return LogSeverity.Trace;

        // Audit failure keyword (0x10000000000000) maps cleanly to Warning so security audit failures stand out.
        if (keywords.HasValue && (keywords.Value & 0x10000000000000L) != 0)
            return LogSeverity.Warning;

        return LogSeverity.Information;
    }

    private static string TryFormatEventMessage(EventRecord record)
    {
        try
        {
            string? formatted = record.FormatDescription();
            if (!string.IsNullOrWhiteSpace(formatted))
                return formatted.Trim();
        }
        catch
        {
            // Missing provider resource DLLs can throw EventLogException during formatting; fall back cleanly.
        }

        try
        {
            if (record.Properties is { Count: > 0 })
            {
                string joined = string.Join(" | ", record.Properties.Select(p => p.Value?.ToString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(joined))
                    return joined;
            }
        }
        catch
        {
            // Ignore unreadable event payload properties.
        }

        return $"Event ID {record.Id} recorded by {record.ProviderName ?? "Windows"}.";
    }

    private static LogEntry PrepareEntryForFiltering(LogEntry entry, LogQueryRequest request) =>
        (request.RedactSensitiveFields || request.RedactUserIdentifiers)
            ? LogSensitiveDataRedactor.RedactEntry(entry, request.RedactSensitiveFields, request.RedactUserIdentifiers)
            : entry;

    internal static bool MatchesFilters(LogEntry entry, LogQueryRequest request)
    {
        if (request.MinimumSeverity.HasValue && (int)entry.Severity < (int)request.MinimumSeverity.Value)
            return false;

        if (request.SinceUtc.HasValue && entry.TimestampUtc < request.SinceUtc.Value)
            return false;

        if (request.UntilUtc.HasValue && entry.TimestampUtc > request.UntilUtc.Value)
            return false;

        if (request.EventIdFilter.HasValue && entry.EventId != request.EventIdFilter.Value)
            return false;

        if (!string.IsNullOrWhiteSpace(request.SearchText))
        {
            string needle = request.SearchText;
            bool match =
                entry.Message.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                entry.ProviderName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(entry.Category) && entry.Category.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
                (entry.EventId.HasValue && entry.EventId.Value.ToString(CultureInfo.InvariantCulture).Contains(needle, StringComparison.OrdinalIgnoreCase));

            if (!match)
                return false;
        }

        return true;
    }
}
