using WinForge.Core.Logs;

namespace WinForge.Modules.Logs;

public sealed class LogsQueryService
{
    public const int DefaultMaxEntries = 500;
    public const int HardMaxEntries = 2000;

    private static readonly LogSourceKind[] DefaultSources =
    [
        LogSourceKind.WinForgeAudit,
        LogSourceKind.WindowsEventSystem,
        LogSourceKind.WindowsEventApplication
    ];

    private readonly ILogsProvider _provider;

    public LogsQueryService(ILogsProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public IReadOnlyList<LogSourceDescriptor> GetAvailableSources() => _provider.GetAvailableSources();

    public async Task<LogQueryResult> QueryAsync(
        LogQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<LogSourceKind> sources = request.Sources is { Count: > 0 }
            ? request.Sources.Distinct().ToArray()
            : DefaultSources;

        int boundedMax = request.MaxEntries <= 0
            ? DefaultMaxEntries
            : Math.Clamp(request.MaxEntries, 1, HardMaxEntries);

        DateTimeOffset? sinceUtc = request.SinceUtc?.ToUniversalTime();
        DateTimeOffset? untilUtc = request.UntilUtc?.ToUniversalTime();
        if (sinceUtc.HasValue && untilUtc.HasValue && sinceUtc.Value > untilUtc.Value)
            (sinceUtc, untilUtc) = (untilUtc, sinceUtc);

        string? normalizedSearch = string.IsNullOrWhiteSpace(request.SearchText)
            ? null
            : request.SearchText.Trim();

        var normalizedRequest = request with
        {
            Sources = sources,
            SinceUtc = sinceUtc,
            UntilUtc = untilUtc,
            SearchText = normalizedSearch,
            MaxEntries = boundedMax
        };

        LogQueryResult raw = await _provider.QueryAsync(normalizedRequest, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (!normalizedRequest.RedactSensitiveFields && !normalizedRequest.RedactUserIdentifiers)
            return raw;

        IReadOnlyList<LogEntry> redactedEntries = raw.Entries
            .Select(e => LogSensitiveDataRedactor.RedactEntry(
                e,
                normalizedRequest.RedactSensitiveFields,
                normalizedRequest.RedactUserIdentifiers))
            .ToArray();

        return raw with { Entries = redactedEntries };
    }
}
