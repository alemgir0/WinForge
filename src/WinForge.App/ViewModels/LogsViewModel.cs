using System.Globalization;
using WinForge.App.Presentation;
using WinForge.Core.Logs;
using WinForge.Modules.Logs;

namespace WinForge.App.ViewModels;

public sealed record LogSourceFilterOption(string Label, IReadOnlyList<LogSourceKind> Sources);
public sealed record LogSeverityFilterOption(string Label, LogSeverity? MinimumSeverity);
public sealed record LogTimeWindowOption(string Label, TimeSpan? LookbackWindow);

public sealed class LogsViewModel : ObservableObject
{
    private readonly LogsQueryService _queryService;
    private readonly LogsExportService _exportService;
    private readonly Func<LogExportFormat, string?> _selectExportPath;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    private CancellationTokenSource? _queryCts;
    private LogQueryResult? _lastResult;
    private IReadOnlyList<LogEntry> _entries = [];
    private IReadOnlyList<LogSourceStatus> _sourceStatuses = [];

    private LogSourceFilterOption _selectedSourceFilter;
    private LogSeverityFilterOption _selectedSeverityFilter;
    private LogTimeWindowOption _selectedTimeWindow;
    private string _searchText = string.Empty;
    private string _eventIdText = string.Empty;
    private int _maxEntries = LogsQueryService.DefaultMaxEntries;
    private bool _redactUserIdentifiersOnExport = true;

    private bool _isLoading;
    private bool _isExporting;
    private string? _errorMessage;
    private string _statusMessage = "Query WinForge audit logs, Windows Event Logs, or legacy v1 session logs.";
    private string? _lastExportSummary;

    public LogsViewModel(
        LogsQueryService queryService,
        LogsExportService exportService,
        Func<LogExportFormat, string?>? selectExportPath = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _selectExportPath = selectExportPath ?? ShowDefaultSaveFileDialog;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);

        _selectedSourceFilter = SourceFilterOptions[0];
        _selectedSeverityFilter = SeverityFilterOptions[0];
        _selectedTimeWindow = TimeWindowOptions[1];

        QueryCommand = new AsyncRelayCommand(() => LoadAsync(), () => !IsLoading && !IsExporting);
        CancelCommand = new RelayCommand(_ => CancelQuery(), _ => IsLoading);
        ClearFiltersCommand = new RelayCommand(_ => ClearFilters(), _ => !IsLoading && !IsExporting);
        ExportJsonCommand = new AsyncRelayCommand(() => ExportAsync(LogExportFormat.Json), () => CanExport);
        ExportCsvCommand = new AsyncRelayCommand(() => ExportAsync(LogExportFormat.Csv), () => CanExport);
    }

    public IReadOnlyList<LogSourceFilterOption> SourceFilterOptions { get; } =
    [
        new("All Standard Sources",
        [
            LogSourceKind.WinForgeAudit,
            LogSourceKind.WindowsEventSystem,
            LogSourceKind.WindowsEventApplication,
            LogSourceKind.WindowsEventPrintService,
            LogSourceKind.WindowsEventWindowsUpdate,
            LogSourceKind.LegacyV1SessionLogs
        ]),
        new("WinForge Audit", [LogSourceKind.WinForgeAudit]),
        new("Windows System", [LogSourceKind.WindowsEventSystem]),
        new("Windows Application", [LogSourceKind.WindowsEventApplication]),
        new("PrintService Operational", [LogSourceKind.WindowsEventPrintService]),
        new("Windows Update Operational", [LogSourceKind.WindowsEventWindowsUpdate]),
        new("Security (Admin)", [LogSourceKind.WindowsEventSecurity]),
        new("Legacy v1 Session Logs", [LogSourceKind.LegacyV1SessionLogs])
    ];

    public IReadOnlyList<LogSeverityFilterOption> SeverityFilterOptions { get; } =
    [
        new("All severities", null),
        new("Information+", LogSeverity.Information),
        new("Warning+", LogSeverity.Warning),
        new("Error+", LogSeverity.Error),
        new("Critical only", LogSeverity.Critical)
    ];

    public IReadOnlyList<LogTimeWindowOption> TimeWindowOptions { get; } =
    [
        new("Last 1 hour", TimeSpan.FromHours(1)),
        new("Last 24 hours", TimeSpan.FromHours(24)),
        new("Last 7 days", TimeSpan.FromDays(7)),
        new("Last 30 days", TimeSpan.FromDays(30)),
        new("All time", null)
    ];

    public AsyncRelayCommand QueryCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public AsyncRelayCommand ExportJsonCommand { get; }
    public AsyncRelayCommand ExportCsvCommand { get; }

    public IReadOnlyList<LogEntry> Entries
    {
        get => _entries;
        private set => SetField(ref _entries, value);
    }

    public IReadOnlyList<LogSourceStatus> SourceStatuses
    {
        get => _sourceStatuses;
        private set => SetField(ref _sourceStatuses, value);
    }

    public LogSourceFilterOption SelectedSourceFilter
    {
        get => _selectedSourceFilter;
        set
        {
            if (value is not null)
                SetField(ref _selectedSourceFilter, value);
        }
    }

    public LogSeverityFilterOption SelectedSeverityFilter
    {
        get => _selectedSeverityFilter;
        set
        {
            if (value is not null)
                SetField(ref _selectedSeverityFilter, value);
        }
    }

    public LogTimeWindowOption SelectedTimeWindow
    {
        get => _selectedTimeWindow;
        set
        {
            if (value is not null)
                SetField(ref _selectedTimeWindow, value);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set => SetField(ref _searchText, value ?? string.Empty);
    }

    public string EventIdText
    {
        get => _eventIdText;
        set => SetField(ref _eventIdText, value ?? string.Empty);
    }

    public int MaxEntries
    {
        get => _maxEntries;
        set => SetField(ref _maxEntries, Math.Clamp(value, 1, LogsQueryService.HardMaxEntries));
    }

    public bool RedactUserIdentifiersOnExport
    {
        get => _redactUserIdentifiersOnExport;
        set => SetField(ref _redactUserIdentifiersOnExport, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetField(ref _isLoading, value);
    }

    public bool IsExporting
    {
        get => _isExporting;
        private set => SetField(ref _isExporting, value);
    }

    public bool HasQueried => _lastResult is not null;
    public bool IsEmpty => !IsLoading && HasQueried && Entries.Count == 0 && !HasError;
    public bool IsTruncated => _lastResult?.IsTruncated == true;
    public bool HasAccessLimitedSource => !IsLoading && SourceStatuses.Any(s => s.AccessStatus == LogSourceAccessStatus.AccessLimited);
    public bool HasDiagnosticWarning => !IsLoading && SourceStatuses.Any(s => s.AccessStatus is LogSourceAccessStatus.Error or LogSourceAccessStatus.Unavailable);
    public bool HasWarning => !IsLoading && _lastResult is { Warnings.Count: > 0 };
    public bool HasAdditionalWarning => !IsLoading && !string.IsNullOrWhiteSpace(AdditionalWarningMessage);
    public bool HasError => !IsLoading && !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool CanExport => !IsLoading && !IsExporting && Entries.Count > 0;

    public string TruncatedBannerText =>
        $"Results truncated at {Entries.Count} entry limit. Refine time range or filters to narrow results.";

    public string AccessLimitedSummary
    {
        get
        {
            LogSourceStatus[] limited = SourceStatuses
                .Where(s => s.AccessStatus == LogSourceAccessStatus.AccessLimited)
                .ToArray();
            if (limited.Length == 0)
                return string.Empty;

            return string.Join(" | ", limited.Select(s => $"{s.DisplayName}: {s.DiagnosticMessage ?? "Access limited"}"));
        }
    }

    public string DiagnosticWarningMessage
    {
        get
        {
            LogSourceStatus[] issues = SourceStatuses
                .Where(s => s.AccessStatus is LogSourceAccessStatus.Error or LogSourceAccessStatus.Unavailable)
                .ToArray();
            if (issues.Length == 0)
                return string.Empty;

            return string.Join(" | ", issues.Select(s => $"{s.DisplayName} ({s.AccessStatus}): {s.DiagnosticMessage ?? "Unavailable"}"));
        }
    }

    public string WarningMessage => _lastResult is { Warnings.Count: > 0 }
        ? string.Join(" | ", _lastResult.Warnings)
        : string.Empty;

    public string AdditionalWarningMessage
    {
        get
        {
            if (_lastResult is null)
                return string.Empty;

            var renderedPrefixes = SourceStatuses
                .Where(s => s.AccessStatus != LogSourceAccessStatus.Available && !string.IsNullOrWhiteSpace(s.DiagnosticMessage))
                .Select(s => $"{s.DisplayName}: {s.DiagnosticMessage}")
                .ToHashSet(StringComparer.Ordinal);

            string[] extra = _lastResult.Warnings
                .Where(w => !string.IsNullOrWhiteSpace(w) && !renderedPrefixes.Contains(w))
                .Concat(SourceStatuses
                    .Where(s => s.AccessStatus == LogSourceAccessStatus.Available && !string.IsNullOrWhiteSpace(s.DiagnosticMessage))
                    .Select(s => $"{s.DisplayName}: {s.DiagnosticMessage}"))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            return extra.Length == 0 ? string.Empty : string.Join(" | ", extra);
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetField(ref _errorMessage, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetField(ref _statusMessage, value);
    }

    public string? LastExportSummary
    {
        get => _lastExportSummary;
        private set => SetField(ref _lastExportSummary, value);
    }

    public bool HasLastExportSummary => !string.IsNullOrWhiteSpace(LastExportSummary);

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading || IsExporting)
            return;

        int? parsedEventId = null;
        if (!string.IsNullOrWhiteSpace(EventIdText))
        {
            if (!int.TryParse(EventIdText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 0)
            {
                ErrorMessage = "Event ID filter must be a non-negative integer.";
                StatusMessage = "Invalid Event ID filter.";
                NotifyState();
                return;
            }

            parsedEventId = parsed;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _queryCts = cts;
        IsLoading = true;
        ErrorMessage = null;
        StatusMessage = "Querying log sources…";
        NotifyState();

        try
        {
            DateTimeOffset? sinceUtc = SelectedTimeWindow.LookbackWindow.HasValue
                ? _utcNowProvider().Subtract(SelectedTimeWindow.LookbackWindow.Value)
                : null;

            var request = new LogQueryRequest(
                Sources: SelectedSourceFilter.Sources,
                MinimumSeverity: SelectedSeverityFilter.MinimumSeverity,
                SinceUtc: sinceUtc,
                SearchText: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
                EventIdFilter: parsedEventId,
                MaxEntries: MaxEntries,
                RedactSensitiveFields: true,
                RedactUserIdentifiers: false);

            LogQueryResult result = await _queryService.QueryAsync(request, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            _lastResult = result;
            Entries = result.Entries;
            SourceStatuses = result.SourceStatuses;
            StatusMessage = $"Loaded {result.Entries.Count} log entry/entries (scanned {result.TotalScanned}) at {result.QueriedAtUtc:HH:mm:ss} UTC.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Log query cancelled.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to query logs.";
        }
        finally
        {
            _queryCts = null;
            IsLoading = false;
            NotifyState();
        }
    }

    public async Task<LogExportResult?> ExportAsync(LogExportFormat format, CancellationToken cancellationToken = default)
    {
        if (IsLoading || IsExporting || Entries.Count == 0)
            return null;

        string? destinationPath = _selectExportPath(format);
        if (string.IsNullOrWhiteSpace(destinationPath))
            return null;

        IsExporting = true;
        ErrorMessage = null;
        StatusMessage = $"Exporting {Entries.Count} redacted log entry/entries as {format}…";
        NotifyState();

        try
        {
            var request = new LogExportRequest(
                DestinationPath: destinationPath,
                Format: format,
                Entries: Entries,
                IsTruncated: IsTruncated,
                RedactUserIdentifiers: RedactUserIdentifiersOnExport);

            LogExportResult result = await _exportService.ExportAsync(request, cancellationToken);
            if (result.Succeeded)
            {
                LastExportSummary = $"Exported {result.ExportedEntryCount} entry/entries to '{result.DestinationPath}' ({result.BytesWritten} bytes).";
                StatusMessage = LastExportSummary;
            }
            else
            {
                ErrorMessage = result.ErrorMessage ?? "Export failed.";
                StatusMessage = $"Export failed: {ErrorMessage}";
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Log export cancelled.";
            return null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Log export failed unexpectedly.";
            return null;
        }
        finally
        {
            IsExporting = false;
            NotifyState();
        }
    }

    public void ClearFilters()
    {
        SelectedSourceFilter = SourceFilterOptions[0];
        SelectedSeverityFilter = SeverityFilterOptions[0];
        SelectedTimeWindow = TimeWindowOptions[1];
        SearchText = string.Empty;
        EventIdText = string.Empty;
        MaxEntries = LogsQueryService.DefaultMaxEntries;
        ErrorMessage = null;
        NotifyState();
    }

    public void CancelQuery() => _queryCts?.Cancel();

    public void CancelReadOnlyOperations() => _queryCts?.Cancel();

    private void NotifyState()
    {
        foreach (string prop in new[]
        {
            nameof(HasQueried), nameof(IsEmpty), nameof(IsTruncated), nameof(TruncatedBannerText),
            nameof(HasAccessLimitedSource), nameof(AccessLimitedSummary),
            nameof(HasDiagnosticWarning), nameof(DiagnosticWarningMessage),
            nameof(HasWarning), nameof(WarningMessage), nameof(HasAdditionalWarning), nameof(AdditionalWarningMessage), nameof(HasError), nameof(CanExport), nameof(HasLastExportSummary)
        })
        {
            OnPropertyChanged(prop);
        }

        QueryCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        ClearFiltersCommand.RaiseCanExecuteChanged();
        ExportJsonCommand.RaiseCanExecuteChanged();
        ExportCsvCommand.RaiseCanExecuteChanged();
    }

    private static string? ShowDefaultSaveFileDialog(LogExportFormat format)
    {
        string ext = format == LogExportFormat.Json ? ".json" : ".csv";
        string filter = format == LogExportFormat.Json
            ? "JSON Log Export (*.json)|*.json"
            : "CSV Log Export (*.csv)|*.csv";

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"Export Redacted WinForge Logs ({format})",
            Filter = filter,
            DefaultExt = ext,
            AddExtension = true,
            FileName = $"WinForge_Logs_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}{ext}"
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
