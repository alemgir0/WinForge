using WinForge.Core.SystemHealth;

namespace WinForge.Modules.SystemHealth;

public sealed class SystemInventoryService
{
    private readonly ISystemInventoryProvider _provider;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public SystemInventoryService(
        ISystemInventoryProvider provider,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await _provider.CollectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SystemInventorySnapshot(
                MachineName: Environment.MachineName,
                OsDescription: "Unavailable",
                OsBuildNumber: 0,
                OsEdition: "Unknown",
                Architecture: "Unknown",
                ProcessorName: "Unknown",
                LogicalProcessorCount: 0,
                TotalMemoryBytes: 0,
                AvailableMemoryBytes: 0,
                Uptime: TimeSpan.Zero,
                IsAdministrator: false,
                Volumes: [],
                KeyServices: [],
                IsPartial: true,
                Diagnostics: [new SystemInventoryDiagnostic("InventoryCollectionFailed", $"Failed to collect system inventory: {ex.Message}", null, ex.HResult)],
                CollectedAtUtc: _utcNowProvider());
        }
    }

    public IReadOnlyList<WindowsServiceHealthInfo> QueryServices(
        IReadOnlyList<WindowsServiceHealthInfo> services,
        string? searchText,
        bool unhealthyOnly)
    {
        ArgumentNullException.ThrowIfNull(services);

        IEnumerable<WindowsServiceHealthInfo> filtered = services;
        if (unhealthyOnly)
            filtered = filtered.Where(s => !s.IsHealthy);

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            string query = searchText.Trim();
            filtered = filtered.Where(s =>
                s.ServiceName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Status.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.StartMode.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        return filtered.OrderBy(s => s.ServiceName, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
