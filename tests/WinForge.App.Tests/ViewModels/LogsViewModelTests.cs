using System.IO;
using WinForge.App.ViewModels;
using WinForge.Core.Logs;
using WinForge.Modules.Logs;

namespace WinForge.App.Tests.ViewModels;

public sealed class LogsViewModelTests
{
    [Fact]
    public async Task LoadAsync_PopulatesEntriesTruncationAndAccessLimitedBanners()
    {
        var provider = new FakeLogsProvider(_ => new LogQueryResult(
            Entries: [new("e1", DateTimeOffset.UtcNow, LogSourceKind.WindowsEventSystem, "Print", LogSeverity.Warning, 50, "Test log message")],
            SourceStatuses: [new(LogSourceKind.WindowsEventSecurity, "Windows Event Log: Security", LogSourceAccessStatus.AccessLimited, 0, false, "Admin required")],
            IsTruncated: true,
            TotalScanned: 200,
            IsElevated: false,
            QueriedAtUtc: DateTimeOffset.UtcNow,
            Warnings: ["Access limited"]));

        var vm = new LogsViewModel(new LogsQueryService(provider), new LogsExportService(new FakeExportWriter()));
        await vm.LoadAsync();

        Assert.True(vm.HasQueried);
        Assert.Single(vm.Entries);
        Assert.True(vm.IsTruncated);
        Assert.True(vm.HasAccessLimitedSource);
        Assert.Contains("Admin required", vm.AccessLimitedSummary, StringComparison.Ordinal);
        Assert.False(vm.IsEmpty);
        Assert.True(vm.CanExport);
    }

    [Fact]
    public async Task LoadAsync_EmptyResultsSetsIsEmpty()
    {
        var provider = new FakeLogsProvider(_ => new LogQueryResult([], [], false, 0, false, DateTimeOffset.UtcNow, []));
        var vm = new LogsViewModel(new LogsQueryService(provider), new LogsExportService(new FakeExportWriter()));

        await vm.LoadAsync();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.CanExport);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task LoadAsync_RejectsInvalidEventIdFilterBeforeQuerying()
    {
        bool queried = false;
        var provider = new FakeLogsProvider(_ =>
        {
            queried = true;
            return new LogQueryResult([], [], false, 0, false, DateTimeOffset.UtcNow, []);
        });

        var vm = new LogsViewModel(new LogsQueryService(provider), new LogsExportService(new FakeExportWriter()))
        {
            EventIdText = "not-a-number"
        };

        await vm.LoadAsync();

        Assert.False(queried);
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task CancelQuery_StopsInFlightQueryCleanlyWithoutError()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeLogsProvider(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new LogQueryResult([], [], false, 0, false, DateTimeOffset.UtcNow, []);
        });

        var vm = new LogsViewModel(new LogsQueryService(provider), new LogsExportService(new FakeExportWriter()));
        Task loadTask = vm.LoadAsync();
        await started.Task;

        Assert.True(vm.IsLoading);
        Assert.False(vm.QueryCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null));

        vm.CancelCommand.Execute(null);
        await loadTask;

        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Equal("Log query cancelled.", vm.StatusMessage);
    }

    [Fact]
    public async Task ExportAsync_CallsExportWriterWhenPathSelected_AndHandlesUserCancel()
    {
        string? selectedPath = null;
        string expectedPath = Path.Combine(Path.GetTempPath(), "vm-export-test.json");
        var provider = new FakeLogsProvider(_ => new LogQueryResult(
            Entries: [new("e1", DateTimeOffset.UtcNow, LogSourceKind.WinForgeAudit, "App", LogSeverity.Information, 1, "Message")],
            SourceStatuses: [],
            IsTruncated: false,
            TotalScanned: 1,
            IsElevated: false,
            QueriedAtUtc: DateTimeOffset.UtcNow,
            Warnings: []));

        var writer = new FakeExportWriter();
        var vm = new LogsViewModel(
            new LogsQueryService(provider),
            new LogsExportService(writer),
            selectExportPath: _ => selectedPath);

        await vm.LoadAsync();

        // User cancelled file save dialog
        LogExportResult? skipped = await vm.ExportAsync(LogExportFormat.Json);
        Assert.Null(skipped);
        Assert.Null(writer.LastRequest);

        // User selected path
        selectedPath = expectedPath;
        LogExportResult? exported = await vm.ExportAsync(LogExportFormat.Json);
        Assert.NotNull(exported);
        Assert.True(exported!.Succeeded);
        Assert.True(vm.HasLastExportSummary);
        Assert.Equal(Path.GetFullPath(expectedPath), writer.LastRequest!.DestinationPath);
    }

    [Fact]
    public async Task LoadAsync_SurfacesDiagnosticWarningsForErrorAndUnavailableSources_AndClearFiltersResetsState()
    {
        var provider = new FakeLogsProvider(_ => new LogQueryResult(
            Entries: [new("e1", DateTimeOffset.UtcNow, LogSourceKind.WinForgeAudit, "App", LogSeverity.Information, 1, "Message")],
            SourceStatuses:
            [
                new(LogSourceKind.WindowsEventPrintService, "PrintService", LogSourceAccessStatus.Unavailable, 0, false, "Channel disabled"),
                new(LogSourceKind.WindowsEventSystem, "System", LogSourceAccessStatus.Error, 0, false, "Reader fault")
            ],
            IsTruncated: false,
            TotalScanned: 1,
            IsElevated: false,
            QueriedAtUtc: DateTimeOffset.UtcNow,
            Warnings: ["PrintService: Channel disabled", "System: Reader fault"]));

        var writer = new FakeExportWriter { FailNext = true };
        var vm = new LogsViewModel(
            new LogsQueryService(provider),
            new LogsExportService(writer),
            selectExportPath: _ => Path.Combine(Path.GetTempPath(), "fail-export.json"))
        {
            SearchText = "spooler",
            EventIdText = "123",
            SelectedSeverityFilter = new LogSeverityFilterOption("Critical only", LogSeverity.Critical)
        };

        await vm.LoadAsync();
        Assert.True(vm.HasDiagnosticWarning);
        Assert.Contains("Channel disabled", vm.DiagnosticWarningMessage, StringComparison.Ordinal);
        Assert.Contains("Reader fault", vm.DiagnosticWarningMessage, StringComparison.Ordinal);

        LogExportResult? failedExport = await vm.ExportAsync(LogExportFormat.Json);
        Assert.NotNull(failedExport);
        Assert.False(failedExport!.Succeeded);
        Assert.True(vm.HasError);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Equal(string.Empty, vm.EventIdText);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task CancelReadOnlyOperations_CancelsQuerySafelyWhenIdleOrRunning()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeLogsProvider(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new LogQueryResult([], [], false, 0, false, DateTimeOffset.UtcNow, []);
        });

        var vm = new LogsViewModel(new LogsQueryService(provider), new LogsExportService(new FakeExportWriter()));
        vm.CancelReadOnlyOperations(); // No-op when idle.

        Task loadTask = vm.LoadAsync();
        await started.Task;
        vm.CancelReadOnlyOperations();
        await loadTask;

        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Equal("Log query cancelled.", vm.StatusMessage);
    }

    [Fact]
    public async Task LoadAsync_AvailableSourceWithWarningSurfacesWarningBannerProperties()
    {
        var provider = new FakeLogsProvider(_ => new LogQueryResult(
            Entries: [new("e1", DateTimeOffset.UtcNow, LogSourceKind.LegacyV1SessionLogs, "Main", LogSeverity.Warning, null, "ok")],
            SourceStatuses: [new(LogSourceKind.LegacyV1SessionLogs, "Legacy v1 Session Logs", LogSourceAccessStatus.Available, 1, false, "Skipped 1 unsafe or symlinked legacy log file(s).")],
            IsTruncated: false,
            TotalScanned: 1,
            IsElevated: false,
            QueriedAtUtc: DateTimeOffset.UtcNow,
            Warnings: ["Legacy v1 Session Logs: Skipped 1 unsafe or symlinked legacy log file(s)."]));

        var vm = new LogsViewModel(new LogsQueryService(provider), new LogsExportService(new FakeExportWriter()));
        await vm.LoadAsync();

        Assert.True(vm.HasWarning);
        Assert.Contains("Skipped 1 unsafe", vm.WarningMessage, StringComparison.Ordinal);
        Assert.True(vm.HasAdditionalWarning);
        Assert.Contains("Skipped 1 unsafe", vm.AdditionalWarningMessage, StringComparison.Ordinal);
        Assert.False(vm.HasDiagnosticWarning);
    }

    private sealed class FakeLogsProvider : ILogsProvider
    {
        private readonly Func<LogQueryRequest, CancellationToken, Task<LogQueryResult>> _handler;

        public FakeLogsProvider(Func<LogQueryRequest, LogQueryResult> syncHandler)
            : this((req, _) => Task.FromResult(syncHandler(req)))
        {
        }

        public FakeLogsProvider(Func<LogQueryRequest, CancellationToken, Task<LogQueryResult>> asyncHandler)
        {
            _handler = asyncHandler;
        }

        public IReadOnlyList<LogSourceDescriptor> GetAvailableSources() => [];

        public Task<LogQueryResult> QueryAsync(LogQueryRequest request, CancellationToken cancellationToken = default) =>
            _handler(request, cancellationToken);
    }

    private sealed class FakeExportWriter : ILogsExportWriter
    {
        public LogExportRequest? LastRequest { get; private set; }
        public bool FailNext { get; set; }

        public Task<LogExportResult> ExportAsync(LogExportRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            if (FailNext)
                return Task.FromResult(new LogExportResult(false, request.DestinationPath, request.Format, 0, 0, true, request.RedactUserIdentifiers, "Disk full"));

            return Task.FromResult(new LogExportResult(true, request.DestinationPath, request.Format, request.Entries.Count, 42, true, request.RedactUserIdentifiers));
        }
    }
}
