using WinForge.Core.Logs;
using WinForge.Modules.Logs;

namespace WinForge.Modules.Logs.Tests;

public sealed class LogsServicesTests
{
    [Fact]
    public void InMemoryOperationAuditLog_EvictsOldestEntriesAndRedactsSecretsOnWrite()
    {
        var clock = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var audit = new InMemoryOperationAuditLog(capacity: 2, utcNowProvider: () => clock);

        audit.Record(LogSeverity.Information, "Step", "ModA", "first entry");
        clock = clock.AddSeconds(1);
        audit.Record(LogSeverity.Warning, "Step", "ModB", "second token=secret123");
        clock = clock.AddSeconds(1);
        audit.Record(LogSeverity.Error, "Step", "ModC", "third entry");

        IReadOnlyList<LogEntry> entries = audit.GetRecentEntries(10);
        Assert.Equal(2, entries.Count);
        Assert.Equal("third entry", entries[0].Message);
        Assert.True(entries[1].WasRedacted);
        Assert.DoesNotContain("secret123", entries[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogsQueryService_NormalizesDefaults_ClampsMax_AndAppliesDefenseInDepthRedaction()
    {
        LogQueryRequest? captured = null;
        var provider = new StubLogsProvider(req =>
        {
            captured = req;
            var rawEntry = new LogEntry(
                "e1",
                DateTimeOffset.UtcNow,
                LogSourceKind.WindowsEventSystem,
                "TestProvider",
                LogSeverity.Warning,
                1001,
                "Raw password=leak-me-now");
            return new LogQueryResult(
                Entries: [rawEntry],
                SourceStatuses: [new(LogSourceKind.WindowsEventSystem, "System", LogSourceAccessStatus.AccessLimited, 1, false, "Limited")],
                IsTruncated: true,
                TotalScanned: 1,
                IsElevated: false,
                QueriedAtUtc: DateTimeOffset.UtcNow,
                Warnings: ["Access limited"]);
        });

        var service = new LogsQueryService(provider);
        var since = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var until = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

        LogQueryResult result = await service.QueryAsync(new LogQueryRequest(
            Sources: [],
            SinceUtc: since,
            UntilUtc: until,
            SearchText: "  spooler ",
            MaxEntries: 99_999,
            RedactSensitiveFields: true));

        Assert.NotNull(captured);
        Assert.Equal(3, captured!.Sources.Count);
        Assert.Equal(LogsQueryService.HardMaxEntries, captured.MaxEntries);
        Assert.Equal("spooler", captured.SearchText);
        Assert.True(captured.SinceUtc <= captured.UntilUtc);

        Assert.True(result.IsTruncated);
        Assert.Single(result.Entries);
        Assert.True(result.Entries[0].WasRedacted);
        Assert.DoesNotContain("leak-me-now", result.Entries[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogsQueryService_PropagatesCancellation()
    {
        var service = new LogsQueryService(new StubLogsProvider(_ => throw new InvalidOperationException("Should not run")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.QueryAsync(new LogQueryRequest([LogSourceKind.WinForgeAudit]), cts.Token));
    }

    [Theory]
    [InlineData(@"\\server\share\out.json", LogExportFormat.Json)]
    [InlineData(@"C:\Temp\out.json:ads", LogExportFormat.Json)]
    [InlineData(@"C:\root-export.json", LogExportFormat.Json)]
    [InlineData(@"C:\Windows\System32\logs.json", LogExportFormat.Json)]
    [InlineData(@"C:\Temp\out.exe", LogExportFormat.Json)]
    [InlineData(@"C:\Temp\out.csv", LogExportFormat.Json)]
    [InlineData(@"C:\Temp\out.json", LogExportFormat.Csv)]
    public async Task LogsExportService_RejectsUnsafeDestinationsAndExtensionMismatches(string path, LogExportFormat format)
    {
        bool writerCalled = false;
        var writer = new StubExportWriter(_ =>
        {
            writerCalled = true;
            return new LogExportResult(true, path, format, 0, 0, true, true);
        });
        var audit = new InMemoryOperationAuditLog();
        var service = new LogsExportService(writer, audit);

        LogExportResult result = await service.ExportAsync(new LogExportRequest(
            DestinationPath: path,
            Format: format,
            Entries: [],
            IsTruncated: false));

        Assert.False(result.Succeeded);
        Assert.False(writerCalled);
        Assert.Contains(audit.GetRecentEntries(), e => e.Severity == LogSeverity.Warning && e.Category == "LogsExport");
    }

    [Fact]
    public async Task LogsExportService_ScrubsSecretsAndUserIdsBeforeCallingWriter_AndAuditsSuccess()
    {
        LogExportRequest? writtenRequest = null;
        var writer = new StubExportWriter(req =>
        {
            writtenRequest = req;
            return new LogExportResult(true, req.DestinationPath, req.Format, req.Entries.Count, 128, true, req.RedactUserIdentifiers);
        });
        var audit = new InMemoryOperationAuditLog();
        var service = new LogsExportService(writer, audit);

        string targetPath = Path.Combine(Path.GetTempPath(), "winforge-export-svc-test.json");
        var entry = new LogEntry(
            "e1",
            DateTimeOffset.UtcNow,
            LogSourceKind.WinForgeAudit,
            "Provider",
            LogSeverity.Error,
            42,
            @"User S-1-5-21-1-2-3-1000 sent Bearer abc.def.ghi",
            UserIdentifier: "CORP\\alice");

        LogExportResult result = await service.ExportAsync(new LogExportRequest(
            DestinationPath: targetPath,
            Format: LogExportFormat.Json,
            Entries: [entry],
            IsTruncated: false,
            RedactUserIdentifiers: true));

        Assert.True(result.Succeeded);
        Assert.NotNull(writtenRequest);
        LogEntry sanitized = Assert.Single(writtenRequest!.Entries);
        Assert.DoesNotContain("abc.def.ghi", sanitized.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("S-1-5-21", sanitized.Message, StringComparison.Ordinal);
        Assert.Equal("[REDACTED_USER]", sanitized.UserIdentifier);
        Assert.Contains(audit.GetRecentEntries(), e => e.Category == "LogsExport" && e.Severity == LogSeverity.Information);
    }

    [Fact]
    public async Task LogsExportService_PropagatesCancellation_AndAuditsWriterFailure()
    {
        bool writerCalled = false;
        var writer = new StubExportWriter(req =>
        {
            writerCalled = true;
            return new LogExportResult(false, req.DestinationPath, req.Format, 0, 0, true, req.RedactUserIdentifiers, "Disk IO error");
        });
        var audit = new InMemoryOperationAuditLog();
        var service = new LogsExportService(writer, audit);
        string validPath = Path.Combine(Path.GetTempPath(), "winforge-fail-audit-test.json");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.ExportAsync(
            new LogExportRequest(validPath, LogExportFormat.Json, [], false),
            cts.Token));
        Assert.False(writerCalled);

        LogExportResult failedResult = await service.ExportAsync(new LogExportRequest(validPath, LogExportFormat.Json, [], false));
        Assert.False(failedResult.Succeeded);
        Assert.Contains(audit.GetRecentEntries(), e =>
            e.Category == "LogsExport" &&
            e.Severity == LogSeverity.Warning &&
            e.Message.Contains("Disk IO error", StringComparison.Ordinal));
    }

    private sealed class StubLogsProvider(Func<LogQueryRequest, LogQueryResult> handler) : ILogsProvider
    {
        public IReadOnlyList<LogSourceDescriptor> GetAvailableSources() => [];

        public Task<LogQueryResult> QueryAsync(LogQueryRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }

    private sealed class StubExportWriter(Func<LogExportRequest, LogExportResult> handler) : ILogsExportWriter
    {
        public Task<LogExportResult> ExportAsync(LogExportRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }
}
