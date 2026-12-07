using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Logs;
using WinForge.Platform.Windows.Logs;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsLogsProviderTests : IDisposable
{
    private readonly string _tempDir;

    public WindowsLogsProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"winforge-logs-tests-{Guid.NewGuid():N}");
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
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public async Task QueryAsync_ParsesLegacyV1SessionLogs_AppliesFilters_AndRedactsSecrets()
    {
        string legacyDir = Path.Combine(_tempDir, "legacy-logs");
        Directory.CreateDirectory(legacyDir);
        string logFile = Path.Combine(legacyDir, "WinForge_20261202_100000.log");
        await File.WriteAllLinesAsync(logFile,
        [
            "[2026-12-02 10:00:01] [INFO ] [Main] Starting maintenance pass",
            "[2026-12-02 10:00:02] [WARN ] [Tweaks] Skipping protected entry",
            "[2026-12-02 10:00:03] [ERROR] [Install] Auth failure api_key=my-secret-value-42"
        ]);

        var auditLog = new StubAuditLog();
        auditLog.Record(LogSeverity.Information, "Startup", "Test", "Session started");

        var provider = new WindowsLogsProvider(auditLog, legacyDir, () => false, () => DateTimeOffset.UtcNow);
        LogQueryResult result = await provider.QueryAsync(new LogQueryRequest(
            Sources: [LogSourceKind.WinForgeAudit, LogSourceKind.LegacyV1SessionLogs],
            MinimumSeverity: LogSeverity.Warning,
            MaxEntries: 50,
            RedactSensitiveFields: true));

        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(LogSeverity.Error, result.Entries[0].Severity);
        Assert.DoesNotContain("my-secret-value-42", result.Entries[0].Message, StringComparison.Ordinal);
        Assert.True(result.Entries[0].WasRedacted);
        Assert.Equal(LogSeverity.Warning, result.Entries[1].Severity);
    }

    [Fact]
    public async Task QueryAsync_LegacyLogsKeepNewestEntriesOnTruncation_AndSearchDoesNotOracleSecrets()
    {
        string legacyDir = Path.Combine(_tempDir, "legacy-newest");
        Directory.CreateDirectory(legacyDir);
        string logFile = Path.Combine(legacyDir, "WinForge_20261202_110000.log");
        await File.WriteAllLinesAsync(logFile,
        [
            "[2026-12-02 10:00:01] [WARN ] [Mod] oldest-line",
            "[2026-12-02 10:00:02] [WARN ] [Mod] middle-line token=hidden-oracle-secret",
            "[2026-12-02 10:00:03] [WARN ] [Mod] newest-alpha",
            "[2026-12-02 10:00:04] [WARN ] [Mod] newest-beta"
        ]);

        var provider = new WindowsLogsProvider(new StubAuditLog(), legacyDir, () => false, () => DateTimeOffset.UtcNow);

        // Tail sliding window retains newest 2 entries instead of oldest 2.
        LogQueryResult capped = await provider.QueryAsync(new LogQueryRequest(
            Sources: [LogSourceKind.LegacyV1SessionLogs],
            MaxEntries: 2));
        Assert.True(capped.IsTruncated);
        Assert.Equal(2, capped.Entries.Count);
        Assert.Contains(capped.Entries, e => e.Message.Contains("newest-beta", StringComparison.Ordinal));
        Assert.Contains(capped.Entries, e => e.Message.Contains("newest-alpha", StringComparison.Ordinal));
        Assert.DoesNotContain(capped.Entries, e => e.Message.Contains("oldest-line", StringComparison.Ordinal));

        // SearchText runs after redaction, so searching the secret substring returns nothing.
        LogQueryResult oracleProbe = await provider.QueryAsync(new LogQueryRequest(
            Sources: [LogSourceKind.LegacyV1SessionLogs],
            SearchText: "hidden-oracle-secret",
            RedactSensitiveFields: true));
        Assert.Empty(oracleProbe.Entries);
    }

    [Fact]
    public async Task QueryAsync_MultiFileLegacyLogsKeepNewestEntriesOverallOnTruncation()
    {
        string legacyDir = Path.Combine(_tempDir, "legacy-multifile");
        Directory.CreateDirectory(legacyDir);

        string olderFile = Path.Combine(legacyDir, "WinForge_20261202_090000.log");
        string newerFile = Path.Combine(legacyDir, "WinForge_20261202_120000.log");
        await File.WriteAllLinesAsync(olderFile,
        [
            "[2026-12-02 09:00:01] [WARN ] [Mod] older-1",
            "[2026-12-02 09:00:02] [WARN ] [Mod] older-2"
        ]);
        await File.WriteAllLinesAsync(newerFile,
        [
            "[2026-12-02 12:00:01] [WARN ] [Mod] newer-1",
            "[2026-12-02 12:00:02] [WARN ] [Mod] newer-2"
        ]);

        File.SetLastWriteTimeUtc(olderFile, new DateTime(2026, 12, 2, 9, 5, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newerFile, new DateTime(2026, 12, 2, 12, 5, 0, DateTimeKind.Utc));

        var provider = new WindowsLogsProvider(new StubAuditLog(), legacyDir, () => false, () => DateTimeOffset.UtcNow);
        LogQueryResult result = await provider.QueryAsync(new LogQueryRequest(
            Sources: [LogSourceKind.LegacyV1SessionLogs],
            MaxEntries: 2));

        Assert.True(result.IsTruncated);
        Assert.Equal(2, result.Entries.Count);
        Assert.Contains(result.Entries, e => e.Message.Contains("newer-2", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Message.Contains("newer-1", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Entries, e => e.Message.Contains("older-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueryAsync_MissingLegacyDirectoryReportsUnavailableWithoutFailing()
    {
        var provider = new WindowsLogsProvider(
            new StubAuditLog(),
            Path.Combine(_tempDir, "does-not-exist"),
            () => false,
            () => DateTimeOffset.UtcNow);

        LogQueryResult result = await provider.QueryAsync(new LogQueryRequest([LogSourceKind.LegacyV1SessionLogs]));

        LogSourceStatus status = Assert.Single(result.SourceStatuses);
        Assert.Equal(LogSourceAccessStatus.Unavailable, status.AccessStatus);
        Assert.Empty(result.Entries);
    }

    [WindowsIntegrationFact]
    public async Task QueryAsync_SecurityChannelHandlesStandardOrElevatedAccessGracefully()
    {
        var provider = new WindowsLogsProvider(new StubAuditLog());

        LogQueryResult result = await provider.QueryAsync(new LogQueryRequest(
            Sources: [LogSourceKind.WindowsEventSecurity],
            MaxEntries: 5));

        LogSourceStatus status = Assert.Single(result.SourceStatuses);
        Assert.Contains(status.AccessStatus, new[] { LogSourceAccessStatus.Available, LogSourceAccessStatus.AccessLimited });
        Assert.True(result.Entries.Count <= 5);
    }

    [Fact]
    public async Task QueryAsync_PreCanceledTokenThrowsOperationCanceledException()
    {
        var provider = new WindowsLogsProvider(new StubAuditLog());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.QueryAsync(new LogQueryRequest([LogSourceKind.WindowsEventSystem], MaxEntries: 10), cts.Token));
    }

    [Fact]
    public async Task WindowsLogsExportWriter_WritesValidJsonAndNeutralizedCsv_WithoutTempLeftovers()
    {
        var writer = new WindowsLogsExportWriter(() => new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var entries = new[]
        {
            new LogEntry("1", new DateTimeOffset(2026, 12, 2, 11, 59, 0, TimeSpan.Zero), LogSourceKind.WinForgeAudit, "WinForge", LogSeverity.Warning, 100, "=CMD('calc')", "Audit", "[REDACTED_USER]", true)
        };

        string jsonPath = Path.Combine(_tempDir, "nested", "export.json");
        LogExportResult jsonResult = await writer.ExportAsync(new LogExportRequest(jsonPath, LogExportFormat.Json, entries, IsTruncated: false));
        Assert.True(jsonResult.Succeeded);
        Assert.True(File.Exists(jsonPath));
        using (JsonDocument doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath)))
        {
            Assert.Equal("WinForge.LogExport", doc.RootElement.GetProperty("schemaName").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("entryCount").GetInt32());
        }

        string csvPath = Path.Combine(_tempDir, "nested", "export.csv");
        LogExportResult csvResult = await writer.ExportAsync(new LogExportRequest(csvPath, LogExportFormat.Csv, entries, IsTruncated: false));
        Assert.True(csvResult.Succeeded);
        string csvContent = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("\"'=CMD('calc')\"", csvContent, StringComparison.Ordinal);

        Assert.Empty(Directory.GetFiles(Path.Combine(_tempDir, "nested"), "*.tmp"));
    }

    [Fact]
    public async Task WindowsLogsExportWriter_DirectCallEnforcesRedactionFormatAndBounds()
    {
        var writer = new WindowsLogsExportWriter();
        string targetPath = Path.Combine(_tempDir, "direct-redacted.json");
        var unredacted = new LogEntry(
            "1",
            DateTimeOffset.UtcNow,
            LogSourceKind.WinForgeAudit,
            "DirectCaller",
            LogSeverity.Error,
            99,
            @"Bearer jwt-secret-123 user profile C:\Users\Alice Smith\notes.txt",
            UserIdentifier: "S-1-5-21-1-2-3-1001");

        LogExportResult ok = await writer.ExportAsync(new LogExportRequest(
            DestinationPath: targetPath,
            Format: LogExportFormat.Json,
            Entries: [unredacted, unredacted],
            IsTruncated: false,
            RedactUserIdentifiers: true,
            MaxExportEntries: 1));

        Assert.True(ok.Succeeded);
        Assert.Equal(1, ok.ExportedEntryCount);
        string written = await File.ReadAllTextAsync(targetPath);
        Assert.DoesNotContain("jwt-secret-123", written, StringComparison.Ordinal);
        Assert.DoesNotContain("Alice Smith", written, StringComparison.Ordinal);
        Assert.DoesNotContain("S-1-5-21-1-2-3-1001", written, StringComparison.Ordinal);

        LogExportResult badFormat = await writer.ExportAsync(new LogExportRequest(
            DestinationPath: targetPath,
            Format: (LogExportFormat)999,
            Entries: [],
            IsTruncated: false));
        Assert.False(badFormat.Succeeded);

        LogExportResult badExt = await writer.ExportAsync(new LogExportRequest(
            DestinationPath: Path.Combine(_tempDir, "wrong.exe"),
            Format: LogExportFormat.Json,
            Entries: [],
            IsTruncated: false));
        Assert.False(badExt.Succeeded);
    }

    [Fact]
    public async Task WindowsLogsExportWriter_RejectsJunctionReparse_Short83ProtectedAlias_AndCleansUpOnCancel()
    {
        var writer = new WindowsLogsExportWriter();

        // 1. Reparse-point junction parent must be refused fail-closed.
        string realDir = Path.Combine(_tempDir, "real-dir");
        string junctionDir = Path.Combine(_tempDir, "junction-dir");
        Directory.CreateDirectory(realDir);
        await CreateNtfsJunctionAsync(junctionDir, realDir);

        LogExportResult junctionResult = await writer.ExportAsync(new LogExportRequest(
            Path.Combine(junctionDir, "reparse.json"),
            LogExportFormat.Json,
            [],
            IsTruncated: false));
        Assert.False(junctionResult.Succeeded);

        // 2. Protected system directory and any 8.3 short alias for ProgramData / Program Files must be blocked.
        string protectedTarget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "winforge-blocked-test.json");
        LogExportResult protectedResult = await writer.ExportAsync(new LogExportRequest(protectedTarget, LogExportFormat.Json, [], IsTruncated: false));
        Assert.False(protectedResult.Succeeded);

        string? systemDriveRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        if (!string.IsNullOrEmpty(systemDriveRoot) && Directory.Exists(Path.Combine(systemDriveRoot, "PROGRA~1")))
        {
            string shortAliasTarget = Path.Combine(systemDriveRoot, "PROGRA~1", "winforge-83-blocked.json");
            LogExportResult shortAliasResult = await writer.ExportAsync(new LogExportRequest(shortAliasTarget, LogExportFormat.Json, [], IsTruncated: false));
            Assert.False(shortAliasResult.Succeeded);
        }

        // 3. Cancellation leaves zero .tmp artifacts.
        string cancelDir = Path.Combine(_tempDir, "cancel-dir");
        Directory.CreateDirectory(cancelDir);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.ExportAsync(new LogExportRequest(Path.Combine(cancelDir, "canceled.json"), LogExportFormat.Json, [], IsTruncated: false), cts.Token));
        Assert.Empty(Directory.GetFiles(cancelDir, "*.tmp"));

        // 4. Hardlinked target file and drive root destination must be refused fail-closed.
        string hardlinkBacking = Path.Combine(_tempDir, "backing.json");
        string hardlinkTarget = Path.Combine(_tempDir, "hardlinked-export.json");
        await File.WriteAllTextAsync(hardlinkBacking, "{}");
        await CreateNtfsHardlinkAsync(hardlinkTarget, hardlinkBacking);

        LogExportResult hardlinkResult = await writer.ExportAsync(new LogExportRequest(hardlinkTarget, LogExportFormat.Json, [], IsTruncated: false));
        Assert.False(hardlinkResult.Succeeded);

        string? windowsRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Assert.False(string.IsNullOrEmpty(windowsRoot));
        LogExportResult rootResult = await writer.ExportAsync(new LogExportRequest(
            Path.Combine(windowsRoot!, "root-export.json"),
            LogExportFormat.Json,
            [],
            IsTruncated: false));
        Assert.False(rootResult.Succeeded);
    }

    [Fact]
    public async Task QueryAsync_LegacyLogsRefusesJunctionDirectory_AndSkipsOversizedFileWithTruncatedFlag()
    {
        string realLegacyDir = Path.Combine(_tempDir, "real-legacy");
        string junctionLegacyDir = Path.Combine(_tempDir, "junction-legacy");
        Directory.CreateDirectory(realLegacyDir);
        await File.WriteAllLinesAsync(Path.Combine(realLegacyDir, "WinForge_20261203_010000.log"),
            ["[2026-12-03 01:00:00] [INFO ] [Main] inside real dir"]);
        await CreateNtfsJunctionAsync(junctionLegacyDir, realLegacyDir);

        var junctionProvider = new WindowsLogsProvider(new StubAuditLog(), junctionLegacyDir, () => false, () => DateTimeOffset.UtcNow);
        LogQueryResult junctionResult = await junctionProvider.QueryAsync(new LogQueryRequest([LogSourceKind.LegacyV1SessionLogs]));
        LogSourceStatus junctionStatus = Assert.Single(junctionResult.SourceStatuses);
        Assert.Equal(LogSourceAccessStatus.Error, junctionStatus.AccessStatus);
        Assert.Empty(junctionResult.Entries);

        // Oversized (>2 MB) legacy file is skipped and flagged IsTruncated.
        string oversizedDir = Path.Combine(_tempDir, "oversized-legacy");
        Directory.CreateDirectory(oversizedDir);
        string bigFile = Path.Combine(oversizedDir, "WinForge_20261203_020000.log");
        await File.WriteAllBytesAsync(bigFile, new byte[(2 * 1024 * 1024) + 128]);
        await File.WriteAllLinesAsync(Path.Combine(oversizedDir, "WinForge_20261203_020001.log"),
            ["[2026-12-03 02:00:01] [WARN ] [Main] valid-small-entry"]);

        var oversizedProvider = new WindowsLogsProvider(new StubAuditLog(), oversizedDir, () => false, () => DateTimeOffset.UtcNow);
        LogQueryResult oversizedResult = await oversizedProvider.QueryAsync(new LogQueryRequest([LogSourceKind.LegacyV1SessionLogs]));
        Assert.True(oversizedResult.IsTruncated);
        Assert.Contains(oversizedResult.Entries, e => e.Message.Contains("valid-small-entry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WindowsLogsExportWriter_MidWriteCancellation_DeletesTempHandleViaDisposition_AndLegacySkipsHardlinkWithWarning()
    {
        // 1. Deterministic mid-write cancellation after TryCreateUniqueFileHandle leaves zero .tmp files.
        string midCancelDir = Path.Combine(_tempDir, "mid-write-cancel");
        Directory.CreateDirectory(midCancelDir);
        using var midCts = new CancellationTokenSource();
        bool hookFired = false;
        var writer = new WindowsLogsExportWriter(
            () => DateTimeOffset.UtcNow,
            onBeforeWriteChunk: () =>
            {
                hookFired = true;
                midCts.Cancel();
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.ExportAsync(
            new LogExportRequest(
                Path.Combine(midCancelDir, "mid-cancel.json"),
                LogExportFormat.Json,
                [new LogEntry("e1", DateTimeOffset.UtcNow, LogSourceKind.WinForgeAudit, "Test", LogSeverity.Information, 1, "Entry")],
                IsTruncated: false),
            midCts.Token));
        Assert.True(hookFired);
        Assert.Empty(Directory.GetFiles(midCancelDir, "*.tmp"));
        Assert.False(File.Exists(Path.Combine(midCancelDir, "mid-cancel.json")));

        // 2. Hardlinked WinForge_*.log alongside valid log emits Warning while keeping valid entry.
        string mixedDir = Path.Combine(_tempDir, "mixed-legacy");
        Directory.CreateDirectory(mixedDir);
        string validFile = Path.Combine(mixedDir, "WinForge_20261203_030001.log");
        string backingFile = Path.Combine(_tempDir, "outside-secret-log.txt");
        string hardlinkedLog = Path.Combine(mixedDir, "WinForge_20261203_030002.log");
        await File.WriteAllLinesAsync(validFile, ["[2026-12-03 03:00:01] [WARN ] [Main] valid-entry"]);
        await File.WriteAllLinesAsync(backingFile, ["[2026-12-03 03:00:02] [WARN ] [Main] hardlink-sneak-entry"]);
        await CreateNtfsHardlinkAsync(hardlinkedLog, backingFile);

        var provider = new WindowsLogsProvider(new StubAuditLog(), mixedDir, () => false, () => DateTimeOffset.UtcNow);
        LogQueryResult mixedResult = await provider.QueryAsync(new LogQueryRequest([LogSourceKind.LegacyV1SessionLogs]));
        LogSourceStatus status = Assert.Single(mixedResult.SourceStatuses);
        Assert.Equal(LogSourceAccessStatus.Available, status.AccessStatus);
        Assert.Single(mixedResult.Entries);
        Assert.Contains("valid-entry", mixedResult.Entries[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(mixedResult.Entries, e => e.Message.Contains("hardlink-sneak-entry", StringComparison.Ordinal));
        Assert.Contains(mixedResult.Warnings, w => w.Contains("Skipped 1 unsafe", StringComparison.Ordinal));

        // 3. Create-new export writer refuses overwriting an existing regular export file cleanly.
        string existingDir = Path.Combine(_tempDir, "no-overwrite");
        Directory.CreateDirectory(existingDir);
        string existingExport = Path.Combine(existingDir, "existing.json");
        await File.WriteAllTextAsync(existingExport, "{\"preserved\":true}");
        LogExportResult overwriteRefused = await new WindowsLogsExportWriter().ExportAsync(new LogExportRequest(
            existingExport,
            LogExportFormat.Json,
            [new LogEntry("e2", DateTimeOffset.UtcNow, LogSourceKind.WinForgeAudit, "Test", LogSeverity.Information, 1, "New")],
            IsTruncated: false));
        Assert.False(overwriteRefused.Succeeded);
        Assert.Equal("{\"preserved\":true}", await File.ReadAllTextAsync(existingExport));
        Assert.Empty(Directory.GetFiles(existingDir, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowsLogsExportWriter_MismatchedDirectoryHandleLeavesBothDirectoriesUntouched(bool missingSubdirectory)
    {
        string selected = Directory.CreateDirectory(Path.Combine(_tempDir, "selected")).FullName;
        string unselected = Directory.CreateDirectory(Path.Combine(_tempDir, "unselected")).FullName;
        string destination = missingSubdirectory
            ? Path.Combine(selected, "new", "nested", "result.json")
            : Path.Combine(selected, "result.json");
        var writer = new WindowsLogsExportWriter(() => DateTimeOffset.UtcNow, openDirectory: OpenUnselected);

        LogExportResult result = await writer.ExportAsync(new LogExportRequest(destination, LogExportFormat.Json, [], false));

        Assert.False(result.Succeeded);
        Assert.Contains("does not match", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(selected));
        Assert.Empty(Directory.EnumerateFileSystemEntries(unselected));

        bool OpenUnselected(string requested, out SafeFileHandle? handle, out string path, out bool isUnsafe, out int error)
        {
            Assert.Equal(selected, requested, StringComparer.OrdinalIgnoreCase);
            return WindowsSystemHealthNative.TryOpenPinnedDirectory(
                unselected, out handle, out path, out isUnsafe, out error, forRelativeAccess: true);
        }
    }

    [Fact]
    public async Task WindowsLogsExportWriter_UsesPinnedNestedDirectoryAndPreservesLateCollision()
    {
        string selected = Directory.CreateDirectory(Path.Combine(_tempDir, "selected")).FullName;
        string nested = Path.Combine(selected, "new", "nested");
        string destination = Path.Combine(nested, "result.json");

        LogExportResult published = await new WindowsLogsExportWriter().ExportAsync(
            new LogExportRequest(destination, LogExportFormat.Json, [], false));

        Assert.True(published.Succeeded, published.ErrorMessage);
        Assert.Equal(destination, published.DestinationPath);
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFiles(selected, "*", SearchOption.AllDirectories)));

        string collision = Path.Combine(nested, "collision.json");
        var writer = new WindowsLogsExportWriter(() => DateTimeOffset.UtcNow,
            onBeforeWriteChunk: () => File.WriteAllText(collision, "late fixture output"));

        LogExportResult refused = await writer.ExportAsync(new LogExportRequest(collision, LogExportFormat.Json, [], false));

        Assert.False(refused.Succeeded);
        Assert.Contains("already exists", refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal("late fixture output", await File.ReadAllTextAsync(collision));
        Assert.Empty(Directory.EnumerateFiles(selected, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowsLogsExportWriter_MaskedSecurityLogonOmitsEveryAccountAndDomainInJsonAndCsv(bool canFormat)
    {
        using var record = new SecurityLogonRecord(canFormat);
        const LogSourceKind source = LogSourceKind.WindowsEventSecurity;
        var query = new LogQueryRequest([source], RedactSensitiveFields: true);
        LogEntry raw = Assert.IsType<LogEntry>(WindowsLogsProvider.PrepareEventEntry(record, source, "Security", query));
        Assert.All(SecurityLogonRecord.Accounts, account => Assert.Contains(account, raw.Message, StringComparison.Ordinal));
        Assert.All(SecurityLogonRecord.Domains, domain => Assert.Contains(domain, raw.Message, StringComparison.Ordinal));

        LogQueryRequest maskedQuery = query with { RedactUserIdentifiers = true };
        LogEntry masked = Assert.IsType<LogEntry>(WindowsLogsProvider.PrepareEventEntry(
            record, source, "Security", maskedQuery with { SearchText = "logon type 9" }));
        Assert.Equal(4624, masked.EventId);
        Assert.True(masked.WasRedacted);
        Assert.Equal("[REDACTED_USER]", masked.UserIdentifier);
        Assert.Contains("Outbound account and domain", masked.Message, StringComparison.Ordinal);
        foreach (string selectedValue in SecurityLogonRecord.Accounts.Concat(SecurityLogonRecord.Domains))
        {
            Assert.Null(WindowsLogsProvider.PrepareEventEntry(record, source, "Security", maskedQuery with { SearchText = selectedValue }));
            Assert.NotNull(WindowsLogsProvider.PrepareEventEntry(record, source, "Security", query with { SearchText = selectedValue }));
        }

        var writer = new WindowsLogsExportWriter();
        foreach (LogExportFormat format in new[] { LogExportFormat.Json, LogExportFormat.Csv })
        {
            string extension = format.ToString().ToLowerInvariant();
            string maskedPath = Path.Combine(_tempDir, $"masked.{extension}");
            string rawPath = Path.Combine(_tempDir, $"raw.{extension}");
            LogExportResult redacted = await writer.ExportAsync(new LogExportRequest(maskedPath, format, [raw], false, true));
            LogExportResult unredacted = await writer.ExportAsync(new LogExportRequest(rawPath, format, [raw], false, false));
            Assert.True(redacted.Succeeded, redacted.ErrorMessage);
            Assert.True(unredacted.Succeeded, unredacted.ErrorMessage);
            Assert.True(redacted.RedactedUserIdentifiers);
            Assert.False(unredacted.RedactedUserIdentifiers);

            string maskedContent = await File.ReadAllTextAsync(maskedPath);
            string rawContent = await File.ReadAllTextAsync(rawPath);
            Assert.All(SecurityLogonRecord.Accounts, account =>
            {
                Assert.DoesNotContain(account, maskedContent, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(account, rawContent, StringComparison.Ordinal);
            });
            Assert.All(SecurityLogonRecord.Domains, domain =>
            {
                Assert.DoesNotContain(domain, maskedContent, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(domain, rawContent, StringComparison.Ordinal);
            });
            Assert.DoesNotContain(raw.UserIdentifier!, maskedContent, StringComparison.Ordinal);
            Assert.Contains(raw.UserIdentifier!, rawContent, StringComparison.Ordinal);
            Assert.Contains("Successful logon (logon type 9)", maskedContent, StringComparison.Ordinal);

            if (format == LogExportFormat.Json)
            {
                using JsonDocument maskedJson = JsonDocument.Parse(maskedContent);
                using JsonDocument rawJson = JsonDocument.Parse(rawContent);
                Assert.True(maskedJson.RootElement.GetProperty("redactedUserIdentifiers").GetBoolean());
                Assert.False(rawJson.RootElement.GetProperty("redactedUserIdentifiers").GetBoolean());
                JsonElement entry = maskedJson.RootElement.GetProperty("entries")[0];
                Assert.Equal("[REDACTED_USER]", entry.GetProperty("userIdentifier").GetString());
                Assert.True(entry.GetProperty("wasRedacted").GetBoolean());
            }
        }
    }

    private sealed class SecurityLogonRecord(bool canFormat) : EventRecord
    {
        public static readonly string[] Accounts = ["subject-fixture-user", "target-fixture-user", "outbound-fixture-user"];
        public static readonly string[] Domains = ["SUBJECT-FIXTURE-DOMAIN", "TARGET-FIXTURE-DOMAIN", "OUTBOUND-FIXTURE-DOMAIN"];

        public override int Id => 4624;
        public override byte? Version => 2;
        public override byte? Level => 0;
        public override int? Task => 12544;
        public override short? Opcode => null;
        public override long? Keywords => null;
        public override long? RecordId => 17;
        public override string ProviderName => "Microsoft-Windows-Security-Auditing";
        public override Guid? ProviderId => null;
        public override string LogName => "Security";
        public override int? ProcessId => null;
        public override int? ThreadId => null;
        public override string MachineName => "Fixture";
        public override SecurityIdentifier UserId => new("S-1-5-21-10-20-30-1000");
        public override DateTime? TimeCreated => new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        public override Guid? ActivityId => null;
        public override Guid? RelatedActivityId => null;
        public override int? Qualifiers => null;
        public override string LevelDisplayName => string.Empty;
        public override string OpcodeDisplayName => string.Empty;
        public override string TaskDisplayName => "Logon";
        public override IEnumerable<string> KeywordsDisplayNames => [];
        public override EventBookmark Bookmark => null!;

        // EventProperty has an internal constructor. Fixture values exercise the real raw fallback.
        public override IList<EventProperty> Properties => Accounts.Concat(Domains).Select(value =>
            (EventProperty)Activator.CreateInstance(typeof(EventProperty), BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, args: [value], culture: null)!).ToArray();

        public override string FormatDescription() => canFormat
            ? $"Hesap adı ve etki alanı {Accounts[0]} {Domains[0]}, {Accounts[1]} {Domains[1]}, {Accounts[2]} {Domains[2]}"
            : string.Empty;

        public override string FormatDescription(IEnumerable<object> values) => FormatDescription();

        public override string ToXml() => $"""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="SubjectUserSid">{UserId.Value}</Data>
                <Data Name="TargetDomainName">{Domains[1]}</Data>
                <Data Name="SubjectUserName">{Accounts[0]}</Data>
                <Data Name="SubjectDomainName">{Domains[0]}</Data>
                <Data Name="LogonType">9</Data>
                <Data Name="TargetUserName">{Accounts[1]}</Data>
                <Data Name="TargetOutboundDomainName">{Domains[2]}</Data>
                <Data Name="TargetOutboundUserName">{Accounts[2]}</Data>
              </EventData>
            </Event>
            """;
    }

    private async Task CreateNtfsJunctionAsync(string junctionPath, string targetDir)
    {
        await RunMklinkAsync("/J", junctionPath, targetDir);
        Assert.True(Directory.Exists(junctionPath));
        Assert.True((File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0);
    }

    private Task CreateNtfsHardlinkAsync(string linkPath, string existingFile) =>
        RunMklinkAsync("/H", linkPath, existingFile);

    private async Task RunMklinkAsync(string flag, string linkPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            WorkingDirectory = _tempDir,
            ArgumentList = { "/c", "mklink", flag, linkPath, targetPath },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await proc.WaitForExitAsync(waitCts.Token);
        await Task.WhenAll(stdoutTask, stderrTask);
        string stderr = await stderrTask;
        Assert.True(proc.ExitCode == 0, $"mklink {flag} failed ({proc.ExitCode}): {stderr}");
    }

    private sealed class StubAuditLog : IOperationAuditLog
    {
        private readonly List<LogEntry> _entries = [];

        public void Record(LogSeverity severity, string category, string providerName, string message, int? eventId = null) =>
            _entries.Insert(0, new LogEntry($"stub-{_entries.Count + 1}", DateTimeOffset.UtcNow, LogSourceKind.WinForgeAudit, providerName, severity, eventId, message, category));

        public IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 500) =>
            _entries.Take(maxCount).ToArray();
    }
}
