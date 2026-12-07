namespace WinForge.Core.Network;

public enum NetworkAdapterFilterStatus
{
    All = 0,
    Up = 1,
    Down = 2
}

public sealed record NetworkAdapterInfo(
    string Id,
    string Name,
    string Description,
    string InterfaceType,
    string OperationalStatus,
    bool IsUp,
    long SpeedBitsPerSecond,
    string MacAddress,
    bool? IsDhcpDnsEnabled,
    IReadOnlyList<string> IPv4Addresses,
    IReadOnlyList<string> IPv6Addresses,
    IReadOnlyList<string> GatewayAddresses,
    IReadOnlyList<string> DnsServerAddresses);

public sealed record NetworkInventoryDiagnostic(
    string Code,
    string Message,
    string? AdapterId = null,
    int? ErrorCode = null);

public sealed record NetworkInventoryResult(
    IReadOnlyList<NetworkAdapterInfo> Adapters,
    bool IsPartial,
    IReadOnlyList<NetworkInventoryDiagnostic> Diagnostics,
    DateTimeOffset CollectedAtUtc);

public interface INetworkInventoryProvider
{
    Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default);
}
