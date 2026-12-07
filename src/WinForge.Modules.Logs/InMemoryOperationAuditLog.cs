using WinForge.Core.Logs;

namespace WinForge.Modules.Logs;

/// <summary>
/// Thread-safe bounded ring buffer holding structured WinForge v2 operation audit records.
/// Automatically scrubs known secret patterns before storage.
/// </summary>
public sealed class InMemoryOperationAuditLog : IOperationAuditLog
{
    public const int DefaultCapacity = 1000;

    private readonly int _capacity;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly LinkedList<LogEntry> _entries = new();
    private readonly Lock _sync = new();
    private long _sequence;

    public InMemoryOperationAuditLog(
        int capacity = DefaultCapacity,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 1.");

        _capacity = capacity;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public void Record(
        LogSeverity severity,
        string category,
        string providerName,
        string message,
        int? eventId = null)
    {
        string safeProvider = LogSensitiveDataRedactor.RedactText(
            string.IsNullOrWhiteSpace(providerName) ? "WinForge" : providerName.Trim(),
            redactUserIdentifiers: false,
            out bool providerRedacted);
        string safeCategory = LogSensitiveDataRedactor.RedactText(
            string.IsNullOrWhiteSpace(category) ? "Operation" : category.Trim(),
            redactUserIdentifiers: false,
            out bool categoryRedacted);
        string safeMessage = LogSensitiveDataRedactor.RedactText(
            message ?? string.Empty,
            redactUserIdentifiers: false,
            out bool messageRedacted);
        bool wasRedacted = providerRedacted || categoryRedacted || messageRedacted;

        lock (_sync)
        {
            long id = ++_sequence;
            var entry = new LogEntry(
                EntryId: $"audit-{id}",
                TimestampUtc: _utcNowProvider(),
                Source: LogSourceKind.WinForgeAudit,
                ProviderName: safeProvider,
                Severity: severity,
                EventId: eventId,
                Message: safeMessage,
                Category: safeCategory,
                UserIdentifier: null,
                WasRedacted: wasRedacted);

            _entries.AddFirst(entry);
            while (_entries.Count > _capacity)
                _entries.RemoveLast();
        }
    }

    public IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 500)
    {
        int bounded = Math.Clamp(maxCount, 1, _capacity);
        lock (_sync)
        {
            return _entries.Take(bounded).ToArray();
        }
    }
}
