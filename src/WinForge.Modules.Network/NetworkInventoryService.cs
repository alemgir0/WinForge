using WinForge.Core.Network;

namespace WinForge.Modules.Network;

public sealed class NetworkInventoryService
{
    private readonly INetworkInventoryProvider _provider;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public NetworkInventoryService(
        INetworkInventoryProvider provider,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            NetworkInventoryResult raw = await _provider.CollectAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var sorted = raw.Adapters
                .OrderByDescending(a => a.IsUp)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new NetworkInventoryResult(
                sorted,
                raw.IsPartial,
                raw.Diagnostics,
                raw.CollectedAtUtc);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new NetworkInventoryResult(
                Adapters: [],
                IsPartial: true,
                Diagnostics: [new NetworkInventoryDiagnostic("NetworkInventoryFailed", $"Failed to collect network adapters: {ex.Message}", ErrorCode: ex.HResult)],
                CollectedAtUtc: _utcNowProvider().ToUniversalTime());
        }
    }

    public IReadOnlyList<NetworkAdapterInfo> Query(
        IReadOnlyList<NetworkAdapterInfo> adapters,
        string? searchText,
        NetworkAdapterFilterStatus statusFilter)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        IEnumerable<NetworkAdapterInfo> query = adapters;

        if (statusFilter == NetworkAdapterFilterStatus.Up)
            query = query.Where(a => a.IsUp);
        else if (statusFilter == NetworkAdapterFilterStatus.Down)
            query = query.Where(a => !a.IsUp);

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            string term = searchText.Trim();
            query = query.Where(a =>
                a.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.Description.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.InterfaceType.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.MacAddress.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.IPv4Addresses.Any(ip => ip.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                a.DnsServerAddresses.Any(dns => dns.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return query
            .OrderByDescending(a => a.IsUp)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
